using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Documents.Inbox;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The e-invoicing module (spec docs/specs/slice-3/e-invoicing.md): commands, events and projections of outgoing and
/// received e-invoices, the setup record, the validator and contributor on <c>purchase.post-invoice</c> for
/// <c>inboundEInvoiceId</c>, the auto-send contributors on <c>sales.post-invoice</c> and <c>sales.post-credit-memo</c>
/// (§5a), and the inbound e-invoice record and list. Country-neutral: formats and channels come from modules
/// implementing <see cref="IEInvoiceProviderSource"/>. Install after finance, sales, purchasing and documents.
/// </summary>
public sealed class EInvoicingModule : IHostedModule, IInboundClassifierSource
{
    /// <summary>The module's name.</summary>
    public const string ModuleName = "e-invoicing";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "E-invoicing", "Elektroonilised arved", "Sending and receiving e-invoices in the formats and through the channels localizations provide.", "Elektrooniliste arvete saatmine ja vastuvõtmine lokaliseeringute pakutavates vormingutes ja kanalites."));
        builder.ExtensionPoint(new ExtensionPointDefinition("e-invoicing.format", ModuleTexts.Of("E-invoice format", "Elektroonilise arve vorming"), ModuleTexts.Of("The e-invoice formats sent and received.", "Saadetavad ja vastuvõetavad elektrooniliste arvete vormingud.")));
        builder
            .Event<EInvoiceSendRequested>()
            .Event<EInvoiceSent>()
            .Event<EInvoiceSendFailed>()
            .Event<EInvoiceAutoSendRefused>()
            .Event<EInvoiceAutoSendRequested>()
            .Event<EInvoiceDeliveryStatusRecorded>()
            .Event<EInvoiceDeliveryUnconfirmed>()
            .Event<EInvoiceReceived>()
            .Event<InboundEInvoiceVendorAssigned>()
            .Event<InboundPurchaseInvoiceProposed>()
            .Event<InboundEInvoiceDiscarded>()
            .Event<InboundEInvoiceReopened>()
            .Event<InboundEInvoiceConverted>()
            .Event<EInvoiceDuplicateReceived>()
            .Event<InboundEInvoiceDuplicateAccepted>()
            .Record<EInvoicingSetup>(EInvoicingStreams.SetupCategory)
            .Projection<OutboundEInvoiceState>(EInvoicingStreams.OutboundCategory, EInvoicingHandlers.FoldOutbound)
            .Projection<InboundEInvoiceState>(EInvoicingStreams.InboundCategory, EInvoicingHandlers.FoldInbound)
            .Projection<EInvoiceAutoSendRequested>(EInvoicingStreams.AutoSendCategory, EInvoicingHandlers.FoldAutoSend)

            // The duplicate indexes (open questions 11, 33, 39): the e-invoice that received a file holds its hash row (a
            // recorded duplicate too); a seller number's row names the e-invoices that took the number (received, or a
            // duplicate accepted), never a recorded duplicate. Two receives of one file or number, or a receive and an
            // accept of one number, change the same row, so they conflict like one stream.
            .SyncProjection<InboundIndexRow>(EInvoicingStreams.InboundByHashCategory, EInvoicingHandlers.HashEvents, EInvoicingHandlers.HashKey, EInvoicingHandlers.FoldHashRow)
            .SyncProjection<InboundIndexRow>(EInvoicingStreams.InboundByNumberCategory, EInvoicingHandlers.NumberEvents, EInvoicingHandlers.NumberRowKey, EInvoicingHandlers.FoldNumberRow)
            .SyncProjection<InboundMonthRow>(EInvoicingCloseBlockers.MonthCategory, EInvoicingCloseBlockers.Events, EInvoicingCloseBlockers.Key, EInvoicingCloseBlockers.Apply)

            // The open inbound e-invoices the close warning reads (#773), in 16 bucket rows per company; state-aware keys (ADR 0045).
            .SyncProjectionByKeys<InboundOpenRow>(InboundOpenSet.Category, InboundOpenSet.Events, InboundOpenSet.Keys, InboundOpenSet.Fold)

            // The open deliveries the status refresh asks about, with the times they changed (spec e-invoice-channel-seams,
            // decision 51, #1028): a read model, since only the log has the times; the commands that send and record lock nothing more.
            .ReadModel<EInvoiceOpenDelivery>(EInvoicingReadNames.OpenDeliveries, OpenDeliveries.Version, OpenDeliveries.Apply)
            .Provide(PeriodSlots.CloseBlockers, new EInvoicingCloseBlockers())
            .Handle<SetUpEInvoicing>(EInvoicingHandlers.SetUp)
            .Handle<SendEInvoice>(EInvoicingHandlers.Send)
            .Handle<RecordEInvoiceSent>(EInvoicingHandlers.RecordSent)
            .Handle<RecordEInvoiceSendFailure>(EInvoicingHandlers.RecordFailure)
            .Handle<RecordEInvoiceAutoSendRefusal>(EInvoicingHandlers.RecordAutoSendRefusal)
            .Handle<RecordEInvoiceDeliveryStatus>(EInvoicingHandlers.RecordDeliveryStatus)
            .Handle<RecordEInvoiceDeliveryUnconfirmed>(EInvoicingHandlers.RecordDeliveryUnconfirmed)
            .Handle<ReceiveEInvoice>(EInvoicingHandlers.Receive)
            .Handle<AssignInboundEInvoiceVendor>(EInvoicingHandlers.AssignVendor)
            .Handle<ProposeInboundPurchaseInvoice>(EInvoicingHandlers.Propose)
            .Handle<DiscardInboundEInvoice>(EInvoicingHandlers.Discard)
            .Handle<ReopenInboundEInvoice>(EInvoicingHandlers.Reopen)
            .Handle<RecordDuplicateEInvoice>(EInvoicingHandlers.RecordDuplicate)
            .Handle<AcceptDuplicateEInvoice>(EInvoicingHandlers.AcceptDuplicate)

            // A purchase invoice that books an inbound e-invoice (open question 9): check the link, mark it converted.
            .Validate(new EInvoicingHandlers.PurchaseInvoiceValidator())
            .Contribute(new EInvoicingHandlers.PurchaseInvoiceContributor())

            // A pair marked an internal correction was never e-invoiced (spec annex-internal-pairs decision 3).
            .Validate(new EInvoicingHandlers.InternalCorrectionValidator())

            // Auto-send is decided at posting (spec §5a): the posting carries the marker when the setup it read has autoSend on.
            .Contribute(new EInvoicingHandlers.InvoiceAutoSendContributor())
            .Contribute(new EInvoicingHandlers.CreditMemoAutoSendContributor());
        EInvoicingReads.Register(builder);
        EInvoiceConnections.Register(builder);
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        EInvoicingServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => ArgumentNullException.ThrowIfNull(routes);

    /// <summary>
    /// One inbox classifier per installed e-invoice format (kind <c>e-invoice</c>, spec inbound channels IN40): a file is
    /// an e-invoice when the format recognizes its root. Nothing is received from it (open question 4).
    /// </summary>
    /// <param name="installed">The installed modules, which bring the formats.</param>
    public IReadOnlyList<IInboundClassifier> InboundClassifiers(IReadOnlyList<IModule> installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        return [.. EInvoiceProviders.Of(installed).Formats.Select(f => (IInboundClassifier)new FormatClassifier(f))];
    }

    private sealed class FormatClassifier(IEInvoiceFormat format) : IInboundClassifier
    {
        public InboundClassification? Classify(ReadOnlySpan<byte> content) =>
            format.Recognizes(content) ? new InboundClassification(InboundKinds.EInvoice, format.Code) : null;
    }
}
