using System.Globalization;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>Reads <c>toy.s/1</c> … <c>toy.s/N</c> and appends one event to <c>toy.out/{command id}</c> (spec period-close §6).</summary>
[ContractName("toy.read-many")]
public sealed record HostReadMany(Guid CommandId, int N) : Command(CommandId);

[ContractName("toy.read-done")]
public sealed record HostReadDone(int Read) : Event;

/// <summary>A numbered toy stream's state.</summary>
public sealed record HostToyCell(int Events);

/// <summary>The §6 toy's <c>toy.read-many</c>, for the host (PC74).</summary>
public sealed class HostFootprintToyModule : IModule
{
    public string Name => "toy-footprint";

    public void Register(IModuleBuilder builder) => builder
        .Event<HostReadDone>()
        .Projection<HostToyCell>("toy.s", (s, _) => new HostToyCell((s?.Events ?? 0) + 1))
        .Projection<HostToyCell>("toy.out", (s, _) => new HostToyCell((s?.Events ?? 0) + 1))
        .Handle<HostReadMany>((c, reads) =>
        {
            for (var i = 1; i <= c.N; i++)
            {
                _ = reads.Get<HostToyCell>(StreamId.For("toy.s", i.ToString(CultureInfo.InvariantCulture)));
            }

            return Decision.Emit(StreamId.For("toy.out", c.CommandId), new HostReadDone(c.N));
        });
}

/// <summary>
/// #318, docs/specs/slice-4/period-close.md PC74 on the real host (PostgreSQL kernel, needs Docker): the host reads
/// <c>Kernel:MaxPlanFootprint</c> as it reads <c>Kernel:MaxSteps</c>, and the running kernel's
/// <see cref="IPlanLimits.MaxPlanFootprint"/> is that number; without the setting it is the default 5,000. Simulate only:
/// the plans of 6,000 and 7,000 reads take no locks. Erratum item 10 (#318): the host builds only the PostgreSQL kernel,
/// so this is where PC74's host check runs; the in-memory kernel's option is checked in the kernel's scenarios.
/// </summary>
public sealed class PlanFootprintHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static IModule[] Modules() => [new FinanceModule(), new HostFootprintToyModule()];

    [Fact]
    public async Task PC74_the_host_reads_Kernel_MaxPlanFootprint_and_the_kernel_enforces_that_number()
    {
        // [SCENARIO] PC74: a host with Kernel:MaxPlanFootprint 7,000 → IPlanLimits.MaxPlanFootprint is 7,000; toy.read-many
        // n = 6,000 (over the default 5,000) succeeds and n = 7,000 (7,000 reads plus its output) is refused with limit
        // 7,000.
        Assert.Equal("Kernel:MaxPlanFootprint", NewDayHost.KernelMaxPlanFootprintKey);
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules(), settings: ["Kernel:MaxPlanFootprint=7000"]);
        var kernel = KernelOf(host);

        Assert.Equal(7_000, ((IPlanLimits)kernel).MaxPlanFootprint);

        var fits = await kernel.SimulateAsync(TestContexts.Default, CommandPlan.Of(new HostReadMany(Guid.NewGuid(), 6_000)), TestContext.Current.CancellationToken);
        Assert.True(fits.Succeeded, $"6,000 reads fit a limit of 7,000: {KernelJson.Canonical(fits.Errors)}");

        var over = await kernel.SimulateAsync(TestContexts.Default, CommandPlan.Of(new HostReadMany(Guid.NewGuid(), 7_000)), TestContext.Current.CancellationToken);
        var error = Assert.Single(over.Errors);
        Assert.Equal((KernelErrorCodes.PlanTooLarge, "plan-footprint"), (error.Code, error.Rule));
        Assert.Equal(("7000", "toy.read-many"), (error.Args!["limit"], error.Args["command"]));
    }

    [Fact]
    public async Task PC74_without_the_setting_the_hosts_kernel_has_the_default_limit()
    {
        // [SCENARIO] PC74: no option set → 5,000 (CommandPlan.DefaultMaxPlanFootprint).
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());

        Assert.Equal(CommandPlan.DefaultMaxPlanFootprint, ((IPlanLimits)KernelOf(host)).MaxPlanFootprint);
        Assert.Equal(5_000, CommandPlan.DefaultMaxPlanFootprint);
    }
}
