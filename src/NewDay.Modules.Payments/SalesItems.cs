using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>
/// The wiring to sales, from the payments side (sales does not know payments): open items for posted sales invoices
/// and credit memos, opened in the posting transaction, and the customer answer of <see cref="PaymentSlots.Parties"/>.
/// </summary>
internal static class SalesItems
{
    /// <summary>The payment reference of a document under the company's scheme (RF without a payment setup); null when the scheme builds none.</summary>
    internal static string? ReferenceFor(CompanyId company, string documentNo, IReadContext reads)
    {
        var code = reads.Use<PaymentSetupState, string?>(PaymentStreams.Setup(company), s => s?.ReferenceScheme) ?? PaymentReferences.Rf;
        return reads.Provide(PaymentReferences.Schemes, new ReferenceSchemeRequest(code))?.Create(documentNo);
    }

    /// <summary>Opens the item of a posted sales invoice: the total on the receivables account, with the company's payment reference.</summary>
    internal sealed class InvoiceItem : IContributor<PostSalesInvoice>
    {
        public Contribution Contribute(PostSalesInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().FirstOrDefault() is not { } invoice)
            {
                return Contribution.None;
            }

            return OpenItems.Open(
                new OpenItemOpened(
                    invoice.No,
                    OpenItemKinds.SalesInvoice,
                    OpenItemRole.Invoice,
                    SalesStreams.Party(invoice.CustomerId),
                    invoice.CustomerName,
                    invoice.ReceivablesAccount,
                    invoice.PostingDate,
                    invoice.DocumentDate,
                    invoice.DueDate,
                    invoice.Currency,
                    invoice.ExchangeRate,
                    invoice.Total,
                    invoice.TotalAccounting,
                    ReferenceFor(reads.Context.Company, invoice.No, reads)),
                reads);
        }
    }

    /// <summary>
    /// Opens the item of a posted sales credit memo (minus its total, due on its date, no reference) and applies it to
    /// its invoice as far as the invoice is open, in the same transaction: one settlement whose id is the credit memo
    /// command's id (spec Y2, Y3). What is left stays open on the customer.
    /// </summary>
    internal sealed class CreditMemoItem : IContributor<PostSalesCreditMemo>
    {
        public Contribution Contribute(PostSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>().FirstOrDefault() is not { } memo)
            {
                return Contribution.None;
            }

            // Only a credit memo whose lines invoice shipments can be reversed (orders OR126); its settlement with the
            // invoice is marked as made on posting so that the reversal undoes it.
            return DocumentItems.OpenAndApply(Item(memo), memo.InvoiceNo, command.CommandId, reads, markOnPosting: memo.Lines.Any(l => l.Shipment is not null));
        }
    }

    /// <summary>
    /// Opens the credit item of a standalone sales credit memo (minus its total, due on its date, no reference), applied to
    /// nothing (docs/specs/standalone-credit-memos.md SCM36).
    /// </summary>
    internal sealed class StandaloneCreditMemoItem : IContributor<PostStandaloneSalesCreditMemo>
    {
        public Contribution Contribute(PostStandaloneSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            return decision.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>().FirstOrDefault() is { } memo
                ? OpenItems.Open(Item(memo), reads)
                : Contribution.None;
        }
    }

    /// <summary>
    /// Reverses the credit item of a reversed sales credit memo in the same commit (a standalone one, or an invoice's whose
    /// lines invoice shipments, orders OR126), or refuses the reversal <c>open-item.applied</c> while a settlement of it
    /// holds other than the one its posting made with its invoice (docs/specs/standalone-credit-memos.md SCM34–SCM36).
    /// </summary>
    internal sealed class CreditMemoReversal : IContributor<ReverseSalesCreditMemo>
    {
        public Contribution Contribute(ReverseSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<SalesCreditMemoReversed>().FirstOrDefault() is not { } reversed)
            {
                return Contribution.None;
            }

            // An invoice's credit memo (orders OR126, as the purchase side's review B2) applied itself to its invoice when
            // posted: that settlement is undone with the reversal. A standalone credit memo has none.
            var credited = reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(reads.Context.Company, reversed.No))?.CreditMemo.InvoiceNo;
            return DocumentItems.Reverse(reversed.No, reversed.PostingDate, reads, credited);
        }
    }

    private static OpenItemOpened Item(SalesCreditMemoPosted memo) => new(
        memo.No,
        OpenItemKinds.SalesCreditMemo,
        OpenItemRole.CreditMemo,
        SalesStreams.Party(memo.CustomerId),
        memo.CustomerName,
        memo.ReceivablesAccount,
        memo.PostingDate,
        memo.DocumentDate,
        memo.DocumentDate,
        memo.Currency,
        memo.ExchangeRate,
        -memo.Total,
        -memo.TotalAccounting,
        null);

    /// <summary>Answers <see cref="PaymentSlots.Parties"/> for customers: the name and the receivables account of the customer's posting group.</summary>
    internal sealed class CustomerParties : IChainedProvider<PartyRequest, PartyLookup?>
    {
        public PartyLookup? Provide(PartyRequest request, PartyLookup? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            if (request.Party.Kind != SalesStreams.CustomerPartyKind || !Guid.TryParseExact(request.Party.Id, "D", out var id))
            {
                return previous;
            }

            var company = reads.Context.Company;
            var customer = reads.Get<CustomerState>(SalesStreams.Customer(company, id));
            if (customer is null)
            {
                return previous;
            }

            var receivables = PostingSetup.ReceivablesAccount(company, customer.PostingGroup, "customerId", reads);
            return receivables.Error is { } error ? new PartyLookup(null, null, error) : new PartyLookup(customer.Name, receivables.Account, null);
        }
    }
}

/// <summary>Opening items for posted documents, shared by the wiring of every module whose documents payments settles.</summary>
internal static class DocumentItems
{
    /// <summary>
    /// Opens <paramref name="item"/> (a credit memo) and applies it to the item of the document it credits as far as that
    /// item is open, in one contribution; the settlement's id is the posting command's id. When the credited document
    /// has no open item (posted before payments was installed), or nothing of it is open, only the item is opened; so is a
    /// standalone credit memo's (<paramref name="creditedNo"/> null, docs/specs/standalone-credit-memos.md SCM30).
    /// </summary>
    /// <remarks>
    /// <paramref name="markOnPosting"/> records the settlement as made on posting (<see cref="SettlementApplied.OnPosting"/>);
    /// it is set where an invoice's credit memo can be reversed and its reversal undoes only that settlement: every
    /// purchase credit memo of an invoice (orders OR75, review B2), and a sales credit memo of an invoice with lines that
    /// invoice shipments (orders OR126). Any other sales credit memo of an invoice cannot be reversed, so its events stay
    /// as they were.
    /// </remarks>
    internal static Contribution OpenAndApply(OpenItemOpened item, string? creditedNo, Guid commandId, IReadContext reads, bool markOnPosting = false)
    {
        var opened = OpenItems.Open(item, reads);
        if (opened.Errors.Count > 0 || creditedNo is null)
        {
            return opened;
        }

        var credited = OpenItems.Find(reads.Context.Company, creditedNo, reads);
        if (credited is null || !Settlements.IsOpen(credited) || credited.Item.Party != item.Party
            || credited.Item.Account != item.Account || credited.Item.Currency != item.Currency)
        {
            return opened;
        }

        var take = Math.Min(Math.Abs(item.Amount), Math.Abs(credited.Remaining));
        var settled = Settlements.Settle(
            new SettlementRequest(new OpenItemState(item, item.Amount, item.AmountAccounting, [], null), null, [new PaymentApplication(creditedNo, take)], item.PostingDate, commandId, OnPosting: markOnPosting),
            reads);
        return settled.Errors.Count > 0
            ? new Contribution([], [], settled.Errors)
            : new Contribution([.. opened.Events, .. settled.Events], [.. settled.Entries], []);
    }

    /// <summary>
    /// Reverses the open item of a reversed standalone credit memo (<c>payments.item-reversed</c>, docs/specs/standalone-credit-memos.md
    /// SCM34), or refuses <c>open-item.applied</c> on <c>creditMemoNo</c> while a settlement of it holds (SCM35). A credit
    /// memo posted before payments was installed has no item: nothing to do.
    /// </summary>
    /// <remarks>
    /// With <paramref name="creditedNo"/> (the invoice an invoice's credit memo credits, orders review B2), the settlement
    /// that posting the credit memo made with that invoice is undone in the same commit (<c>SettlementUnapplied</c> on the
    /// reversal date, the items unsettled, its entries reversed) before the item is reversed; any other settlement still
    /// refuses.
    /// </remarks>
    internal static Contribution Reverse(string documentNo, DateOnly postingDate, IReadContext reads, string? creditedNo = null)
    {
        var company = reads.Context.Company;
        var item = OpenItems.Find(company, documentNo, reads);
        if (item is null || item.ReversedOn is not null)
        {
            return Contribution.None;
        }

        var automatic = creditedNo is null ? null : Automatic(company, item, creditedNo, reads);
        var holding = item.Settlements.Where(s => s.UnappliedOn is null && s.SettlementId != automatic?.Settlement.SettlementId).ToArray();
        if (holding.Length > 0)
        {
            var counter = holding.SelectMany(s => s.CounterDocuments).Distinct(StringComparer.Ordinal).ToArray();
            return new Contribution([], [], [new TypedError(
                PaymentErrors.OpenItemApplied,
                counter.Length == 0
                    ? $"Credit memo {documentNo} has a write-off; unapply it first."
                    : $"Credit memo {documentNo} is applied to {string.Join(", ", counter)}; unapply it first.",
                "creditMemoNo",
                "reverse-unapplied-only",
                new SuggestedCommand(PaymentRules.Name<UnapplySettlement>(), $"Unapply every settlement of {documentNo}, then reverse it."))]);
        }

        var events = new List<EmittedEvent>();
        var entries = new List<JournalEntry>();
        if (automatic is not null)
        {
            var settlement = automatic.Settlement;
            events.Add(new EmittedEvent(PaymentStreams.Settlement(company, settlement.SettlementId), new SettlementUnapplied(settlement.SettlementId, postingDate)));
            events.AddRange(settlement.Lines.Select(l => new EmittedEvent(
                PaymentStreams.OpenItem(company, l.DocumentNo),
                new OpenItemUnsettled(l.DocumentNo, settlement.SettlementId, postingDate, l.Amount, l.AmountAccounting))));
            if ((settlement.GainLossAccount is not null || settlement.WriteOffs is { Count: > 0 }) && PaymentRules.AccountingCurrency(company, reads) is { } accounting)
            {
                var currency = PaymentRules.CurrencyOf(company, settlement.Currency, accounting, reads)
                    ?? throw new InvalidOperationException($"Currency {settlement.Currency} of settlement {settlement.SettlementId:D} no longer exists; currencies are never deleted.");
                entries.AddRange(Settlements.Entries(settlement, accounting, currency).Select(e => e.Reverse(postingDate)));
            }
        }

        events.Add(new EmittedEvent(PaymentStreams.OpenItem(company, documentNo), new OpenItemReversed(documentNo, postingDate)));
        return new Contribution(events, entries, []);
    }

    /// <summary>
    /// The settlement that posting a credit memo made with the invoice it credits (<see cref="OpenAndApply"/>), as recorded
    /// (<see cref="SettlementApplied.OnPosting"/>), while it still holds. Null when there is none: the invoice was not
    /// open, it was unapplied since, or every settlement was applied by hand, however alike it looks.
    /// </summary>
    private static SettlementState? Automatic(CompanyId company, OpenItemState item, string creditedNo, IReadContext reads)
    {
        foreach (var held in item.Settlements.Where(s => s.UnappliedOn is null && s.CounterDocuments.Contains(creditedNo, StringComparer.Ordinal)))
        {
            var state = reads.Get<SettlementState>(PaymentStreams.Settlement(company, held.SettlementId));
            if (state is { UnappliedOn: null, Settlement.OnPosting: true } && state.Settlement.DocumentNo == item.Item.DocumentNo)
            {
                return state;
            }
        }

        return null;
    }
}
