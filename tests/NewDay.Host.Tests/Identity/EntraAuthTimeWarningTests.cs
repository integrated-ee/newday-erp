using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Review of PR #860 (#813), M1: an app registration without the optional ID token claim <c>auth_time</c> leaves everyone
/// who signs in through it without a sign-in time, so step-up and the commands only a person signed in may run are refused
/// to them. The host tells the operator: warning 4622, once per process and issuer, naming the issuer and never the person.
/// Needs Docker.
/// </summary>
public sealed class EntraAuthTimeWarningTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const int NoAuthTime = 4622;

    private const string PersonScopes = "openid offline_access customer.write sales.post";

    private static readonly RoleGrant AccountantOfDemo = new("Accountant", [DevTenant.DemoCompanyId]);

    [Fact]
    public async Task Sign_ins_without_auth_time_are_warned_about_once_per_issuer_naming_no_person()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var logs = new CapturingLogs();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var kati = new EntraUser("kati@contoso.test", "Kati Karu") { AuthTime = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var mari = new EntraUser("mari@contoso.test", "Mari Maasikas");
        var jaan = new EntraUser("jaan@contoso.test", "Jaan Tamm");
        var maret = new EntraUser("maret@fabrikam.test", "Maret Kask") { TenantId = FakeEntra.FabrikamTenant };
        EntraUser[] people = [kati, mari, jaan, maret];
        await host.GivenAsync([.. people.Select(p => EntraHost.Invite(p.Email!, [AccountantOfDemo]))]);

        // A token with auth_time: nothing to tell.
        await host.SignInWebWithEntraAsync(fake, kati, PersonScopes);
        Assert.Empty(Warnings(logs));

        // Two people of one directory without it: told once, about that directory.
        await host.SignInWebWithEntraAsync(fake, mari, PersonScopes);
        await host.SignInWebWithEntraAsync(fake, jaan, PersonScopes);
        Assert.Equal([FakeEntra.IssuerOf(FakeEntra.ContosoTenant)], Warnings(logs).Select(w => w.Issuer));

        // Another directory without it: told once more, about that one; the first is not told again.
        await host.SignInWebWithEntraAsync(fake, maret, PersonScopes);
        await host.SignInWebWithEntraAsync(fake, mari, PersonScopes);
        var warnings = Warnings(logs);
        Assert.Equal([FakeEntra.IssuerOf(FakeEntra.ContosoTenant), FakeEntra.IssuerOf(FakeEntra.FabrikamTenant)], warnings.Select(w => w.Issuer));

        Assert.All(warnings, w =>
        {
            Assert.Equal(LogLevel.Warning, w.Level);
            Assert.Contains(w.Issuer!, w.Message, StringComparison.Ordinal);
            Assert.Contains("auth_time", w.Message, StringComparison.Ordinal);
            foreach (var person in people)
            {
                foreach (var personal in new[] { person.Email!, person.Name, person.ObjectId.ToString("D"), person.ObjectId.ToString("N") })
                {
                    Assert.DoesNotContain(personal, w.Message, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(w.Values, v => (v.Value?.ToString() ?? "").Contains(personal, StringComparison.OrdinalIgnoreCase));
                }
            }
        });
    }

    private static CapturedLog[] Warnings(CapturingLogs logs) => [.. logs.Entries.Where(e => e.EventId == NoAuthTime)];

    private sealed record CapturedLog(LogLevel Level, int EventId, string Message, IReadOnlyList<KeyValuePair<string, object?>> Values)
    {
        public string? Issuer => Values.FirstOrDefault(v => v.Key == "Issuer").Value as string;
    }

    private sealed class CapturingLogs : ILoggerProvider
    {
        public ConcurrentQueue<CapturedLog> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLogs provider) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                provider.Entries.Enqueue(new CapturedLog(
                    logLevel,
                    eventId.Id,
                    formatter(state, exception),
                    state is IEnumerable<KeyValuePair<string, object?>> values ? [.. values] : []));
        }
    }
}
