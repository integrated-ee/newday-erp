using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Payments;

/// <summary>What to settle: a payment or credit memo applied to open items of the same party, account and currency.</summary>
/// <param name="Applied">The payment or credit memo as it stands (it may have been opened by the same command).</param>
/// <param name="AppliedField">The command field naming it (<c>paymentNo</c>, <c>creditMemoNo</c>), or null when the command opened it.</param>
/// <param name="Applications">The items to apply it to, in order.</param>
/// <param name="PostingDate">The settlement date.</param>
/// <param name="SettlementId">The settlement's id: the id of the command that applies it.</param>
/// <param name="OnPosting">True only when a credit memo's posting applies it to its invoice (<c>SettlementApplied.OnPosting</c>).</param>
internal sealed record SettlementRequest(
    OpenItemState Applied,
    string? AppliedField,
    IReadOnlyList<PaymentApplication>? Applications,
    DateOnly PostingDate,
    Guid SettlementId,
    bool OnPosting = false);

/// <summary>The events and the entries of a settlement, or why it cannot be made.</summary>
/// <param name="Events">The settlement and each item's part, in line order.</param>
/// <param name="Entries">
/// The realised exchange difference entry (when the parts net to something in the base currency), then the write-off
/// entry (when an application wrote off the rest of its item); empty when neither.
/// </param>
/// <param name="Errors">The refusal; empty when the settlement can be made.</param>
internal sealed record SettlementOutcome(IReadOnlyList<EmittedEvent> Events, IReadOnlyList<JournalEntry> Entries, IReadOnlyList<TypedError> Errors);

/// <summary>
/// The settlement rule (spec "Settlement" and "Base-currency part of an item"): pure. Applying x of an item with
/// remaining (F, L) takes all of L when x is all of F, otherwise round(L × x / F) at the base precision, half away
/// from zero. The item-currency parts net to zero; the base-currency parts sum to D, and D ≠ 0 posts one entry:
/// the control account −D for the party and D on the realised loss (D &gt; 0) or gain (D &lt; 0) account. An application
/// with <see cref="PaymentApplication.WriteOffRemainder"/> takes the item's whole remaining amount: the paid part as
/// above, the rest written off within the payment setup's tolerance (spec docs/specs/fx-payments-write-off.md WO20–WO25),
/// so D is the lines' base amounts minus the written-off base amounts.
/// </summary>
internal static class Settlements
{
    public static SettlementOutcome Settle(SettlementRequest request, IReadContext reads)
    {
        var company = reads.Context.Company;
        var applied = request.Applied;
        var errors = new List<TypedError>();
        if (request.Applications is not { Count: > 0 } applications)
        {
            return Refused(new TypedError(PaymentErrors.NoApplications, "Name at least one open item to apply it to.", "applications", "applications-required"));
        }

        if (!IsOpen(applied))
        {
            return Refused(Closed(applied.Item.DocumentNo, request.AppliedField ?? "applications"));
        }

        var accounting = PaymentRules.AccountingCurrency(company, reads);
        if (accounting is not { } baseCurrency)
        {
            return Refused(PaymentRules.CompanyNotFound());
        }

        var itemCurrency = PaymentRules.CurrencyOf(company, applied.Item.Currency, baseCurrency, reads);
        if (itemCurrency is not { } currency)
        {
            return Refused(new TypedError(FinanceErrors.CurrencyNotFound, $"Currency '{applied.Item.Currency}' of {applied.Item.DocumentNo} does not exist.", request.AppliedField, "currency-exists", args: ErrorArgs.Of(("currency", applied.Item.Currency))));
        }

        var available = Math.Abs(applied.Remaining);
        var takes = new List<(OpenItemState Item, decimal Take, bool WriteOff, string At)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < applications.Count; i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"applications[{i}]");
            var application = applications[i];
            var documentNo = application?.DocumentNo;
            if (string.IsNullOrWhiteSpace(documentNo))
            {
                errors.Add(NotFound(documentNo, at + ".documentNo"));
                continue;
            }

            if (!seen.Add(documentNo))
            {
                errors.Add(new TypedError(PaymentErrors.DuplicateDocument, $"{documentNo} is named twice.", at + ".documentNo", "each-item-once"));
                continue;
            }

            var item = string.Equals(documentNo, applied.Item.DocumentNo, StringComparison.Ordinal) ? applied : OpenItems.Find(company, documentNo, reads);
            if (CheckItem(applied, item, documentNo, at + ".documentNo") is { } itemError)
            {
                errors.Add(itemError);
                continue;
            }

            var open = Math.Abs(item!.Remaining);
            decimal take;
            if (application!.Amount is { } amount)
            {
                if (amount <= 0m || amount >= PaymentRules.MaxAmount || decimal.Round(amount, currency.Decimals) != amount)
                {
                    errors.Add(new TypedError(
                        PaymentErrors.ApplicationAmountInvalid,
                        FormattableString.Invariant($"The amount to apply must be above 0 with at most {currency.Decimals} decimals ({currency.Code}); got {amount}."),
                        at + ".amount",
                        "application-amount-positive"));
                    continue;
                }

                if (amount > open)
                {
                    errors.Add(new TypedError(
                        PaymentErrors.AmountExceedsOpen,
                        FormattableString.Invariant($"{documentNo} has {open} {currency.Code} open; {amount} cannot be applied to it."),
                        at + ".amount",
                        "application-within-open"));
                    continue;
                }

                take = amount;
            }
            else
            {
                take = Math.Min(open, available);
            }

            if (take == 0m || take > available)
            {
                errors.Add(new TypedError(
                    PaymentErrors.AmountExceedsAvailable,
                    FormattableString.Invariant($"{applied.Item.DocumentNo} has only {available} {currency.Code} left to apply; {documentNo} would get {(take == 0m ? "nothing" : take.ToString(CultureInfo.InvariantCulture))}."),
                    at + ".amount",
                    "applications-within-available"));
                continue;
            }

            available -= take;
            takes.Add((item, take, application.WriteOffRemainder, at));
        }

        var before = new[] { applied }.Concat(takes.Select(t => t.Item)).FirstOrDefault(i => request.PostingDate < i.Item.PostingDate);
        if (before is not null)
        {
            errors.Add(new TypedError(
                PaymentErrors.BeforeItem,
                FormattableString.Invariant($"The settlement cannot be dated {request.PostingDate:yyyy-MM-dd}, before {before.Item.DocumentNo} was posted ({before.Item.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "settlement-on-or-after-items"));
        }

        if (errors.Count > 0)
        {
            return new SettlementOutcome([], [], errors);
        }

        var total = takes.Sum(t => t.Take);
        var lines = new List<SettlementLine> { Line(applied, total, baseCurrency) };
        var writeOffs = new List<SettlementWriteOff>();
        PaymentSetupState? setup = null;
        foreach (var (item, take, writeOff, at) in takes)
        {
            var paid = Line(item, take, baseCurrency);
            if (!writeOff || paid.Amount == item.Remaining)
            {
                lines.Add(paid);
                continue;
            }

            // The item's line is its whole remaining amount: the paid part plus the rest, written off.
            setup ??= PaymentRules.SetupOf(company, reads);
            var rest = item.Remaining - paid.Amount;
            var restAccounting = item.RemainingAccounting - paid.AmountAccounting;
            var (account, writeOffErrors) = WriteOffs.Check(company, setup, item, rest, restAccounting, baseCurrency, at + ".writeOffRemainder", reads);
            errors.AddRange(writeOffErrors);
            lines.Add(new SettlementLine(item.Item.DocumentNo, item.Remaining, item.RemainingAccounting));
            writeOffs.Add(new SettlementWriteOff(item.Item.DocumentNo, rest, restAccounting, account ?? ""));
        }

        if (errors.Count > 0)
        {
            return new SettlementOutcome([], [], errors);
        }

        var difference = lines.Sum(l => l.AmountAccounting) - writeOffs.Sum(w => w.AmountAccounting);
        string? gainLossAccount = null;
        if (difference != 0m)
        {
            setup ??= PaymentRules.SetupOf(company, reads);
            gainLossAccount = difference < 0m ? setup.RealizedGainsAccount : setup.RealizedLossesAccount;
            if (gainLossAccount is null)
            {
                var what = difference < 0m ? "gains" : "losses";
                return Refused(new TypedError(
                    FinanceErrors.SetupMissingAccount,
                    FormattableString.Invariant($"The settlement realises an exchange {(difference < 0m ? "gain" : "loss")} of {Math.Abs(difference)} {baseCurrency.Code}, but the payment setup has no realised exchange {what} account."),
                    rule: "realized-exchange-account-set",
                    suggestion: new SuggestedCommand(PaymentRules.Name<SetPaymentSetup>(), $"Set the realised exchange {what} account in the payment setup.")));
            }

            // The setup checked the account when it was set; it may have been blocked since.
            if (PaymentRules.IsBlocked(company, gainLossAccount, reads))
            {
                return Refused(PaymentRules.AccountBlocked(gainLossAccount, null));
            }
        }

        var settlement = new SettlementApplied(
            request.SettlementId,
            applied.Item.DocumentNo,
            applied.Item.Party,
            applied.Item.Account,
            applied.Item.Currency,
            request.PostingDate,
            lines,
            -difference,
            gainLossAccount,
            // A payment-time write-off has no reason of its own (WO20, WO27); any reason the caller gave is kept only in the audit provenance.
            writeOffs.Count == 0 ? null : writeOffs,
            OnPosting: request.OnPosting);
        var events = new List<EmittedEvent> { new(PaymentStreams.Settlement(company, request.SettlementId), settlement) };
        // The applied item was applied with every other item; each other item with the applied one only.
        var targets = lines.Skip(1).Select(l => l.DocumentNo).ToArray();
        foreach (var line in lines)
        {
            string[] counter = line == lines[0] ? targets : [applied.Item.DocumentNo];
            events.Add(new EmittedEvent(
                PaymentStreams.OpenItem(company, line.DocumentNo),
                new OpenItemSettled(line.DocumentNo, request.SettlementId, request.PostingDate, line.Amount, line.AmountAccounting, counter)));
        }

        return new SettlementOutcome(events, Entries(settlement, baseCurrency, currency), []);
    }

    /// <summary>
    /// The entries a settlement posts, in order: the realised exchange difference entry (when it has a gain or loss
    /// account), then the write-off entry (when it has write-offs). <c>settlement.unapply</c> reverses exactly these.
    /// </summary>
    /// <param name="settlement">The settlement.</param>
    /// <param name="accounting">The base currency.</param>
    /// <param name="itemCurrency">The currency of the settlement's items.</param>
    public static IReadOnlyList<JournalEntry> Entries(SettlementApplied settlement, Currency accounting, Currency itemCurrency)
    {
        var entries = new List<JournalEntry>(2);
        if (settlement.GainLossAccount is not null)
        {
            entries.Add(ExchangeEntry(settlement, accounting, itemCurrency));
        }

        if (settlement.WriteOffs is { Count: > 0 })
        {
            entries.Add(WriteOffs.Entry(settlement, accounting, itemCurrency));
        }

        return entries;
    }

    /// <summary>
    /// The realised exchange difference entry of a settlement, dated the settlement date with the applied document's
    /// number: the control account −D naming the party (a source amount of 0 in a foreign item currency, so the
    /// party's balance in that currency is untouched) and D on the gain or loss account. Line texts: the documents. Kind
    /// <see cref="PaymentEntryKinds.ExchangeDifference"/>.
    /// </summary>
    public static JournalEntry ExchangeEntry(SettlementApplied settlement, Currency accounting, Currency itemCurrency)
    {
        var difference = -settlement.RealizedGainLoss;
        var text = string.Join(' ', settlement.Lines.Select(l => l.DocumentNo));
        return new JournalEntry(
            settlement.PostingDate,
            [
                new JournalLine(
                    settlement.Account,
                    new Money(-difference, accounting),
                    Dimensions.None,
                    SourceAmount: itemCurrency == accounting ? null : new Money(0m, itemCurrency),
                    Description: text,
                    Party: settlement.Party),
                new JournalLine(settlement.GainLossAccount!, new Money(difference, accounting), Dimensions.None, Description: text),
            ],
            settlement.DocumentNo,
            kind: PaymentEntryKinds.ExchangeDifference);
    }

    /// <summary>True while something of the item is open and its document was not reversed.</summary>
    public static bool IsOpen(OpenItemState item) => item.ReversedOn is null && item.Remaining != 0m;

    /// <summary>One item's part: <paramref name="take"/> (positive) of its remaining, signed like the item.</summary>
    internal static SettlementLine Line(OpenItemState item, decimal take, Currency accounting)
    {
        var amount = Math.Sign(item.Remaining) * take;
        var amountAccounting = amount == item.Remaining
            ? item.RemainingAccounting
            : decimal.Round(item.RemainingAccounting * amount / item.Remaining, accounting.Decimals, MidpointRounding.AwayFromZero);
        return new SettlementLine(item.Item.DocumentNo, amount, amountAccounting);
    }

    private static TypedError? CheckItem(OpenItemState applied, OpenItemState? item, string documentNo, string field)
    {
        if (item is null)
        {
            return NotFound(documentNo, field);
        }

        if (item.Item.Party != applied.Item.Party)
        {
            return new TypedError(
                PaymentErrors.PartyMismatch,
                $"{documentNo} belongs to {item.Item.PartyName}, not to {applied.Item.PartyName}.",
                field,
                "same-party");
        }

        if (!string.Equals(item.Item.Currency, applied.Item.Currency, StringComparison.Ordinal))
        {
            return new TypedError(
                PaymentErrors.CurrencyMismatch,
                $"{documentNo} is in {item.Item.Currency}, {applied.Item.DocumentNo} in {applied.Item.Currency}; items of different currencies are not settled with each other.",
                field,
                "same-currency");
        }

        if (!string.Equals(item.Item.Account, applied.Item.Account, StringComparison.Ordinal))
        {
            return new TypedError(
                PaymentErrors.AccountMismatch,
                $"{documentNo} is on account {item.Item.Account}, {applied.Item.DocumentNo} on {applied.Item.Account}; settling them would leave both balances on the accounts.",
                field,
                "same-control-account");
        }

        if (!IsOpen(item))
        {
            return Closed(documentNo, field);
        }

        return Math.Sign(item.Remaining) == Math.Sign(applied.Remaining)
            ? new TypedError(
                PaymentErrors.NotOpposite,
                $"{documentNo} and {applied.Item.DocumentNo} are on the same side of the account; a payment or credit memo settles invoices.",
                field,
                "opposite-items")
            : null;
    }

    internal static TypedError NotFound(string? documentNo, string field) => new(
        PaymentErrors.DocumentNotFound,
        $"No open item has the number '{documentNo}'.",
        field,
        "open-item-exists",
        args: ErrorArgs.Of(("no", documentNo)));

    internal static TypedError Closed(string documentNo, string field) => new(
        PaymentErrors.ItemClosed,
        $"Nothing of {documentNo} is open.",
        field,
        "item-open");

    private static SettlementOutcome Refused(TypedError error) => new([], [], [error]);
}
