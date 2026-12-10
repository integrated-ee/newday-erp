using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD57 with the projects module (review M6 of #51): a time or expense entry
/// keeps its resource's name (<see cref="ProjectEntryState.ResourceName"/>); when the entry has a resource the name is
/// that resource's personal data, sealed with its key, and reads as the placeholder after the resource is erased; an
/// expense without a resource has no name. Resource R1 is "Mari Maasikas".
/// </summary>
public sealed class PersonalDataProjectsTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>
{
    private static readonly Guid X2 = new("00000000-0000-4000-8000-0000000e0f02");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Time E1 and expense X1 by R1 (an expense keeps no resource name today); expense X2 with no resource.</summary>
    private static Command[] Entries() =>
    [
        .. Resources(), NewWeb1(), RecordE1(), RecordX1(),
        new RecordProjectExpense(Id(), X2, Web1, Analysis, Nov2, "Parking", 5.00m),
    ];

    private static ProjectEntryState Entry(InMemoryKernel kernel, Guid entry) =>
        kernel.State<ProjectEntryState>(ProjectStreams.Entry(Company, entry)) ?? throw new InvalidOperationException($"No entry {entry}.");

    [Fact]
    public void PD57_an_entrys_resource_name_reads_erased_after_the_resource_is_erased_and_an_entry_without_a_resource_has_none()
    {
        // [SCENARIO] PD57: before: time entry E1 names "Mari Maasikas", expense X2 names no one. R1 (a natural person, no
        // postings) erased on 1 Jan 2034: R1's record and E1 read the placeholder; X2 still names no one; R2's record is
        // untouched.
        var clock = new Clock(new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero));
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, Entries());
        Assert.Equal((R1Name, (string?)null), (Entry(kernel, E1).ResourceName, Entry(kernel, X2).ResourceName));

        clock.Now = new DateTimeOffset(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var erased = kernel.Execute(
            TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now },
            CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(ProjectReadNames.Resource, R1)])));

        Assert.True(erased.Committed, KernelJson.Canonical(erased.Errors));
        Assert.Equal(ErasedPersonalData.Placeholder, kernel.State<ResourceState>(ProjectStreams.Resource(Company, R1))?.Name);
        Assert.Equal(ErasedPersonalData.Placeholder, Entry(kernel, E1).ResourceName);
        Assert.Null(Entry(kernel, X2).ResourceName);
        Assert.Equal(R2Name, kernel.State<ResourceState>(ProjectStreams.Resource(Company, R2))?.Name);
    }

    [Fact]
    public async Task PD57_on_postgresql_no_table_holds_a_resources_name_in_plaintext()
    {
        // [SCENARIO] PD57 with PD8: the entries of R1 store its name sealed, so no table holds "maasikas" in any case.
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(
            connectionString,
            AllModules(),
            new PostgresKernelOptions { Time = new Clock(new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero)), ErasureLog = new InMemoryPersonalDataErasureLog() },
            Ct);
        foreach (var command in Entries())
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }

        await pg.ReadModels.CatchUpAsync(Ct);

        Assert.Empty(await TablesContainingAsync(connectionString, "maasikas"));
        Assert.Equal(R1Name, (await pg.StateAsync<ProjectEntryState>(ProjectStreams.Entry(Company, E1), Ct))?.ResourceName);
        Assert.Null((await pg.StateAsync<ProjectEntryState>(ProjectStreams.Entry(Company, X2), Ct))?.ResourceName);
    }

    /// <summary>The tables whose rows contain <paramref name="needle"/> in any letter case (rows as text).</summary>
    private static async Task<IReadOnlyList<string>> TablesContainingAsync(string connectionString, string needle)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "select format('%I.%I', table_schema, table_name) from information_schema.tables where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema') order by 1",
            connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var hits = new List<string>();
        foreach (var table in tables)
        {
            await using var count = new NpgsqlCommand($"select count(*) from {table} t where strpos(lower(t::text), lower(@n)) > 0", connection);
            count.Parameters.AddWithValue("n", needle);
            if ((long)(await count.ExecuteScalarAsync(Ct))! > 0)
            {
                hits.Add(table);
            }
        }

        return hits;
    }
}
