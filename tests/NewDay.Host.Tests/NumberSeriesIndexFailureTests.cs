using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Host.Tests.Identity.InviteLinks;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "An error that comes each time" (#964), for the number series index: the
/// database fails while the index of a company is made. The real host on PostgreSQL, with the Finance module. Needs Docker. Written
/// with the code.
/// </summary>
public sealed class NumberSeriesIndexFailureTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>The attempts that an event of the log gets at a failure that would come each time.</summary>
    private const int Attempts = 3;

    [Theory]
    [InlineData("the connection is lost")]
    [InlineData("a failover ends the session")]
    public async Task WL18_an_index_that_the_database_cannot_make_now_is_waited_for(string trouble)
    {
        // [SCENARIO] WL18: more failures in a row than an event has attempts.
        const int Failures = Attempts + 2;
        var alfa = Guid.NewGuid();
        var database = new Fails((company, attempt) => company == alfa && attempt <= Failures ? Passing(trouble) : null);
        var logs = new CapturedLogs();
        await using var host = await StartAsync(await postgres.CreateDatabaseAsync(), database, logs);

        await CreateAsync(KernelOf(host), alfa);

        await UntilIndexedAsync(KernelOf(host), alfa);
        Assert.Equal(Failures + 1, database.Calls.Count(c => c == alfa));
        Assert.DoesNotContain(logs.Messages, m => IsErrorAbout(m, alfa));
    }

    [Fact]
    public async Task WL31_an_index_that_ran_into_a_time_limit_is_waited_for()
    {
        // [SCENARIO] WL31: more often than an event has attempts, and not wrapped in an error of the database.
        const int Failures = Attempts + 2;
        var alfa = Guid.NewGuid();
        var database = new Fails((company, attempt) => company == alfa && attempt <= Failures ? new TimeoutException("injected") : null);
        var logs = new CapturedLogs();
        await using var host = await StartAsync(await postgres.CreateDatabaseAsync(), database, logs);

        await CreateAsync(KernelOf(host), alfa);

        await UntilIndexedAsync(KernelOf(host), alfa);
        Assert.Equal(Failures + 1, database.Calls.Count(c => c == alfa));
        Assert.DoesNotContain(logs.Messages, m => IsErrorAbout(m, alfa));
    }

    [Fact]
    public async Task WL19_an_index_that_the_database_refuses_each_time_holds_up_no_other_company_and_the_next_start_makes_it()
    {
        // [SCENARIO] WL19
        var (alfa, beeta) = (Guid.NewGuid(), Guid.NewGuid());
        var connection = await postgres.CreateDatabaseAsync();
        var database = new Fails((company, _) => company == alfa ? EachTime() : null);
        var logs = new CapturedLogs();
        await using (var host = await StartAsync(connection, database, logs))
        {
            await CreateAsync(KernelOf(host), alfa);
            await CreateAsync(KernelOf(host), beeta);

            await UntilIndexedAsync(KernelOf(host), beeta);
            await UntilAsync(() => IsAtTheEndOfTheLogAsync(connection), "the subscriber past the last event");
            Assert.False(await IsIndexedAsync(KernelOf(host), alfa));
            Assert.Equal(0, database.Calls.Count(c => c == alfa) % Attempts);
            Assert.Contains(logs.Messages, m => IsErrorAbout(m, alfa) && m.Contains("is skipped", StringComparison.Ordinal) && m.Contains(nameof(PostgresException), StringComparison.Ordinal));
        }

        // The log does not have it any more: only the pass over the companies finds it.
        await using var next = await StartAsync(connection, new Fails((_, _) => null), new CapturedLogs());
        await UntilIndexedAsync(KernelOf(next), alfa);
    }

    [Fact]
    public async Task WL19_an_event_whose_command_cannot_be_read_holds_up_no_other_company()
    {
        // [SCENARIO] WL19: the worker learns the tenant from the stored command, before it looks at the company.
        var (alfa, beeta) = (Guid.NewGuid(), Guid.NewGuid());
        var connection = await postgres.CreateDatabaseAsync();
        await using (var bare = await PostgresKernel.CreateAsync(connection, [new FinanceModule()], new PostgresKernelOptions(), Ct))
        {
            await CreateAsync(bare, alfa);
        }

        await using (var source = NpgsqlDataSource.Create(connection))
        await using (var damage = source.CreateCommand(
            """
            ALTER TABLE audit_record DISABLE TRIGGER USER;
            UPDATE audit_record SET actor = '[]';
            ALTER TABLE audit_record ENABLE TRIGGER USER;
            """))
        {
            await damage.ExecuteNonQueryAsync(Ct);
        }

        var logs = new CapturedLogs();
        await using var host = await StartAsync(connection, new Fails((_, _) => null), logs);
        await CreateAsync(KernelOf(host), beeta);

        await UntilIndexedAsync(KernelOf(host), beeta);
        await UntilAsync(() => IsAtTheEndOfTheLogAsync(connection), "the subscriber past the last event");
        Assert.Contains(logs.Messages, m => IsErrorAbout(m, alfa) && m.Contains("is skipped", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("refused each time", new[] { 0, 1, 2, 0, 0 }, 2)]
    [InlineData("away twice", new[] { 0, 0, 0, 1, 2 }, 2)]
    [InlineData("away once, then refused each time", new[] { 0, 0, 1, 2, 0, 0 }, 3)]
    [InlineData("refused each time, and away three times at the second", new[] { 0, 1, 0, 1, 0, 1, 1, 2 }, 3)]
    public async Task WL20_the_pass_at_the_start_goes_on_after_a_company_that_fails_each_time_and_waits_when_the_database_is_away(string trouble, int[] order, int warnings)
    {
        // [SCENARIO] WL20: three companies without an index, in the order the pass reads them, and the first one fails: each time, or
        // because the connection was lost. Then nothing could be done for the other two either, and it is no attempt of the company.
        var connection = await postgres.CreateDatabaseAsync();
        Guid[] companies = [.. Enumerable.Range(0, order.Max() + 1).Select(_ => Guid.NewGuid()).OrderBy(id => id.ToString("D"), StringComparer.Ordinal)];
        await using (var bare = await PostgresKernel.CreateAsync(connection, [new FinanceModule()], new PostgresKernelOptions(), Ct))
        {
            foreach (var company in companies)
            {
                await CreateAsync(bare, company);
                Assert.False(await IsIndexedAsync(bare, company));
            }
        }

        var database = new Fails((company, attempt) => (trouble, Array.IndexOf(companies, company)) switch
        {
            ("refused each time", 0) => EachTime(),
            ("away twice", 0) when attempt <= 2 => Passing("the connection is lost"),
            ("away once, then refused each time", 0) => attempt == 1 ? Passing("the connection is lost") : EachTime(),
            ("refused each time, and away three times at the second", 0) => EachTime(),
            ("refused each time, and away three times at the second", 1) when attempt <= 3 => Passing("the connection is lost"),
            _ => null,
        });
        var logs = new CapturedLogs();
        await using var host = await StartAsync(connection, database, logs);

        await UntilAsync(() => Task.FromResult(database.Calls.Count >= order.Length), "the rounds of the pass");
        Assert.Equal(order, database.Calls.Take(order.Length).Select(c => Array.IndexOf(companies, c)));
        await UntilIndexedAsync(KernelOf(host), companies[1]);
        await UntilIndexedAsync(KernelOf(host), companies[2]);
        if (trouble.Contains("refused", StringComparison.Ordinal))
        {
            await UntilAsync(() => Task.FromResult(logs.Messages.Any(m => IsErrorAbout(m, companies[0]) && m.Contains("in the pass over all companies", StringComparison.Ordinal))), "the company that failed in the log");
        }
        else
        {
            await UntilIndexedAsync(KernelOf(host), companies[0]);
            Assert.DoesNotContain(logs.Messages, m => IsErrorAbout(m, companies[0]));
        }

        Assert.Equal(warnings, logs.Messages.Count(m => m.StartsWith("[Warning ", StringComparison.Ordinal) && m.Contains("the start-up pass failed", StringComparison.Ordinal)));
    }

    private static NpgsqlException Passing(string trouble) => trouble switch
    {
        "the connection is lost" => new NpgsqlException("injected", new IOException("injected")),
        _ => new PostgresException("injected", "FATAL", "FATAL", PostgresErrorCodes.AdminShutdown),
    };

    private static PostgresException EachTime() => new("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation);

    private static Task<IdentityTestHost> StartAsync(string connection, Fails database, CapturedLogs logs) => IdentityTestHost.StartOnDatabaseAsync(
        connection,
        modules: [new FinanceModule(), database],
        settings: ["NumberSeries:IndexPollInterval=00:00:00.050"],
        services: services => services.AddSingleton<ILoggerProvider>(logs));

    /// <summary>A company with one number series: two events that ask for its index.</summary>
    private static Task CreateAsync(PostgresKernel kernel, Guid company) => GivenAsync(kernel, company, new CommandPlan(Guid.NewGuid(),
    [
        new CreateCompany(Guid.NewGuid(), company, "Alfa OÜ", "14000001", "EUR", "EE", new DateOnly(2026, 1, 1)),
        new DefineNumberSeries(Guid.NewGuid(), "SI", "SI-", 5),
    ]));

    private static async Task<bool> IsIndexedAsync(PostgresKernel kernel, Guid company) =>
        (await kernel.GetStateAsync(new TenantId(DevTenant.TenantId), Numbering.Prefixes(new CompanyId(company)), Ct))?.State is NumberSeriesPrefixesState { Indexed: true };

    private static Task UntilIndexedAsync(PostgresKernel kernel, Guid company) => UntilAsync(() => IsIndexedAsync(kernel, company), $"company {company:D} indexed");

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        for (var until = DateTimeOffset.UtcNow.AddSeconds(60); !await condition(); await Task.Delay(50, Ct))
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"Not within 60 s: {what}.");
        }
    }

    private static async Task<bool> IsAtTheEndOfTheLogAsync(string connection)
    {
        await using var source = NpgsqlDataSource.Create(connection);
        await using var command = source.CreateCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM subscriber_position p
                WHERE p.name = 'number-series.index'
                  AND (p.tx_id, p.position) = (SELECT tx_id, position FROM event ORDER BY tx_id DESC, position DESC LIMIT 1))
            """);
        return (bool)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static bool IsErrorAbout(string message, Guid company) =>
        message.StartsWith("[Error ", StringComparison.Ordinal) && message.Contains("Number series index", StringComparison.Ordinal) && message.Contains(company.ToString("D"), StringComparison.Ordinal);

    /// <summary>
    /// A module that has its say before the index of a company is made: it writes down which company, and fails as the database would.
    /// It gets the company and the number of the attempt at it, from 1.
    /// </summary>
    private sealed class Fails(Func<Guid, int, Exception?> failure) : IModule, ICommandValidator<IndexNumberSeriesPrefixes>
    {
        private readonly ConcurrentQueue<Guid> _calls = new();

        public string Name => "test-index-failures";

        /// <summary>The company of each attempt, in order.</summary>
        public IReadOnlyCollection<Guid> Calls => _calls;

        public void Register(IModuleBuilder builder) => builder.Validate<IndexNumberSeriesPrefixes>(this);

        public IEnumerable<TypedError> Validate(IndexNumberSeriesPrefixes command, IReadContext reads)
        {
            var company = reads.Context.Company.Value;
            _calls.Enqueue(company);
            if (failure(company, _calls.Count(c => c == company)) is { } thrown)
            {
                throw thrown;
            }

            return [];
        }
    }
}
