using System.Collections.Concurrent;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// The toy module of docs/specs/e-invoice-channel-seams.md, section 9, for decision 37: like <see cref="ToyChannelModule"/>, and
/// it names its channel in <see cref="ConnectsChannels"/>. It also registers a hosted service (ES115).
/// </summary>
/// <param name="environment">The environment of its description and its connection.</param>
/// <param name="connects">False for a module that names the channel and is missing its connection.</param>
internal sealed class ToyRequiredModule(string environment = EInvoiceEnvironments.Test, bool connects = true)
    : IHostedModule, IEInvoiceProviderSource, IEInvoiceChannelModule
{
    private int _serviceCalls;

    public string Name => "toy.required";

    public int ServiceCalls => _serviceCalls;

    public CountedToyChannel Channel { get; } = new(environment);

    public StartCounter HostedService { get; } = new();

    public IReadOnlyList<string> ConnectsChannels => [CountedToyChannel.ChannelCode];

    public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [new ToyJsonFormat()];

    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() =>
        [new(CountedToyChannel.ChannelCode, [ToyJsonFormat.FormatCode], Sends: true, Receives: true) { Environment = environment }];

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        Interlocked.Increment(ref _serviceCalls);
        if (string.IsNullOrEmpty(context.Configuration[ToyChannelModule.KeySetting]))
        {
            throw new InvalidOperationException($"The toy channel needs {ToyChannelModule.KeySetting}.");
        }

        if (connects)
        {
            services.AddSingleton<IEInvoiceChannel>(Channel);
        }

        services.AddSingleton<IHostedService>(HostedService);
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
    }
}

/// <summary>What a test's server needs and sees, apart from any channel: no port, its log, and whether it started its services.</summary>
internal sealed class StartProbeModule : IHostedModule
{
    public string Name => "test.start-probe";

    /// <summary>The first hosted service of the server, so it is started unless the check came before all of them.</summary>
    public StartCounter First { get; } = new();

    public LoggedLines Log { get; } = new();

    public void Register(IModuleBuilder builder)
    {
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        AdditionalModulesKit.ServeInMemory(services);
        services.AddSingleton<ILoggerProvider>(Log);
        services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(First));
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
    }
}

internal sealed class StartCounter : IHostedService
{
    private int _starts;

    public int Starts => _starts;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _starts);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The channel <c>toy</c>, which counts every call and has nothing to say.</summary>
internal sealed class CountedToyChannel(string environment) : IEInvoiceChannel
{
    public const string ChannelCode = "toy";

    private int _calls;

    public int Calls => _calls;

    public string Code => ChannelCode;

    public string Environment => environment;

    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) =>
        Called(EInvoiceSendResult.Ok("toy-" + message.DocumentNo));

    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) =>
        Called<EInvoiceDeliveryReport?>(null);

    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => Called(true);

    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) =>
        Called<IReadOnlyList<EInvoiceInboundMessage>>([]);

    private Task<T> Called<T>(T answer)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(answer);
    }
}

/// <summary>Everything logged at Information or above.</summary>
internal sealed class LoggedLines : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyList<string> Lines => [.. _lines];

    public ILogger CreateLogger(string categoryName) => new Logger(_lines);

    public void Dispose()
    {
    }

    private sealed class Logger(ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lines.Enqueue(formatter(state, exception));
            }
        }
    }
}
