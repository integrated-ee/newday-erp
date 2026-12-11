using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ArchiveToys;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md on PostgreSQL: a company archived between the phases of a command reruns it and
/// refuses it (CA19, and the invariant "no toy.noted ... including a toy.note that was decided before the archive"), and the
/// archive record survives a restart and is read fresh. (CA11 is withdrawn: tenants are kept apart by the rule of one
/// tenant in a database.)
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CompanyArchivePostgresTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private readonly List<PostgresKernel> _kernels = [];

    private static Guid Id() => Guid.NewGuid();

    private static IModule[] Modules() => [new ArchiveToyModule()];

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
    public async Task CA19_a_company_archived_between_the_phases_of_a_command_reruns_it_and_refuses_it()
    {
        var connectionString = await server.CreateDatabaseAsync();
        var other = await KernelAsync(connectionString);
        var kernel = await KernelAsync(connectionString, new PostgresKernelOptions { Hooks = _interference.Hooks });
        var reruns = kernel.Reruns;
        var note = new ToyNote(Id(), "raced");
        _interference.Target = note.CommandId;
        _interference.Action = async ct => Assert.True((await other.ExecuteAsync(PersonIn(A), CommandPlan.Of(new ArchiveCompany(Id())), ct)).Committed);

        var result = await kernel.ExecuteAsync(PersonIn(A), CommandPlan.Of(note), Ct);

        Assert.False(result.Committed, "A command decided before its company was archived must not commit after it.");
        var error = Assert.Single(result.Errors);
        Assert.Equal((CompanyArchiveErrorCodes.Archived, "company-not-archived", "toy.note"), (error.Code, error.Rule, error.Args?["command"]));
        Assert.True(kernel.Reruns > reruns, "The archive record read in phase 1 changed before phase 2, so the plan must rerun.");
        Assert.DoesNotContain(await kernel.ReadLogAsync(Ct), e => e.Event is ToyNoted);
        Assert.Equal(new CompanyArchiveState(true), await kernel.StateAsync<CompanyArchiveState>(CompanyArchive.RecordOf(A), Ct));
    }

    [Fact]
    public async Task CA1_the_archive_record_survives_a_restart_and_is_read_fresh_on_every_command()
    {
        var connectionString = await server.CreateDatabaseAsync();
        var first = await KernelAsync(connectionString);
        Assert.True((await RunAsync(first, PersonIn(A), new ToyNote(Id(), "before"))).Committed);

        // Another server on the same database archives A: the first server must refuse its next command in A.
        var second = await KernelAsync(connectionString);
        Assert.True((await RunAsync(second, PersonIn(A) with { Provenance = new Provenance("Trial copy") }, new ArchiveCompany(Id()))).Committed);
        var refused = await RunAsync(first, PersonIn(A), new ToyNote(Id(), "after"));
        Assert.Equal(CompanyArchiveErrorCodes.Archived, Assert.Single(refused.Errors).Code);

        Assert.True((await RunAsync(first, PersonIn(A), new UnarchiveCompany(Id()))).Committed);
        var versions = await second.ReadRecordVersionsAsync(Ctx.Tenant, CompanyArchive.RecordOf(A), Ct);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal([true, false], versions.Select(v => ((CompanyArchiveState)v.State).Archived));
        var audit = Assert.Single(await second.FindAuditAsync(Ctx.Tenant, [versions[0].CommandId], Ct));
        Assert.Equal(("company.archive", "Trial copy", Ctx.Actor), (audit.CommandName, audit.Provenance.Reason, audit.Actor));
    }
}
