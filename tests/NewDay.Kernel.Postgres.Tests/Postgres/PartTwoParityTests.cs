using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Parity for kernel part 2: module authors test records, sync projections and read models on the
/// in-memory kernel, so for one caller the PostgreSQL kernel must give the same step results, the same
/// rows, the same record change logs and histories, and the same read model rows.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PartTwoParityTests(PostgresServer server)
{
    private static readonly DateTimeOffset Clock = HistoryScenarios.Clock;

    private static async Task<string> RecordsAsync(IKernelUnderTest kernel)
    {
        var parts = new List<string>();
        foreach (var customer in PartTwoGenerators.Customers.Select(ToyCustomerModule.Customer))
        {
            parts.Add(PartTwoCanon.Versions(await kernel.RecordVersionsAsync(customer)));
            parts.Add(Canon.Json(await kernel.RecordHistoryAsync(customer, includeFreeText: true)));
        }

        return Canon.Json(parts);
    }

    [Fact]
    public Task The_same_random_sequence_gives_the_same_records_projections_and_read_models_on_both_kernels() =>
        Check.SampleAsync(
            KernelProperties.Sequences(PartTwoGenerators.All, maxLength: 10, maxPlanSize: 2),
            async sequence =>
            {
                // [SCENARIO] Parity (#28/#29/#30): simulate and execute steps (records included) compared
                // as canonical JSON, then streams, log, every record's versions and history, and the read
                // model's keys and rows (positions may differ). Finally every existing customer is set back
                // to version 1 on both kernels: same results, same histories.
                await using var memory = await new InMemoryKernelFactory(new FixedTime(Clock)).StartAsync(PartTwoModules.All());
                await using var postgres = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = new FixedTime(Clock) }).StartAsync(PartTwoModules.All());
                var series = ToyInvoiceSeries();
                await memory.GivenAsync(series);
                await postgres.GivenAsync(series);

                foreach (var commands in sequence)
                {
                    var plan = CommandPlan.Of(commands);
                    Assert.Equal(PartTwoCanon.Steps(await memory.SimulateAsync(plan)), PartTwoCanon.Steps(await postgres.SimulateAsync(plan)));

                    var inMemory = await memory.ExecuteAsync(plan);
                    var onPostgres = await postgres.ExecuteAsync(plan);

                    Assert.Equal(PartTwoCanon.Steps(inMemory), PartTwoCanon.Steps(onPostgres));
                    Assert.Equal(inMemory.Committed, onPostgres.Committed);
                }

                await postgres.CatchUpReadModelsAsync();
                Assert.Equal(Canon.Streams(await memory.StreamsAsync()), Canon.Streams(await postgres.StreamsAsync()));
                Assert.Equal(Canon.Log(await memory.LogAsync()), Canon.Log(await postgres.LogAsync()));
                Assert.Equal(await RecordsAsync(memory), await RecordsAsync(postgres));
                Assert.Equal(
                    PartTwoCanon.Rows(await memory.ReadModels().AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)),
                    PartTwoCanon.Rows(await postgres.ReadModels().AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)));

                foreach (var customer in PartTwoGenerators.Customers)
                {
                    var restore = new RestoreRecordVersion(Guid.NewGuid(), "toy-customer/" + customer, 1);
                    var inMemory = await memory.ExecuteAsync(restore);
                    var onPostgres = await postgres.ExecuteAsync(restore);
                    Assert.Equal(PartTwoCanon.Steps(inMemory), PartTwoCanon.Steps(onPostgres));
                }

                Assert.Equal(await RecordsAsync(memory), await RecordsAsync(postgres));
                Assert.Equal(Canon.Streams(await memory.StreamsAsync()), Canon.Streams(await postgres.StreamsAsync()));
            },
            iter: 8,
            threads: 1);
}
