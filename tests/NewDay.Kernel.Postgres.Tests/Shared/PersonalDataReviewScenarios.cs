using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Starts a fresh kernel (a new tenant) with personal data keys and an erasure log and the given modules.</summary>
public interface IPdReviewKernelFactory
{
    Task<PdKernel> StartAsync(PdClock clock, params IModule[] modules);
}

public sealed class InMemoryPdReviewKernelFactory : IPdReviewKernelFactory
{
    public Task<PdKernel> StartAsync(PdClock clock, params IModule[] modules)
    {
        var keys = new InMemoryPersonalDataKeyStore();
        var log = new InMemoryPersonalDataErasureLog();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock, keys, log);
        return Task.FromResult(new PdKernel(
            new InMemoryUnderTest(kernel),
            log,
            (subject, kind) => keys.StatusAsync(Ctx.Tenant, subject, kind, Ct),
            no => kernel.GetAsync<PdSaleRow>(PdModule.SalesList, no, Ct)));
    }
}

public sealed class PostgresPdReviewKernelFactory(PostgresServer server) : IPdReviewKernelFactory
{
    public async Task<PdKernel> StartAsync(PdClock clock, params IModule[] modules)
    {
        var connectionString = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        var kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock, ErasureLog = log }, Ct);
        return new PdKernel(
            new PostgresUnderTest(kernel, connectionString),
            log,
            async (subject, kind) => await (await PostgresPersonalDataKeyStore.CreateAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString), Ct)).StatusAsync(Ctx.Tenant, subject, kind, Ct),
            async no =>
            {
                await kernel.ReadModels.CatchUpAsync(Ct);
                return await kernel.ReadModels.GetAsync<PdSaleRow>(PdModule.SalesList, no, Ct);
            });
    }
}

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md, scenarios added after the code review of #51 (orchestrator decisions in open
/// question 12), on both kernels: a personal text whose subject member is optional is sealed when the subject is set and
/// absent when not (PD57); a personal text without a usable subject id is never stored (PD58); the export command with
/// restricted data works during retention (PD60); the ledger-text check matches whole words only (PD61). On PostgreSQL
/// the scenarios also scan every table for the plaintext.
/// </summary>
public abstract class PersonalDataReviewScenarios(IPdReviewKernelFactory factory)
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private readonly PdClock _clock = new();

    private Task<PdKernel> StartAsync(params IModule[] modules) => factory.StartAsync(_clock, modules);

    private static IModule[] People() => [new PdModule()];

    private static IModule[] PeopleAndVisits() => [new PdModule(), new PdVisitModule()];

    /// <summary>
    /// True when the kernel did not store the command's data: it refused the plan (any error) or threw. The spec leaves
    /// open which (PD58: "refused or throws"); either way nothing may be stored.
    /// </summary>
    private static async Task<bool> RefusedOrThrewAsync(Func<Task<ExecutionResult>> run)
    {
        try
        {
            var result = await run();
            return !result.Committed && result.Errors.Count > 0;
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            return true;
        }
    }

    /// <summary>On PostgreSQL, the tables holding <paramref name="needle"/> in any case; in memory (which keeps plaintext by design, open question 12 (g)) none.</summary>
    private static async Task<IReadOnlyList<string>> PlaintextAsync(PdKernel kernel, string needle) =>
        kernel.Under is PostgresUnderTest pg ? await DatabaseScan.TablesContainingAsync(pg.ConnectionString, needle, ignoreCase: true) : [];

    private static TypedError SingleError(ExecutionResult result)
    {
        Assert.False(result.Committed);
        return Assert.Single(result.Errors);
    }

    // --- PD57, PD58: optional and missing subjects -----------------------------------------------------

    [Fact]
    public async Task PD57_a_personal_text_of_an_optional_subject_is_sealed_when_the_subject_is_set_and_absent_when_not()
    {
        // [SCENARIO] PD57 (review M6): a visit by P names P ("Mari Maasikas"): the text is P's personal data, sealed with
        // P's key, read back as written and as the placeholder after P's erasure. A visit by nobody known has no visitor
        // name: it stores and reads null.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync(PeopleAndVisits());
        var byP = Guid.NewGuid();
        var byNobody = Guid.NewGuid();
        await kernel.Under.GivenAsync(PdData.RegisterP(), new RecordVisit(PdData.Id(), byP, PdData.P, PdData.PName), new RecordVisit(PdData.Id(), byNobody, null, null));

        Assert.Equal(new PdVisit(byP, PdData.P, PdData.PName, PdData.Segment), await kernel.Under.StateAsync<PdVisit>(PdVisitModule.Visit(byP)));
        Assert.Equal(new PdVisit(byNobody, null, null, PdData.Segment), await kernel.Under.StateAsync<PdVisit>(PdVisitModule.Visit(byNobody)));
        Assert.Empty(await PlaintextAsync(kernel, "maasikas"));

        _clock.Now = PdData.ErasureDay;
        var erased = await kernel.Under.ExecuteAsync(PdData.Person(_clock), PdData.Erase(PdData.P));

        Assert.True(erased.Committed, Canon.Json(erased.Errors));
        Assert.Equal(new PdVisit(byP, PdData.P, Erased, PdData.Segment), await kernel.Under.StateAsync<PdVisit>(PdVisitModule.Visit(byP)));
        Assert.Equal(new PdVisit(byNobody, null, null, PdData.Segment), await kernel.Under.StateAsync<PdVisit>(PdVisitModule.Visit(byNobody)));
        Assert.Empty(await PlaintextAsync(kernel, "maasikas"));
    }

    [Fact]
    public async Task PD58_a_personal_text_whose_optional_subject_is_missing_is_never_stored()
    {
        // [SCENARIO] PD58 (review minor 1): a visitor name with no person to seal it for cannot be sealed, so the kernel
        // refuses the plan or throws; it never stores the text in plaintext.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync(PeopleAndVisits());
        var visit = Guid.NewGuid();

        Assert.True(await RefusedOrThrewAsync(() => kernel.Under.ExecuteAsync(new RecordVisit(PdData.Id(), visit, null, PdData.PName))));

        Assert.Null(await kernel.Under.StateAsync<PdVisit>(PdVisitModule.Visit(visit)));
        Assert.Empty(await PlaintextAsync(kernel, "maasikas"));
    }

    [Fact]
    public async Task PD58_a_personal_text_of_the_empty_subject_id_is_never_stored()
    {
        // [SCENARIO] PD58 (review minor 1): Guid.Empty is no subject: registering a person under it is refused or throws,
        // and the name is stored nowhere.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync(People());

        Assert.True(await RefusedOrThrewAsync(() => kernel.Under.ExecuteAsync(new RegisterPerson(PdData.Id(), Guid.Empty, PdData.PName, PdData.PEmail, null, null, PdData.Segment))));

        Assert.Null(await kernel.Under.StateAsync<PdPerson>(PdModule.Person(Guid.Empty)));
        Assert.Empty(await PlaintextAsync(kernel, "maasikas"));
        Assert.Empty(await PlaintextAsync(kernel, PdData.PEmail));
    }

    // --- PD60: the audited export of restricted data ------------------------------------------------------

    [Fact]
    public async Task PD60_the_export_command_works_for_a_subject_erased_during_retention_and_is_refused_once_fully_erased()
    {
        // [SCENARIO] PD60 (review minor 4): P erased on 1 Feb 2027 (restricted until 31 Dec 2033). person-data.export with
        // includeRestricted is the audited path to the restricted document data: it commits and records
        // person-data.exported(.., includeRestricted: true); without restricted data it commits too (only a fully erased
        // subject is refused). After maintenance shreds the document key on 1 Jan 2034, P is fully erased: refused
        // already-erased on subjects[0].id.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync(People());
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.SaleS1(), PdData.PayS1());
        _clock.Now = PdData.InRetention;
        Assert.True((await kernel.Under.ExecuteAsync(PdData.Person(_clock), PdData.Erase(PdData.P))).Committed);
        _clock.Now = PdData.InRetention.AddDays(1);

        var restricted = await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ExportPersonalData(PdData.Id(), [PdData.Ref(PdData.P)], IncludeRestricted: true));
        var plain = await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ExportPersonalData(PdData.Id(), [PdData.Ref(PdData.P)]));

        Assert.True(restricted.Committed, Canon.Json(restricted.Errors));
        var emitted = Assert.Single(restricted.Events);
        Assert.Equal(
            (PdModule.Subject(PdData.P).Stream, (Event)new PersonalDataExported(PdModule.PersonKind, PdData.P, new DateOnly(2027, 2, 2), true)),
            (emitted.Stream, emitted.Event));
        Assert.True(plain.Committed, Canon.Json(plain.Errors));
        Assert.Equal(new PersonalDataExported(PdModule.PersonKind, PdData.P, new DateOnly(2027, 2, 2), false), Assert.Single(plain.Events).Event);
        Assert.Contains(
            (await kernel.Export.ExportPersonalDataAsync(Ctx.Tenant, [PdModule.Subject(PdData.P)], includeRestricted: true, Ct)).Items,
            i => i is { Member: "personName", Value: PdData.PName, Restricted: true });

        _clock.Now = PdData.ErasureDay;
        await kernel.Maintenance.RunPersonalDataMaintenanceAsync(Ct);
        var full = SingleError(await kernel.Under.ExecuteAsync(PdData.Person(_clock), new ExportPersonalData(PdData.Id(), [PdData.Ref(PdData.P)], IncludeRestricted: true)));

        Assert.Equal((PersonalDataErrorCodes.AlreadyErased, "subjects[0].id"), (full.Code, full.Field));
    }

    // --- PD61: the ledger-text check matches whole words ----------------------------------------------

    [Fact]
    public async Task PD61_a_name_inside_another_word_of_a_ledger_text_is_not_a_match_but_the_whole_word_is()
    {
        // [SCENARIO] PD61 (review minor 5): a sale's revenue line reads "S-5 Sales". A person named "Sale" is not in it
        // ("Sale" is only part of the word "Sales"), so the sale to them posts. A person named "Sales" is the whole word:
        // personal-data.in-ledger-text, nothing written.
        _clock.Now = PdData.Nov5;
        await using var kernel = await StartAsync(People());
        var sale = Guid.NewGuid();
        var sales = Guid.NewGuid();
        await kernel.Under.GivenAsync(
            new RegisterPerson(PdData.Id(), sale, "Sale", null, null, null, PdData.Segment),
            new RegisterPerson(PdData.Id(), sales, "Sales", null, null, null, PdData.Segment));

        var posted = await kernel.Under.ExecuteAsync(new PostPersonSale(PdData.Id(), sale, "S-5", new DateOnly(2026, 11, 7), 10m));
        var refused = await kernel.Under.ExecuteAsync(new PostPersonSale(PdData.Id(), sales, "S-6", new DateOnly(2026, 11, 7), 10m));

        Assert.True(posted.Committed, Canon.Json(posted.Errors));
        Assert.Equal(new[] { "S-5", "S-5 Sales" }, Assert.Single(posted.JournalEntries).Lines.Select(l => l.Description));
        Assert.Equal(PersonalDataErrorCodes.InLedgerText, SingleError(refused).Code);
        Assert.DoesNotContain(await kernel.Under.JournalAsync(), j => j.Entry.DocumentNo == "S-6");
    }
}

public sealed class InMemoryPersonalDataReviewScenarios() : PersonalDataReviewScenarios(new InMemoryPdReviewKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonalDataReviewScenarios(PostgresServer server) : PersonalDataReviewScenarios(new PostgresPdReviewKernelFactory(server));
