using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD81, PD82 (third review of #51, decision 12 (aa)): <c>FindSubjectsAsync</c>
/// takes the company the export or erasure will run in and returns only subjects that company's subjects providers know.
/// Export run there accepts every subject find returns; erase accepts them too but refuses a legal person. A human who is
/// a customer in two companies is found and erased once per company.
/// </summary>
public sealed class PersonalDataFindPerCompanyTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Company A: the default test company (EE, pack applied).</summary>
    private static readonly CompanyId CompanyA = Company;

    /// <summary>Company B: a second EE company of the same tenant.</summary>
    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000081b2"));

    /// <summary>A company id no command ever created.</summary>
    private static readonly CompanyId NoSuchCompany = new(new Guid("00000000-0000-0000-0000-0000000081f9"));

    private static readonly CommandContext InA = TestContexts.Default;

    private static readonly CommandContext InB = TestContexts.Default with { Company = CompanyB };

    // --- Test data of PD81 --------------------------------------------------------------------------------------------

    private static readonly Guid C1 = new("00000000-0000-4000-8000-000000081001");
    private static readonly Guid C2 = new("00000000-0000-4000-8000-000000081002");

    private const string MName = "Mari Maasikas";
    private const string MEmail = "mari.maasikas@example.test";

    private static PersonalDataSubject C1Subject => new(SalesStreams.CustomerPartyKind, C1);

    private static PersonalDataSubject C2Subject => new(SalesStreams.CustomerPartyKind, C2);

    // --- Test data of PD82 --------------------------------------------------------------------------------------------

    /// <summary>Acme's id sorts before T's in text form, so find returns Acme first.</summary>
    private static readonly Guid Acme = new("00000000-0000-4000-8000-000000082001");
    private static readonly Guid T = new("00000000-0000-4000-8000-000000082002");

    private const string AcmeName = "Acme OÜ";
    private const string TName = "Tiina Tamm";
    private const string TEmail = "tiina.tamm@example.test";

    private static PersonalDataSubject AcmeSubject => new(SalesStreams.CustomerPartyKind, Acme);

    private static PersonalDataSubject TSubject => new(SalesStreams.CustomerPartyKind, T);

    private static IModule[] Modules() => AllModules();

    private static CreateCustomer PrivateCustomer(Guid id, string name, string address, string email) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, null, null, address, PartyVatTreatment.Domestic, Email: email);

    /// <summary>Company B with the Estonian pack, created in its own context.</summary>
    private static Command[] CompanyBGivens() =>
    [
        new CreateCompany(Id(), CompanyB.Value, "Teine OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
        ApplyPack(),
    ];

    private static CommandContext Person(TestClock clock, CommandContext company) =>
        company with { Actor = new Actor("dpo-1", ActorKind.Person), OnBehalfOf = null, SignedInAt = clock.Now };

    private static PersonalDataSubjectRef[] Refs(IEnumerable<PersonalDataSubject> subjects) =>
        [.. subjects.Select(s => new PersonalDataSubjectRef(s.Kind, s.Id))];

    /// <summary>One kernel as these scenarios use it, in memory or on PostgreSQL.</summary>
    private sealed record Books(
        IPersonalDataExport Export,
        Func<CommandContext, CommandPlan, Task<ExecutionResult>> Execute,
        Func<CommandContext, CommandPlan, Task<ExecutionResult>> Simulate,
        Func<CompanyId, Guid, Task<CustomerState?>> Customer);

    private async Task<(Books Books, TestClock Clock, PostgresKernel? Pg)> StartAsync(string kernel)
    {
        var clock = new TestClock(Start);
        if (kernel == "memory")
        {
            var memory = new InMemoryKernel(ModuleCatalog.Build(Modules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
            return (new Books(
                memory,
                (context, plan) => Task.FromResult(memory.Execute(context, plan)),
                (context, plan) => Task.FromResult(memory.Simulate(context, plan)),
                (company, id) => Task.FromResult(memory.State<CustomerState>(SalesStreams.Customer(company, id)))), clock, null);
        }

        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() }, Ct);
        return (new Books(
            pg,
            (context, plan) => pg.ExecuteAsync(context, plan, Ct),
            (context, plan) => pg.SimulateAsync(context, plan, Ct),
            (company, id) => pg.StateAsync<CustomerState>(SalesStreams.Customer(company, id), Ct)), clock, pg);
    }

    private static async Task GivenAsync(Books books, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await books.Execute(context, CommandPlan.Of(command));
            Assert.True(
                result.Committed && result.Succeeded,
                $"Given: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }
    }

    private static async Task<(string? Name, string? Email)> NameAndEmailAsync(Books books, CompanyId company, Guid id)
    {
        var state = await books.Customer(company, id);
        Assert.NotNull(state);
        return (state.Name, state.Email);
    }

    // --- PD81: the same human, a customer in two companies -------------------------------------------------------------

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD81_find_is_scoped_to_the_company_and_a_human_in_two_companies_is_erased_once_per_company(string kernel)
    {
        // [SCENARIO] PD81 (decision 12 (aa)): C1 in A and C2 in B share an e-mail. Find with A returns C1 only, with B
        // C2 only, with an unknown company nothing. Erase in A of C2 is refused unknown-subject (12 (a)), so a tenant-wide
        // find would have broken find-then-erase. Export and erase of A's result commit in A and leave C2 untouched; then
        // the erasure of B's result commits in B.
        var (books, clock, pg) = await StartAsync(kernel);
        await using var _k = pg;
        await GivenAsync(books, InA, NewCompany(), ApplyPack(), PrivateCustomer(C1, MName, "Kase 1", MEmail));
        await GivenAsync(books, InB, [.. CompanyBGivens(), PrivateCustomer(C2, MName, "Kase 1", MEmail)]);

        var foundInA = await books.Export.FindSubjectsAsync(InA.Tenant, CompanyA, " MARI.MAASIKAS@Example.test ", Ct);
        var foundInB = await books.Export.FindSubjectsAsync(InA.Tenant, CompanyB, " MARI.MAASIKAS@Example.test ", Ct);
        var foundElsewhere = await books.Export.FindSubjectsAsync(InA.Tenant, NoSuchCompany, " MARI.MAASIKAS@Example.test ", Ct);

        Assert.Equal([C1Subject], foundInA);
        Assert.Equal([C2Subject], foundInB);
        Assert.Empty(foundElsewhere);

        // B's subject named in A: refused, simulated and executed alike, and nothing erased.
        var c2InA = new ErasePersonalData(Id(), Refs([C2Subject]));
        foreach (var (what, result) in new[]
        {
            ("simulated", await books.Simulate(Person(clock, InA), CommandPlan.Of(c2InA))),
            ("executed", await books.Execute(Person(clock, InA), CommandPlan.Of(c2InA))),
        })
        {
            Assert.False(result.Committed, $"The {what} erasure of company B's customer, run in company A, must not commit.");
            var error = Assert.Single(result.Errors);
            Assert.Equal((PersonalDataErrorCodes.UnknownSubject, "subjects[0].id"), (error.Code, error.Field));
        }

        Assert.Equal((MName, MEmail), await NameAndEmailAsync(books, CompanyB, C2));

        // Find, export and erase in A.
        var exportedInA = await books.Execute(Person(clock, InA), CommandPlan.Of(new ExportPersonalData(Id(), Refs(foundInA))));
        Assert.True(exportedInA.Committed && exportedInA.Succeeded, "The export of A's found set, run in A, must commit, got " + Json(exportedInA.Errors));
        Assert.Equal(
            [(SalesStreams.CustomerPartyKind, C1)],
            exportedInA.Events.Select(e => e.Event).OfType<PersonalDataExported>().Select(e => (e.SubjectKind, e.SubjectId)));

        var erasedInA = await books.Execute(Person(clock, InA), CommandPlan.Of(new ErasePersonalData(Id(), Refs(foundInA))));
        Assert.True(erasedInA.Committed && erasedInA.Succeeded, "The erasure of A's found set, run in A, must commit, got " + Json(erasedInA.Errors));
        Assert.Equal(
            [(SalesStreams.CustomerPartyKind, C1)],
            erasedInA.Events.Select(e => e.Event).OfType<PersonalDataErased>().Select(e => (e.SubjectKind, e.SubjectId)));

        Assert.Equal((Erased, Erased), await NameAndEmailAsync(books, CompanyA, C1));
        Assert.Equal((MName, MEmail), await NameAndEmailAsync(books, CompanyB, C2));
        Assert.Empty(await books.Export.FindSubjectsAsync(InA.Tenant, CompanyA, MEmail, Ct));
        Assert.Equal([C2Subject], await books.Export.FindSubjectsAsync(InA.Tenant, CompanyB, MEmail, Ct));

        // Then B: find with B, erase in B.
        var erasedInB = await books.Execute(Person(clock, InB), CommandPlan.Of(new ErasePersonalData(Id(), Refs(foundInB))));
        Assert.True(erasedInB.Committed && erasedInB.Succeeded, "The erasure of B's found set, run in B, must commit, got " + Json(erasedInB.Errors));
        Assert.Equal(
            [(SalesStreams.CustomerPartyKind, C2)],
            erasedInB.Events.Select(e => e.Event).OfType<PersonalDataErased>().Select(e => (e.SubjectKind, e.SubjectId)));
        Assert.Equal((Erased, Erased), await NameAndEmailAsync(books, CompanyB, C2));
        Assert.Empty(await books.Export.FindSubjectsAsync(InA.Tenant, CompanyB, MEmail, Ct));
    }

    // --- PD82: a legal person whose e-mail matches -------------------------------------------------------------------

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD82_find_returns_a_matching_legal_person_export_accepts_it_and_erase_refuses_it_as_legal_person(string kernel)
    {
        // [SCENARIO] PD82 (decisions 12 (x), 12 (aa)): legal-person customer Acme and private customer T share an e-mail
        // in company A. Find returns both (find does not leave legal persons out); export of the set commits; erasure of
        // the set is refused legal-person on Acme's index and erases nothing; erasure of [T] alone commits.
        var (books, clock, pg) = await StartAsync(kernel);
        await using var _k = pg;
        await GivenAsync(
            books,
            InA,
            NewCompany(),
            ApplyPack(),
            new CreateCustomer(Id(), Acme, AcmeName, EstonianPostingGroups.Domestic, 14, "10000001", null, "Tartu mnt 1", PartyVatTreatment.Domestic, Email: TEmail),
            PrivateCustomer(T, TName, "Lepa 3", TEmail));

        var found = await books.Export.FindSubjectsAsync(InA.Tenant, CompanyA, TEmail, Ct);

        Assert.Equal([AcmeSubject, TSubject], found);

        var exported = await books.Execute(Person(clock, InA), CommandPlan.Of(new ExportPersonalData(Id(), Refs(found))));
        Assert.True(exported.Committed && exported.Succeeded, "The export of the found set must commit, got " + Json(exported.Errors));
        Assert.Equal(
            [(SalesStreams.CustomerPartyKind, Acme), (SalesStreams.CustomerPartyKind, T)],
            exported.Events.Select(e => e.Event).OfType<PersonalDataExported>().Select(e => (e.SubjectKind, e.SubjectId)));

        var eraseFound = new ErasePersonalData(Id(), Refs(found));
        foreach (var (what, result) in new[]
        {
            ("simulated", await books.Simulate(Person(clock, InA), CommandPlan.Of(eraseFound))),
            ("executed", await books.Execute(Person(clock, InA), CommandPlan.Of(eraseFound))),
        })
        {
            Assert.False(result.Committed, $"The {what} erasure of a set holding a legal person must not commit.");
            var error = Assert.Single(result.Errors);
            Assert.Equal((PersonalDataErrorCodes.LegalPerson, "subjects[0].id"), (error.Code, error.Field));
        }

        Assert.Equal((AcmeName, TEmail), await NameAndEmailAsync(books, CompanyA, Acme));
        Assert.Equal((TName, TEmail), await NameAndEmailAsync(books, CompanyA, T));

        var erasedT = await books.Execute(Person(clock, InA), CommandPlan.Of(new ErasePersonalData(Id(), Refs([TSubject]))));

        Assert.True(erasedT.Committed && erasedT.Succeeded, "The erasure of [T] must commit, got " + Json(erasedT.Errors));
        Assert.Equal(
            [(SalesStreams.CustomerPartyKind, T)],
            erasedT.Events.Select(e => e.Event).OfType<PersonalDataErased>().Select(e => (e.SubjectKind, e.SubjectId)));
        Assert.Equal((Erased, Erased), await NameAndEmailAsync(books, CompanyA, T));
        Assert.Equal((AcmeName, TEmail), await NameAndEmailAsync(books, CompanyA, Acme));
        Assert.Equal([AcmeSubject], await books.Export.FindSubjectsAsync(InA.Tenant, CompanyA, TEmail, Ct));
    }
}
