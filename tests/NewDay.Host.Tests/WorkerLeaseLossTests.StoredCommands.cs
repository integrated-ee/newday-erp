using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "Whose event it is" (#998), WL28 for the eight workers that have a unit
/// of work here. It is about no lease; it needs the same servers and the same units. Written with the code.
/// </summary>
public sealed partial class WorkerLeaseLossTests
{
    [Fact]
    public async Task WL28_every_worker_does_its_work_although_no_stored_command_can_be_restored()
    {
        // [SCENARIO] WL28: that is so from the first command on, so each worker comes across such events in the seed already.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await UnreadableCommands.FromNowOnAsync(server.App.Services.GetRequiredService<NpgsqlDataSource>());
        await world.SeedAsync(server);

        await world.AddAsync();
        await world.AddAsync();

        await world.UntilDoneAsync();
        await world.AssertOnceAsync();
    }
}
