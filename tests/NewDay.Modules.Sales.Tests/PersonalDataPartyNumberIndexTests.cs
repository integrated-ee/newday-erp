using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using Npgsql;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD76, PD77 (decision 12 (w), Villem 2 Dec) and the exception added to
/// docs/specs/slice-4/parties.md decision 4: the party number index of #248 holds no registration or VAT numbers of a
/// natural person (<c>naturalPerson</c> true), because an unsalted SHA-256 of a personal code is reversible and erasure
/// does not reach the row. Legal persons keep the duplicate warning; that is proven by parties P26-P35
/// (<see cref="CustomerDuplicateTests"/>, the vendor tests in NewDay.Modules.Purchasing.Tests VendorPartyDetailsTests,
/// and <see cref="PartyDetailsPostgresTests"/> P35, P56, P57), which this class does not repeat.
/// </summary>
public sealed class PersonalDataPartyNumberIndexTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    /// <summary>An Estonian personal code used as a sole trader's registration number (no country, so no registry-code format check).</summary>
    private const string PersonalCode = "48001010007";

    private const string NaturalVat = "EE100000777";

    private const string LegalRegistration = "10000005";

    private static IModule[] Modules() => [.. AllModules(), new PurchasingModule()];

    /// <summary>One kernel, in memory or on PostgreSQL: execute a command and read an index row.</summary>
    private sealed record Books(Func<Command, Task<ExecutionResult>> Execute, Func<StreamId, Task<PartyNumberIndexRow?>> Row, string? Database, IAsyncDisposable? Owner);

    private async Task<Books> StartAsync(string kernel)
    {
        Command[] givens = [NewCompany(), ApplyPack()];
        if (kernel == "memory")
        {
            var memory = new InMemoryKernel(ModuleCatalog.Build(Modules()));
            Given(memory, TestContexts.Default, givens);
            return new Books(
                c => Task.FromResult(memory.Execute(TestContexts.Default, CommandPlan.Of(c))),
                s => Task.FromResult(memory.State<PartyNumberIndexRow>(s)),
                null,
                null);
        }

        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions(), Ct);
        foreach (var command in givens)
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        return new Books(
            c => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct),
            s => pg.StateAsync<PartyNumberIndexRow>(s, Ct),
            database,
            pg);
    }

    private static async Task<ExecutionResult> SavedAsync(Books books, Command command)
    {
        var result = await books.Execute(command);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static StreamId CustomerRow(PartyNumber number, string value) =>
        PartyNumberIndex.Row(SalesStreams.CustomerNumberIndexCategory, Company, number, PartyDetails.Key(value)!);

    private static StreamId VendorRow(PartyNumber number, string value) =>
        PartyNumberIndex.Row(PurchaseStreams.VendorNumberIndexCategory, Company, number, PartyDetails.Key(value)!);

    private static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static CreateCustomer NaturalCustomer(Guid id, string name) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, PersonalCode, NaturalVat, null, PartyVatTreatment.Domestic, NaturalPerson: true);

    private static CreateVendor NaturalVendor(Guid id, string name) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, PersonalCode, NaturalVat, null, null, PartyVatTreatment.Domestic, NaturalPerson: true);

    private static CreateCustomer LegalCustomer(Guid id, string name, string registration) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, registration, null, null, PartyVatTreatment.Domestic);

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD76_natural_persons_with_the_same_numbers_get_no_duplicate_warning_and_no_index_row(string kernel)
    {
        // [SCENARIO] PD76: two natural-person customers and two natural-person vendors share a personal code and a VAT
        // number: no warning, no index row for either number; a legal customer with the personal code afterwards warns
        // about no one (the natural persons are not indexed).
        var books = await StartAsync(kernel);
        await using var _ = books.Owner;

        await SavedAsync(books, NaturalCustomer(Guid.NewGuid(), "Kadri Kask FIE"));
        var secondCustomer = await SavedAsync(books, NaturalCustomer(Guid.NewGuid(), "Kaie Kask FIE"));
        await SavedAsync(books, NaturalVendor(Guid.NewGuid(), "Kalju Kask FIE"));
        var secondVendor = await SavedAsync(books, NaturalVendor(Guid.NewGuid(), "Kaido Kask FIE"));

        Assert.Empty(secondCustomer.Warnings);
        Assert.Empty(secondVendor.Warnings);
        foreach (var row in new[]
        {
            CustomerRow(PartyNumber.RegistrationNumber, PersonalCode), CustomerRow(PartyNumber.VatNumber, NaturalVat),
            VendorRow(PartyNumber.RegistrationNumber, PersonalCode), VendorRow(PartyNumber.VatNumber, NaturalVat),
        })
        {
            var state = await books.Row(row);
            Assert.True(state is null || state.Parties.Count == 0, $"{row} indexes natural persons: {Json(state)}");
        }

        var legal = await SavedAsync(books, LegalCustomer(Guid.NewGuid(), "Kask ja Pojad OÜ", PersonalCode));
        Assert.Empty(legal.Warnings);

        if (books.Database is { } database)
        {
            // The legal customer's own row holds the personal code's hash now (legal persons are indexed); the natural
            // persons' VAT number must be nowhere, neither hashed nor plain, and the personal code never plain.
            var hits = new List<string>();
            foreach (var needle in new[] { Sha256Hex(PartyDetails.Key(NaturalVat)!), NaturalVat, PersonalCode })
            {
                hits.AddRange((await TablesContainingAsync(database, needle)).Select(t => $"'{needle}' in {t}"));
            }

            Assert.True(hits.Count == 0, "The natural persons' numbers are at rest:\n" + string.Join("\n", hits));
        }
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD76_while_only_natural_persons_hold_a_personal_code_neither_it_nor_its_hash_is_indexed(string kernel)
    {
        // [SCENARIO] PD76: only natural persons hold the personal code, so no index row lists it; on PostgreSQL no table
        // holds its SHA-256 hex or the plain code.
        var books = await StartAsync(kernel);
        await using var _ = books.Owner;

        await SavedAsync(books, NaturalCustomer(Guid.NewGuid(), "Kadri Kask FIE"));
        await SavedAsync(books, NaturalVendor(Guid.NewGuid(), "Kalju Kask FIE"));

        foreach (var stream in new[] { CustomerRow(PartyNumber.RegistrationNumber, PersonalCode), VendorRow(PartyNumber.RegistrationNumber, PersonalCode) })
        {
            var row = await books.Row(stream);
            Assert.True(row is null || row.Parties.Count == 0, $"{stream} indexes a natural person: {Json(row)}");
        }

        if (books.Database is { } database)
        {
            var hits = new List<string>();
            foreach (var needle in new[] { Sha256Hex(PartyDetails.Key(PersonalCode)!), PersonalCode })
            {
                hits.AddRange((await TablesContainingAsync(database, needle)).Select(t => $"'{needle}' in {t}"));
            }

            Assert.True(hits.Count == 0, "The personal code is at rest:\n" + string.Join("\n", hits));
        }
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD77_marking_a_party_a_natural_person_takes_it_out_of_the_index_and_back_in_when_unmarked(string kernel)
    {
        // [SCENARIO] PD77.
        var books = await StartAsync(kernel);
        await using var _ = books.Owner;
        var l = Guid.NewGuid();
        var x = Guid.NewGuid();
        var y = Guid.NewGuid();
        var row = CustomerRow(PartyNumber.RegistrationNumber, LegalRegistration);
        await SavedAsync(books, LegalCustomer(l, "Lemmik OÜ", LegalRegistration));
        Assert.Equal([l], (await books.Row(row))!.Parties.Select(p => p.Id));

        var marked = await SavedAsync(books, new UpdateCustomer(Id(), l, NaturalPerson: Optional.Of(true)));
        Assert.Empty(marked.Warnings);
        Assert.DoesNotContain(l, (await books.Row(row))?.Parties.Select(p => p.Id) ?? []);

        var xCreated = await SavedAsync(books, LegalCustomer(x, "Lemmik AS", LegalRegistration));
        Assert.Empty(xCreated.Warnings);

        var unmarked = await SavedAsync(books, new UpdateCustomer(Id(), l, NaturalPerson: Optional.Of(false)));
        Assert.Empty(unmarked.Warnings);
        Assert.Equal(new[] { l, x }.Order(), (await books.Row(row))!.Parties.Select(p => p.Id).Order());

        var yCreated = await SavedAsync(books, LegalCustomer(y, "Lemmik Grupp OÜ", LegalRegistration));
        var named = yCreated.Warnings.Where(w => w.Code == SalesErrors.CustomerDuplicateRegistrationNumber).Select(w => w.Args!["customerId"]).ToArray();
        Assert.Equal([l.ToString("D"), x.ToString("D")], named);
    }

    /// <summary>The tables whose rows contain <paramref name="needle"/> in any letter case.</summary>
    private static async Task<IReadOnlyList<string>> TablesContainingAsync(string database, string needle)
    {
        await using var connection = new NpgsqlConnection(database);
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
