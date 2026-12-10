using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// The purchasing module: vendors (versioned master-data records whose bank accounts change only when a person
/// confirms) and posted purchase invoices and credit memos. Country-neutral: the payables account comes from
/// the finance vendor posting group, lines name their own G/L account, tax comes from the finance tax engine
/// (country rules plug in there), numbers from the series a country pack defines. Contract names follow the
/// spec: <c>vendor.*</c> and <c>purchase.*</c>.
/// </summary>
public sealed class PurchasingModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "purchasing";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Purchasing", "Ost", "Vendors and purchase invoices.", "Hankijad ja ostuarved."));

        builder
            .Provide(PersonalDataSlots.Subjects, new VendorPersonalData())
            .Event<PurchaseInvoicePosted>()
            .Event<PurchaseCreditMemoPosted>()
            .Event<PurchaseInvoiceCredited>()
            .Event<PurchaseInvoiceCreditReversed>()
            .Event<PurchaseCreditMemoReversed>()
            .Event<PurchaseInternalCorrectionMarked>()
            .Event<PurchaseInternalCorrectionUnmarked>()
            .Record<VendorState>(PurchaseStreams.VendorCategory)
            .Record<VendorBankAccountControlState>(PurchaseStreams.VendorBankAccountControlCategory)
            .Record<VendorIbanIndexState>(PurchaseStreams.VendorIbanCategory)
            .Record<VendorCallbackPhoneSetterState>(PurchaseStreams.VendorCallbackPhoneSetterCategory)
            .Projection<PurchaseInvoiceState>(PurchaseStreams.InvoiceCategory, PurchaseInvoiceHandlers.ApplyInvoice)
            .Projection<PurchaseCreditMemoState>(PurchaseStreams.CreditMemoCategory, PurchaseInvoiceHandlers.ApplyCreditMemo)
            .SyncProjection<PurchaseInvoicePosted, VendorDocumentNumbers>(
                PurchaseStreams.VendorInvoiceNoCategory, PurchaseInvoiceHandlers.InvoiceNumberKey, PurchaseInvoiceHandlers.ApplyInvoiceNumber)
            .SyncProjection<PurchaseCreditMemoPosted, VendorDocumentNumbers>(
                PurchaseStreams.VendorCreditMemoNoCategory, PurchaseInvoiceHandlers.CreditMemoNumberKey, PurchaseInvoiceHandlers.ApplyCreditMemoNumber)
            .Handle<CreateVendor>(VendorHandlers.Create)
            .Handle<UpdateVendor>(VendorHandlers.Update)
            .Handle<RestoreVendorVersion>(VendorHandlers.Restore)
            .Validate(new VendorHandlers.GenericRestoreGuard())
            .Handle<RequestVendorBankAccountChange>(VendorHandlers.RequestBankAccountChange)
            .Handle<ConfirmVendorBankAccountChange>(VendorHandlers.ConfirmBankAccountChange)
            .Handle<RejectVendorBankAccountChange>(VendorHandlers.RejectBankAccountChange)
            .Handle<SetVendorCallbackPhone>(VendorHandlers.SetCallbackPhone)
            .Handle<RecordVendorBankAccountCallback>(VendorHandlers.RecordCallback)
            .Handle<ProposeVendorVatTreatment>(VendorVatTreatmentHandlers.Propose)
            .Handle<AcceptVendorVatTreatment>(VendorVatTreatmentHandlers.Accept)
            .Handle<RejectVendorVatTreatment>(VendorVatTreatmentHandlers.Reject)
            .Handle<PostPurchaseInvoice>(PurchaseInvoiceHandlers.PostInvoice)
            .Handle<PostPurchaseCreditMemo>(PurchaseInvoiceHandlers.PostCreditMemo)
            .Handle<PostStandalonePurchaseCreditMemo>(PurchaseInvoiceHandlers.PostStandaloneCreditMemo)
            .Handle<ReversePurchaseCreditMemo>(PurchaseInvoiceHandlers.ReverseCreditMemo)
            .Handle<MarkPurchaseInternalCorrection>(PurchaseInternalCorrectionHandlers.Mark)
            .Handle<UnmarkPurchaseInternalCorrection>(PurchaseInternalCorrectionHandlers.Unmark)
            .Explain(new PurchaseTaxLineExplainer())
            .Explain(new PurchasePartyLineExplainer())
            .Explain(new PurchasePostingLineExplainer());
        PartyNumberIndex.Register<VendorState>(
            builder, PurchaseStreams.VendorNumberIndexCategory, PurchaseStreams.VendorCategory, v => new PartyNumbers(v.VendorId, v.Number, v.RegistrationNumber, v.VatNumber, v.NaturalPerson));
        PurchaseReads.Register(builder);
    }
}
