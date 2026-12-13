using NewDay.Kernel;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md, the <c>annual-report.format-invalid</c> erratum (increment A review):
/// <see cref="XbrlInstanceWriter.Check"/> refuses an instance whose namespace prefix is empty, the core's own or declared
/// twice, whose element or dimension names no declared prefix, whose context base is unknown, whose prior context has no
/// prior year, or whose amount has more than two decimals (never rounded). <see cref="XbrlInstanceWriter.Write"/> throws
/// <see cref="XbrlInstanceException"/> with the same errors; the read reports them with no file (<see cref="ArSurfaceTests"/>
/// and the reader test below).
/// </summary>
public sealed class ArXbrlCheckTests
{
    private static readonly XbrlNamespace T = new("t", TestAnnualReportModule.Namespace);

    private static readonly XbrlPeriod Year2026 = new(Y2026, D(12, 31));

    private static readonly XbrlPeriod Year2025 = new(Y2025, new DateOnly(2025, 12, 31));

    private static XbrlFact Fact(string element, string context, decimal value, params XbrlMember[] members) => new(element, context, members, value);

    private static XbrlInstance Instance(IReadOnlyList<XbrlNamespace>? namespaces = null, XbrlPeriod? prior = null, params XbrlFact[] facts) => new(
        "http://example.test/s.xsd",
        namespaces ?? [T],
        "http://example.test/id",
        "ID-1",
        Year2026,
        prior,
        facts.Length > 0 ? facts : [Fact("t:Cash", XbrlContextBases.CurrentEnd, 10.00m)]);

    /// <summary>The one error, as the erratum's table row says: code, field <c>definition</c>, rule <c>format-valid</c>, a reason.</summary>
    private static TypedError OneFormatInvalid(XbrlInstance instance)
    {
        var errors = XbrlInstanceWriter.Check(instance);
        var error = Assert.Single(errors);
        AssertError(error, AnnualReportErrors.FormatInvalid, "definition", "format-valid");
        Assert.False(string.IsNullOrWhiteSpace(Arg(error, "reason")), "format-invalid carries a reason: " + Json(error.Args));

        // Write refuses the same instance with the same errors, instead of writing it or failing some other way.
        var thrown = Assert.Throws<XbrlInstanceException>(() => XbrlInstanceWriter.Write(instance));
        Assert.Equal(Codes(errors), Codes(thrown.Errors));
        Assert.Equal(errors.Select(e => (e.Field, e.Rule)), thrown.Errors.Select(e => (e.Field, e.Rule)));
        return error;
    }

    [Fact]
    public void Erratum_a_valid_instance_with_prior_year_and_members_has_no_problems()
    {
        // The baseline: none of the checks below refuses a well-formed instance, so each refusal is caused by its one fault.
        var instance = Instance(
            prior: Year2025,
            facts:
            [
                Fact("t:Cash", XbrlContextBases.CurrentEnd, 10.00m),
                Fact("t:Cash", XbrlContextBases.PriorEnd, -3.5m),
                Fact("t:Profit", XbrlContextBases.Current, 0m),
                Fact("t:Profit", XbrlContextBases.Prior, 1234567.89m, TestAnnualReportModule.ScopeMember),
            ]);

        Assert.Empty(XbrlInstanceWriter.Check(instance));
        Assert.NotEmpty(XbrlInstanceWriter.Write(instance));
    }

    [Theory]
    [InlineData("xbrli")]
    [InlineData("link")]
    [InlineData("xlink")]
    [InlineData("iso4217")]
    [InlineData("xbrldi")]
    [InlineData("xml")]
    [InlineData("xmlns")]
    public void Erratum_a_format_prefix_reserved_by_the_core_is_refused(string prefix)
    {
        var error = OneFormatInvalid(Instance([T, new XbrlNamespace(prefix, "http://example.test/other")]));

        AssertError(error, AnnualReportErrors.FormatInvalid, "definition", "format-valid", ("prefix", prefix));
    }

    [Fact]
    public void Erratum_an_empty_prefix_is_refused()
    {
        // The empty prefix would redeclare the default namespace; the error has no prefix to name.
        OneFormatInvalid(Instance([T, new XbrlNamespace("", "http://example.test/default")]));
    }

    [Theory]
    [InlineData("http://example.test/t")]
    [InlineData("http://example.test/other")]
    public void Erratum_a_prefix_declared_twice_is_refused_whether_or_not_the_uri_is_the_same(string secondUri)
    {
        var error = OneFormatInvalid(Instance([T, new XbrlNamespace("t", secondUri)]));

        AssertError(error, AnnualReportErrors.FormatInvalid, "definition", "format-valid", ("prefix", "t"));
    }

    [Theory]
    [InlineData("u:Cash")]
    [InlineData("Cash")]
    public void Erratum_an_element_with_no_declared_prefix_is_refused(string element)
    {
        var error = OneFormatInvalid(Instance(facts: [Fact(element, XbrlContextBases.CurrentEnd, 10.00m)]));

        AssertError(error, AnnualReportErrors.FormatInvalid, "definition", "format-valid", ("element", element));
    }

    [Fact]
    public void Erratum_a_dimension_with_no_declared_prefix_is_refused()
    {
        var error = OneFormatInvalid(Instance(facts: [Fact("t:Cash", XbrlContextBases.CurrentEnd, 10.00m, new XbrlMember("u:ScopeAxis", "t:Separate"))]));

        // "prefix or element where known": the spec does not say which; the undeclared prefix, the dimension or the fact's
        // element all locate the fault (the dimension is the only one in this instance).
        Assert.True(
            Arg(error, "prefix") == "u" || Arg(error, "element") is "u:ScopeAxis" or "t:Cash",
            "The error names the undeclared prefix u, the dimension u:ScopeAxis or the fact t:Cash; got " + Json(error.Args));
    }

    [Fact]
    public void Erratum_an_unknown_context_base_is_refused()
    {
        OneFormatInvalid(Instance(facts: [Fact("t:Cash", "CY_START", 10.00m)]));
    }

    [Theory]
    [InlineData(XbrlContextBases.PriorEnd)]
    [InlineData(XbrlContextBases.Prior)]
    public void Erratum_a_prior_context_without_a_prior_year_is_refused(string context)
    {
        OneFormatInvalid(Instance(prior: null, facts: [Fact("t:Cash", XbrlContextBases.CurrentEnd, 10.00m), Fact("t:Cash", context, 5.00m)]));

        // The same fact with a prior year is fine: the check is about the missing year, not the context.
        Assert.Empty(XbrlInstanceWriter.Check(Instance(prior: Year2025, facts: [Fact("t:Cash", XbrlContextBases.CurrentEnd, 10.00m), Fact("t:Cash", context, 5.00m)])));
    }

    [Theory]
    [InlineData("10.005")]
    [InlineData("-0.001")]
    [InlineData("0.009")]
    public void Erratum_an_amount_with_more_than_two_decimals_is_refused_not_rounded(string amount)
    {
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);

        var error = OneFormatInvalid(Instance(facts: [Fact("t:Cash", XbrlContextBases.CurrentEnd, value)]));

        AssertError(error, AnnualReportErrors.FormatInvalid, "definition", "format-valid", ("element", "t:Cash"));
        Assert.Throws<ArgumentOutOfRangeException>(() => XbrlInstanceWriter.Amount(value));
    }

    [Theory]
    [InlineData("10.5", "10.50")]
    [InlineData("-3", "-3.00")]
    [InlineData("1234567.89", "1234567.89")]
    [InlineData("-0.00", "0.00")]
    public void Erratum_amount_writes_two_decimals_for_amounts_at_currency_precision(string amount, string written)
    {
        Assert.Equal(written, XbrlInstanceWriter.Amount(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Erratum_every_problem_of_the_instance_is_reported_not_only_the_first()
    {
        var instance = Instance(
            [T, new XbrlNamespace("xbrli", "http://example.test/other")],
            prior: null,
            facts: [Fact("u:Cash", XbrlContextBases.CurrentEnd, 10.00m), Fact("t:Cash", XbrlContextBases.Prior, 1.00m), Fact("t:Profit", XbrlContextBases.Current, 0.125m)]);

        var errors = XbrlInstanceWriter.Check(instance);

        Assert.Equal(4, errors.Count);
        Assert.All(errors, e => AssertError(e, AnnualReportErrors.FormatInvalid, "definition", "format-valid"));
        Assert.Contains(errors, e => Arg(e, "prefix") == "xbrli");
        Assert.Contains(errors, e => Arg(e, "element") == "u:Cash");
        Assert.Contains(errors, e => Arg(e, "element") == "t:Profit");
        Assert.Equal(4, Assert.Throws<XbrlInstanceException>(() => XbrlInstanceWriter.Write(instance)).Errors.Count);
    }

    [Fact]
    public async Task Erratum_the_read_reports_a_format_that_builds_an_invalid_instance_with_no_file()
    {
        // The test format declares xbrli itself, so the core writer refuses inside the format; the read must not fail.
        var kernel = Givens(new ArSetup(new ArModuleOptions { ExtraNamespace = new XbrlNamespace("xbrli", "http://example.test/other") }));

        var preview = await Ar1(kernel);

        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors);
        AssertError(error, AnnualReportErrors.FormatInvalid, "definition", "format-valid", ("prefix", "xbrli"));

        // The statements are still there: only the file is missing.
        Assert.Equal(2940.00m, Current(preview, "CASH"));
        Assert.Equal(Expected(Ar1Current), CurrentText(preview));
    }
}
