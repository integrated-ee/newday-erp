using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Payments;

/// <summary>
/// The Payments module: open items per party (receivables and payables alike), received and made payments,
/// settlements with realised exchange differences, and payment references. Country-neutral: the core ships
/// the ISO 11649 RF reference; a localization module adds its national scheme and its pack's payment setup
/// through <see cref="PaymentReferences.Schemes"/> and <see cref="PaymentSlots.PackSetup"/>. Spec:
/// <c>docs/specs/slice-2/payments.md</c>.
/// </summary>
public sealed class PaymentsModule : IModule
{
    /// <summary>One follow-up instance for both pack events (spec auto-pack-updates AP8).</summary>
    private static readonly PaymentPackSetup PaymentPackSetup = new();

    /// <summary>The module name.</summary>
    public const string ModuleName = "payments";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Payments", "Maksed", "Open items, receipts and payments, and their settlement.", "Lahtised kanded, laekumised ja maksed ning nende sidumine."));
        builder.ExtensionPoint(new ExtensionPointDefinition("payments.reference", ModuleTexts.Of("Payment reference", "Viitenumber"), ModuleTexts.Of("The structured payment reference on invoices and payments.", "Struktureeritud viitenumber arvetel ja maksetel.")));
        builder
            .Event<OpenItemOpened>()
            .Event<OpenItemSettled>()
            .Event<OpenItemUnsettled>()
            .Event<OpenItemReversed>()
            .Event<SettlementApplied>()
            .Event<SettlementUnapplied>()
            .Event<PaymentRecorded>()
            .Event<PaymentReversed>()
            .Projection<OpenItemState>(PaymentStreams.OpenItemCategory, PaymentFolds.Item)
            .Projection<SettlementState>(PaymentStreams.SettlementCategory, PaymentFolds.Settlement)
            .Projection<PaymentState>(PaymentStreams.PaymentCategory, PaymentFolds.Payment)
            .SyncProjection<OpenItemOpened, PaymentReferenceIndex>(PaymentStreams.ReferenceCategory, PaymentFolds.ReferenceKey, PaymentFolds.Reference)
            .SyncProjection<OpenAmountsState>(OpenAmounts.Category, OpenAmounts.Events, OpenAmounts.Key, OpenAmounts.Apply)
            .Record<PaymentSetupState>(PaymentStreams.SetupCategory)
            .Handle<RecordReceivedPayment>(PaymentHandlers.RecordReceived)
            .Handle<RecordMadePayment>(PaymentHandlers.RecordMade)
            .Handle<RecordVendorRefund>(PaymentHandlers.RecordVendorRefund)
            .Handle<RecordCustomerRefund>(PaymentHandlers.RecordCustomerRefund)
            .Handle<ReversePayment>(PaymentHandlers.Reverse)
            .Handle<ApplyPayment>(PaymentHandlers.ApplyPayment)
            .Handle<ApplyCreditMemo>(PaymentHandlers.ApplyCreditMemo)
            .Handle<UnapplySettlement>(PaymentHandlers.Unapply)
            .Handle<SetPaymentSetup>(PaymentHandlers.SetSetup)
            .Handle<WriteOffOpenItem>(WriteOffs.WriteOff)
            .Contribute(new SalesItems.InvoiceItem())
            .Contribute(new SalesItems.CreditMemoItem())
            .Contribute(new SalesItems.StandaloneCreditMemoItem())
            .Contribute(new SalesItems.CreditMemoReversal())
            .Provide(PaymentSlots.Parties, new SalesItems.CustomerParties())
            .Provide(FinanceSlots.AccountUses, new PaymentAccountUses())
            .React<CountryPackApplied>(PaymentPackSetup)
            .React<CountryPackAdditionsApplied>(PaymentPackSetup)
            .Explain(new SettlementLineExplainer())
            .Explain(new PaymentLineExplainer());
        PaymentReads.Register(builder);
    }
}
