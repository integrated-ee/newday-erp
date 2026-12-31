using System.Collections.Concurrent;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.EInvoicing;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// A toy module that connects the channel <c>ee-operator</c>, which the Estonian pack describes as <c>local</c> (ADR 0066). It
/// learns its environment from the setting <see cref="EnvironmentSetting"/> in <see cref="AddServices"/>, so before that it has
/// no description to give. It talks to nobody.
/// </summary>
/// <param name="connection">The environment its connection names; null for the one of the setting.</param>
/// <param name="describes">False for a module that connects the channel but leaves the pack's description as it is.</param>
internal sealed class ToyOperatorModule(string? connection = null, bool describes = true) : IHostedModule, IEInvoiceProviderSource
{
    public const string EnvironmentSetting = "ToyOperator:Environment";

    private string? _environment;

    public string Name => "toy.operator";

    public ToyOperatorChannel? Connection { get; private set; }

    /// <summary>What a test's server needs besides the channel; not part of the toy itself.</summary>
    public Action<IServiceCollection>? Extra { get; init; }

    public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() =>
        describes && _environment is { } environment
            ? [new(EstonianOperator.ChannelCode, [EArveFormat.FormatCode], Sends: true, Receives: true) { Environment = environment }]
            : [];

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        _environment = context.Configuration[EnvironmentSetting] ?? throw new InvalidOperationException($"The toy operator needs {EnvironmentSetting}.");
        Connection = new ToyOperatorChannel(connection ?? _environment);
        services.AddSingleton<IEInvoiceChannel>(Connection);
        Extra?.Invoke(services);
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
    }
}

/// <summary>The toy's connection: keeps what was sent, names documents <c>T-{documentNo}</c> and counts every call.</summary>
internal sealed class ToyOperatorChannel(string environment) : IEInvoiceChannel
{
    private readonly ConcurrentQueue<EInvoiceOutboundMessage> _sent = new();
    private int _calls;

    public string Code => EstonianOperator.ChannelCode;

    public string Environment => environment;

    public int Calls => _calls;

    public IReadOnlyList<EInvoiceOutboundMessage> Sent => [.. _sent];

    public string? DocumentId(EInvoiceDocumentIdRequest request) => "T-" + request.DocumentNo;

    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        _sent.Enqueue(message);
        return Task.FromResult(EInvoiceSendResult.Ok("toy-" + message.DocumentNo));
    }

    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult<EInvoiceDeliveryReport?>(null);
    }

    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
    }
}
