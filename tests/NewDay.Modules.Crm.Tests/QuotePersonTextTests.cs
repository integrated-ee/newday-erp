using NewDay.Kernel;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md IL19d (M6): a quote line never carries a person text. Create and update
/// refuse a line with <c>personText</c> on that line's field, and nothing is written.
/// </summary>
public sealed class QuotePersonTextTests
{
    private static readonly Guid R1 = new("00000000-0000-4000-8000-0000000000a1");

    private static SalesLine WithPerson(SalesLine line) => line with { PersonText = new LinePersonText("resource", R1, "Mari") };

    [Fact]
    public void IL19d_creating_a_quote_with_a_person_text_is_refused_on_that_line_and_nothing_is_written()
    {
        // [SCENARIO] IL19d
        var result = WithCustomer().When(NewQuote(lines: [Line(3m, 100.00m, "Consulting"), WithPerson(Line(1m, 50.00m, "Travel"))]));

        result.ThenRefused(CrmErrors.QuotePersonTextNotAllowed, "lines[1].personText");
        Assert.Empty(result.Executed.Events);
        Assert.Null(result.Kernel.State<SalesQuoteState>(CrmStreams.Quote(Company, QuoteQ)));
    }

    [Fact]
    public void IL19d_the_first_line_is_named_when_it_carries_the_person_text()
    {
        WithCustomer()
            .When(NewQuote(lines: [WithPerson(Line(1m, 10m))]))
            .ThenRefused(CrmErrors.QuotePersonTextNotAllowed, "lines[0].personText");
    }

    [Fact]
    public void IL19d_updating_an_open_quote_with_a_person_text_is_refused_and_the_quote_is_unchanged()
    {
        // [SCENARIO] IL19d
        var given = WithCustomer().GivenExecuted(NewQuote());
        var quote = CrmStreams.Quote(Company, QuoteQ);

        var result = given.When(new UpdateSalesQuote(Id(), QuoteQ, Lines: [WithPerson(Line(2m, 100.00m, "Consulting"))]));

        result.ThenRefused(CrmErrors.QuotePersonTextNotAllowed, "lines[0].personText");
        Assert.Empty(result.Executed.Events);
        var state = result.Kernel.State<SalesQuoteState>(quote)!;
        Assert.Equal((1, 350.00m), (state.Revision, state.Net));
        Assert.Equal(["Consulting", "Travel"], state.Lines.Select(l => l.Description));
    }
}
