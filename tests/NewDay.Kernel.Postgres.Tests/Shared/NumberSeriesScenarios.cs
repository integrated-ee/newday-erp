using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #27 number series as master data, on both kernels: defined by <c>number-series.define</c>, per
/// company, formatted prefix + zero-padded sequence, gapless, and never burnt by a refusal.
/// </summary>
public abstract class NumberSeriesScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    private async Task<IKernelUnderTest> ToyWithAccountAsync()
    {
        var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(new OpenAccount(Id(), "A1", "Alice"));
        return kernel;
    }

    [Fact]
    public async Task Defining_a_series_emits_its_definition_to_the_definition_stream()
    {
        // [SCENARIO] #27: the definition is master data with history (design rule 4), so it is an
        // event in the stream NumberSeries.Definition(company, code), folded to NumberSeriesState.
        await using var kernel = await factory.StartAsync(new ToyModule());
        var stream = NumberSeries.Definition(Ctx.Company, "SI");

        var result = await kernel.ExecuteAsync(new DefineNumberSeries(Id(), "SI", "SI-", 6, 41));

        Assert.True(result.Committed);
        Assert.Equal([new EmittedEvent(stream, new NumberSeriesDefined("SI", "SI-", 6, 41))], result.Events);
        var snapshot = await kernel.LoadAsync(stream);
        Assert.Equal(1, snapshot.Version);
        Assert.Equal(new NumberSeriesState("SI", "SI-", 6), snapshot.State);
    }

    [Fact]
    public async Task The_first_draw_after_LastSequence_41_is_42_formatted_with_prefix_and_width()
    {
        // [SCENARIO] #27: LastSequence carries over numbers already used (migration from another
        // system), so the first draw continues after it: prefix INV, width 4 gives INV0042.
        await using var kernel = await ToyWithAccountAsync();
        await kernel.GivenAsync(new DefineNumberSeries(Id(), InvoiceSeries, "INV", 4, 41));

        var result = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 10m));

        Assert.Equal([new DrawnNumber(InvoiceSeries, 42, "INV0042")], result.Numbers);
        Assert.Equal(42, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));
    }

    [Fact]
    public async Task Width_18_is_the_widest_allowed_and_pads_to_18_digits()
    {
        // [SCENARIO] #27: width is 0 to 18 (a long has 19 digits); 18 is valid and pads fully.
        await using var kernel = await ToyWithAccountAsync();
        await kernel.GivenAsync(new DefineNumberSeries(Id(), InvoiceSeries, "", 18));

        var result = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 10m));

        Assert.Equal("000000000000000001", Assert.Single(result.Numbers).Value);
    }

    [Fact]
    public async Task Consecutive_invoices_draw_consecutive_numbers()
    {
        // [SCENARIO] #27: gapless means 1, 2, 3 with nothing skipped and LastSequence at the last one.
        await using var kernel = await ToyWithAccountAsync();
        await kernel.GivenAsync(ToyInvoiceSeries());

        var numbers = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            numbers.AddRange((await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 1m))).Numbers.Select(n => n.Value));
        }

        Assert.Equal(["SI-1", "SI-2", "SI-3"], numbers);
        Assert.Equal(3, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));
    }

    [Fact]
    public async Task Defining_a_series_the_company_already_has_is_refused()
    {
        // [SCENARIO] #27: a second definition would silently change the format of an issued sequence.
        await using var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(ToyInvoiceSeries());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new DefineNumberSeries(Id(), InvoiceSeries, "OTHER-", 3));

        Assert.False(result.Committed);
        Assert.Equal(NumberSeriesErrorCodes.Exists, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Theory]
    [InlineData("")]
    [InlineData("SI/2026")]
    [InlineData("SI:2026")]
    public async Task A_series_code_that_is_empty_or_contains_a_slash_or_colon_is_refused(string code)
    {
        // [SCENARIO] #27: the code keys the definition stream ({company}:{code}) and read sets
        // (category/key), so '/' and ':' would make keys ambiguous.
        await using var kernel = await factory.StartAsync(new ToyModule());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new DefineNumberSeries(Id(), code, "X-", 0));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == NumberSeriesErrorCodes.InvalidCode);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Theory]
    [InlineData(-1, 0L)]
    [InlineData(19, 0L)]
    [InlineData(0, -1L)]
    public async Task A_width_outside_0_to_18_or_a_negative_last_sequence_is_refused(int width, long lastSequence)
    {
        // [SCENARIO] #27: a width over 18 cannot be formatted from a long and a negative last sequence
        // would issue number 0 or below.
        await using var kernel = await factory.StartAsync(new ToyModule());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new DefineNumberSeries(Id(), "SI", "SI-", width, lastSequence));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == NumberSeriesErrorCodes.InvalidFormat);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task Series_are_per_company_so_two_companies_each_start_at_one()
    {
        // [SCENARIO] #27: numbering is per legal entity. Two companies of one tenant with the same
        // code draw independently; one company's draws never advance the other's.
        await using var kernel = await ToyWithAccountAsync();
        var other = OtherCompany();
        await kernel.GivenAsync(ToyInvoiceSeries("SA-"));
        await kernel.GivenAsync(other, ToyInvoiceSeries("SB-"));

        var first = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 1m));
        var second = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 2m));
        var otherFirst = await kernel.ExecuteAsync(other, new IssueInvoice(Id(), "A1", 3m));

        Assert.Equal("SA-1", Assert.Single(first.Numbers).Value);
        Assert.Equal("SA-2", Assert.Single(second.Numbers).Value);
        Assert.Equal("SB-1", Assert.Single(otherFirst.Numbers).Value);
        Assert.Equal(2, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));
        Assert.Equal(1, await kernel.LastSequenceAsync(other.Company, InvoiceSeries));
    }

    [Fact]
    public async Task A_series_defined_in_a_plan_cannot_be_drawn_by_a_later_step_of_that_plan_but_by_a_later_plan()
    {
        // [SCENARIO] #27 (NumberSeries docs): the series row exists only once its definition commits,
        // so a later step of the same plan is refused and the whole plan, definition included, is not
        // written. A later plan can draw.
        await using var kernel = await ToyWithAccountAsync();
        var before = await Canon.StateAsync(kernel);

        var sameplan = await kernel.ExecuteAsync(ToyInvoiceSeries(), new IssueInvoice(Id(), "A1", 1m));

        Assert.False(sameplan.Committed);
        Assert.Equal(KernelErrorCodes.UnknownNumberSeries, Assert.Single(sameplan.Errors).Code);
        Assert.Equal(before, await Canon.StateAsync(kernel));

        await kernel.GivenAsync(ToyInvoiceSeries());
        var later = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 1m));
        Assert.Equal("SI-1", Assert.Single(later.Numbers).Value);
    }

    [Fact]
    public async Task Drawing_from_an_undefined_series_is_refused()
    {
        // [SCENARIO] #27: a handler asking for a series the company has not defined is refused with a
        // typed kernel error, not an exception.
        await using var kernel = await ToyWithAccountAsync();

        var result = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 1m));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.UnknownNumberSeries, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task A_refused_plan_never_burns_a_number()
    {
        // [SCENARIO] #27: the invoice step drew SI-1, but a later step was refused; nothing commits, so
        // the next invoice must still get SI-1 (a gap would break the legal numbering requirement).
        await using var kernel = await ToyWithAccountAsync();
        await kernel.GivenAsync(ToyInvoiceSeries());

        var refused = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 1m), new Deposit(Id(), "MISSING", 1m));
        Assert.False(refused.Committed);
        Assert.Equal(0, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));

        var next = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 1m));
        Assert.Equal("SI-1", Assert.Single(next.Numbers).Value);
    }
}

public sealed class InMemoryNumberSeriesScenarios() : NumberSeriesScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresNumberSeriesScenarios(PostgresServer server) : NumberSeriesScenarios(new PostgresKernelFactory(server));
