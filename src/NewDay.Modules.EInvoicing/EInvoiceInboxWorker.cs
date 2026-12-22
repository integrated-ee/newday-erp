using NewDay.Kernel;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// Hands inbox items of kind <c>e-invoice</c> on to <c>e-invoice.receive</c> (spec docs/specs/slice-4/inbox-hand-on.md
/// §1): reacts to a committed <c>inbox.item-received</c> or <c>inbox.item-reopened</c> (IN96), reads the item's stored bytes, parses them with the installed
/// formats (typed fields only), matches the vendor by identifiers and runs <c>e-invoice.receive</c> with the item as
/// <see cref="Actor"/>; the receive completes the item in the same commit. A refusal is recorded on the item
/// (<c>inbox.record-hand-on-refusal</c>). Which items it acts on is decided by the item's recorded kind only.
/// </summary>
public sealed class EInvoiceInboxWorker
{
    private readonly IStateStore _state;
    private readonly EInvoiceProviderSet _providers;
    private readonly TenantId _tenant;
    private readonly InboxHandOnRunner _runner;

    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store (items, vendors).</param>
    /// <param name="content">The content store holding the items' bytes.</param>
    /// <param name="providers">The installed formats (<see cref="EInvoiceProviders.Of"/>).</param>
    /// <param name="tenant">The tenant.</param>
    public EInvoiceInboxWorker(IKernel kernel, IStateStore state, ContentStore content, EInvoiceProviderSet providers, TenantId tenant)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        _state = state ?? throw new ArgumentNullException(nameof(state));
        ArgumentNullException.ThrowIfNull(content);
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _tenant = tenant;
        _runner = new InboxHandOnRunner(
            kernel, state, content, tenant, Actor, InboundKinds.EInvoice, ReceiveCommand, InboxHandOnOutcomeKind.HandedOn, (company, item) => EInvoicingStreams.Inbound(company, InboundId(tenant, company, item)));
    }

    /// <summary>The contract name of the hand-on command, <c>e-invoice.receive</c>.</summary>
    public static string ReceiveCommand { get; } = ContractNameAttribute.Of(typeof(ReceiveEInvoice))!;

    /// <summary>The system actor the worker commits as.</summary>
    public static Actor Actor { get; } = new("e-invoicing.inbox", ActorKind.System);

    /// <summary>
    /// Asked before an item is received or its refusal recorded, once the item was read; what it throws ends the step as it is
    /// (see <see cref="InboxHandOnRunner.HandleAsync"/>). Null asks nothing.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeStep { get; init; }

    /// <summary>The channel code of e-invoices handed on from the inbox.</summary>
    public const string ChannelCode = "inbox";

    /// <summary>The inbound e-invoice an item becomes: <see cref="EInvoiceInboundWorker.InboundId"/> of channel <see cref="ChannelCode"/> and the item id "D".</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="itemId">The inbox item.</param>
    public static Guid InboundId(TenantId tenant, CompanyId company, Guid itemId) =>
        EInvoiceInboundWorker.InboundId(tenant, company, ChannelCode, itemId.ToString("D"));

    /// <summary>The id of the item's <c>e-invoice.receive</c>: <see cref="EInvoiceInboundWorker.ReceiveCommandId"/> of channel <see cref="ChannelCode"/> and the item id "D".</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="itemId">The inbox item.</param>
    public static Guid ReceiveCommandId(TenantId tenant, CompanyId company, Guid itemId) =>
        EInvoiceInboundWorker.ReceiveCommandId(tenant, company, ChannelCode, itemId.ToString("D"));

    /// <summary>Handles one committed event: hands an <c>e-invoice</c> item on, ignores anything else.</summary>
    /// <param name="recorded">The event as committed.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    public Task<InboxHandOnOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default) =>
        _runner.HandleAsync(recorded, BuildAsync, BeforeStep, cancellationToken);

    /// <summary>The receive of one item: read exactly as the operator channel reads a message, the vendor matched by identifiers.</summary>
    private async Task<InboxHandOnStep> BuildAsync(InboxHandOnInput input, CancellationToken cancellationToken)
    {
        var (company, item) = (input.Company, input.Item);
        var itemId = item.ItemId;
        var inboundId = InboundId(_tenant, company, itemId);
        var unreadable = new ReceiveEInvoice(
            ReceiveCommandId(_tenant, company, itemId), inboundId, ChannelCode, itemId.ToString("D"), item.ContentSha256, item.Length, null, null, [], InboxItemId: itemId);
        var command = EInvoiceInboundWorker.Parse(unreadable, input.Content, _providers, cancellationToken);

        // An unauthenticated sender (mail that did not pass DMARC, an upload by an agent or service) may be anyone: its
        // seller identifiers match no vendor (spec IN98, IN107);
        // e-invoice.receive records the problem from the item.
        var vendor = command.Invoice is { } invoice && InboxHandOn.SenderAuthenticated(item)
            ? await EInvoiceInboundWorker.MatchVendorAsync(_state, _tenant, company, invoice.Seller, cancellationToken).ConfigureAwait(false)
            : null;
        return InboxHandOnStep.Run(command with { VendorId = vendor }, EInvoicingStreams.Inbound(company, inboundId));
    }
}
