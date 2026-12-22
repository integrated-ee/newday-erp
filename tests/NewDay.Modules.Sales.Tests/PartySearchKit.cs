using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using Npgsql;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Gives a customer a number of the test's choice. No shipped command takes one (<c>customer.create</c> draws it from
/// series C), and docs/specs/global-search.md GS6 needs a customer numbered POHJAPUIT, without a sequence.
/// </summary>
[ContractName("testsearch.renumber-customer")]
public sealed record RenumberCustomer(Guid CommandId, Guid CustomerId, string Number) : Command(CommandId);

public sealed class RenumberCustomerModule : IModule
{
    public string Name => "testsearch";

    public void Register(IModuleBuilder builder) => builder.Handle<RenumberCustomer>((c, reads) =>
    {
        var stream = SalesStreams.Customer(reads.Context.Company, c.CustomerId);
        var state = reads.Get<CustomerState>(stream)!;
        return Decision.Save(stream, state with { Number = c.Number, Version = state.Version + 1 });
    });
}

/// <summary>A customer or vendor as the search tests describe it; its card is written here from the spec's table (section 1).</summary>
public sealed record SearchParty(Guid Id, string Name, string? Registration = null, string? Vat = null, string? Email = null, bool? Natural = null)
{
    public CreateCustomer AsCustomer(string? postalCode = null) => new(
        Guid.NewGuid(), Id, Name, EstonianPostingGroups.Domestic, 14, Registration, Vat, null, PartyVatTreatment.Domestic, Email, PostalCode: postalCode, NaturalPerson: Natural);

    public CreateVendor AsVendor(string? postalCode = null) => new(
        Guid.NewGuid(), Id, Name, EstonianPostingGroups.Domestic, 14, Registration, Vat, null, null, PartyVatTreatment.Domestic, Email, PostalCode: postalCode, NaturalPerson: Natural);

    /// <summary>
    /// The record the oracle ranks: title the name, detail number and registration number, terms per the table; a legal
    /// person's registration and VAT number are also found through the party number index, by its comparison key.
    /// </summary>
    public OracleRecord Record(string entity, string number)
    {
        List<SearchTerm> terms = [new(number, SearchTermKind.Code), new(Name, SearchTermKind.Name, Personal: true)];
        foreach (var code in new[] { Registration, Vat, Email }.OfType<string>())
        {
            terms.Add(new SearchTerm(code, SearchTermKind.Code, Personal: true));
        }

        var natural = Natural ?? (Registration is null && Vat is null);
        string[] indexed = natural ? [] : [.. new[] { PartyDetails.Key(Registration), PartyDetails.Key(Vat) }.OfType<string>()];
        return new OracleRecord(
            entity, Id.ToString("D"), Name, Registration is null ? number : $"{number} · {Registration}", terms,
            q => PartyDetails.Key(q) is { } key && indexed.Contains(key, StringComparer.Ordinal));
    }
}

/// <summary>A company's books on one kernel, searched through <see cref="Search"/>.</summary>
public sealed class PartySearchBooks(
    SearchBooks search,
    TestClock clock,
    Func<CommandContext, CommandPlan, Task<ExecutionResult>> execute,
    Func<CommandContext, CommandPlan, Task<ExecutionResult>> simulate,
    Func<StreamId, Task<PartyNumberIndexRow?>> numberRow,
    Func<Task<SearchBooks>> rebuild,
    string? database,
    IAsyncDisposable? owner) : IAsyncDisposable
{
    public const string Memory = "memory";

    public const string Postgres = "postgres";

    public static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    public static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000122b1"));

    public static readonly CommandContext InB = TestContexts.Default with { Company = CompanyB };

    // The spec's test data. The ids are ordered so that no expectation depends on them.
    public static readonly SearchParty C1 = new(new("00000000-0000-4000-8000-000000122001"), "Põhja Puit OÜ", "10000001", "EE100000001", "info@pohjapuit.ee", false);

    public static readonly SearchParty C2 = new(new("00000000-0000-4000-8000-000000122002"), "Pohja Kala AS", Natural: false);

    public static readonly SearchParty C3 = new(new("00000000-0000-4000-8000-000000122003"), "Mari Maasikas", "48001010007", null, "mari@example.com", true);

    public static readonly SearchParty C4 = new(new("00000000-0000-4000-8000-000000122004"), "Acme OÜ", Natural: false);

    public static readonly SearchParty V1 = new(new("00000000-0000-4000-8000-000000122101"), "Tarnija AS", Natural: false);

    public static readonly SearchParty CustomerOfB = new(new("00000000-0000-4000-8000-000000122201"), "Põhja Puit OÜ", Natural: false);

    public SearchBooks Search => search;

    public string? Database => database;

    public static StreamId Customer(SearchParty party, CompanyId? company = null) => SalesStreams.Customer(company ?? Company, party.Id);

    /// <summary>Every module the scenarios need: sales and purchasing with the Estonian pack, the toy records, the renumbering.</summary>
    public static IModule[] Modules(params IModule[] more) =>
        [.. AllModules(), new PurchasingModule(), new SearchToyModule(), new RenumberCustomerModule(), .. more];

    /// <summary>Company A with the pack and nothing else.</summary>
    public static async Task<PartySearchBooks> StartAsync(string kernel, SalesPostgres postgres, params IModule[] more)
    {
        ArgumentNullException.ThrowIfNull(postgres);
        var clock = new TestClock(Start);
        PartySearchBooks books;
        if (kernel == Memory)
        {
            books = InMemory(ModuleCatalog.Build(Modules(more)), clock);
        }
        else
        {
            var database = await postgres.CreateDatabaseAsync();
            books = await OpenAsync(database, clock, more);
        }

        await books.GivenAsync(NewCompany(), ApplyPack());
        return books;
    }

    public static PartySearchBooks InMemory(ModuleCatalog catalog, TestClock clock)
    {
        var memory = new InMemoryKernel(catalog, clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        return new PartySearchBooks(
            SearchBooks.Of(memory),
            clock,
            (context, plan) => Task.FromResult(memory.Execute(context, plan)),
            (context, plan) => Task.FromResult(memory.Simulate(context, plan)),
            stream => Task.FromResult(memory.State<PartyNumberIndexRow>(stream)),
            () => Task.FromResult(SearchBooks.Of(memory.Replay())),
            null,
            null);
    }

    /// <summary>A PostgreSQL kernel started on a database, as a server start does.</summary>
    public static Task<PartySearchBooks> OpenAsync(string database, TestClock clock, params IModule[] more) =>
        OpenAsync(database, clock, new InMemoryPersonalDataErasureLog(), more);

    /// <summary>The same with the erasure log of an earlier start: a database that recorded a log refuses to start with an empty one.</summary>
    public static async Task<PartySearchBooks> OpenAsync(string database, TestClock clock, IPersonalDataErasureLog erasures, params IModule[] more)
    {
        var pg = await PostgresKernel.CreateAsync(database, Modules(more), new PostgresKernelOptions { Time = clock, ErasureLog = erasures }, Ct);
        return new PartySearchBooks(
            SearchBooks.Of(pg),
            clock,
            (context, plan) => pg.ExecuteAsync(context, plan, Ct),
            (context, plan) => pg.SimulateAsync(context, plan, Ct),
            stream => pg.StateAsync<PartyNumberIndexRow>(stream, Ct),
            async () =>
            {
                await pg.RebuildProjectionsAsync(Ct);
                return SearchBooks.Of(pg);
            },
            database,
            pg);
    }

    /// <summary>The spec's customers, vendor and company B's customer.</summary>
    public async Task GivenTestDataAsync()
    {
        await GivenAsync(C1.AsCustomer(), C2.AsCustomer(), C3.AsCustomer(), C4.AsCustomer(), V1.AsVendor(postalCode: "10111"));
        await GivenInBAsync(CustomerOfB.AsCustomer());
    }

    /// <summary>Company B of the same tenant with the pack, then the commands.</summary>
    public async Task GivenInBAsync(params Command[] commands)
    {
        await GivenAsync(InB, new CreateCompany(Id(), CompanyB.Value, "Teine OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)));
        await GivenAsync(InB, ApplyPack());
        await GivenAsync(InB, commands);
    }

    public Task GivenAsync(params Command[] commands) => GivenAsync(TestContexts.Default, commands);

    public async Task GivenAsync(CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }
    }

    public Task<ExecutionResult> ExecuteAsync(params Command[] commands) => execute(TestContexts.Default, CommandPlan.Of(commands));

    public Task<ExecutionResult> SimulateAsync(params Command[] commands) => simulate(TestContexts.Default, CommandPlan.Of(commands));

    /// <summary>A signed-in administrator erases a customer of company A.</summary>
    public Task<ExecutionResult> EraseCustomerAsync(SearchParty party) => execute(
        TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now },
        CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, party.Id)])));

    /// <summary>The customers the party number index holds under a registration number.</summary>
    public async Task<Guid[]> IndexedByRegistrationAsync(string registration)
    {
        var row = await numberRow(PartyNumberIndex.Row(SalesStreams.CustomerNumberIndexCategory, Company, PartyNumber.RegistrationNumber, PartyDetails.Key(registration)!));
        return row is null ? [] : [.. row.Parties.Select(p => p.Id)];
    }

    /// <summary>The search over the state rebuilt from what was committed: a replay in memory, a projection rebuild on PostgreSQL.</summary>
    public Task<SearchBooks> RebuildAsync() => rebuild();

    /// <summary>Rows of a query against the database under test, first column as text.</summary>
    public static async Task<IReadOnlyList<string>> TextsAsync(string database, string sql, string? parameter = null)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        if (parameter is not null)
        {
            command.Parameters.AddWithValue("n", parameter);
        }

        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        }

        return rows;
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return owner?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
