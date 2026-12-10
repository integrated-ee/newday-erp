using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Modules.Projects.Tests.Il;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md on the PostgreSQL kernel (Testcontainers; needs Docker): the name is sealed
/// with the resource's document key at rest (IL13c, IL19), no table holds a resource's name under role (IL13a with PD8),
/// and the plan's reads conflict with a concurrent change of the setting, the override, a role, a name or the binding
/// (IL30), or with a concurrent erasure (IL22d). A command is held between deciding and committing
/// (<see cref="KernelTestHooks.BetweenPhases"/>) while another commits, so the interleaving is certain.
/// </summary>
public sealed class InvoiceLinePersonPostgresTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>
{
    /// <summary>Runs <see cref="Between"/> once, between the phases of the first attempt of the plan <see cref="PlanId"/>.</summary>
    private sealed class Interleave
    {
        public Guid PlanId { get; set; }

        public Func<CancellationToken, Task>? Between { get; set; }

        public Task Run(CommandPlan plan, int attempt, CancellationToken cancellationToken) =>
            plan.PlanId == PlanId && attempt == 0 && Between is { } between ? between(cancellationToken) : Task.CompletedTask;
    }

    private Task<(PostgresKernel Kernel, string ConnectionString)> NewKernelAsync(IlClock clock, Interleave interleave, InvoiceLinePerson? company, params Command[] more) =>
        NewKernelAsync(clock, interleave, new InMemoryPersonalDataErasureLog(), company, more);

    private async Task<(PostgresKernel Kernel, string ConnectionString)> NewKernelAsync(IlClock clock, Interleave interleave, InMemoryPersonalDataErasureLog erasureLog, InvoiceLinePerson? company, params Command[] more)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(
            connectionString,
            [.. AllModules(), new InvoiceLineTextToys(new InvoiceLineTextSpy())],
            new PostgresKernelOptions { Time = clock, ErasureLog = erasureLog, Hooks = new KernelTestHooks { BetweenPhases = interleave.Run } },
            Ct);
        Command[] givens = [.. Resources(), NewWeb1(), .. RecordMonth(), ApproveMonth(), .. Roles()];
        foreach (var command in givens)
        {
            await GivenAsync(pg, TestContexts.Default, command);
        }

        if (company is { } value)
        {
            await GivenAsync(pg, Ann, Settings(value));
        }

        foreach (var command in more)
        {
            await GivenAsync(pg, Ann, command);
        }

        return (pg, connectionString);
    }

    private static async Task GivenAsync(PostgresKernel pg, CommandContext context, Command command)
    {
        var result = await pg.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
    }

    private static async Task<SalesInvoicePosted> InvoiceAsync(PostgresKernel pg, string no = "SI-1") =>
        (await pg.StateAsync<SalesInvoiceState>(SalesStreams.Invoice(Company, no), Ct))?.Invoice ?? throw new Xunit.Sdk.XunitException($"No invoice {no}.");

    /// <summary>Executes <paramref name="held"/>; <paramref name="between"/> commits after it decided and before it commits.</summary>
    private static async Task<(ExecutionResult Held, long Reruns)> InterleavedAsync(PostgresKernel pg, Interleave interleave, Command held, CommandContext betweenContext, Command between)
    {
        var plan = CommandPlan.Of(held);
        ExecutionResult? betweenResult = null;
        interleave.PlanId = plan.PlanId;
        interleave.Between = async ct => betweenResult = await pg.ExecuteAsync(betweenContext, CommandPlan.Of(between), ct);
        var reruns = pg.Reruns;

        var heldResult = await pg.ExecuteAsync(Ann, plan, Ct);

        Assert.NotNull(betweenResult);
        Assert.True(betweenResult.Committed && betweenResult.Succeeded, $"The command between the phases must commit: {Json(betweenResult.Errors)}");
        Assert.True(heldResult.Committed && heldResult.Succeeded, $"The held plan must commit: {Json(heldResult.Errors)}");
        return (heldResult, pg.Reruns - reruns);
    }

    private static async Task<IReadOnlyList<JsonObject>> EventsAsync(string connectionString, string contract)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select data::text from event where contract_name = @c order by 1", connection);
        command.Parameters.AddWithValue("c", contract);
        var rows = new List<JsonObject>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(JsonNode.Parse(reader.GetString(0))!.AsObject());
        }

        return rows;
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

    // ==== IL13c, IL19, IL13a at rest =====================================================================================

    [Fact]
    public async Task IL13c_on_postgresql_each_person_text_is_sealed_with_the_document_key_and_no_table_holds_the_name()
    {
        // [SCENARIO] IL13c (sealing at rest) with PD8: the person texts of sales.invoice-posted are pd1:d: values; the
        // descriptions are plaintext role texts; neither the events nor the stored step command nor any other table holds
        // "maasikas" or "jaan tamm"; R1 and R2 have document keys.
        var clock = new IlClock(Start);
        var (pg, db) = await NewKernelAsync(clock, new Interleave(), InvoiceLinePerson.Name);
        await using var owner = pg;

        var result = await pg.ExecuteAsync(Ann, CommandPlan.Of(InvoiceWeb1()), Ct);
        Assert.True(result.Committed, Json(result.Errors));
        await pg.ReadModels.CatchUpAsync(Ct);

        var stored = Assert.Single(await EventsAsync(db, "sales.invoice-posted"));
        var lines = stored["lines"]!.AsArray().Select(l => l!.AsObject()).ToArray();
        Assert.Equal(NameColumn.Select(c => c.Description), lines.Select(l => (string)l["description"]!));
        foreach (var i in new[] { 0, 2, 3 })
        {
            var person = lines[i]["personText"]!.AsObject();
            Assert.StartsWith("pd1:d:", (string)person["text"]!, StringComparison.Ordinal);
            Assert.Equal((ProjectReadNames.Resource, NameSubjects[i]!.Value.ToString("D")), ((string)person["subjectKind"]!, (string)person["subjectId"]!));
        }

        Assert.True(lines[1]["personText"] is null || lines[1]["personText"]!.GetValueKind() == System.Text.Json.JsonValueKind.Null);
        Assert.Empty(await TablesContainingAsync(db, "maasikas"));
        Assert.Empty(await TablesContainingAsync(db, "jaan tamm"));
        Assert.NotNull(await pg.PersonalDataKeys.FindAsync(TestContexts.Default.Tenant, new PersonalDataSubject(ProjectReadNames.Resource, R1), PersonalDataKeyKind.Document, Ct));
        Assert.NotNull(await pg.PersonalDataKeys.FindAsync(TestContexts.Default.Tenant, new PersonalDataSubject(ProjectReadNames.Resource, R2), PersonalDataKeyKind.Document, Ct));

        // Reads open them.
        Assert.Equal(NameColumn, Texts((await InvoiceAsync(pg)).Lines));
    }

    [Fact]
    public async Task IL13a_on_postgresql_under_role_no_table_holds_a_resources_name()
    {
        // [SCENARIO] IL13a with PD8 and DD52 restored: the request and the invoice hold no name at all.
        var clock = new IlClock(Start);
        var (pg, db) = await NewKernelAsync(clock, new Interleave(), null);
        await using var owner = pg;

        var result = await pg.ExecuteAsync(Ann, CommandPlan.Of(InvoiceWeb1()), Ct);
        Assert.True(result.Committed, Json(result.Errors));
        await pg.ReadModels.CatchUpAsync(Ct);

        Assert.Empty(await TablesContainingAsync(db, "maasikas"));
        Assert.Empty(await TablesContainingAsync(db, "jaan tamm"));
        Assert.Null(await pg.PersonalDataKeys.FindAsync(TestContexts.Default.Tenant, new PersonalDataSubject(ProjectReadNames.Resource, R1), PersonalDataKeyKind.Document, Ct));
    }

    [Fact]
    public async Task IL19_on_postgresql_a_caller_typed_person_text_is_sealed_too()
    {
        // [SCENARIO] IL19, first case at rest.
        var clock = new IlClock(Start);
        var (pg, db) = await NewKernelAsync(clock, new Interleave(), InvoiceLinePerson.Role);
        await using var owner = pg;
        var line = new SalesLine("Consulting", 2m, 80.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PersonText: new LinePersonText(ProjectReadNames.Resource, R1, "Mari Maasikas, 2 h"));

        var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new PostSalesInvoice(Id(), CustomerC, Nov30, [line])), Ct);
        Assert.True(result.Committed, Json(result.Errors));
        await pg.ReadModels.CatchUpAsync(Ct);

        var stored = Assert.Single(await EventsAsync(db, "sales.invoice-posted"));
        Assert.StartsWith("pd1:d:", (string)stored["lines"]![0]!["personText"]!["text"]!, StringComparison.Ordinal);
        Assert.Empty(await TablesContainingAsync(db, "maasikas"));
        Assert.Equal("Mari Maasikas, 2 h", (await InvoiceAsync(pg)).Lines[0].PersonText?.Text);
    }

    // ==== IL30: concurrent changes conflict the plan =====================================================================

    public static TheoryData<string> ConcurrentChanges() => ["setting", "override", "role", "name", "binding"];

    [Theory]
    [MemberData(nameof(ConcurrentChanges))]
    public async Task IL30_a_change_that_commits_while_the_billing_plan_is_decided_conflicts_it_and_the_new_value_is_used(string change)
    {
        // [SCENARIO] IL30: the plan conflicts on what it read, is decided again and uses the new value.
        var clock = new IlClock(Start);
        var interleave = new Interleave();
        var company = change == "name" ? InvoiceLinePerson.Name : InvoiceLinePerson.Role;
        var (pg, _) = await NewKernelAsync(clock, interleave, company);
        await using var owner = pg;
        Command between = change switch
        {
            "setting" => Settings(InvoiceLinePerson.None),
            "override" => Override(Web1, InvoiceLinePerson.None),
            "role" => new UpdateResourceRole(Id(), RoleAnalyst, "Ärianalüütik"),
            "name" => new UpdateResource(Id(), R1, Name: "Mari Mustikas"),
            _ => new SetRuleBinding(Id(), Slot, "toy.week"),
        };

        var (held, reruns) = await InterleavedAsync(pg, interleave, InvoiceWeb1(), Ann, between);

        Assert.True(reruns >= 1, $"The billing plan must be decided again after the concurrent {change}.");
        var lines = (await InvoiceAsync(pg)).Lines;
        Assert.Equal(Json(Invoice(held).Lines), Json(lines));
        switch (change)
        {
            case "setting":
            case "override":
                Assert.Equal(NoneColumn, Texts(lines));
                break;
            case "role":
                Assert.Equal("2026-11-02 Ärianalüütik: Requirements workshop", lines[0].Description);
                break;
            case "name":
                Assert.Equal("2026-11-02 Mari Mustikas: Requirements workshop", lines[0].PersonText?.Text);
                break;
            default:
                Assert.Equal("Week 45: Requirements workshop", lines[0].Description);
                break;
        }
    }

    // ==== IL22d: a concurrent erasure ====================================================================================

    [Fact]
    public async Task IL22d_an_erasure_that_commits_while_the_billing_plan_is_decided_conflicts_it_and_E1_falls_back_to_the_role_text()
    {
        // [SCENARIO] IL22d
        var clock = new IlClock(Start);
        var interleave = new Interleave();
        var (pg, _) = await NewKernelAsync(clock, interleave, InvoiceLinePerson.Name);
        await using var owner = pg;

        var (held, reruns) = await InterleavedAsync(pg, interleave, InvoiceWeb1(), Dpo(clock), EraseResource(R1));

        Assert.True(reruns >= 1, "The kernel's read of R1's subject stream must conflict the billing plan.");
        Assert.DoesNotContain(held.Errors, e => e.Code == PersonalDataErrorCodes.SubjectErased);
        var lines = (await InvoiceAsync(pg)).Lines;
        Assert.Equal(("2026-11-02 Analüütik: Requirements workshop", (LinePersonText?)null), (lines[0].Description, lines[0].PersonText));
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-03 Jaan Tamm: Checkout page"), lines[2].PersonText);
        Assert.Null(await pg.PersonalDataKeys.FindAsync(TestContexts.Default.Tenant, new PersonalDataSubject(ProjectReadNames.Resource, R1), PersonalDataKeyKind.Document, Ct));
    }

    [Fact]
    public async Task IL22d_on_the_lock_first_path_an_erasure_between_phase_1_and_the_locked_decision_gives_the_role_text()
    {
        // [SCENARIO] IL22d on the hot path (#25 lock-first): WEB-1's record first has a read-set conflict, so it is hot and the
        // billing plan, which reads it, decides under its locks. R1's erasure commits after phase 1 and before the locked
        // decision; the locked decision must see it: E1 falls back to the role text, nothing is sealed for R1, and the
        // erasure is never refused as personal-data.subject-erased.
        var clock = new IlClock(Start);
        var interleave = new Interleave();
        var erasureLog = new InMemoryPersonalDataErasureLog();
        var (pg, connectionString) = await NewKernelAsync(clock, interleave, erasureLog, InvoiceLinePerson.Name);
        await using var owner = pg;
        var (_, heating) = await InterleavedAsync(pg, interleave, Override(Web1, InvoiceLinePerson.Name), Ann, new UpdateProject(Id(), Web1, Name: "Acme web shop 2"));
        Assert.True(heating >= 1, "The rename between the phases must conflict the override, or WEB-1 never became hot.");
        var lockFirst = pg.LockFirstPlans;

        // The erasure commits on another server (a second kernel on the same database), as in LockFirstTests, so the hot
        // kernel learns of it only from the database.
        await using var other = await PostgresKernel.CreateAsync(
            connectionString,
            [.. AllModules(), new InvoiceLineTextToys(new InvoiceLineTextSpy())],
            new PostgresKernelOptions { Time = clock, ErasureLog = erasureLog },
            Ct);
        var billing = CommandPlan.Of(InvoiceWeb1());
        ExecutionResult? erasure = null;
        interleave.PlanId = billing.PlanId;
        interleave.Between = async ct => erasure = await other.ExecuteAsync(Dpo(clock), CommandPlan.Of(EraseResource(R1)), ct);

        var held = await pg.ExecuteAsync(Ann, billing, Ct);

        Assert.True(erasure?.Committed, $"The erasure between the phases must commit: {Json(erasure?.Errors)}");
        Assert.True(held.Committed && held.Succeeded, $"The billing plan must commit: {Json(held.Errors)}");

        Assert.True(pg.LockFirstPlans > lockFirst, "The billing plan reads the hot WEB-1 record, so it must run lock-first.");
        Assert.DoesNotContain(held.Errors, e => e.Code == PersonalDataErrorCodes.SubjectErased);
        var lines = (await InvoiceAsync(pg)).Lines;
        Assert.Equal(("2026-11-02 Analüütik: Requirements workshop", (LinePersonText?)null), (lines[0].Description, lines[0].PersonText));
        Assert.DoesNotContain(lines, l => l.PersonText?.SubjectId == R1);
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-03 Jaan Tamm: Checkout page"), lines[2].PersonText);
        Assert.Null(await pg.PersonalDataKeys.FindAsync(TestContexts.Default.Tenant, new PersonalDataSubject(ProjectReadNames.Resource, R1), PersonalDataKeyKind.Document, Ct));
    }
}
