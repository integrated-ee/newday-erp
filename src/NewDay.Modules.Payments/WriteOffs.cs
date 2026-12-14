using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Payments;

/// <summary>
/// Writing off what remains of an open item (spec docs/specs/fx-payments-write-off.md WO1–WO25): the tolerance and
/// account rules shared by <see cref="WriteOffOpenItem"/> and an application's
/// <see cref="PaymentApplication.WriteOffRemainder"/>, the write-off entry, and the handler of
/// <c>settlement.write-off</c>. A write-off is a settlement, so <c>settlement.unapply</c> is its compensating command.
/// Pure: reads through the context.
/// </summary>
internal static class WriteOffs
{
    /// <summary>
    /// Checks the remainder of an item against the payment setup. Within the write-off tolerance: the remainder's base
    /// amount plus what live settlements already wrote off of the same item (so repeated pay, write-off, unapply and
    /// reverse cycles cannot write off more than the tolerance in total); none set means nothing can be written off, and
    /// a tolerance of 0 allows only remainders of 0.00 in the base currency. The account is the one of its direction: a
    /// debit remainder (the company was owed it) to the losses account, a credit remainder to the gains account; the
    /// direction is the base amount's sign, or the item-currency amount's when the base amount is 0.00. An account is only
    /// required, and checked for being blocked, when a line will post to it (a base amount other than 0.00, spec open
    /// question 12); otherwise the direction's account is named when set and "" when not.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="setup">The company's payment setup.</param>
    /// <param name="item">The item a part of which is written off.</param>
    /// <param name="remaining">The part to write off in the item currency, signed like the item.</param>
    /// <param name="remainingAccounting">The part to write off in the base currency, signed like the item.</param>
    /// <param name="accounting">The base currency.</param>
    /// <param name="field">The command field the tolerance error names.</param>
    /// <param name="reads">The read context.</param>
    /// <returns>The account to name (null when refused) and the errors.</returns>
    public static (string? Account, IReadOnlyList<TypedError> Errors) Check(
        CompanyId company,
        PaymentSetupState setup,
        OpenItemState item,
        decimal remaining,
        decimal remainingAccounting,
        Currency accounting,
        string field,
        IReadContext reads)
    {
        var amount = Math.Abs(remainingAccounting);
        var writtenOff = WrittenOff(company, item, reads);
        if (setup.WriteOffTolerance is not { } tolerance || writtenOff + amount > tolerance)
        {
            var limit = PaymentRules.Text(setup.WriteOffTolerance ?? 0m, accounting.Decimals);
            var text = PaymentRules.Text(amount, accounting.Decimals);
            var before = PaymentRules.Text(writtenOff, accounting.Decimals);
            return (null, [new TypedError(
                PaymentErrors.WriteOffOverTolerance,
                setup.WriteOffTolerance is null
                    ? $"{text} {accounting.Code} cannot be written off: the payment setup has no write-off tolerance."
                    : writtenOff == 0m
                        ? $"{text} {accounting.Code} is more than the write-off tolerance of {limit} {accounting.Code}."
                        : $"{text} {accounting.Code} on top of the {before} {accounting.Code} already written off of {item.Item.DocumentNo} is more than the write-off tolerance of {limit} {accounting.Code}.",
                field,
                "write-off-within-tolerance",
                new SuggestedCommand(PaymentRules.Name<SetPaymentSetup>(), "Record the missing payment or a credit memo, or set a higher write-off tolerance in the payment setup."),
                ErrorArgs.Of(("remaining", text), ("tolerance", limit), ("writtenOff", before)))]);
        }

        var debit = remainingAccounting != 0m ? remainingAccounting > 0m : remaining > 0m;
        var account = debit ? setup.WriteOffLossesAccount : setup.WriteOffGainsAccount;
        if (remainingAccounting == 0m)
        {
            // Nothing posts to the write-off account (only the item-currency amount closes): it is not required.
            return (account ?? "", []);
        }

        if (account is null)
        {
            var what = debit ? "losses" : "gains";
            return (null, [new TypedError(
                FinanceErrors.SetupMissingAccount,
                $"The payment setup has no write-off {what} account to write off {PaymentRules.Text(amount, accounting.Decimals)} {accounting.Code} to.",
                rule: "write-off-account-set",
                suggestion: new SuggestedCommand(PaymentRules.Name<SetPaymentSetup>(), $"Set the write-off {what} account in the payment setup."))]);
        }

        // The setup checked the account when it was set; it may have been blocked since.
        return PaymentRules.IsBlocked(company, account, reads)
            ? (null, [PaymentRules.AccountBlocked(account, null)])
            : (account, []);
    }

    /// <summary>
    /// The base amounts the item's settlements that still hold wrote off of it, absolute and summed (each live settlement's
    /// write-offs naming the item, read from the settlement).
    /// </summary>
    private static decimal WrittenOff(CompanyId company, OpenItemState item, IReadContext reads) =>
        item.Settlements
            .Where(s => s.UnappliedOn is null)
            .Select(s => reads.Get<SettlementState>(PaymentStreams.Settlement(company, s.SettlementId))?.Settlement.WriteOffs)
            .OfType<IReadOnlyList<SettlementWriteOff>>()
            .SelectMany(w => w)
            .Where(w => string.Equals(w.DocumentNo, item.Item.DocumentNo, StringComparison.Ordinal))
            .Sum(w => Math.Abs(w.AmountAccounting));

    /// <summary>
    /// The write-off entry of a settlement, dated the settlement date with its document number. Per write-off: the
    /// control account minus the written-off base amount, naming the party (with the item-currency amount as source
    /// amount when the items are in a foreign currency), then the write-off account plus it (left out when it is 0.00,
    /// spec open question 12). Line texts: the reason of <c>settlement.write-off</c>, otherwise
    /// <c>{settlement's document} {item}</c>. Kind <see cref="PaymentEntryKinds.WriteOff"/>.
    /// </summary>
    /// <param name="settlement">A settlement with write-offs.</param>
    /// <param name="accounting">The base currency.</param>
    /// <param name="itemCurrency">The items' currency.</param>
    public static JournalEntry Entry(SettlementApplied settlement, Currency accounting, Currency itemCurrency)
    {
        var foreign = itemCurrency != accounting;
        var lines = new List<JournalLine>();
        foreach (var writeOff in settlement.WriteOffs ?? [])
        {
            var text = settlement.Reason ?? settlement.DocumentNo + " " + writeOff.DocumentNo;
            lines.Add(new JournalLine(
                settlement.Account,
                new Money(-writeOff.AmountAccounting, accounting),
                Dimensions.None,
                SourceAmount: foreign ? new Money(-writeOff.Amount, itemCurrency) : null,
                Description: text,
                Party: settlement.Party));
            if (writeOff.AmountAccounting != 0m)
            {
                lines.Add(new JournalLine(writeOff.Account, new Money(writeOff.AmountAccounting, accounting), Dimensions.None, Description: text));
            }
        }

        return new JournalEntry(settlement.PostingDate, lines, settlement.DocumentNo, kind: PaymentEntryKinds.WriteOff);
    }

    /// <summary>The handler of <see cref="WriteOffOpenItem"/>: a settlement of one line, the item's remainder, written off.</summary>
    public static Decision WriteOff(WriteOffOpenItem c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (PaymentRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(PaymentRules.CompanyNotFound());
        }

        var item = string.IsNullOrWhiteSpace(c.DocumentNo) ? null : OpenItems.Find(company, c.DocumentNo, reads);
        if (item is null)
        {
            return Decision.Refuse(Settlements.NotFound(c.DocumentNo, "documentNo"));
        }

        if (!Settlements.IsOpen(item))
        {
            return Decision.Refuse(Settlements.Closed(item.Item.DocumentNo, "documentNo"));
        }

        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(new TypedError(PaymentErrors.ReasonRequired, "Give the reason for the write-off.", "reason", "write-off-reason"));
        }

        if (c.PostingDate < item.Item.PostingDate)
        {
            errors.Add(new TypedError(
                PaymentErrors.BeforeItem,
                FormattableString.Invariant($"The write-off cannot be dated {c.PostingDate:yyyy-MM-dd}, before {item.Item.DocumentNo} was posted ({item.Item.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "settlement-on-or-after-items"));
        }

        if (PaymentRules.CheckPeriod(company, c.PostingDate, PaymentRules.Name<WriteOffOpenItem>(), reads) is { } periodError)
        {
            errors.Add(periodError);
        }

        var (account, writeOffErrors) = Check(company, PaymentRules.SetupOf(company, reads), item, item.Remaining, item.RemainingAccounting, accounting, "documentNo", reads);
        errors.AddRange(writeOffErrors);
        var currency = PaymentRules.CurrencyOf(company, item.Item.Currency, accounting, reads);
        if (currency is null)
        {
            errors.Add(new TypedError(FinanceErrors.CurrencyNotFound, $"Currency '{item.Item.Currency}' of {item.Item.DocumentNo} does not exist.", "documentNo", "currency-exists", args: ErrorArgs.Of(("currency", item.Item.Currency))));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var settlement = new SettlementApplied(
            c.CommandId,
            item.Item.DocumentNo,
            item.Item.Party,
            item.Item.Account,
            item.Item.Currency,
            c.PostingDate,
            [new SettlementLine(item.Item.DocumentNo, item.Remaining, item.RemainingAccounting)],
            0m,
            null,
            [new SettlementWriteOff(item.Item.DocumentNo, item.Remaining, item.RemainingAccounting, account!)],
            c.Reason.Trim());
        return Decision
            .Emit(PaymentStreams.Settlement(company, c.CommandId), settlement)
            .AndEmit(PaymentStreams.OpenItem(company, item.Item.DocumentNo), new OpenItemSettled(item.Item.DocumentNo, c.CommandId, c.PostingDate, item.Remaining, item.RemainingAccounting, []))
            .AndPost(Entry(settlement, accounting, currency!.Value));
    }
}
