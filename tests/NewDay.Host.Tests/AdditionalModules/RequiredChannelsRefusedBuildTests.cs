using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using NewDay.Server;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 37: what a refused start leaves behind. The server is refused while it is
/// built, so there is no database here. No Docker.
/// </summary>
public sealed class RequiredChannelsRefusedBuildTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refused_server_is_disposed_and_says_why_also_when_disposing_fails(bool disposeFails)
    {
        var module = new DisposableChannelModule(disposeFails);

        var refused = Assert.Throws<InvalidOperationException>(
            () => ServerApp.Build(Staging(NoDatabase, $"--{EInvoiceRequiredChannels.Key}=other"), additional: [module]));

        Assert.Contains(EInvoiceRequiredChannels.Key, refused.Message, StringComparison.Ordinal);
        Assert.Contains("'other'", refused.Message, StringComparison.Ordinal);
        Assert.Equal(1, module.Channel.Disposals);
        var line = Assert.Single(module.Log.Lines, l => l.Contains(EInvoiceRequiredChannels.Key, StringComparison.Ordinal));
        Assert.Contains("other", line, StringComparison.Ordinal);
        Assert.Contains("disposable (test)", line, StringComparison.Ordinal);
    }

    private sealed class DisposableChannelModule(bool disposeFails) : IHostedModule
    {
        public string Name => "test.disposable-channel";

        public DisposableChannel Channel { get; } = new(disposeFails);

        public LoggedLines Log { get; } = new();

        public void Register(IModuleBuilder builder)
        {
        }

        public void AddServices(IServiceCollection services, HostedModuleContext context)
        {
            services.AddSingleton<ILoggerProvider>(Log);

            // From a factory: the container disposes only what it created.
            services.AddSingleton<IEInvoiceChannel>(_ => Channel);
        }

        public void MapRoutes(IEndpointRouteBuilder routes)
        {
        }
    }

    private sealed class DisposableChannel(bool disposeFails) : IEInvoiceChannel, IDisposable
    {
        public int Disposals { get; private set; }

        public string Code => "disposable";

        public string Environment => EInvoiceEnvironments.Test;

        public void Dispose()
        {
            Disposals++;
            if (disposeFails)
            {
                throw new NotSupportedException("The channel cannot be disposed.");
            }
        }

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) => throw Called();

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) => throw Called();

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => throw Called();

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) => throw Called();

        private static NotSupportedException Called() => new("The check calls no channel.");
    }
}
