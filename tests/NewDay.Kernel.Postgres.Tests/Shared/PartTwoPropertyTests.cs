using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Kernel part 2 invariants under random sequences on both kernels: K3 (simulate equals execute,
/// record saves included, and a simulation writes nothing), K10 (stored rows equal a rebuild from the
/// event log and the record change log) and identical read model rebuilds whenever catch-ups happen.
/// </summary>
public abstract class PartTwoPropertyTests(IKernelFactory factory, PropertyBudget budget)
{
    private Task SampleAsync<T>(Gen<T> gen, Func<T, Task> property) =>
        Check.SampleAsync(gen, property, iter: budget.Iterations, threads: budget.Threads);

    private async Task<IKernelUnderTest> StartAsync()
    {
        var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(ToyInvoiceSeries());
        return kernel;
    }

    private static async Task<IReadOnlyList<StoredRecordVersion>> AllVersionsAsync(IKernelUnderTest kernel)
    {
        var versions = new List<StoredRecordVersion>();
        foreach (var customer in PartTwoGenerators.Customers)
        {
            versions.AddRange(await kernel.RecordVersionsAsync(ToyCustomerModule.Customer(customer)));
        }

        // #549, Model §3: every define (ToyInvoiceSeries, in the default company) saves a version of the prefixes record.
        versions.AddRange(await kernel.RecordVersionsAsync(Numbering.Prefixes(Ctx.Company)));
        return [.. versions.OrderBy(v => v.Record.Key, StringComparer.Ordinal)];
    }

    [Fact]
    public Task K3_simulate_then_execute_gives_identical_steps_with_records_and_the_simulation_changes_nothing() =>
        SampleAsync(KernelProperties.Sequences(PartTwoGenerators.All, budget.MaxLength, maxPlanSize: 3), async sequence =>
        {
            // [SCENARIO] K3/#30: for any plan of one to three commands (record saves and set-backs, sync
            // projection reads and folds, numbers, postings, refusals), simulating and then executing at
            // once gives the same steps: events, journal entries, numbers, errors and saved record versions
            // (canonical JSON). The simulation alone changes nothing: log, journal, streams (records and
            // sync rows), record change logs, read model rows, number series and audit trail.
            await using var kernel = await StartAsync();

            foreach (var commands in sequence)
            {
                var plan = CommandPlan.Of(commands);
                var before = await PartTwoCanon.StateAsync(kernel);

                var simulated = await kernel.SimulateAsync(plan);

                Assert.Equal(before, await PartTwoCanon.StateAsync(kernel));
                Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [.. commands.Select(c => c.CommandId)], Ct));

                var executed = await kernel.ExecuteAsync(plan);

                Assert.Equal(PartTwoCanon.Steps(simulated), PartTwoCanon.Steps(executed));
                Assert.Equal(executed.Succeeded, executed.Committed);
                if (!executed.Committed)
                {
                    Assert.Equal(before, await PartTwoCanon.StateAsync(kernel));
                }
            }
        });

    [Fact]
    public Task K10_stored_rows_equal_a_rebuild_from_the_event_log_and_the_record_change_log() =>
        SampleAsync(KernelProperties.Sequences(PartTwoGenerators.All, budget.MaxLength, maxPlanSize: 2), async sequence =>
        {
            // [SCENARIO] K10/#28/#29: after any sequence, every stored row (event streams, sync
            // projection rows, records' current versions) equals the kernel's own replay and the
            // reference KernelRebuild.Streams; the in-memory replay copies the record change log
            // unchanged; on PostgreSQL, RebuildProjectionsAsync rewrites the stream table to the same
            // rows and reports one row written per stream.
            await using var kernel = await StartAsync();

            foreach (var commands in sequence)
            {
                await kernel.ExecuteAsync(CommandPlan.Of(commands));
            }

            var streams = Canon.Streams(await kernel.StreamsAsync());
            Assert.Equal(streams, Canon.Streams(await kernel.ReplayAsync()));
            Assert.Equal(streams, Canon.Streams(KernelRebuild.Streams(kernel.Catalog, await kernel.LogAsync(), await AllVersionsAsync(kernel))));

            switch (kernel)
            {
                case InMemoryUnderTest m:
                    Assert.Equal(PartTwoCanon.Versions(m.Inner.RecordVersions), PartTwoCanon.Versions(m.Inner.Replay().RecordVersions));
                    Assert.Equal(PartTwoCanon.Versions(await AllVersionsAsync(kernel)), PartTwoCanon.Versions(m.Inner.RecordVersions.OrderBy(v => v.Record.Key, StringComparer.Ordinal).ThenBy(v => v.Version)));
                    break;
                case PostgresUnderTest pg:
                    var count = (await kernel.StreamsAsync()).Count;
                    var written = await pg.Inner.RebuildProjectionsAsync(Ct);
                    Assert.Equal(streams, Canon.Streams(await kernel.StreamsAsync()));
                    Assert.Equal(count, written);
                    break;
            }
        });

    [Fact]
    public Task Read_model_rows_equal_a_rebuild_wherever_catch_ups_happened() =>
        SampleAsync(
            Gen.Select(KernelProperties.Sequences(PartTwoGenerators.All, budget.MaxLength, maxPlanSize: 2), Gen.UInt, (sequence, mask) => (sequence, mask)),
            async sample =>
            {
                // [SCENARIO] #28/K10: catch-ups at random points between commits (bit i of the mask: catch
                // up after plan i) must not change the result: after a final catch-up the rows equal the
                // reference fold of the whole log, the counter row has seen every event exactly once,
                // the status is at the last event, and a rebuild gives identical rows.
                var (sequence, mask) = sample;
                await using var kernel = await StartAsync();

                for (var i = 0; i < sequence.Length; i++)
                {
                    await kernel.ExecuteAsync(CommandPlan.Of(sequence[i]));
                    if (((mask >> (i % 32)) & 1u) != 0)
                    {
                        await kernel.CatchUpReadModelsAsync();
                    }
                }

                await kernel.CatchUpReadModelsAsync();
                var log = await kernel.LogAsync();
                var store = kernel.ReadModels();
                var live = PartTwoCanon.Rows(await store.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model));

                Assert.Equal(PartTwoCanon.Rows(KernelRebuild.ReadModel(kernel.Catalog, ToyBalancesModule.Model, log)), live);
                Assert.Equal(new ToyBalanceRow(0m, log.Count), await store.GetAsync<ToyBalanceRow>(ToyBalancesModule.Model, ToyBalancesModule.CounterKey, Ct));
                Assert.Equal(new ReadModelStatus(ToyBalancesModule.Model, 1, log.Max(e => e.Position)), await store.StatusAsync(ToyBalancesModule.Model, Ct));

                await kernel.RebuildReadModelAsync(ToyBalancesModule.Model);
                Assert.Equal(live, PartTwoCanon.Rows(await store.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)));
            });
}

public sealed class InMemoryPartTwoPropertyTests()
    : PartTwoPropertyTests(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 100, MaxLength: 20, Threads: Environment.ProcessorCount));

/// <summary>Every sequence gets its own database, so the budget is small (the suite must stay fast).</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPartTwoPropertyTests(PostgresServer server)
    : PartTwoPropertyTests(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 6, MaxLength: 10, Threads: 1));
