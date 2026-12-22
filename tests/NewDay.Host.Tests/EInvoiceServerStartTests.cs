using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 3, 6 and 8 as decided on 22 Dec 2026: a server whose channel names an
/// environment nobody knows, or whose e-invoicing settings cannot be read, does not start and says which one it is, before any
/// worker or the web server runs. ES4 and ES5 are in <see cref="EInvoiceChannelSeamHostTests"/>. Needs Docker.
/// </summary>
public sealed class EInvoiceServerStartTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string RegisterSyncAt = "EInvoicing:RegisterSyncAt";

    private const string SmallestRegister = "EInvoicing:SmallestRegister";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Staging", "production")]
    [InlineData("Staging", "Live")]
    [InlineData("Testing", "test ")]
    [InlineData("Testing", "")]
    public async Task A_channel_in_an_environment_nobody_knows_stops_the_start(string host, string environment)
    {
        // [SCENARIO] ES4a, decided 22 Dec 2026: a misspelt name is not taken for "local" or "test", and allowing a live channel
        // does not let it through either. Everything the environment decides (the id of a received message, which copy of the
        // receiver list counts) would go wrong silently.
        var start = await StartAsync(host, environment, "--EInvoicing:AllowLive=true");

        AssertRefused(start, "'fake'", $"'{environment}'", "local", "test", "live");
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("24:00")]
    [InlineData("noon")]
    [InlineData("7")]
    [InlineData("0030")]
    [InlineData("00:30+02:00")]
    [InlineData("1.00:30")]
    public async Task A_daily_time_that_is_no_time_of_day_stops_the_start(string value)
    {
        // [SCENARIO] ES16a, decided 22 Dec 2026: a server that guessed would sync at a time nobody asked for.
        var start = await StartAsync("Testing", EInvoiceEnvironments.Local, $"--{RegisterSyncAt}={value}");

        AssertRefused(start, RegisterSyncAt, $"'{value}'", "00:30");
    }

    [Theory]
    [InlineData("many")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1 000")]
    [InlineData("99999999999")]
    public async Task A_smallest_list_that_is_no_whole_number_stops_the_start(string value)
    {
        // [SCENARIO] ES16a: the setting is changed when the list really halved. A value that is left aside would look like one
        // that does not help.
        var start = await StartAsync("Testing", EInvoiceEnvironments.Local, $"--{SmallestRegister}={value}");

        AssertRefused(start, SmallestRegister, $"'{value}'");
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("7:05", "0")]
    [InlineData(" 23:59:59 ", " 400 ")]
    public async Task Settings_that_can_be_read_or_are_left_empty_let_the_server_start(string syncAt, string smallest)
    {
        // [SCENARIO] ES16a, the other half.
        var start = await StartAsync("Testing", EInvoiceEnvironments.Local, $"--{RegisterSyncAt}={syncAt}", $"--{SmallestRegister}={smallest}");

        Assert.Null(start.Failure);
        Assert.Equal(1, start.Probe.Starts);
    }

    private sealed record Started(Exception? Failure, StartProbe Probe, SilentChannel Channel);

    /// <summary>Starts a server with one channel on a database of its own and stops it again.</summary>
    private async Task<Started> StartAsync(string host, string channelEnvironment, params string[] settings)
    {
        var channel = new SilentChannel(channelEnvironment);
        var probe = new StartProbe();
        var builder = NewDayHost.CreateBuilder(
            [
                $"--environment={host}",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
                $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-e-invoice-start-" + Guid.NewGuid().ToString("N"))}",
                .. host == "Staging" ? [.. TestKeys.A.ToArgs(), "--Identity:SeedDevTenant=true"] : Array.Empty<string>(),
                .. settings,
            ],
            [new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new DocumentsModule(), new EInvoicingModule()]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IEInvoiceChannel>(channel);
        builder.Services.AddSingleton<IHostedService>(probe);
        await using var app = builder.Build();
        app.MapNewDay();
        var failure = await Record.ExceptionAsync(() => app.StartAsync(Ct));
        return new Started(failure, probe, channel);
    }

    /// <summary>The start failed with one clear message that has every one of <paramref name="says"/>, and nothing ran.</summary>
    private static void AssertRefused(Started start, params string[] says)
    {
        var error = Assert.IsType<InvalidOperationException>(start.Failure);
        Assert.All(says, s => Assert.Contains(s, error.Message, StringComparison.Ordinal));
        Assert.Equal((0, 0), (start.Probe.Starts, start.Channel.Calls));
    }

    /// <summary>Notes whether the host got as far as starting its services (the web server's and the workers' among them).</summary>
    private sealed class StartProbe : IHostedService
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

    /// <summary>A channel nobody has a reason to call.</summary>
    private sealed class SilentChannel(string environment) : IEInvoiceChannel
    {
        private int _calls;

        public int Calls => _calls;

        public string Code => "fake";

        public string Environment => environment;

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) => Called<EInvoiceSendResult>();

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) => Called<EInvoiceDeliveryReport?>();

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => Called<bool>();

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) => Called<IReadOnlyList<EInvoiceInboundMessage>>();

        private Task<T> Called<T>()
        {
            Interlocked.Increment(ref _calls);
            return Task.FromException<T>(new EInvoiceChannelUnavailableException("nobody may call this"));
        }
    }
}
