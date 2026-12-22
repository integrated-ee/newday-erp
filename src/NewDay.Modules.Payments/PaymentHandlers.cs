using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>
/// The handlers of the payments commands. Pure: the command and what it reads in, a decision out. A payment posts
/// one entry (bank and control account), opens its item and, with applications, settles in the same decision.
/// </summary>
internal static class PaymentHandlers
{
    public static Decision RecordReceived(RecordReceivedPayment c, IReadContext reads) =>
        Record(c.CommandId, PaymentRules.Name<RecordReceivedPayment>(), PaymentDirection.Received, OpenItemKinds.Payment, SalesStreams.Party(c.CustomerId), c.PostingDate, c.BankAccount, c.Amount, c.Currency, c.BankAmount, c.Reference, c.Applications, reads);

    public static Decision RecordMade(RecordMadePayment c, IReadContext reads) =>
        Record(c.CommandId, PaymentRules.Name<RecordMadePayment>(), PaymentDirection.Made, OpenItemKinds.Payment, PaymentStreams.Vendor(c.VendorId), c.PostingDate, c.BankAccount, c.Amount, c.Currency, c.BankAmount, c.Reference, c.Applications, reads);

    /// <summary>A refund from a vendor (spec docs/specs/refunds.md §1): money in, series PR, an item of kind <c>vendor-refund</c>.</summary>
    public static Decision RecordVendorRefund(RecordVendorRefund c, IReadContext reads) =>
        Record(c.CommandId, PaymentRules.Name<RecordVendorRefund>(), PaymentDirection.Received, OpenItemKinds.VendorRefund, PaymentStreams.Vendor(c.VendorId), c.PostingDate, c.BankAccount, c.Amount, c.Currency, c.BankAmount, c.Reference, c.Applications, reads);

    /// <summary>A refund to a customer (spec docs/specs/refunds.md §2): money out, series PM, an item of kind <c>customer-refund</c>.</summary>
    public static Decision RecordCustomerRefund(RecordCustomerRefund c, IReadContext reads) =>
        Record(c.CommandId, PaymentRules.Name<RecordCustomerRefund>(), PaymentDirection.Made, OpenItemKinds.CustomerRefund, SalesStreams.Party(c.CustomerId), c.PostingDate, c.BankAccount, c.Amount, c.Currency, c.BankAmount, c.Reference, c.Applications, reads);

    public static Decision Reverse(ReversePayment c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (PaymentRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(PaymentRules.CompanyNotFound());
        }

        var state = string.IsNullOrWhiteSpace(c.PaymentNo) ? null : reads.Get<PaymentState>(PaymentStreams.Payment(company, c.PaymentNo));
        if (state is null)
        {
            return Decision.Refuse(new TypedError(PaymentErrors.PaymentNotFound, $"No payment has the number '{c.PaymentNo}'.", "paymentNo", "payment-exists", args: ErrorArgs.Of(("no", c.PaymentNo))));
        }

        var payment = state.Payment;
        if (state.ReversedOn is { } reversedOn)
        {
            return Decision.Refuse(new TypedError(
                PaymentErrors.PaymentAlreadyReversed,
                FormattableString.Invariant($"Payment {payment.No} was already reversed on {reversedOn:yyyy-MM-dd}."),
                "paymentNo",
                "reverse-once"));
        }

        var errors = new List<TypedError>();
        var item = OpenItems.Find(company, payment.No, reads);
        if (item is not null && item.Settlements.Any(s => s.UnappliedOn is null))
        {
            var counter = item.Settlements.Where(s => s.UnappliedOn is null).SelectMany(s => s.CounterDocuments).Distinct(StringComparer.Ordinal).ToArray();
            errors.Add(new TypedError(
                PaymentErrors.PaymentApplied,
                counter.Length == 0
                    ? $"Payment {payment.No} has a write-off; unapply it first."
                    : $"Payment {payment.No} is applied to {string.Join(", ", counter)}; unapply it first.",
                "paymentNo",
                "reverse-unapplied-only",
                new SuggestedCommand(PaymentRules.Name<UnapplySettlement>(), $"Unapply every settlement of {payment.No}, then reverse it.")));
        }

        if (c.PostingDate < payment.PostingDate)
        {
            errors.Add(new TypedError(
                PaymentErrors.ReverseBeforePayment,
                FormattableString.Invariant($"The reversal cannot be dated before the payment ({payment.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "reverse-on-or-after-payment"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var currency = PaymentRules.CurrencyOf(company, payment.Currency, accounting, reads)
            ?? throw new InvalidOperationException($"Currency {payment.Currency} of payment {payment.No} no longer exists; currencies are never deleted.");
        return Decision
            .Emit(PaymentStreams.Payment(company, payment.No), new PaymentReversed(payment.No, c.PostingDate))
            .AndEmit(PaymentStreams.OpenItem(company, payment.No), new OpenItemReversed(payment.No, c.PostingDate))
            .AndPost(PaymentEntry(payment, accounting, currency).Reverse(c.PostingDate));
    }

    public static Decision ApplyPayment(ApplyPayment c, IReadContext reads) =>
        Apply(c.CommandId, c.PaymentNo, "paymentNo", OpenItemRole.Payment, c.PostingDate, c.Applications, PaymentRules.Name<ApplyPayment>(), reads);

    public static Decision ApplyCreditMemo(ApplyCreditMemo c, IReadContext reads) =>
        Apply(c.CommandId, c.CreditMemoNo, "creditMemoNo", OpenItemRole.CreditMemo, c.PostingDate, c.Applications, PaymentRules.Name<ApplyCreditMemo>(), reads);

    public static Decision Unapply(UnapplySettlement c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (PaymentRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(PaymentRules.CompanyNotFound());
        }

        var state = reads.Get<SettlementState>(PaymentStreams.Settlement(company, c.SettlementId));
        if (state is null)
        {
            return Decision.Refuse(new TypedError(PaymentErrors.SettlementNotFound, $"No settlement has the id {c.SettlementId:D}.", "settlementId", "settlement-exists"));
        }

        var settlement = state.Settlement;
        if (state.UnappliedOn is { } unappliedOn)
        {
            return Decision.Refuse(new TypedError(
                PaymentErrors.AlreadyUnapplied,
                FormattableString.Invariant($"The settlement was already unapplied on {unappliedOn:yyyy-MM-dd}."),
                "settlementId",
                "unapply-once"));
        }

        var errors = new List<TypedError>();
        if (c.PostingDate < settlement.PostingDate)
        {
            errors.Add(new TypedError(
                PaymentErrors.UnapplyBeforeApply,
                FormattableString.Invariant($"The unapplication cannot be dated before the settlement ({settlement.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "unapply-on-or-after-apply"));
        }

        if (PaymentRules.CheckPeriod(company, c.PostingDate, PaymentRules.Name<UnapplySettlement>(), reads) is { } periodError)
        {
            errors.Add(periodError);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var decision = Decision.Emit(PaymentStreams.Settlement(company, settlement.SettlementId), new SettlementUnapplied(settlement.SettlementId, c.PostingDate));
        foreach (var line in settlement.Lines)
        {
            decision = decision.AndEmit(
                PaymentStreams.OpenItem(company, line.DocumentNo),
                new OpenItemUnsettled(line.DocumentNo, settlement.SettlementId, c.PostingDate, line.Amount, line.AmountAccounting));
        }

        if (settlement.GainLossAccount is null && settlement.WriteOffs is not { Count: > 0 })
        {
            return decision;
        }

        var currency = PaymentRules.CurrencyOf(company, settlement.Currency, accounting, reads)
            ?? throw new InvalidOperationException($"Currency {settlement.Currency} of settlement {settlement.SettlementId:D} no longer exists; currencies are never deleted.");
        return Settlements.Entries(settlement, accounting, currency).Aggregate(decision, (d, entry) => d.AndPost(entry.Reverse(c.PostingDate)));
    }

    public static Decision SetSetup(SetPaymentSetup c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (PaymentRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(PaymentRules.CompanyNotFound());
        }

        var stream = PaymentStreams.Setup(company);
        var current = reads.Get<PaymentSetupState>(stream);
        var setup = current ?? PaymentRules.Default;
        var errors = new List<TypedError>();
        if (c.ReferenceScheme is { } scheme && reads.Provide(PaymentReferences.Schemes, new ReferenceSchemeRequest(scheme)) is null)
        {
            errors.Add(new TypedError(
                PaymentErrors.UnknownScheme,
                $"No installed module supplies the payment reference scheme '{scheme}'.",
                "referenceScheme",
                "scheme-installed"));
        }

        var gains = Account(c.RealizedGainsAccount, setup.RealizedGainsAccount, "realizedGainsAccount", "realised exchange differences post to it directly");
        var losses = Account(c.RealizedLossesAccount, setup.RealizedLossesAccount, "realizedLossesAccount", "realised exchange differences post to it directly");
        var writeOffGains = Account(c.WriteOffGainsAccount, setup.WriteOffGainsAccount, "writeOffGainsAccount", "written-off remainders post to it directly");
        var writeOffLosses = Account(c.WriteOffLossesAccount, setup.WriteOffLossesAccount, "writeOffLossesAccount", "written-off remainders post to it directly");
        if (c.WriteOffTolerance is { } tolerance
            && (tolerance < 0m || tolerance >= PaymentRules.MaxAmount || decimal.Round(tolerance, accounting.Decimals) != tolerance))
        {
            errors.Add(new TypedError(
                PaymentErrors.ToleranceInvalid,
                FormattableString.Invariant($"The write-off tolerance must be 0 or more with at most {accounting.Decimals} decimals ({accounting.Code}); got {tolerance}."),
                "writeOffTolerance",
                "write-off-tolerance-valid"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var next = new PaymentSetupState(
            c.ReferenceScheme ?? setup.ReferenceScheme,
            gains,
            losses,
            c.WriteOffTolerance ?? setup.WriteOffTolerance,
            writeOffGains,
            writeOffLosses);
        return current == next ? Decision.None : Decision.Save(stream, next);

        string? Account(string? given, string? kept, string field, string purpose)
        {
            if (given is null)
            {
                return kept;
            }

            if (given.Length == 0)
            {
                return null;
            }

            if (PaymentRules.CheckDirectAccount(company, given, field, purpose, reads) is { } accountError)
            {
                errors.Add(accountError);
            }

            return given;
        }
    }

    /// <summary>
    /// The entry of a payment: received (money in: a payment from a customer or a refund from a vendor), the bank debited
    /// and the party's control account credited; made (money out: a payment to a vendor or a refund to a customer), the
    /// party's control account debited and the bank credited. In a foreign currency each line carries the payment
    /// amount as its source amount, except the bank line of a payment with a bank amount: that account is a
    /// base-currency account and moved by exactly the bank amount (spec fx-payments-write-off, open question 3).
    /// Both lines read "{no}". Kind <see cref="PaymentEntryKinds.Payment"/>.
    /// </summary>
    internal static JournalEntry PaymentEntry(PaymentRecorded p, Currency accounting, Currency currency)
    {
        var foreign = currency != accounting;
        // ADR 0024: ledger texts name no one; the party reference names the party.
        var text = p.No;
        var sign = p.Direction == PaymentDirection.Received ? 1m : -1m; // the bank side: debit when received
        var bankSource = foreign && p.BankAmount is null ? new Money(sign * p.Amount, currency) : (Money?)null;
        var bank = new JournalLine(p.BankAccount, new Money(sign * p.AmountAccounting, accounting), Dimensions.None, SourceAmount: bankSource, Description: text);
        var control = new JournalLine(p.ControlAccount, new Money(-sign * p.AmountAccounting, accounting), Dimensions.None, SourceAmount: foreign ? new Money(-sign * p.Amount, currency) : null, Description: text, Party: p.Party);
        return new JournalEntry(p.PostingDate, p.Direction == PaymentDirection.Received ? [bank, control] : [control, bank], p.No, kind: PaymentEntryKinds.Payment);
    }

    private static Decision Record(
        Guid commandId,
        string command,
        PaymentDirection direction,
        string kind,
        PartyRef party,
        DateOnly postingDate,
        string bankAccount,
        decimal amount,
        string? currencyCode,
        decimal? bankAmount,
        string? reference,
        IReadOnlyList<PaymentApplication>? applications,
        IReadContext reads)
    {
        var company = reads.Context.Company;
        Prefetch(company, party, bankAccount, reference, applications, reads);
        if (PaymentRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(PaymentRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        var currency = PaymentCurrency(company, currencyCode, bankAmount, postingDate, accounting, reads);
        if (currency.Error is { } currencyError)
        {
            errors.Add(currencyError);
        }

        if (bankAmount is { } given && CheckBankAmount(given, currencyCode, accounting) is { } bankAmountError)
        {
            errors.Add(bankAmountError);
        }

        if (amount <= 0m || amount >= PaymentRules.MaxAmount || (currency.Found && decimal.Round(amount, currency.Currency.Decimals) != amount))
        {
            errors.Add(new TypedError(
                PaymentErrors.AmountInvalid,
                currency.Found
                    ? FormattableString.Invariant($"The amount must be above 0 and below {PaymentRules.MaxAmount} with at most {currency.Currency.Decimals} decimals ({currency.Currency.Code}); got {amount}.")
                    : FormattableString.Invariant($"The amount must be above 0 and below {PaymentRules.MaxAmount}; got {amount}."),
                "amount",
                "amount-positive"));
        }

        if (PaymentRules.CheckBankAccount(company, bankAccount, "bankAccount", reads) is { } bankError)
        {
            errors.Add(bankError);
        }

        // The party's kind, not the money's direction, names the field: a refund from a vendor is money in (refunds RF12, RF24).
        var customer = party.Kind == SalesStreams.CustomerPartyKind;
        var partyField = customer ? "customerId" : "vendorId";
        var lookup = reads.Provide(PaymentSlots.Parties, new PartyRequest(party));
        if (lookup is null)
        {
            errors.Add(customer
                ? PaymentRules.CustomerNotFound(Guid.Parse(party.Id), partyField)
                : new TypedError(PaymentErrors.PartyNotFound, $"No installed module knows {party}.", partyField, "party-exists"));
        }
        else if (lookup.Error is { } partyError)
        {
            errors.Add(partyError);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The series is the company's rule numbering.series (reservation-due-date-numbering-rules Model §3); built-in: today's
        // choice by direction.
        var received = direction == PaymentDirection.Received;
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company,
            received ? PaymentNumberSeries.ReceivedKind : PaymentNumberSeries.MadeKind,
            received ? PaymentNumberSeries.Received : PaymentNumberSeries.Made,
            command,
            postingDate,
            postingDate,
            party,
            null,
            currency.Currency.Code));
        // With a bank amount the base amount is what the bank moved; the rate only records it (information).
        var amountAccounting = bankAmount ?? PaymentRules.Round(amount * currency.Rate, accounting);
        var rate = bankAmount is { } moved ? decimal.Round(moved / amount, 10, MidpointRounding.AwayFromZero) : currency.Rate;
        var quoted = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        var sign = direction == PaymentDirection.Received ? -1m : 1m; // the payment's item, as on the control account
        var applying = (applications ?? []).Select(a => a?.DocumentNo).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var suggestions = quoted is null ? [] : Suggestions(company, quoted, party, sign, applying, reads);
        var deviation = bankAmount is null ? null : RateDeviation(company, currencyCode, postingDate, rate, reads);
        return Decision.WithNumber(series, no =>
        {
            var recorded = new PaymentRecorded(
                no.Value,
                direction,
                party,
                lookup!.Name!,
                bankAccount,
                lookup.ControlAccount!,
                postingDate,
                currency.Currency.Code,
                rate,
                amount,
                amountAccounting,
                quoted,
                suggestions,
                bankAmount);
            var item = new OpenItemOpened(
                no.Value,
                kind,
                OpenItemRole.Payment,
                party,
                recorded.PartyName,
                recorded.ControlAccount,
                postingDate,
                postingDate,
                postingDate,
                recorded.Currency,
                recorded.ExchangeRate,
                sign * amount,
                sign * amountAccounting,
                null);
            var opened = OpenItems.Open(item, reads);
            if (opened.Errors.Count > 0)
            {
                return Decision.Refuse(opened.Errors);
            }

            var decision = Decision.Emit(PaymentStreams.Payment(reads.Context.Company, no.Value), recorded);
            decision = opened.Events.Aggregate(decision, (d, e) => d.AndEmit(e.Stream, e.Event));
            decision = decision.AndPost(PaymentEntry(recorded, accounting, currency.Currency));
            if (deviation is not null)
            {
                decision = decision.AndWarn(deviation);
            }

            if (applications is not { Count: > 0 })
            {
                return decision;
            }

            var settled = Settlements.Settle(
                new SettlementRequest(new OpenItemState(item, item.Amount, item.AmountAccounting, [], null), null, applications, postingDate, commandId),
                reads);
            if (settled.Errors.Count > 0)
            {
                return Decision.Refuse(settled.Errors);
            }

            decision = settled.Events.Aggregate(decision, (d, e) => d.AndEmit(e.Stream, e.Event));
            return settled.Entries.Aggregate(decision, (d, entry) => d.AndPost(entry));
        });
    }

    /// <summary>
    /// Names what recording a payment reads, known from the command (docs/adr/0047-prefetch-hint.md): the company, the bank
    /// account, the quoted reference's documents, the items it applies and, read by the kernel for the control line, the party.
    /// </summary>
    private static void Prefetch(
        CompanyId company, PartyRef party, string? bankAccount, string? reference, IReadOnlyList<PaymentApplication>? applications, IReadContext reads)
    {
        var soon = new List<StreamId> { FinanceStreams.Company(company) };
        if (FinanceCodes.IsValid(bankAccount))
        {
            soon.Add(FinanceStreams.Account(company, bankAccount!));
        }

        if (PersonalDataLedgers.SubjectOf(party) is { } subject)
        {
            soon.Add(subject.Stream);
        }

        if (!string.IsNullOrWhiteSpace(reference) && PaymentReferences.Normalize(reference) is var quoted && PaymentReferences.IsLettersAndDigits(quoted))
        {
            soon.Add(PaymentStreams.Reference(company, quoted));
        }

        soon.AddRange((applications ?? []).Select(a => a?.DocumentNo).Where(no => !string.IsNullOrWhiteSpace(no)).Take(IReadContext.MaxPrefetch).Select(no => PaymentStreams.OpenItem(company, no!)));
        reads.Prefetch(soon);
    }

    /// <summary>
    /// The payment's currency. Without a bank amount, with its rate valid on the posting date (finance's lookup and
    /// errors). With one in a foreign currency, only the currency and its precision: the bank amount is the base amount,
    /// so no rate is looked up (spec fx-payments-write-off).
    /// </summary>
    private static CurrencyLookup PaymentCurrency(CompanyId company, string? code, decimal? bankAmount, DateOnly postingDate, Currency accounting, IReadContext reads)
    {
        if (bankAmount is null || string.IsNullOrWhiteSpace(code) || string.Equals(code, accounting.Code, StringComparison.Ordinal))
        {
            return ExchangeRates.Lookup(company, code, postingDate, "currency", reads);
        }

        return PaymentRules.CurrencyOf(company, code, accounting, reads) is { } currency
            ? new CurrencyLookup(currency, 0m, null, false, null)
            : new CurrencyLookup(accounting, 0m, null, false, new TypedError(
                FinanceErrors.CurrencyNotFound,
                $"Currency '{code}' does not exist.",
                "currency",
                "currency-exists",
                new SuggestedCommand(PaymentRules.Name<CreateCurrency>(), $"Create currency {code} first."),
                ErrorArgs.Of(("currency", code))));
    }

    /// <summary>
    /// The bank amount's rules (spec fx-payments-write-off FX7): only on a payment in another currency than the base
    /// currency, above 0 and below the maximum, at the base currency's precision. Returns the error, or null.
    /// </summary>
    private static TypedError? CheckBankAmount(decimal bankAmount, string? currencyCode, Currency accounting)
    {
        if (string.IsNullOrWhiteSpace(currencyCode) || string.Equals(currencyCode, accounting.Code, StringComparison.Ordinal))
        {
            return new TypedError(
                PaymentErrors.BankAmountSameCurrency,
                $"The payment is in the base currency {accounting.Code}; the amount in the account currency is only for a payment in another currency.",
                "bankAmount",
                "bank-amount-foreign-payment");
        }

        return bankAmount <= 0m || bankAmount >= PaymentRules.MaxAmount || decimal.Round(bankAmount, accounting.Decimals) != bankAmount
            ? new TypedError(
                PaymentErrors.BankAmountInvalid,
                FormattableString.Invariant($"The amount in the account currency must be above 0 and below {PaymentRules.MaxAmount} with at most {accounting.Decimals} decimals ({accounting.Code}); got {bankAmount}."),
                "bankAmount",
                "bank-amount-positive")
            : null;
    }

    /// <summary>
    /// A warning when the rate a bank amount implies is more than 10 % away from the rate table's rate valid on the
    /// posting date, or null (also when the table has no usable rate for the date: the bank amount needs none). A value
    /// read of the dated rate, so the decision stays deterministic.
    /// </summary>
    private static TypedError? RateDeviation(CompanyId company, string? code, DateOnly postingDate, decimal implied, IReadContext reads)
    {
        var table = ExchangeRates.Lookup(company, code, postingDate, "currency", reads);
        if (!table.Found || table.IsBaseCurrency || table.Rate <= 0m || Math.Abs(implied - table.Rate) <= table.Rate * 0.10m)
        {
            return null;
        }

        var impliedText = implied.ToString(CultureInfo.InvariantCulture);
        var rateText = table.Rate.ToString(CultureInfo.InvariantCulture);
        return new TypedError(
            PaymentErrors.BankRateDeviates,
            $"The amount in the account currency implies a rate of {impliedText}, more than 10% away from the {table.Currency.Code} rate {rateText} valid on {postingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}; check the amount.",
            "bankAmount",
            "bank-amount-near-rate",
            args: ErrorArgs.Of(("rate", impliedText), ("tableRate", rateText)));
    }

    /// <summary>
    /// The open items of the party issued with the quoted reference (compared normalised), on the other side of the
    /// account from the payment, that the command does not apply: proposals only (design rule 7), in opening order.
    /// </summary>
    private static PaymentSuggestion[] Suggestions(CompanyId company, string reference, PartyRef party, decimal paymentSign, HashSet<string> applying, IReadContext reads) =>
        OpenItems.FindByReference(company, reference, reads)
            .Where(no => !applying.Contains(no))
            .Select(no => OpenItems.Find(company, no, reads))
            .OfType<OpenItemState>()
            .Where(i => i.Item.Party == party && Settlements.IsOpen(i) && Math.Sign(i.Remaining) == -Math.Sign(paymentSign))
            .Select(i => new PaymentSuggestion(i.Item.DocumentNo, Math.Abs(i.Remaining)))
            .ToArray();

    private static Decision Apply(
        Guid commandId,
        string? documentNo,
        string field,
        OpenItemRole role,
        DateOnly postingDate,
        IReadOnlyList<PaymentApplication>? applications,
        string commandName,
        IReadContext reads)
    {
        var company = reads.Context.Company;
        if (PaymentRules.AccountingCurrency(company, reads) is null)
        {
            return Decision.Refuse(PaymentRules.CompanyNotFound());
        }

        var applied = string.IsNullOrWhiteSpace(documentNo) ? null : OpenItems.Find(company, documentNo, reads);
        if (applied is null)
        {
            return Decision.Refuse(new TypedError(PaymentErrors.DocumentNotFound, $"No open item has the number '{documentNo}'.", field, "open-item-exists", args: ErrorArgs.Of(("no", documentNo))));
        }

        if (applied.Item.Role != role)
        {
            return Decision.Refuse(new TypedError(
                PaymentErrors.WrongDocumentKind,
                $"{documentNo} is a {applied.Item.Kind}, not a {(role == OpenItemRole.Payment ? "payment" : "credit memo")}.",
                field,
                role == OpenItemRole.Payment ? "apply-a-payment" : "apply-a-credit-memo"));
        }

        if (!Settlements.IsOpen(applied))
        {
            return Decision.Refuse(new TypedError(PaymentErrors.ItemClosed, $"Nothing of {documentNo} is open.", field, "item-open"));
        }

        var errors = new List<TypedError>();
        if (PaymentRules.CheckPeriod(company, postingDate, commandName, reads) is { } periodError)
        {
            errors.Add(periodError);
        }

        var settled = Settlements.Settle(new SettlementRequest(applied, field, applications, postingDate, commandId), reads);
        errors.AddRange(settled.Errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var decision = settled.Events.Skip(1).Aggregate(Decision.Emit(settled.Events[0].Stream, settled.Events[0].Event), (d, e) => d.AndEmit(e.Stream, e.Event));
        return settled.Entries.Aggregate(decision, (d, entry) => d.AndPost(entry));
    }
}
