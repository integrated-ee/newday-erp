using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// The Sales module: customers (versioned master-data records), posted sales invoices and credit memos, and invoice
/// drafts (docs/specs/sales-invoice-drafts.md).
/// Country-neutral: accounts come from the finance posting setup, tax from the finance tax engine
/// (country rules plug in there), numbers from the series a country pack defines. Contract names
/// follow the slice spec: the prefix names the record (<c>customer.*</c>) or the area (<c>sales.*</c>).
/// </summary>
public sealed class SalesModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "sales";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Sales", "Müük", "Customers, sales invoices and credit memos.", "Kliendid, müügiarved ja kreeditarved."));
        builder
            .Provide(PersonalDataSlots.Subjects, new CustomerPersonalData())
            .Event<SalesInvoicePosted>()
            .Event<SalesCreditMemoPosted>()
            .Event<SalesInvoiceCredited>()
            .Event<SalesInvoiceCreditReversed>()
            .Event<SalesCreditMemoReversed>()
            .Event<SalesInternalCorrectionMarked>()
            .Event<SalesInternalCorrectionUnmarked>()
            .Event<SalesInvoiceDraftSaved>()
            .Event<SalesInvoiceDraftDiscarded>()
            .Event<SalesInvoiceDraftPosted>()
            .Record<CustomerState>(SalesStreams.CustomerCategory)
            .Projection<SalesInvoiceState>(SalesStreams.InvoiceCategory, InvoiceHandlers.ApplyInvoice)
            .Projection<SalesCreditMemoState>(SalesStreams.CreditMemoCategory, InvoiceHandlers.ApplyCreditMemo)
            .Projection<SalesInvoiceDraftState>(SalesStreams.InvoiceDraftCategory, InvoiceHandlers.ApplyDraft)
            .SyncProjection<IssuedNoDocuments>(SalesStreams.IssuedNoCategory, [typeof(SalesInvoicePosted), typeof(SalesCreditMemoPosted)], IssuedNumbers.RowKey, IssuedNumbers.Apply)
            .Handle<CreateCustomer>(CustomerHandlers.Create)
            .Handle<UpdateCustomer>(CustomerHandlers.Update)
            .Handle<RestoreCustomerVersion>(CustomerHandlers.Restore)
            .Validate(new CustomerHandlers.GenericRestoreGuard())
            .Handle<ProposeCustomerVatTreatment>(CustomerVatTreatmentHandlers.Propose)
            .Handle<AcceptCustomerVatTreatment>(CustomerVatTreatmentHandlers.Accept)
            .Handle<RejectCustomerVatTreatment>(CustomerVatTreatmentHandlers.Reject)
            .Handle<PostSalesInvoice>(InvoiceHandlers.PostInvoice)
            .Handle<PostSalesCreditMemo>(InvoiceHandlers.PostCreditMemo)
            .Handle<PostStandaloneSalesCreditMemo>(InvoiceHandlers.PostStandaloneCreditMemo)
            .Handle<ReverseSalesCreditMemo>(InvoiceHandlers.ReverseCreditMemo)
            .Handle<MarkSalesInternalCorrection>(InternalCorrectionHandlers.Mark)
            .Handle<UnmarkSalesInternalCorrection>(InternalCorrectionHandlers.Unmark)
            .Handle<SaveSalesInvoiceDraft>(InvoiceHandlers.SaveDraft)
            .Handle<DiscardSalesInvoiceDraft>(InvoiceHandlers.DiscardDraft)
            .Explain(new TaxLineExplainer())
            .Explain(new PartyLineExplainer())
            .Explain(new PostingLineExplainer());
        PartyNumberIndex.Register<CustomerState>(
            builder, SalesStreams.CustomerNumberIndexCategory, SalesStreams.CustomerCategory, c => new PartyNumbers(c.CustomerId, c.Number, c.RegistrationNumber, c.VatNumber, c.NaturalPerson));
        SalesReads.Register(builder);
    }
}
