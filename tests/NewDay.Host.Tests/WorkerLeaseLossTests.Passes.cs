using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Two more cases of the same erratum, written with the code: WL2 when one round brings both units, and WL13, the work of a server
/// that starts.
/// </summary>
public sealed partial class WorkerLeaseLossTests
{
    /// <summary>
    /// The workers of which every unit is a step of its own. Rendering and e-mail are in WL2 above. Costing covers all it finds in one
    /// step, so its questions are in WL10.
    /// </summary>
    public static TheoryData<string> OneStepEach() => [Workers.SeriesIndex, Workers.BankInbox, Workers.EInvoiceInbox, Workers.TaxFiling];

    [Theory]
    [MemberData(nameof(OneStepEach))]
    public async Task WL2_the_second_unit_of_a_round_is_not_begun_when_the_lease_is_lost_during_the_first(string worker)
    {
        // [SCENARIO] WL2: both units are there before the worker looks, so one round brings both, and only the question before each
        // step stands between them. No command can be committed while the test locks the streams, so the first step ends when it wants.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await world.SeedAsync(server);
        await using var connection = await server.App.Services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(Ct);
        NpgsqlTransaction hold;
        int before;
        await using (await world.TakeOverAsync(worker))
        {
            await world.AddAsync(worker);
            await world.AddAsync(worker);
            await UntilAsync(() => ReadableAsync(connection), "everything in the event log readable");
            before = server.Fakes.Count(worker);
            hold = await connection.BeginTransactionAsync(Ct);
            await using var streams = new NpgsqlCommand("LOCK TABLE stream IN SHARE MODE", connection, hold);
            await streams.ExecuteNonQueryAsync(Ct);
        }

        await UntilAsync(() => Task.FromResult(server.Fakes.Count(worker) > before), $"{worker}'s first step under way");
        await using (await world.TakeOverAsync(worker))
        {
            Assert.False(await OneIsDoneAsync(), "Test setup: the first step must still be under way.");
            await hold.RollbackAsync(Ct);
            await UntilAsync(OneIsDoneAsync, $"{worker}'s first step recorded");
            await Task.Delay(Chance, Ct);
            var steps = server.Fakes.Units(worker).Skip(before).Distinct().Count(); // a step is decided more than once when others commit meanwhile
            Assert.True(steps == 1, $"{worker} took {steps} steps although it lost its lease during the first.");
        }

        await world.UntilDoneAsync(worker);
        await world.AssertOnceAsync(worker);

        async Task<bool> OneIsDoneAsync() => await world.IsDoneAsync(worker, unit: 0) || await world.IsDoneAsync(worker, unit: 1);
    }

    [Fact]
    public async Task WL13_a_server_that_starts_goes_over_the_companies_only_when_it_has_the_lease()
    {
        // [SCENARIO] WL13: the pass at the start finds the new company in the database, not in the log.
        await using var world = await World.CreateAsync(postgres);
        var a = await world.StartAsync("a");
        await world.SeedAsync(a);
        await using (await world.TakeOverAsync(Workers.SeriesIndex))
        {
            var before = a.Fakes.Count(Workers.SeriesIndex);
            await world.AddAsync(Workers.SeriesIndex);
            var b = await world.StartAsync("b");
            await Task.Delay(Chance, Ct);
            Assert.Equal((before, 0), (a.Fakes.Count(Workers.SeriesIndex), b.Fakes.Count(Workers.SeriesIndex)));
        }

        await world.UntilDoneAsync(Workers.SeriesIndex);
        await world.AssertOnceAsync(Workers.SeriesIndex);
    }

    /// <summary>Whether subscribers get all that is in the log by now: they wait for every transaction that began before an event did.</summary>
    private static async Task<bool> ReadableAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT tx_id < pg_snapshot_xmin(pg_current_snapshot()) FROM event ORDER BY tx_id DESC LIMIT 1", connection);
        return await command.ExecuteScalarAsync(Ct) is true;
    }
}
