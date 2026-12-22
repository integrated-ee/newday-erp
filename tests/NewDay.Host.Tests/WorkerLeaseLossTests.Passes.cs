using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>WL13 of the same erratum, written with the code: the work of a server that starts.</summary>
public sealed partial class WorkerLeaseLossTests
{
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
}
