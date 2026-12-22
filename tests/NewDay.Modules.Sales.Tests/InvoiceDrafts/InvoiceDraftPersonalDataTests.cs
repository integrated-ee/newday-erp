using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// docs/specs/sales-invoice-drafts.md section 5, DR60–DR63 (#350, decision 12): the customer's name on a draft is sealed
/// under the customer's master key, so erasing the customer erases it at once, and an open draft does not stop the erasure.
/// The customer is the private person M "Mari Maasikas" (no registration number).
/// </summary>
public sealed class InvoiceDraftPersonalDataTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private static readonly Guid M = new("00000000-0000-4000-8000-00000000c0e1");

    private const string MName = "Mari Maasikas";

    private static CreateCustomer NewPrivateCustomer() => new(Id(), M, MName, EstonianPostingGroups.Domestic, 14, null, null, "Kase 1, Tartu", PartyVatTreatment.Domestic);

    private static ErasePersonalData Erase() => new(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, M)]);

    private static CommandContext Person(TestClock clock) => TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

    private static InMemoryKernel Kernel(TestClock clock, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, [.. Givens(), NewPrivateCustomer(), .. more]);
        return kernel;
    }

    /// <summary>DR61's end: D saved for M, then M erased.</summary>
    private static InMemoryKernel AfterErasure()
    {
        var clock = Clock();
        var kernel = Kernel(clock, SaveX(D, M));
        Given(kernel, Person(clock), Erase());
        return kernel;
    }

    [Fact]
    public void DR60_no_index_entry_of_a_draft_holds_more_than_three_characters_of_the_name()
    {
        // [SCENARIO] DR60, the index; the kernel's own check (personal-data.in-list-index) would refuse the save.
        var kernel = Kernel(Clock(), SaveX(D, M));

        var entries = kernel.Catalog.ListIndexEntries(Stream(D), StateOf(kernel, D));

        Assert.NotEmpty(entries);
        var pieces = Enumerable.Range(0, MName.Length - 3).Select(i => MName.Substring(i, 4)).ToArray();
        Assert.DoesNotContain(entries, e => pieces.Any(p => (e.Partition + "\n" + e.SortKey).Contains(p, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(entries, e => e.SortKey.Contains("MAR", StringComparison.OrdinalIgnoreCase)); // sorted by the prefix, so not left out altogether
    }

    [Fact]
    public async Task DR60_the_name_belongs_to_the_customer_and_is_exported_unrestricted()
    {
        // [SCENARIO] DR60: a master-key member is the subject's own data, not a restricted document's.
        var kernel = Kernel(Clock(), SaveX(D, M));

        var export = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [new PersonalDataSubject(SalesStreams.CustomerPartyKind, M)], cancellationToken: Ct);

        Assert.Contains(export.Items, i => i is { Source: PersonalDataSources.Event, Contract: "sales.invoice-draft-saved", Member: "customerName", Value: MName, Restricted: false });
    }

    [Fact]
    public async Task DR61_an_open_draft_does_not_stop_the_erasure_and_its_name_reads_erased()
    {
        // [SCENARIO] DR61.
        var clock = Clock();
        var kernel = Kernel(clock, SaveX(D, M));

        var result = kernel.Execute(Person(clock), CommandPlan.Of(Erase()));

        Assert.True(result.Committed, Json(result.Errors));
        var (record, version) = await RecordAsync(kernel, D);
        Assert.Equal((M.ToString("D"), Erased), (RefId(record["customer"]), Text(record["customer"]!["label"])));
        Assert.Equal((1L, "draft", 350.00m), (version, Text(record["status"]), Dec(record["net"])));
        Assert.Equal(["Consulting", "Travel"], record["lines"]!.AsArray().Select(l => Text(l!["description"])));
        var row = Assert.Single(await ListAsync(kernel));
        Assert.Equal((Erased, 350.00m), (Text(row["customerName"]), Dec(row["net"])));
        Assert.Equal(Erased, Assert.IsType<SalesInvoiceDraftSaved>(Assert.Single(EventsOf(kernel, D))).CustomerName);
    }

    [Fact]
    public void DR62_the_erased_customer_is_not_stored_again()
    {
        // [SCENARIO] DR62.
        var kernel = AfterErasure();

        Assert.Contains(Refused(kernel, Resave(D, 1, first: 4m, customer: M)), e => e.Code == PersonalDataErrorCodes.SubjectErased);
        Assert.Contains(Refused(kernel, PostX(D) with { CustomerId = M }), e => e.Code == PersonalDataErrorCodes.SubjectErased);
        Assert.Contains(Refused(kernel, SaveX(E, M)), e => e.Code == PersonalDataErrorCodes.SubjectErased);

        AssertOpen(kernel, D);
        Assert.Equal(0, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void DR62a_a_save_that_changes_nothing_is_accepted()
    {
        // [SCENARIO] DR62a.
        var kernel = AfterErasure();

        Assert.Empty(Ok(kernel, Resave(D, 1, customer: M)).Events);
    }

    [Fact]
    public async Task DR62b_the_draft_can_move_to_another_customer()
    {
        // [SCENARIO] DR62b.
        var kernel = AfterErasure();

        Assert.Equal((C2, NameTwo), (Saved(Ok(kernel, Resave(D, 1, customer: C2)), D).CustomerId, StateOf(kernel, D).Content.CustomerName));
        Assert.Equal(NameTwo, Text(Assert.Single(await ListAsync(kernel))["customerName"]));
        Ok(kernel, PostX(D, 2) with { CustomerId = C2 });
    }

    [Fact]
    public async Task DR62c_the_draft_can_be_discarded()
    {
        // [SCENARIO] DR62c.
        var kernel = AfterErasure();

        Ok(kernel, Discard(D));

        Assert.Equal(SalesInvoiceDraftStatus.Discarded, StateOf(kernel, D).Status);
        Assert.Empty(await ListedAsync(kernel));
    }

    [Fact]
    public async Task DR63_the_drafts_name_is_gone_while_the_invoice_is_still_kept_for_accounting()
    {
        // [SCENARIO] DR63: SI-1 (credited, so the balance is zero) is within its retention, so its name is restricted, not
        // shredded; the draft's name has no such reason and is gone from a restricted export too.
        var clock = Clock();
        var kernel = Kernel(clock, PostX() with { CustomerId = M }, CreditMemo("SI-1", Dec22), SaveX(D, M));

        var result = kernel.Execute(Person(clock), CommandPlan.Of(Erase()));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(new DateOnly(2033, 12, 31), Assert.IsType<PersonalDataErased>(Assert.Single(result.Events).Event).RestrictedUntil);
        Assert.Equal(Erased, Text((await RecordAsync(kernel, D)).Values["customer"]!["label"]));
        var restricted = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [new PersonalDataSubject(SalesStreams.CustomerPartyKind, M)], includeRestricted: true, Ct);
        Assert.Contains(restricted.Items, i => i is { Contract: "sales.invoice-posted", Member: "customerName", Value: MName, Restricted: true });
        Assert.DoesNotContain(restricted.Items, i => i.Contract.StartsWith("sales.invoice-draft", StringComparison.Ordinal) || i.Contract == "sales.save-invoice-draft");
    }

    [Fact]
    public async Task DR60_DR61_on_postgresql_no_table_holds_the_name_and_replay_rebuilds_the_erased_draft()
    {
        // [SCENARIO] DR60 (the stored event and the list index), DR61, DR105 on PostgreSQL.
        var clock = Clock();
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(connectionString, AllModules(), new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() }, Ct);
        foreach (var command in (Command[])[.. Givens(), NewPrivateCustomer(), SaveX(D, M), Resave(D, 1, first: 4m, customer: M)])
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, Json(given.Errors));
        }

        await pg.ReadModels.CatchUpAsync(Ct);
        Assert.Equal(MName, (await pg.StateAsync<SalesInvoiceDraftState>(Stream(D), Ct))?.Content.CustomerName);
        Assert.Empty(await TablesContainingAsync(connectionString, "maasikas"));

        var erased = await pg.ExecuteAsync(Person(clock), CommandPlan.Of(Erase()), Ct);

        Assert.True(erased.Committed, Json(erased.Errors));
        var state = await pg.StateAsync<SalesInvoiceDraftState>(Stream(D), Ct);
        Assert.Equal((Erased, 450.00m, SalesInvoiceDraftStatus.Draft), (state!.Content.CustomerName, state.Content.Net, state.Status));
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));
        Assert.Equal(Erased, Text(Assert.Single(await ListAsync(scope, pg.Catalog))["customerName"]));
        Assert.Equal(Streams(await pg.StreamsAsync(Ct)), Streams(await pg.ReplayAsync(Ct)));

        var refused = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(PostX(D, 2) with { CustomerId = M }), Ct);
        Assert.Contains(refused.Errors, e => e.Code == PersonalDataErrorCodes.SubjectErased);
    }

    private static string Streams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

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
