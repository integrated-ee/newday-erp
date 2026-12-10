using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Payments;

/// <summary>
/// The wiring of payments to purchasing, from the payments side (purchasing does not know payments, spec open
/// question 16), as a module of its own: a distribution with purchasing installs it after both, one without
/// purchasing leaves it out (the vendor answer below reads purchasing's vendors, which then do not exist). It opens
/// items for posted purchase invoices and credit memos in the posting transaction, answers
/// <see cref="PaymentSlots.Parties"/> for vendors, and adds open items and "Record payment" to the vendor record.
/// Mirrors <see cref="SalesItems"/> with the payables signs.
/// </summary>
public sealed class PurchasePaymentsModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "payments.purchasing";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Vendor payments", "Hankijate maksed", "Open items and payments of purchase invoices.", "Ostuarvete lahtised kanded ja maksed."));
        builder
            .Contribute(new InvoiceItem())
            .Contribute(new CreditMemoItem())
            .Contribute(new StandaloneCreditMemoItem())
            .Contribute(new CreditMemoReversal())
            .Provide(PaymentSlots.Parties, new VendorParties())
            .ExtendRecord(
                PurchaseReadNames.Vendor,
                [new RelatedList("open-items", PaymentReadNames.OpenItemList, "partyId", PaymentReads.Labels("Open items", "Avatud kanded"), PaymentReads.OpenItemColumns)],
                [new RecordAction(PaymentRules.Name<RecordMadePayment>(), new Dictionary<string, string> { ["vendorId"] = "$self", ["postingDate"] = "$today" }, PaymentReads.Labels("Record payment", "Registreeri tasumine"))]);
    }

    /// <summary>
    /// Opens the item of a posted purchase invoice: minus the total on the vendor's payables account, due on the
    /// invoice's due date, without a payment reference (purchase invoices carry none this slice, open question 17).
    /// </summary>
    internal sealed class InvoiceItem : IContributor<PostPurchaseInvoice>
    {
        public Contribution Contribute(PostPurchaseInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>().FirstOrDefault() is not { } invoice)
            {
                return Contribution.None;
            }

            return OpenItems.Open(
                new OpenItemOpened(
                    invoice.No,
                    OpenItemKinds.PurchaseInvoice,
                    OpenItemRole.Invoice,
                    PurchaseStreams.Party(invoice.VendorId),
                    invoice.VendorName,
                    invoice.PayablesAccount,
                    invoice.PostingDate,
                    invoice.DocumentDate,
                    invoice.DueDate,
                    invoice.Currency,
                    invoice.ExchangeRate,
                    -invoice.Total,
                    -invoice.TotalAccounting,
                    null),
                reads);
        }
    }

    /// <summary>
    /// Opens the item of a posted purchase credit memo (plus its total, due on its date) and applies it to its invoice as
    /// far as the invoice is open, like a sales credit memo (spec Y2, Y3): crediting a paid or part-paid purchase
    /// invoice leaves the rest open as a credit with the vendor.
    /// </summary>
    internal sealed class CreditMemoItem : IContributor<PostPurchaseCreditMemo>
    {
        public Contribution Contribute(PostPurchaseCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>().FirstOrDefault() is not { } memo)
            {
                return Contribution.None;
            }

            return DocumentItems.OpenAndApply(Item(memo), memo.InvoiceNo, command.CommandId, reads, markOnPosting: true);
        }
    }

    /// <summary>
    /// Opens the credit item of a standalone purchase credit memo (plus its total, due on its date), applied to nothing
    /// (docs/specs/standalone-credit-memos.md SCM30).
    /// </summary>
    internal sealed class StandaloneCreditMemoItem : IContributor<PostStandalonePurchaseCreditMemo>
    {
        public Contribution Contribute(PostStandalonePurchaseCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            return decision.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>().FirstOrDefault() is { } memo
                ? OpenItems.Open(Item(memo), reads)
                : Contribution.None;
        }
    }

    /// <summary>
    /// Reverses the credit item of a reversed standalone purchase credit memo in the same commit, or refuses the reversal
    /// <c>open-item.applied</c> while a settlement of it holds (docs/specs/standalone-credit-memos.md SCM34, SCM35).
    /// </summary>
    internal sealed class CreditMemoReversal : IContributor<ReversePurchaseCreditMemo>
    {
        public Contribution Contribute(ReversePurchaseCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseCreditMemoReversed>().FirstOrDefault() is not { } reversed)
            {
                return Contribution.None;
            }

            // An invoice's credit memo (orders OR75, review B2) applied itself to its invoice when posted: that settlement
            // is undone with the reversal. A standalone credit memo has none.
            var credited = reads.Get<PurchaseCreditMemoState>(PurchaseStreams.CreditMemo(reads.Context.Company, reversed.No))?.CreditMemo.InvoiceNo;
            return DocumentItems.Reverse(reversed.No, reversed.PostingDate, reads, credited);
        }
    }

    private static OpenItemOpened Item(PurchaseCreditMemoPosted memo) => new(
        memo.No,
        OpenItemKinds.PurchaseCreditMemo,
        OpenItemRole.CreditMemo,
        PurchaseStreams.Party(memo.VendorId),
        memo.VendorName,
        memo.PayablesAccount,
        memo.PostingDate,
        memo.DocumentDate,
        memo.DocumentDate,
        memo.Currency,
        memo.ExchangeRate,
        memo.Total,
        memo.TotalAccounting,
        null);

    /// <summary>Answers <see cref="PaymentSlots.Parties"/> for vendors: the name and the payables account of the vendor's posting group.</summary>
    internal sealed class VendorParties : IChainedProvider<PartyRequest, PartyLookup?>
    {
        public PartyLookup? Provide(PartyRequest request, PartyLookup? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            if (request.Party.Kind != PurchaseStreams.VendorPartyKind || !Guid.TryParseExact(request.Party.Id, "D", out var id))
            {
                return previous;
            }

            var company = reads.Context.Company;
            var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, id));
            if (vendor is null)
            {
                return previous;
            }

            var payables = PostingSetup.PayablesAccount(company, vendor.PostingGroup, "vendorId", reads);
            return payables.Error is { } error ? new PartyLookup(null, null, error) : new PartyLookup(vendor.Name, payables.Account, null);
        }
    }
}
