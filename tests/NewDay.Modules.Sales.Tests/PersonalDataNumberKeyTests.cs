using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Issue #752: the personal-data list-index check (spec personal-data decision 3, <c>personal-data.in-list-index</c>)
/// compares a sealed text without letters (a postal code, a registration number) whole against every list-index key of the
/// state. A document's number is keyed zero-padded to 19 digits (<see cref="ListKeys.Number"/>: SI-150 is
/// <c>SI-␁0000000000000000150</c>) after its posting date (<c>2026-11-05</c>), so the invoice's own number or date can hold
/// the customer's postal code by chance. A number or a date is not personal data: the invoice must post.
/// </summary>
public sealed class PersonalDataNumberKeyTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    /// <summary>One kernel, in memory or on PostgreSQL: execute a command.</summary>
    private sealed record Books(Func<Command, Task<ExecutionResult>> Execute, IAsyncDisposable? Owner);

    private async Task<Books> StartAsync(string kernel, long lastInvoice)
    {
        // The series is defined before the pack, which then keeps it; SI-{lastInvoice + 1} is the next invoice.
        Command[] givens = [NewCompany(), new DefineNumberSeries(Id(), SalesNumberSeries.Invoice, "SI-", 0, lastInvoice), ApplyPack()];
        if (kernel == "memory")
        {
            var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
            Given(memory, TestContexts.Default, givens);
            return new Books(c => Task.FromResult(memory.Execute(TestContexts.Default, CommandPlan.Of(c))), null);
        }

        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in givens)
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        return new Books(c => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct), pg);
    }

    private static async Task SavedAsync(Books books, Command command)
    {
        var result = await books.Execute(command);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
    }

    [Theory]
    // Control: SI-1's key holds no "0150"; this case passes today.
    [InlineData("memory", "0150", null, 0L, "SI-1")]
    [InlineData("postgres", "0150", null, 0L, "SI-1")]
    // An Oslo postal code inside the zero-padded number: SI-150 is keyed ...0000000000000000150.
    [InlineData("memory", "0150", null, 149L, "SI-150")]
    [InlineData("postgres", "0150", null, 149L, "SI-150")]
    // A Helsinki postal code inside the zero-padded number: SI-100 is keyed ...0000000000000000100.
    [InlineData("memory", "00100", null, 99L, "SI-100")]
    [InlineData("postgres", "00100", null, 99L, "SI-100")]
    // A four-digit postal code equal to the posting year, inside the date part of the key (2026-11-05).
    [InlineData("memory", "2026", null, 0L, "SI-1")]
    [InlineData("postgres", "2026", null, 0L, "SI-1")]
    // A Tallinn postal code equal to the number's digits: SI-10115 (also a word of the journal entry's text).
    [InlineData("memory", "10115", null, 10114L, "SI-10115")]
    [InlineData("postgres", "10115", null, 10114L, "SI-10115")]
    // A registration code (no letters) equal to the number's digits.
    [InlineData("memory", null, "10000150", 10000149L, "SI-10000150")]
    [InlineData("postgres", null, "10000150", 10000149L, "SI-10000150")]
    public async Task An_invoice_posts_when_its_number_or_date_key_holds_the_customers_postal_code_or_registration_code(
        string kernel, string? postalCode, string? registrationNumber, long lastInvoice, string number)
    {
        // [SCENARIO] #752: the customer's sealed postal code or registration code is a window of the invoice's own list-index
        // key (its zero-padded number or its posting date), which is not personal data; the posting commits.
        var books = await StartAsync(kernel, lastInvoice);
        await using var _ = books.Owner;
        await SavedAsync(books, Customer(CustomerC, CustomerName, registrationNumber, "EE100000001", "Tartu mnt 1", postalCode: postalCode, city: "Tallinn", countryCode: "EE"));

        var result = await books.Execute(V1Invoice());

        Assert.True(result.Committed && result.Succeeded, $"{number} must post, but got {Json(result.Errors)}");
        Assert.Contains(number, Json(result.Events));
    }
}
