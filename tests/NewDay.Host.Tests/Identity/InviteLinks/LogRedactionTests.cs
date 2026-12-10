using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity.InviteLinks;

/// <summary>
/// docs/specs/platform-hooks-invites.md Q17, open question 16 (#264), added by the implementer after review: the host's
/// log redaction covers exceptions (Kestrel's bad-request exception names the request target), and start-up refuses a
/// logger factory that would bypass it. No Docker.
/// </summary>
public sealed class LogRedactionTests
{
    private const string Key = "3uJaNI41mrCwQ-U1D6W9ORnRVlCd56kJTg2xGvZWAcA";

    [Fact]
    public async Task An_exception_carrying_a_link_key_is_logged_without_it()
    {
        var logs = new CapturedLogs();
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        builder.Logging.AddProvider(logs);
        builder.Logging.AddFilter<CapturedLogs>(null, LogLevel.Trace);
        await using var app = builder.Build();
        app.MapNewDay();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.AspNetCore.Server.Kestrel");

        var exception = new InvalidOperationException($"Invalid request target: '/account/invitation?tenant=dev&id=x&key={Key}'", new FormatException($"inner ?key={Key}"));

        logger.Log(LogLevel.Debug, new EventId(17, "ConnectionBadRequest"), "Connection id c1 bad request data", exception, static (state, _) => state);

        var message = Assert.Single(logs.Messages, m => m.Contains("bad request data", StringComparison.Ordinal));
        Assert.DoesNotContain(Key, message, StringComparison.Ordinal);
        Assert.Contains("Invalid request target", message, StringComparison.Ordinal);
        Assert.Contains("key=***", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_logger_factory_registered_after_the_host_stops_start_up()
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<ILoggerFactory>(new LoggerFactory());
        await using var app = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(() => app.MapNewDay());

        Assert.Contains("ILoggerFactory", error.Message, StringComparison.Ordinal);
    }
}
