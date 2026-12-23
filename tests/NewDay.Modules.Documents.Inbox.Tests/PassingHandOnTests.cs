using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, WL36 and WL39 for the inbox (#1061): a failure of the moment is no attempt at an item. The
/// hosted service runs in a generic host on PostgreSQL. Needs Docker. Written with the code.
/// </summary>
public sealed class PassingHandOnTests(InboxPostgres postgres) : IClassFixture<InboxPostgres>
{
    private const string Subscriber = "test.inbox-passing";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task WL36_an_item_whose_database_was_away_more_often_than_it_has_attempts_is_handed_on()
    {
        // [SCENARIO] WL36
        var failures = Enumerable.Range(0, InboxHandOnService.MaxAttempts + 2).Select(i => i % 2 == 0 ? Away() : new TimeoutException("injected"));

        var (events, attempts) = await RunAsync(new Queue<Exception>(failures));

        Assert.Equal([typeof(InboxItemReceived)], events.Select(e => e.GetType()));
        Assert.Equal(InboxHandOnService.MaxAttempts + 3, attempts);
    }

    [Fact]
    public async Task WL39_only_the_failures_that_may_come_each_time_use_up_the_attempts()
    {
        // [SCENARIO] WL39: three lost connections among ten bugs.
        var bugs = Enumerable.Range(0, InboxHandOnService.MaxAttempts - 2).Select(_ => Bug());

        var (events, attempts) = await RunAsync(new Queue<Exception>([Away(), Bug(), Away(), Away(), .. bugs, Bug()]));

        Assert.Equal([typeof(InboxItemReceived), typeof(InboxHandOnRefused)], events.Select(e => e.GetType()));
        Assert.Equal(InboxErrors.HandOnFailed, Assert.Single(((InboxHandOnRefused)events[1]).Errors).Code);
        Assert.Equal(InboxHandOnService.MaxAttempts + 3, attempts);
    }

    private static Exception Away() => new NpgsqlException("injected", new IOException("injected"));

    private static Exception Bug() => new InvalidOperationException("injected");

    /// <summary>Two items: at P1 the worker fails as given, once for each delivery, and P2 behind it shows that the service went on.</summary>
    private async Task<(Event[] OfP1, int Attempts)> RunAsync(Queue<Exception> failures)
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(database, [new InboxModule()], new PostgresKernelOptions(), Ct);
        foreach (var file in new[] { P1, P2 })
        {
            var result = await kernel.ExecuteAsync(Person, CommandPlan.Of(Upload(file)), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        var attempts = 0;
        var wentOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [InboxHandOnService.IntervalKey] = "00:00:00.050",
            [InboxHandOnService.RetryDelayKey] = "00:00:00.001",
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        InboxHandOnService.Add(builder.Services, Subscriber, InboundKinds.Other, new Actor(Subscriber, ActorKind.System), "test.hand-on", (_, _, _, _) => (recorded, _) =>
        {
            if (recorded.Stream == StreamOf(P1))
            {
                Interlocked.Increment(ref attempts);
                return failures.TryDequeue(out var failure) ? throw failure : Task.FromResult(new InboxHandOnOutcome(InboxHandOnOutcomeKind.Ignored));
            }

            wentOn.TrySetResult();
            return Task.FromResult(new InboxHandOnOutcome(InboxHandOnOutcomeKind.Ignored));
        });
        using var host = builder.Build();
        await host.StartAsync(Ct);
        await wentOn.Task.WaitAsync(Limit, Ct);
        await host.StopAsync(Ct);
        return ([.. (await kernel.ReadStreamAsync(Tenant, StreamOf(P1), Ct)).Select(e => e.Event)], attempts);
    }
}
