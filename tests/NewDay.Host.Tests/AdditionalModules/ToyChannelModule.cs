using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// The toy module of docs/specs/e-invoice-channel-seams.md, "A hoster's own channel": it brings the format
/// <c>test-json</c>, describes the mailbox channel <c>toy</c> and connects it in <see cref="AddServices"/>. No commands, no
/// events. Without the setting <c>Toy:Key</c> it stops the start.
/// </summary>
internal sealed class ToyChannelModule : IHostedModule, IEInvoiceProviderSource
{
    public const string ModuleName = "toy.channel";
    public const string Version = "3.1.4";
    public const string KeySetting = "Toy:Key";

    private int _serviceCalls;

    public string Name => ModuleName;

    /// <summary>How often the host called <see cref="AddServices"/>.</summary>
    public int ServiceCalls => _serviceCalls;

    public ToyMailbox Mailbox { get; } = new();

    /// <summary>What a test's server needs besides the channel, e.g. a server without a port; not part of the toy itself.</summary>
    public Action<IServiceCollection>? Extra { get; init; }

    public void Register(IModuleBuilder builder)
    {
        var text = new Dictionary<string, string> { ["en"] = "Toy channel" };
        builder.About(new ModuleAbout(Version, text, text));
        EInvoiceProviders.Register(builder, this);
    }

    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [new ToyJsonFormat()];

    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() =>
        [new(ToyMailbox.ChannelCode, [ToyJsonFormat.FormatCode], Sends: true, Receives: true) { Environment = EInvoiceEnvironments.Test }];

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        Interlocked.Increment(ref _serviceCalls);
        if (string.IsNullOrEmpty(context.Configuration[KeySetting]))
        {
            throw new InvalidOperationException($"The toy channel needs {KeySetting}.");
        }

        services.AddSingleton<IEInvoiceChannel>(Mailbox);
        Extra?.Invoke(services);
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
    }
}

/// <summary>The channel <c>toy</c>: keeps what was sent and offers what a test put in, to the company it is for.</summary>
internal sealed class ToyMailbox : IEInvoiceChannel
{
    public const string ChannelCode = "toy";

    private readonly ConcurrentQueue<EInvoiceOutboundMessage> _sent = new();
    private readonly ConcurrentQueue<(CompanyId Company, EInvoiceInboundMessage Message)> _offered = new();

    public string Code => ChannelCode;

    public string Environment => EInvoiceEnvironments.Test;

    public IReadOnlyList<EInvoiceOutboundMessage> Sent => [.. _sent];

    public void Offer(CompanyId company, EInvoiceInboundMessage message) => _offered.Enqueue((company, message));

    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default)
    {
        _sent.Enqueue(message);
        return Task.FromResult(EInvoiceSendResult.Ok("toy-" + message.DocumentNo));
    }

    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) =>
        Task.FromResult<EInvoiceDeliveryReport?>(null);

    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);

    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([.. _offered.Where(o => o.Company == account.Company).Select(o => o.Message)]);
}

/// <summary>The format <c>test-json</c>: the model as JSON behind a marker no other format has.</summary>
internal sealed class ToyJsonFormat : IEInvoiceFormat
{
    public const string FormatCode = "test-json";

    private static readonly byte[] Marker = Encoding.UTF8.GetBytes("{\"toyJson\":");

    public string Code => FormatCode;

    public string MediaType => "application/json";

    public string FileExtension => ".json";

    public bool Recognizes(ReadOnlySpan<byte> content) => content.StartsWith(Marker);

    public IReadOnlyList<TypedError> Validate(EInvoice invoice) => [];

    public byte[] Serialize(EInvoice invoice, EInvoiceSerializeContext context) =>
        JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, context.FileId, invoice), KernelJson.Options);

    public EInvoiceParseResult Parse(ReadOnlyMemory<byte> content)
    {
        try
        {
            return JsonSerializer.Deserialize<Envelope>(content.Span, KernelJson.Options)?.Invoice is { } invoice
                ? new EInvoiceParseResult(invoice, [])
                : new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.FieldInvalid, "No invoice in the file.")]);
        }
        catch (JsonException e)
        {
            return new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.FieldInvalid, e.Message)]);
        }
    }

    private sealed record Envelope(int ToyJson, string FileId, EInvoice Invoice);
}
