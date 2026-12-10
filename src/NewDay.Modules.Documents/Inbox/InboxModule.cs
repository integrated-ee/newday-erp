using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// The inbox module (spec docs/specs/slice-4/inbound-channels.md): <c>inbox.receive</c>, <c>inbox.complete</c>,
/// <c>inbox.dismiss</c> and <c>inbox.reopen</c>, the item streams, the list query, record read and view; through
/// <see cref="IHostedModule"/> the upload route <c>POST /files</c> (<c>files.upload</c>), the content download
/// <c>GET /inbox/{itemId}/content</c> and the mailbox worker. Country-neutral.
/// </summary>
public sealed class InboxModule : IHostedModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "inbox";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Inbox", "Sisendkaust", "Received files and the documents waiting to be handled.", "Saabunud failid ja käsitlemist ootavad dokumendid."));
        builder
            .Event<InboxItemReceived>()
            .Event<InboxItemCompleted>()
            .Event<InboxItemDismissed>()
            .Event<InboxItemReopened>()
            .Event<InboxAddressAssigned>()
            .Event<InboxHandOnRefused>()
            .Projection<InboxItemState>(InboxStreams.ItemCategory, InboxHandlers.Fold)
            .Projection<InboxMailboxState>(InboxStreams.MailboxCategory, InboxHandlers.FoldMailbox)
            .Handle<ReceiveInboundFile>(InboxHandlers.Receive)
            .Handle<CompleteInboxItem>(InboxHandlers.Complete)
            .Handle<DismissInboxItem>(InboxHandlers.Dismiss)
            .Handle<ReopenInboxItem>(InboxHandlers.Reopen)
            .Handle<AssignInboxAddress>(InboxHandlers.AssignAddress)
            .Handle<RecordInboxHandOnRefusal>(InboxHandOn.RecordRefusal);
        InboxReads.Register(builder);

        // The file upload, declared once (spec mcp-parity decision 5): the MCP tool upload_inbox_file.
        builder.Endpoint(InboxRoutes.UploadFile);
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        InboxServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        InboxServer.MapRoutes(routes);
    }
}
