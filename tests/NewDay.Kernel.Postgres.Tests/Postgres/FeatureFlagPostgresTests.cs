using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.FeatureToys;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/feature-flags.md on PostgreSQL: the feature set is per tenant in a database every tenant shares (FF11, FF39), survives a restart
/// (no cache), and a flag that changes between the phases of a flagged command reruns it on the new set (FF22).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class FeatureFlagPostgresTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private readonly List<PostgresKernel> _kernels = [];

    private static Guid Id() => Guid.NewGuid();

    private static IModule[] Modules() => [new PreviewToyModule(), new BetaToyModule()];

    private static CommandContext TenantB { get; } = Ctx with { Tenant = new TenantId(new Guid("00000000-0000-0000-0000-0000000000b2")) };

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private async Task<PostgresKernel> KernelAsync(string connectionString, PostgresKernelOptions? options = null)
    {
        var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), options, Ct);
        _kernels.Add(kernel);
        return kernel;
    }

    private static async Task<ExecutionResult> RunAsync(PostgresKernel kernel, CommandContext context, params Command[] commands) =>
        await kernel.ExecuteAsync(context, CommandPlan.Of(commands), Ct);

    [Fact]
    public async Task FF11_a_feature_one_tenant_enables_stays_off_for_another_tenant_in_the_same_database()
    {
        // Today one database holds every tenant (NewDayHost: one PostgresKernel); the records are keyed by tenant.
        var kernel = await KernelAsync(await server.CreateDatabaseAsync());

        var enabled = await RunAsync(kernel, Ctx, new EnableFeature(Id(), Preview));
        Assert.True(enabled.Committed, Canon.Json(enabled.Errors));

        var ofA = await RunAsync(kernel, Ctx, new PreviewNote(Id(), "n1", "tenant A"));
        var ofB = await RunAsync(kernel, TenantB, new PreviewNote(Id(), "n2", "tenant B"));

        Assert.True(ofA.Committed, Canon.Json(ofA.Errors));
        Assert.False(ofB.Committed);
        Assert.Equal(FeatureErrorCodes.NotEnabled, Assert.Single(ofB.Errors).Code);
        Assert.Empty(await kernel.ReadRecordVersionsAsync(TenantB.Tenant, FeatureFlags.RecordOf(TenantB.Tenant), Ct));
    }

    [Fact]
    public async Task FF39_tenant_A_cannot_change_tenant_B_flags_or_ring_in_the_same_database()
    {
        var kernel = await KernelAsync(await server.CreateDatabaseAsync());
        Assert.True((await RunAsync(kernel, TenantB, new EnableFeature(Id(), Beta))).Committed);
        Assert.True((await RunAsync(kernel, TenantB, new SetReleaseRing(Id(), ReleaseRing.Early))).Committed);

        var disable = await RunAsync(kernel, Ctx, new DisableFeature(Id(), Beta));
        var ring = await RunAsync(kernel, Ctx, new SetReleaseRing(Id(), ReleaseRing.Canary));
        var restore = await RunAsync(kernel, Ctx, new RestoreRecordVersion(Id(), FeatureFlags.RecordOf(TenantB.Tenant).ToString(), 1));

        Assert.True(disable.Committed, Canon.Json(disable.Errors));
        Assert.Empty(disable.Records);
        Assert.Equal([FeatureFlags.RingRecordOf(Ctx.Tenant)], ring.Records.Select(r => r.Record));
        Assert.Equal(FeatureErrorCodes.RestoreNotSupported, Assert.Single(restore.Errors).Code);
        Assert.True((await RunAsync(kernel, TenantB, new BetaPing(Id(), "B still has beta"))).Committed);
        var ringsOfB = await kernel.ReadRecordVersionsAsync(TenantB.Tenant, FeatureFlags.RingRecordOf(TenantB.Tenant), Ct);
        Assert.Equal([ReleaseRing.Early], ringsOfB.Select(v => ((ReleaseRingState)v.State).Ring));
    }

    [Fact]
    public async Task FF1_the_feature_set_survives_a_restart_and_is_read_fresh_on_every_command()
    {
        var connectionString = await server.CreateDatabaseAsync();
        var first = await KernelAsync(connectionString);
        Assert.True((await RunAsync(first, Ctx, new EnableFeature(Id(), Preview))).Committed);
        Assert.True((await RunAsync(first, Ctx, new PreviewNote(Id(), "n1", "before restart"))).Committed);

        // Another server on the same database disables it: the first server must see it on its next command.
        var second = await KernelAsync(connectionString);
        Assert.True((await RunAsync(second, Ctx, new DisableFeature(Id(), Preview))).Committed);
        var afterDisable = await RunAsync(first, Ctx, new PreviewNote(Id(), "n1", "after disable"));
        Assert.Equal(FeatureErrorCodes.NotEnabled, Assert.Single(afterDisable.Errors).Code);

        var versions = await second.ReadRecordVersionsAsync(Ctx.Tenant, FeatureFlags.RecordOf(Ctx.Tenant), Ct);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal([[Preview], Array.Empty<string>()], versions.Select(v => ((FeatureSetState)v.State).Enabled.ToArray()));
    }

    [Fact]
    public async Task FF22_a_feature_disabled_between_the_phases_reruns_the_flagged_command_and_refuses_it()
    {
        var connectionString = await server.CreateDatabaseAsync();
        var other = await KernelAsync(connectionString);
        var kernel = await KernelAsync(connectionString, new PostgresKernelOptions { Hooks = _interference.Hooks });
        Assert.True((await RunAsync(other, Ctx, new EnableFeature(Id(), Preview))).Committed);
        var reruns = kernel.Reruns;
        var note = new PreviewNote(Id(), "n1", "raced");
        _interference.Target = note.CommandId;
        _interference.Action = async ct => Assert.True((await other.ExecuteAsync(Ctx, CommandPlan.Of(new DisableFeature(Id(), Preview)), ct)).Committed);

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(note), Ct);

        Assert.False(result.Committed, "A command decided on a feature that was switched off before commit must not commit.");
        Assert.Equal(FeatureErrorCodes.NotEnabled, Assert.Single(result.Errors).Code);
        Assert.True(kernel.Reruns > reruns, "The flag read in phase 1 changed before phase 2, so the plan must rerun.");
        Assert.DoesNotContain(await kernel.ReadLogAsync(Ct), e => e.Event is PreviewNoted);
    }
}
