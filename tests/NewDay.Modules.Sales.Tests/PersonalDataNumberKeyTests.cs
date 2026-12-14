using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md "Added for #752", PD85-PD90 and PD98 (decisions 13 and 15). The personal-data
/// checks compared a sealed text without a letter (a postal code, a registration code) against list index keys and journal
/// texts, so the invoice's own zero-padded number (<see cref="ListKeys.Number"/>: SI-150 is
/// <c>SI-␁0000000000000000150</c>), its posting date (<c>2026-11-05</c>), its number as a word of the entry's text, or its
/// number kept whole as the id key of the invoice lookup could hold the customer's postal code by chance. A document number
/// or a date is not personal data: the documents must post, be listed and be found, on both kernels.
/// </summary>
public sealed class PersonalDataNumberKeyTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    /// <summary>One kernel, in memory or on PostgreSQL: execute a command, read through the read surface.</summary>
    private sealed record Books(Func<Command, Task<ExecutionResult>> Execute, ReadScope Scope, ModuleCatalog Catalog, IAsyncDisposable? Owner);

    private async Task<Books> StartAsync(string kernel, long lastInvoice, long lastCreditMemo = 0)
    {
        // The series are defined before the pack, which then keeps them; SI-{lastInvoice + 1} is the next invoice.
        Command[] givens =
        [
            NewCompany(),
            new DefineNumberSeries(Id(), SalesNumberSeries.Invoice, "SI-", 0, lastInvoice),
            new DefineNumberSeries(Id(), SalesNumberSeries.CreditMemo, "SC-", 0, lastCreditMemo),
            ApplyPack(),
        ];
        if (kernel == "memory")
        {
            var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
            Given(memory, TestContexts.Default, givens);
            return new Books(
                c => Task.FromResult(memory.Execute(TestContexts.Default, CommandPlan.Of(c))),
                new ReadScope(TestContexts.Default.Tenant, Company, memory, memory, memory.Explainer()),
                memory.Catalog,
                null);
        }

        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in givens)
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        return new Books(
            c => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct),
            new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)),
            pg.Catalog,
            pg);
    }

    private static async Task<ExecutionResult> SavedAsync(Books books, Command command, string what)
    {
        var result = await books.Execute(command);
        Assert.True(result.Committed && result.Succeeded, $"{what} must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static CreateCustomer CustomerWith(string? postalCode, string? registrationNumber) =>
        Customer(CustomerC, CustomerName, registrationNumber, "EE100000001", "Tartu mnt 1", postalCode: postalCode, city: "Tallinn", countryCode: "EE");

    private static async Task<string> ListedAsync(Books books, string? search = null) =>
        Json((await books.Catalog.Queries.Single(q => q.Name == SalesReadNames.InvoiceList)
            .Read(books.Scope, new QueryRequest(new Dictionary<string, string>(), null, 50) { Search = search }, Ct)).Rows);

    private static async Task<IReadOnlyList<LookupOption>> FoundAsync(Books books, string text) =>
        await books.Catalog.Lookups.Single(l => l.Entity == SalesReadNames.Invoice)
            .SearchAsync(books.Scope, new LookupRequest(text, 20, new Dictionary<string, string>()), Ct);

    [Theory]
    // PD85 control: SI-1's key holds no "0150"; this case passes today.
    [InlineData("memory", "0150", null, 0L, "SI-1")]
    [InlineData("postgres", "0150", null, 0L, "SI-1")]
    // PD85: an Oslo postal code inside the zero-padded number: SI-150 is keyed ...0000000000000000150.
    [InlineData("memory", "0150", null, 149L, "SI-150")]
    [InlineData("postgres", "0150", null, 149L, "SI-150")]
    // PD86: a Helsinki postal code inside the zero-padded number: SI-100 is keyed ...0000000000000000100.
    [InlineData("memory", "00100", null, 99L, "SI-100")]
    [InlineData("postgres", "00100", null, 99L, "SI-100")]
    // PD87: a four-digit postal code equal to the posting year, inside the date part of the key (2026-11-05).
    [InlineData("memory", "2026", null, 0L, "SI-1")]
    [InlineData("postgres", "2026", null, 0L, "SI-1")]
    // PD88: a Tallinn postal code equal to the number's digits: SI-10115 (also a word of the journal entry's text and the
    // invoice lookup's id key).
    [InlineData("memory", "10115", null, 10114L, "SI-10115")]
    [InlineData("postgres", "10115", null, 10114L, "SI-10115")]
    // PD89: a registration code (no letters) equal to the number's digits.
    [InlineData("memory", null, "10000150", 10000149L, "SI-10000150")]
    [InlineData("postgres", null, "10000150", 10000149L, "SI-10000150")]
    public async Task PD85_PD89_an_invoice_posts_and_is_listed_when_its_number_or_date_holds_the_customers_postal_code_or_registration_code(
        string kernel, string? postalCode, string? registrationNumber, long lastInvoice, string number)
    {
        // [SCENARIO] PD85-PD89: the customer's sealed postal code or registration code is a window of the invoice's own
        // list index key (its zero-padded number or its posting date) or a word of its entry's text (its number), neither of
        // which is personal data; the posting commits and the invoice is in the invoice list.
        var books = await StartAsync(kernel, lastInvoice);
        await using var _ = books.Owner;
        await SavedAsync(books, CustomerWith(postalCode, registrationNumber), "customer.create");

        var result = await books.Execute(V1Invoice());

        Assert.True(result.Committed && result.Succeeded, $"{number} must post, but got {Json(result.Errors)}");
        Assert.Contains(number, Json(result.Events));
        Assert.Contains($"\"{number}\"", await ListedAsync(books));
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD90_a_credit_memo_posts_when_its_number_holds_the_customers_postal_code(string kernel)
    {
        // [SCENARIO] PD90: SI-1 posts (its key holds no "0150"); its credit memo draws SC-150, keyed ...0000000000000000150,
        // and carries the invoice's snapshot with postal code 0150.
        var books = await StartAsync(kernel, lastInvoice: 0, lastCreditMemo: 149);
        await using var _ = books.Owner;
        await SavedAsync(books, CustomerWith("0150", null), "customer.create");
        await SavedAsync(books, V1Invoice(), "SI-1");

        var result = await books.Execute(CreditMemo("SI-1", Nov5));

        Assert.True(result.Committed && result.Succeeded, $"SC-150 must post, but got {Json(result.Errors)}");
        Assert.Contains("SC-150", Json(result.Events));
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD98_the_invoice_lookup_finds_SI_10115_by_its_first_digits_and_whole(string kernel)
    {
        // [SCENARIO] PD98 (review B1): the lookup's id key SI-10115 holds the customer's postal code 10115; marked, it is
        // not personal data, the posting commits, and a search with or without its last digits, in any case, finds it.
        var books = await StartAsync(kernel, lastInvoice: 10114);
        await using var _ = books.Owner;
        await SavedAsync(books, CustomerWith("10115", null), "customer.create");
        await SavedAsync(books, V1Invoice(), "SI-10115");

        foreach (var text in new[] { "SI-101", "si-10115", "SI-10115" })
        {
            Assert.Contains("SI-10115", (await FoundAsync(books, text)).Select(o => o.Label));
        }

        // Round 2 MA2: a list search compares the unmarked search text, so it finds the invoice by its first digits too.
        foreach (var text in new[] { "SI-101", "1011" })
        {
            Assert.Contains("\"SI-10115\"", await ListedAsync(books, text));
        }
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD98_a_customer_whose_id_holds_letters_of_its_vat_number_is_created(string kernel)
    {
        // [SCENARIO] PD98 (round 2 MA1): the customer lookup's id key is the customer's GUID, whose hex holds ee10, and the
        // sealed VAT number EE100000001 holds EE10; the id key stays unmarked, so the check blanks it as a GUID.
        var books = await StartAsync(kernel, lastInvoice: 0);
        await using var _ = books.Owner;
        var id = new Guid("00000000-0000-4000-8000-0000ee100001");

        await SavedAsync(books, Customer(id, "Qzx Kask OÜ", "12345678", "EE100000001", "Tartu mnt 1", postalCode: "10115", city: "Tallinn", countryCode: "EE"), "customer.create");

        Assert.Contains(id.ToString("D"), (await books.Catalog.Lookups.Single(l => l.Entity == SalesReadNames.Customer)
            .SearchAsync(books.Scope, new LookupRequest("Qzx", 20, new Dictionary<string, string>()), Ct)).Select(o => o.Id));
    }
}
