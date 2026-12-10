using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The two kernels share the pure decision path, so for a single caller they must be
/// indistinguishable: the same random sequence gives the same step results and the same final state.
/// This is what lets module authors trust in-memory scenario tests for production behaviour.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ParityPropertyTests(PostgresServer server)
{
    private static IModule[] Modules() => [new ToyModule(), new ToyPolicyModule(), new LedgerModule()];

    [Fact]
    public Task The_same_random_sequence_gives_the_same_results_and_state_on_both_kernels() =>
        Check.SampleAsync(
            KernelProperties.Sequences(Generators.Mixed, maxLength: 12, maxPlanSize: 2),
            async sequence =>
            {
                // [SCENARIO] Parity (#24/#25): events, journal entries, numbers and errors of every step,
                // compared as canonical JSON, then streams, log, journal and series position at the end.
                await using var memory = await new InMemoryKernelFactory().StartAsync(Modules());
                await using var postgres = await new PostgresKernelFactory(server).StartAsync(Modules());
                var series = ToyInvoiceSeries();
                await memory.GivenAsync(series);
                await postgres.GivenAsync(series);

                foreach (var commands in sequence)
                {
                    var plan = CommandPlan.Of(commands);
                    Assert.Equal(Canon.Steps(await memory.SimulateAsync(plan)), Canon.Steps(await postgres.SimulateAsync(plan)));

                    var inMemory = await memory.ExecuteAsync(plan);
                    var onPostgres = await postgres.ExecuteAsync(plan);

                    Assert.Equal(Canon.Steps(inMemory), Canon.Steps(onPostgres));
                    Assert.Equal(inMemory.Committed, onPostgres.Committed);
                    Assert.Equal(inMemory.Duplicate, onPostgres.Duplicate);
                }

                Assert.Equal(Canon.Streams(await memory.StreamsAsync()), Canon.Streams(await postgres.StreamsAsync()));
                Assert.Equal(Canon.Log(await memory.LogAsync()), Canon.Log(await postgres.LogAsync()));
                Assert.Equal(Canon.Json(await memory.JournalAsync()), Canon.Json(await postgres.JournalAsync()));
                Assert.Equal(
                    await memory.LastSequenceAsync(Ctx.Company, ToyModule.InvoiceSeries),
                    await postgres.LastSequenceAsync(Ctx.Company, ToyModule.InvoiceSeries));
            },
            iter: 10,
            threads: 1);
}
