namespace NewDay.Kernel.Postgres.Tests;

/// <summary>#26 <see cref="JournalEntry.Reverse"/> and #27 the number series definition stream: pure contracts in Kernel.Abstractions.</summary>
public sealed class PostingContractTests
{
    private static readonly Currency Eur = new("EUR", 2);
    private static readonly Currency Usd = new("USD", 2);
    private static readonly DateOnly Oct15 = new(2026, 10, 15);
    private static readonly DateOnly Oct10 = new(2026, 10, 10);
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    /// <summary>Three primary-ledger lines and two lines of ledger X; one line with its own tax date, one with a source amount.</summary>
    private static JournalEntry Original() => new(
        Oct15,
        [
            new JournalLine("1200", new Money(121.00m, Eur), new Dimensions(Global1: "SALES", Global3: "EE", DimensionSetId: 7), null, new Money(130.50m, Usd), null, "Receivable"),
            new JournalLine("3000", new Money(-100.00m, Eur), Dimensions.None, Oct10, null, null, "Revenue"),
            new JournalLine("2400", new Money(-21.00m, Eur), new Dimensions(Global2: "VAT")),
            new JournalLine("1200", new Money(5.00m, Eur), Dimensions.None, null, null, "X"),
            new JournalLine("9999", new Money(-5.00m, Eur), Dimensions.None, null, null, "X", "Parallel"),
        ],
        "SI-42",
        "Invoice SI-42");

    [Fact]
    public void Reverse_negates_every_amount_and_source_amount_and_keeps_everything_else_line_by_line()
    {
        // [SCENARIO] Design rule 4: corrections by reversal. The reversal is the mirror image of the
        // original, line by line in the same order, so auditors can match it and every account and
        // dimension total returns to where it was.
        var original = Original();

        var reversal = original.Reverse(Nov1);

        Assert.Equal(Nov1, reversal.PostingDate);
        Assert.Equal(original.Lines.Count, reversal.Lines.Count);
        for (var i = 0; i < original.Lines.Count; i++)
        {
            var o = original.Lines[i];
            var r = reversal.Lines[i];
            Assert.Equal(o.Account, r.Account);
            Assert.Equal(-o.Amount.Amount, r.Amount.Amount);
            Assert.Equal(o.Amount.Currency, r.Amount.Currency);
            Assert.Equal(o.Dimensions, r.Dimensions);
            Assert.Equal(o.Ledger, r.Ledger);
            Assert.Equal(o.Description, r.Description);
            Money? expectedSource = o.SourceAmount is { } source ? new Money(-source.Amount, source.Currency) : null;
            Assert.Equal(expectedSource, r.SourceAmount);
        }
    }

    [Fact]
    public void Reverse_keeps_each_lines_original_tax_date_or_the_original_posting_date()
    {
        // [SCENARIO] #26: a reversal posted in November of an October invoice corrects October's VAT,
        // so each line keeps its own tax date, and a line without one gets the original posting date
        // (which was its effective tax date), never the reversal's date.
        var reversal = Original().Reverse(Nov1);

        DateOnly?[] expected = [Oct15, Oct10, Oct15, Oct15, Oct15];
        Assert.Equal(expected, reversal.Lines.Select(l => l.TaxDate));
    }

    [Fact]
    public void Reverse_keeps_the_document_number_and_description_unless_new_ones_are_given()
    {
        // [SCENARIO] Null keeps the original's document number and text; given values replace them.
        var kept = Original().Reverse(Nov1);
        var replaced = Original().Reverse(Nov1, "CM-1", "Credit memo CM-1");

        Assert.Equal("SI-42", kept.DocumentNo);
        Assert.Equal("Invoice SI-42", kept.Description);
        Assert.Equal("CM-1", replaced.DocumentNo);
        Assert.Equal("Credit memo CM-1", replaced.Description);
    }

    [Fact]
    public void A_reversal_balances_per_ledger_and_cancels_the_original()
    {
        // [SCENARIO] Every journal entry sums to zero (CLAUDE.md invariant), the reversal included, and
        // original plus reversal leave every account at zero.
        var original = Original();
        var reversal = original.Reverse(Nov1);

        Assert.Null(JournalEntry.Check(reversal.Lines));
        var net = original.Lines.Concat(reversal.Lines)
            .GroupBy(l => (l.Account, l.Ledger))
            .Select(g => g.Sum(l => l.Amount.Amount));
        Assert.All(net, sum => Assert.Equal(0m, sum));
    }

    [Fact]
    public void The_definition_stream_of_a_series_is_keyed_by_company_and_code_and_parses_back()
    {
        // [SCENARIO] #27: series are per company, so the definition stream key is {company}:{code} in
        // category number-series.definition, and ParseDefinition reverses it.
        var company = new CompanyId(Guid.Parse("4b0c8a2e-1d1f-4a55-9a7e-3f5d2c1b0a99"));

        var stream = NumberSeries.Definition(company, "SI");

        Assert.Equal(NumberSeries.DefinitionCategory, stream.Category);
        Assert.Equal("4b0c8a2e-1d1f-4a55-9a7e-3f5d2c1b0a99:SI", stream.Key);
        Assert.Equal((company, "SI"), NumberSeries.ParseDefinition(stream));
    }

    [Fact]
    public void ParseDefinition_refuses_a_stream_of_another_category()
    {
        // [SCENARIO] Documented: ArgumentException when the stream is not a definition stream.
        Assert.Throws<ArgumentException>(() => NumberSeries.ParseDefinition(StreamId.For("toy.account", "A1")));
    }
}
