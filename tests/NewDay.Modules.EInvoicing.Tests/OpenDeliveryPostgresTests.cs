using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// A PostgreSQL 17 server of its own for <see cref="OpenDeliveryPostgresTests"/>, not the process's shared one. ES174b holds a
/// transaction open and expects the next refresh to read the read model within 2 s once that transaction has ended. What a
/// catch-up may read ends at the oldest transaction still open anywhere on the server, not only in its own database: on the
/// shared server a long transaction of another class, such as a new database's migrations, holds that refresh back as well.
/// </summary>
public sealed class OpenDeliveryPostgres : PostgresFixture, IAsyncLifetime
{
    protected override bool OwnServer => true;
}

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 23 Dec 2026 (#1028), ES174: a worker built on the PostgreSQL kernel finds
/// the open deliveries in the read model <see cref="EInvoicingReadNames.OpenDeliveries"/>, which it catches up before it reads;
/// ES174b: a transaction elsewhere that holds the catch-up back ends the refresh after its limit. Needs Docker.
/// </summary>
public sealed class OpenDeliveryPostgresTests(OpenDeliveryPostgres postgres) : IClassFixture<OpenDeliveryPostgres>
{
    private static TimeSpan Days(double days) => TimeSpan.FromDays(days);

    private static RecordEInvoiceSent Sent(string number) =>
        new(Id(), Si, number, 1, new string('a', 64), 100, number + ".json", "m:" + number, Environment: EInvoiceEnvironments.Local);

    [Fact]
    public async Task ES174_a_worker_on_the_postgresql_kernel_reads_the_open_deliveries_from_the_read_model()
    {
        // [SCENARIO] ES174: SI-1 sent a minute ago, SI-2 delivered 31 days ago, SI-3 sent 30 days ago without a report.
        var clock = new TestClock(Start);
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        async Task GivenAsync(DateTimeOffset at, params Command[] commands)
        {
            clock.Now = at;
            foreach (var command in commands)
            {
                var given = await kernel.ExecuteAsync(Person with { SignedInAt = at }, CommandPlan.Of(command), Ct);
                Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
            }
        }

        await GivenAsync(Start, Basics(SetUp(), Si1(), Si1(), Si1(), Send("SI-1"), Send("SI-2"), Send("SI-3")));
        await GivenAsync(Start + Days(1), Sent("SI-2"));
        await GivenAsync(Start + Days(2), new RecordEInvoiceDeliveryStatus(Id(), Si, "SI-2", 1, EInvoiceDeliveryState.Delivered));
        await GivenAsync(Start + Days(3), Sent("SI-3"));
        var t = Start + Days(33);
        await GivenAsync(t, Sent("SI-1"));

        var channel = new SeamChannel(clock) { Report = _ => null };
        var worker = new EInvoiceOutboundWorker(
            kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, new EInvoiceWorkerOptions(AttachPdf: false, Time: clock));
        clock.Now = t + TimeSpan.FromMinutes(1);

        var outcomes = await worker.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(["m:SI-1", "m:SI-3"], channel.AskedAbout.Order(StringComparer.Ordinal));
        var marked = Assert.Single(outcomes);
        Assert.Equal((EInvoiceOutcomeKind.DeliveryUnconfirmed, "SI-3"), (marked.Kind, marked.DocumentNo));
        Assert.True((await kernel.ReadModels.StatusAsync(EInvoicingReadNames.OpenDeliveries, Ct)).Position > 0, "The worker reads the read model, caught up.");
    }

    [Fact]
    public async Task ES174b_a_transaction_that_holds_the_read_model_back_ends_the_refresh_after_its_limit()
    {
        // [SCENARIO] ES174b: a transaction elsewhere on the server has an id and stays open, so the log's high-water mark
        // stays below SI-1's sending and a catch-up would wait for it as long as it runs. The refresh gives up after 2 s,
        // without failing and with a warning, and asks at the next refresh, once the transaction has ended.
        var clock = new TestClock(Start);
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        async Task GivenAsync(DateTimeOffset at, params Command[] commands)
        {
            clock.Now = at;
            foreach (var command in commands)
            {
                var given = await kernel.ExecuteAsync(Person with { SignedInAt = at }, CommandPlan.Of(command), Ct);
                Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
            }
        }

        await GivenAsync(Start, Basics(SetUp(), Si1(), Send("SI-1")));
        var log = new CapturingLogger();
        var channel = new SeamChannel(clock) { Report = _ => null };
        var worker = new EInvoiceOutboundWorker(
            kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant,
            new EInvoiceWorkerOptions(AttachPdf: false, Time: clock, Logger: log, IndexReadTimeout: TimeSpan.FromSeconds(2)));

        await using (var elsewhere = new NpgsqlConnection(database))
        {
            await elsewhere.OpenAsync(Ct);
            await using var held = await elsewhere.BeginTransactionAsync(Ct);
            await using (var id = new NpgsqlCommand("SELECT pg_current_xact_id()", elsewhere, held))
            {
                await id.ExecuteScalarAsync(Ct);
            }

            await GivenAsync(Start + TimeSpan.FromMinutes(1), Sent("SI-1"));
            clock.Now = Start + TimeSpan.FromMinutes(2);

            var outcomes = await worker.RefreshStatusesAsync(Company, Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);

            Assert.Empty(outcomes);
            Assert.Empty(channel.AskedAbout);
            Assert.Equal(LogLevel.Warning, Assert.Single(log.Entries, e => e.Level >= LogLevel.Warning).Level);
            await held.RollbackAsync(Ct);
        }

        clock.Now = Start + TimeSpan.FromMinutes(3);
        await worker.RefreshStatusesAsync(Company, Ct);
        Assert.Equal(["m:SI-1"], channel.AskedAbout);
    }
}
