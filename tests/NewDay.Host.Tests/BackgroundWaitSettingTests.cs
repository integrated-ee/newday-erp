using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Server;

namespace NewDay.Host.Tests;

/// <summary>
/// MF373 (docs/specs/manufacturing.md, A1, "The host"; #951) for every wait of a background service that the configuration sets, on the
/// server as it ships. Its database does not exist: a wrong wait is refused before anything starts, so this needs no Docker.
/// </summary>
public sealed class BackgroundWaitSettingTests
{
    /// <summary>Zero turns these off.</summary>
    private static readonly string[] Passes =
        ["Costing:CyclePassInterval", "Costing:PendingPassInterval", "ProductionCosting:PeriodEndPassInterval", "CountryPacks:CheckInterval"];

    private static readonly string[] Polls =
    [
        "Costing:PollInterval", "ProductionCosting:PollInterval", "NumberSeries:IndexPollInterval", "TaxFiling:PollInterval",
        "Documents:PollInterval", "Email:PollInterval", "Inbox:PollInterval", "Inbox:HandOnInterval", "Inbox:HandOnRetryDelay",
        "EInvoicing:PollInterval", "EInvoicing:SubscriberInterval",
    ];

    /// <summary>Whole numbers, with the number that is a day.</summary>
    private static readonly (string Key, int Day)[] Numbers = [("Scheduler:TickSeconds", 86_400), ("PersonalData:MaintenanceHours", 24)];

    /// <summary>60 is 60 days.</summary>
    public static TheoryData<string, string> OutOfBounds => new(
        Passes.Concat(Polls).Select(k => (k, "60"))
            .Concat(Passes.Select(k => (k, "00:00:00.050")))
            .Concat(Numbers.Select(n => (n.Key, $"{n.Day + 1}"))));

    [Theory]
    [MemberData(nameof(OutOfBounds))]
    public async Task MF373_the_server_does_not_start_with_a_wait_out_of_bounds_and_says_which_setting_it_is(string key, string value)
    {
        await using var server = Server((key, value));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => server.StartAsync(TestContext.Current.CancellationToken));

        Assert.StartsWith($"{key} must be ", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"'{value}'", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MF373_every_wait_may_be_a_day_or_zero(bool day)
    {
        await using var server = Server(
            [.. Passes.Concat(Polls).Select(k => (k, day ? "1.00:00:00" : "0")), .. Numbers.Select(n => (n.Key, day ? $"{n.Day}" : "0"))]);

        // The host makes them all before it starts the first, and each reads its waits then.
        Assert.NotEmpty(server.Services.GetServices<IHostedService>());
    }

    private static WebApplication Server(params (string Key, string Value)[] settings) =>
        ServerApp.Build(
        [
            "--environment=Testing", "--ConnectionStrings:newday=Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y",
            "--ExchangeRates:UseFixed=true", "--Email:Smtp:Host=localhost", "--Email:From=invoices@example.com",
            .. settings.Select(s => $"--{s.Key}={s.Value}"),
        ]);
}
