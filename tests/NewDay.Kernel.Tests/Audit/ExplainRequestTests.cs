using System.Text.Json;
using static NewDay.Kernel.Tests.Audit.Books;
using static NewDay.Kernel.Tests.Audit.SalesTestModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// The explain request's rules: malformed requests are refused, explain only sees the caller's company,
/// and a request travels as JSON with a <c>kind</c> discriminator so MCP and REST can accept it.
/// </summary>
public sealed class ExplainRequestTests
{
    private static Books WithInvoice()
    {
        var books = Books.With();
        books.Run(Person, NewCustomer("C"));
        books.Run(Person, NewInvoice("C", 350.00m));
        return books;
    }

    [Fact]
    public async Task A_balance_with_neither_account_nor_party_is_refused_as_malformed()
    {
        // It would be "the sum of every line", which is always zero and never what a caller meant.
        var books = WithInvoice();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => books.Explain(new BalanceTarget()));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => books.Explain(new BalanceTarget(From: new DateOnly(2026, 1, 1), To: new DateOnly(2026, 12, 31))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ExplainRequest.MaxEntriesLimit + 1)]
    public async Task MaxEntries_outside_1_to_the_limit_is_refused(int maxEntries)
    {
        var books = WithInvoice();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => books.Explain(new BalanceTarget(Receivables), maxEntries));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(ExplainRequest.MaxEntriesLimit)]
    public async Task MaxEntries_at_the_bounds_is_accepted(int maxEntries)
    {
        var books = WithInvoice();

        var explanation = await books.Explain(new BalanceTarget(Receivables), maxEntries);

        Assert.NotNull(explanation);
        Assert.Equal(434.00m, explanation.Amount);
        Assert.Single(explanation.Entries);
    }

    [Fact]
    public async Task Entries_of_another_company_are_invisible()
    {
        var books = WithInvoice();
        books.Run(OtherCompany, NewCustomer("D"));
        books.Run(OtherCompany, NewInvoice("D", 1000.00m));
        var foreign = books.Kernel.Journal[^1];
        var own = books.Entry("SI-1");
        Assert.NotEqual(own.Sequence, foreign.Sequence);

        var receivables = await books.Explain(Person, new BalanceTarget(Receivables));
        var partyD = await books.Explain(Person, new BalanceTarget(Receivables, Party("D")));
        var foreignEntry = await books.Explain(Person, new EntryTarget(foreign.Sequence));
        var foreignLine = await books.Explain(Person, new JournalLineTarget(foreign.Sequence, 0));
        var foreignDocument = await books.Explain(Person, new DocumentTarget(foreign.Entry.DocumentNo!));

        Assert.NotNull(receivables);
        Assert.Equal(434.00m, receivables.Amount);
        Assert.Equal(own.Sequence, Assert.Single(receivables.Entries).Sequence);

        Assert.NotNull(partyD);
        Assert.Equal(0m, partyD.Amount);
        Assert.Empty(partyD.Entries);

        Assert.Null(foreignEntry);
        Assert.Null(foreignLine);

        // Numbering may be per company, so the document number may exist here too; the foreign entry must not.
        Assert.DoesNotContain(foreign.Sequence, foreignDocument?.Entries.Select(e => e.Sequence) ?? []);

        // The other company sees its own entry (positive control) and not the first company's.
        var fromThere = await books.Explain(OtherCompany, new EntryTarget(foreign.Sequence));
        var ownFromThere = await books.Explain(OtherCompany, new EntryTarget(own.Sequence));
        var receivablesThere = await books.Explain(OtherCompany, new BalanceTarget(Receivables));
        Assert.NotNull(fromThere);
        Assert.Equal(foreign.Sequence, Assert.Single(fromThere.Entries).Sequence);
        Assert.Null(ownFromThere);
        Assert.NotNull(receivablesThere);
        Assert.Equal(1240.00m, receivablesThere.Amount);
    }

    public static TheoryData<string, ExplainRequest> Requests() => new()
    {
        { "balance", new ExplainRequest(new BalanceTarget("1200", new PartyRef("customer", "C"), new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 30)), 50) },
        { "balance", new ExplainRequest(new BalanceTarget(Party: new PartyRef("vendor", "V-7"))) },
        { "entry", new ExplainRequest(new EntryTarget(42)) },
        { "line", new ExplainRequest(new JournalLineTarget(42, 1), 1) },
        { "document", new ExplainRequest(new DocumentTarget("SI-1")) },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public void A_request_of_every_target_kind_round_trips_through_kernel_json_with_a_kind_discriminator(string kind, ExplainRequest request)
    {
        var json = JsonSerializer.Serialize(request, KernelJson.Options);
        var back = JsonSerializer.Deserialize<ExplainRequest>(json, KernelJson.Options);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(kind, document.RootElement.GetProperty("target").GetProperty("kind").GetString());
        Assert.Equal(request, back);
    }

    [Fact]
    public void A_request_written_by_an_mcp_client_is_read_with_defaults()
    {
        const string Line = """{"target":{"kind":"line","sequence":7,"line":2},"maxEntries":5}""";
        const string Document = """{"target":{"kind":"document","documentNo":"SC-1"}}""";
        const string Balance = """{"target":{"kind":"balance","account":"1200","party":{"kind":"customer","id":"C"},"to":"2026-11-30"}}""";

        Assert.Equal(new ExplainRequest(new JournalLineTarget(7, 2), 5), JsonSerializer.Deserialize<ExplainRequest>(Line, KernelJson.Options));
        Assert.Equal(new ExplainRequest(new DocumentTarget("SC-1"), 200), JsonSerializer.Deserialize<ExplainRequest>(Document, KernelJson.Options));
        Assert.Equal(
            new ExplainRequest(new BalanceTarget("1200", new PartyRef("customer", "C"), To: new DateOnly(2026, 11, 30))),
            JsonSerializer.Deserialize<ExplainRequest>(Balance, KernelJson.Options));
    }
}
