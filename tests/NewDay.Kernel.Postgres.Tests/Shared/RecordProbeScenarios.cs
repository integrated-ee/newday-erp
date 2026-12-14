using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #745 on both kernels: the record registry's existence and stream probe (<see cref="RecordReadDefinition.LocateAsync"/>)
/// answers from the record's state row alone, never running the record's full read, and gives the stream the full read
/// names (null where it finds nothing): an archived record is found as before, another company's or tenant's record is
/// not. The activity log's record filter (<c>activity.list?record={entity}/{id}</c>) uses it, so it lists the same rows
/// as before without the read.
/// </summary>
public abstract class RecordProbeScenarios(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly CompanyId CompanyA = Ctx.Company;

    private static Guid Id() => Guid.NewGuid();

    private static CommandContext InCompany(CompanyId company) => Ctx with { Company = company };

    private static IStateStore Store(IKernelUnderTest kernel) => kernel switch
    {
        InMemoryUnderTest memory => memory.Inner,
        PostgresUnderTest postgres => postgres.Inner,
        _ => throw new InvalidOperationException("Unknown kernel under test: " + kernel.GetType().Name),
    };

    private static ReadScope Scope(IKernelUnderTest kernel, CompanyId company, IStateStore? store = null, TenantId? tenant = null) =>
        new(tenant ?? Ctx.Tenant, company, store ?? Store(kernel), new UnusedReadModels(), new ExplainService(kernel.Catalog, kernel.History))
        {
            Services = new CatalogServices(kernel.Catalog),
        };

    private static RecordReadDefinition Record(IKernelUnderTest kernel, string entity) =>
        Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);

    private async Task<(IKernelUnderTest Kernel, ProbeToyModule Toy)> StartAsync()
    {
        var toy = new ProbeToyModule();
        return (await factory.StartAsync(toy), toy);
    }

    // ---- the probe -----------------------------------------------------------------------------------

    [Fact]
    public async Task An_existing_record_is_located_at_its_stream_from_one_state_row_read_without_the_full_read()
    {
        // [SCENARIO] #745: X-1 exists in company A. The probe returns its stream, reads exactly that one state row of the
        // scope's tenant (no category scan, no index, no read model) and never runs the record read.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        await kernel.GivenAsync(new SaveProbeThing(Id(), "X-1", "First"));
        var store = new RecordingStateStore(Store(kernel));

        var located = await Record(kernel, ProbeToyModule.Entity).LocateAsync(Scope(kernel, CompanyA, store), "X-1", Ct);

        var expected = ProbeToyModule.Thing(CompanyA, "X-1");
        Assert.Equal(expected, located);
        Assert.Equal([(Ctx.Tenant, expected)], store.Gets);
        Assert.Equal(0, store.Scans);
        Assert.Equal(0, toy.ReadCalls);
    }

    [Fact]
    public async Task A_missing_record_is_not_located_and_the_full_read_never_runs()
    {
        // [SCENARIO] #745: nothing saved under X-404 (Y-1 is, so the category is not empty).
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        await kernel.GivenAsync(new SaveProbeThing(Id(), "Y-1", "Other"));

        var located = await Record(kernel, ProbeToyModule.Entity).LocateAsync(Scope(kernel, CompanyA), "X-404", Ct);

        Assert.Null(located);
        Assert.Equal(0, toy.ReadCalls);
    }

    [Fact]
    public async Task An_archived_record_is_located_as_the_full_read_finds_it()
    {
        // [SCENARIO] #745 "archived records behave as today": a record read returns an archived (or discarded) record
        // while its state row exists, so the probe finds it at the same stream.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        await kernel.GivenAsync(new SaveProbeThing(Id(), "X-1", "First"), new ArchiveProbeThing(Id(), "X-1"));
        var scope = Scope(kernel, CompanyA);
        var record = Record(kernel, ProbeToyModule.Entity);

        var located = await record.LocateAsync(scope, "X-1", Ct);

        Assert.Equal(0, toy.ReadCalls);
        toy.ReadThrows = false;
        var read = await record.Read(scope, "X-1", Ct);
        Assert.True(Assert.IsType<ProbeThingView>(read?.Values).Archived);
        Assert.Equal(read.Stream, located);
    }

    [Fact]
    public async Task Another_companys_record_is_not_located_from_this_company_by_its_id_or_by_its_stream_key()
    {
        // [SCENARIO] #745 isolation: B-1 exists only in company B and X-1 only in company A. From A, neither B-1 nor B's
        // stream key form of it ("{B}:B-1") is found; from B, A's X-1 is not found; each company finds its own.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        var companyB = new CompanyId(Id());
        await kernel.GivenAsync(new SaveProbeThing(Id(), "X-1", "A's"));
        await kernel.GivenAsync(InCompany(companyB), new SaveProbeThing(Id(), "B-1", "B's"));
        var record = Record(kernel, ProbeToyModule.Entity);
        var fromA = Scope(kernel, CompanyA);
        var fromB = Scope(kernel, companyB);

        Assert.Null(await record.LocateAsync(fromA, "B-1", Ct));
        Assert.Null(await record.LocateAsync(fromA, companyB.Value.ToString("D") + ":B-1", Ct));
        Assert.Null(await record.LocateAsync(fromB, "X-1", Ct));
        Assert.Null(await record.LocateAsync(fromB, CompanyA.Value.ToString("D") + ":X-1", Ct));
        Assert.Equal(ProbeToyModule.Thing(CompanyA, "X-1"), await record.LocateAsync(fromA, "X-1", Ct));
        Assert.Equal(ProbeToyModule.Thing(companyB, "B-1"), await record.LocateAsync(fromB, "B-1", Ct));
        Assert.Equal(0, toy.ReadCalls);
    }

    [Fact]
    public async Task Another_tenants_record_is_not_located()
    {
        // [SCENARIO] #745 isolation: a tenant is a kernel (a database on PostgreSQL). X-1 exists in tenant 1 only; a scope
        // over tenant 2's store, same company id, does not find it. The probe reads the scope's own store and tenant.
        var (one, toy) = await StartAsync();
        await using var _ = one;
        var (two, otherToy) = await StartAsync();
        await using var __ = two;
        await one.GivenAsync(new SaveProbeThing(Id(), "X-1", "Tenant one's"));
        var tenantTwo = new TenantId(Id());
        var store = new RecordingStateStore(Store(two));

        var located = await Record(two, ProbeToyModule.Entity).LocateAsync(Scope(two, CompanyA, store, tenantTwo), "X-1", Ct);

        Assert.Null(located);
        Assert.All(store.Gets, g => Assert.Equal(tenantTwo, g.Tenant));
        Assert.Equal(0, toy.ReadCalls + otherToy.ReadCalls);
    }

    [Fact]
    public async Task An_id_holding_url_reserved_characters_is_located_at_its_escaped_key_and_links_back_to_the_same_id()
    {
        // [SCENARIO] #745 with RecordLink.Of: a number such as "T/2026 1%" is kept escaped in the stream key; the probe
        // finds it by the number, and the record link of the stream it returns is the number again.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        const string number = "T/2026 1%";
        await kernel.GivenAsync(new SaveProbeThing(Id(), number, "Reserved characters"));

        var located = await Record(kernel, ProbeToyModule.Entity).LocateAsync(Scope(kernel, CompanyA), number, Ct);

        Assert.Equal(ProbeToyModule.Thing(CompanyA, number), located);
        Assert.Equal(new RecordLink(ProbeToyModule.Entity, number), RecordLink.Of(located!.Value, kernel.Catalog.RecordReads));
        Assert.Equal(0, toy.ReadCalls);
    }

    [Fact]
    public async Task A_record_type_that_declares_its_own_locate_is_located_by_it_not_by_the_key_form()
    {
        // [SCENARIO] #745: probe-alias keys its records by the upper-cased code, so "a-1" is not the key form of A-1's
        // stream; its declared Locate finds it (as its read would), and the full read still never runs.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        await kernel.GivenAsync(new SaveProbeAlias(Id(), "A-1", "Alias"));
        var scope = Scope(kernel, CompanyA);

        var located = await Record(kernel, ProbeToyModule.AliasEntity).LocateAsync(scope, "a-1", Ct);
        var missing = await Record(kernel, ProbeToyModule.AliasEntity).LocateAsync(scope, "a-2", Ct);

        Assert.Equal(ProbeToyModule.Alias(CompanyA, "A-1"), located);
        Assert.Null(missing);
        Assert.Equal(2, toy.AliasLocateCalls);
        Assert.Equal(0, toy.ReadCalls);
    }

    [Fact]
    public Task The_probe_names_the_stream_the_full_read_names_for_any_ids_companies_and_archiving() =>
        Check.SampleAsync(ProbeCaseGen, async @case =>
        {
            // [PROPERTY] #745 "keep observable behaviour identical": for random ids (reserved characters, colons, case,
            // non-ASCII), saved in company A or B, some archived, and every id asked from both companies plus each id in
            // the other company's stream key form, the probe returns exactly what the full read's snapshot names (its
            // stream, or null), and while probing the read never runs.
            var (kernel, toy) = await StartAsync();
            await using var _ = kernel;
            var companyB = new CompanyId(new Guid("0b0b0b0b-0000-4000-8000-00000000000b"));
            foreach (var (id, inB, archived) in @case.Saved)
            {
                var ctx = inB ? InCompany(companyB) : Ctx;
                await kernel.GivenAsync(ctx, new SaveProbeThing(Id(), id, "N"));
                if (archived)
                {
                    await kernel.GivenAsync(ctx, new ArchiveProbeThing(Id(), id));
                }
            }

            var record = Record(kernel, ProbeToyModule.Entity);
            var asked = @case.Saved.Select(s => s.Id).Concat(@case.Others)
                .SelectMany(a => new[] { a, a.ToUpperInvariant(), a.ToLowerInvariant() })
                .Distinct(StringComparer.Ordinal).ToArray();
            foreach (var (scope, other) in new[] { (Scope(kernel, CompanyA), companyB), (Scope(kernel, companyB), CompanyA) })
            {
                foreach (var id in asked.Concat(asked.Select(a => other.Value.ToString("D") + ":" + a)))
                {
                    toy.ReadThrows = true;
                    var before = toy.ReadCalls;
                    var located = await record.LocateAsync(scope, id, Ct);
                    Assert.Equal(before, toy.ReadCalls);

                    toy.ReadThrows = false;
                    var read = await record.Read(scope, id, Ct);
                    Assert.True(read?.Stream == located, $"Id '{id}' in company {scope.Company}: the read names {read?.Stream}, the probe {located}.");
                }
            }
        }, iter: budget.Iterations, threads: budget.Threads);

    private sealed record ProbeCase((string Id, bool InB, bool Archived)[] Saved, string[] Others);

    /// <summary>Short ids with reserved characters, or (review M1) a GUID in lower, upper or "N" spelling: probe-thing keys it as sent.</summary>
    private static readonly Gen<string> IdGen = Gen.Frequency(
        (3, Gen.String[Gen.Char["Aa1-/ %:.é_+"], 1, 6].Where(s => !string.IsNullOrWhiteSpace(s))),
        (1, Gen.Select(Gen.Guid, Gen.Int[0, 2], (g, spelling) => spelling switch { 0 => g.ToString("D"), 1 => g.ToString("D").ToUpperInvariant(), _ => g.ToString("N") })));

    private static readonly Gen<ProbeCase> ProbeCaseGen = Gen.Select(
        Gen.Select(IdGen, Gen.Bool, Gen.Bool).Array[0, 5],
        IdGen.Array[0, 3],
        (saved, others) => new ProbeCase(saved.DistinctBy(s => (s.Item1, s.Item2)).ToArray(), others));

    // ---- review M1: GUID normalisation only for types that say their ids are GUIDs ----------------------

    [Fact]
    public async Task A_free_form_guid_shaped_id_asked_in_another_spelling_is_not_located_as_its_read_finds_nothing()
    {
        // [SCENARIO] #745 review M1: probe-free keys ids as sent (like planning-proposal-set, partner records) and does not
        // say GuidIds. A record saved as a lower-case GUID is found by that id; asked in upper case or in "N" format the
        // read finds nothing, and neither may the probe (no GUID normalisation). The read never runs while probing.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        var guid = Guid.NewGuid();
        var lower = guid.ToString("D");
        await kernel.GivenAsync(new SaveProbeFree(Id(), lower, "Free"));
        var record = Record(kernel, ProbeToyModule.FreeEntity);
        var scope = Scope(kernel, CompanyA);
        Assert.False(record.GuidIds);

        var asLinked = await record.LocateAsync(scope, lower, Ct);
        var upper = await record.LocateAsync(scope, lower.ToUpperInvariant(), Ct);
        var compact = await record.LocateAsync(scope, guid.ToString("N"), Ct);
        Assert.Equal(0, toy.ReadCalls);

        toy.ReadThrows = false;
        Assert.Null(await record.Read(scope, lower.ToUpperInvariant(), Ct));
        Assert.Null(await record.Read(scope, guid.ToString("N"), Ct));
        Assert.Equal(ProbeToyModule.Free(CompanyA, lower), asLinked);
        Assert.Null(upper);
        Assert.Null(compact);
    }

    [Fact]
    public async Task A_type_that_says_its_ids_are_guids_is_located_by_any_spelling_its_read_takes()
    {
        // [SCENARIO] #745 review M1: probe-guid says GuidIds; its read parses the id, so upper case, "N" and braces all find
        // the record at its "D"-format stream, and so does the probe, without the read.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        var guid = Guid.NewGuid();
        await kernel.GivenAsync(new SaveProbeGuid(Id(), guid, "Guid"));
        var record = Record(kernel, ProbeToyModule.GuidEntity);
        var scope = Scope(kernel, CompanyA);
        Assert.True(record.GuidIds);
        string[] spellings = [guid.ToString("D"), guid.ToString("D").ToUpperInvariant(), guid.ToString("N"), guid.ToString("B")];

        var located = new List<StreamId?>();
        foreach (var spelling in spellings)
        {
            located.Add(await record.LocateAsync(scope, spelling, Ct));
        }

        Assert.Equal(0, toy.ReadCalls);
        toy.ReadThrows = false;
        foreach (var spelling in spellings)
        {
            Assert.Equal(ProbeToyModule.GuidRecord(CompanyA, guid), (await record.Read(scope, spelling, Ct))?.Stream);
        }

        Assert.All(located, l => Assert.Equal(ProbeToyModule.GuidRecord(CompanyA, guid), l));
        Assert.Null(await record.LocateAsync(scope, Guid.NewGuid().ToString("D").ToUpperInvariant(), Ct));
    }

    [Fact]
    public async Task The_activity_log_by_a_free_form_record_in_another_spelling_is_empty()
    {
        // [SCENARIO] #745 review M1 through the activity filter: record=probe-free/{GUID in upper case} names no record of
        // this company (its read finds none), so the page is empty; the id as saved lists its command.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        var lower = Guid.NewGuid().ToString("D");
        var save = new SaveProbeFree(Id(), lower, "Free");
        await kernel.GivenAsync(save);

        var asSaved = await ActivityAsync(kernel, CompanyA, ProbeToyModule.FreeEntity + "/" + lower);
        var upper = await ActivityPageAsync(kernel, CompanyA, ProbeToyModule.FreeEntity + "/" + lower.ToUpperInvariant());

        Assert.Equal([save.CommandId.ToString("D")], asSaved.Select(r => r.Id));
        Assert.Empty(upper.Rows);
        Assert.Equal(0, toy.ReadCalls);
    }

    // ---- the activity log's record filter ------------------------------------------------------------

    [Fact]
    public async Task The_activity_log_filtered_by_a_record_lists_what_changed_it_newest_first_without_the_full_read()
    {
        // [SCENARIO] #745 activity lookup: save X-1, save Y-1, archive X-1 in A; save X-1 in B. activity.list with
        // record=probe-thing/X-1 lists A's two commands on X-1, newest first, each row naming the record; the full read
        // never runs.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        var companyB = new CompanyId(Id());
        var saveX = new SaveProbeThing(Id(), "X-1", "First");
        var saveY = new SaveProbeThing(Id(), "Y-1", "Second");
        var archiveX = new ArchiveProbeThing(Id(), "X-1");
        await kernel.GivenAsync(saveX);
        await kernel.GivenAsync(saveY);
        await kernel.GivenAsync(archiveX);
        await kernel.GivenAsync(InCompany(companyB), new SaveProbeThing(Id(), "X-1", "B's"));

        var rows = await ActivityAsync(kernel, CompanyA, ProbeToyModule.Entity + "/X-1");

        Assert.Equal([archiveX.CommandId.ToString("D"), saveX.CommandId.ToString("D")], rows.Select(r => r.Id));
        Assert.All(rows, r => Assert.Equal("probe-thing/X-1", r.Record));
        Assert.Equal(0, toy.ReadCalls);
    }

    [Fact]
    public async Task The_activity_log_filtered_by_a_missing_or_another_companys_record_is_empty_without_the_full_read()
    {
        // [SCENARIO] #745 activity lookup, as today: no such record in this company means nothing changed it, so the page
        // is empty and ends (no cursor); B's X-1 is not A's, and A's Y-1 is not B's.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        var companyB = new CompanyId(Id());
        var saveBx = new SaveProbeThing(Id(), "X-1", "B's");
        await kernel.GivenAsync(new SaveProbeThing(Id(), "Y-1", "A's"));
        await kernel.GivenAsync(InCompany(companyB), saveBx);

        var missing = await ActivityPageAsync(kernel, CompanyA, ProbeToyModule.Entity + "/X-404");
        var bFromA = await ActivityPageAsync(kernel, CompanyA, ProbeToyModule.Entity + "/X-1");
        var bKeyFromA = await ActivityPageAsync(kernel, CompanyA, ProbeToyModule.Entity + "/" + companyB.Value.ToString("D") + ":X-1");
        var aFromB = await ActivityPageAsync(kernel, companyB, ProbeToyModule.Entity + "/Y-1");
        var bFromB = await ActivityPageAsync(kernel, companyB, ProbeToyModule.Entity + "/X-1");

        foreach (var page in new[] { missing, bFromA, bKeyFromA, aFromB })
        {
            Assert.Empty(page.Rows);
            Assert.Null(page.Next);
        }

        Assert.Equal([saveBx.CommandId.ToString("D")], bFromB.Rows.Cast<ActivityRow>().Select(r => r.Id));
        Assert.Equal(0, toy.ReadCalls);
    }

    [Fact]
    public async Task The_activity_log_finds_a_record_whose_type_declares_its_own_locate()
    {
        // [SCENARIO] #745: record=probe-alias/a-1 finds A-1 through the declared Locate, as the read would have.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        var save = new SaveProbeAlias(Id(), "A-1", "Alias");
        await kernel.GivenAsync(save);

        var rows = await ActivityAsync(kernel, CompanyA, ProbeToyModule.AliasEntity + "/a-1");

        Assert.Equal([save.CommandId.ToString("D")], rows.Select(r => r.Id));
        Assert.True(toy.AliasLocateCalls > 0, "The record type's declared Locate answers the lookup.");
        Assert.Equal(0, toy.ReadCalls);
    }

    [Theory]
    [InlineData("X-1")]
    [InlineData("nope/X-1")]
    public async Task A_record_filter_that_names_no_record_type_is_still_refused_on_the_record_field(string named)
    {
        // [SCENARIO] #745 keeps today's refusal: a value that is not {entity}/{id} of an installed record type is a typed
        // refusal on the "record" filter (never an empty page), before any record is looked up.
        var (kernel, toy) = await StartAsync();
        await using var _ = kernel;
        await kernel.GivenAsync(new SaveProbeThing(Id(), "X-1", "First"));

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => ActivityPageAsync(kernel, CompanyA, named));

        Assert.Equal(("query.invalid-filter", "record"), (refused.Error.Code, refused.Error.Field));
        Assert.Equal(0, toy.ReadCalls);
    }

    private static async Task<QueryPage> ActivityPageAsync(IKernelUnderTest kernel, CompanyId company, string record)
    {
        var query = Assert.Single(kernel.Catalog.KernelQueries, q => q.Name == "activity.list");
        return await query.Read(Scope(kernel, company), new QueryRequest(new Dictionary<string, string> { ["record"] = record }, null, 100), Ct);
    }

    private static async Task<ActivityRow[]> ActivityAsync(IKernelUnderTest kernel, CompanyId company, string record) =>
        [.. (await ActivityPageAsync(kernel, company, record)).Rows.Cast<ActivityRow>()];

    /// <summary>A state store that records each single-row read (tenant and stream) and counts every scan.</summary>
    private sealed class RecordingStateStore(IStateStore inner) : IStateStore
    {
        private readonly List<(TenantId Tenant, StreamId Stream)> _gets = [];
        private int _scans;

        public IReadOnlyList<(TenantId Tenant, StreamId Stream)> Gets
        {
            get
            {
                lock (_gets)
                {
                    return [.. _gets];
                }
            }
        }

        public int Scans => Volatile.Read(ref _scans);

        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            lock (_gets)
            {
                _gets.Add((tenant, stream));
            }

            return inner.GetStateAsync(tenant, stream, cancellationToken);
        }

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scans);
            return inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);
        }

        public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scans);
            return inner.ListIndexAsync(tenant, read, cancellationToken);
        }

        public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scans);
            return inner.LastNumberAsync(tenant, company, series, cancellationToken);
        }
    }

    /// <summary>The host's services as the read endpoints give them: the installed modules.</summary>
    private sealed class CatalogServices(ModuleCatalog catalog) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ModuleCatalog) ? catalog : null;
    }

    /// <summary>The scope's read models; an existence probe reads none, so any use is a failure.</summary>
    private sealed class UnusedReadModels : IReadModelStore
    {
        public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
            where TRow : class => throw new InvalidOperationException("An existence probe must not use read models.");

        public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
            where TRow : class => throw new InvalidOperationException("An existence probe must not use read models.");

        public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("An existence probe must not use read models.");
    }
}

public sealed class InMemoryRecordProbeScenarios() : RecordProbeScenarios(new InMemoryKernelFactory(), new PropertyBudget(40, 0, 1));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresRecordProbeScenarios(PostgresServer server) : RecordProbeScenarios(new PostgresKernelFactory(server), new PropertyBudget(5, 0, 1));
