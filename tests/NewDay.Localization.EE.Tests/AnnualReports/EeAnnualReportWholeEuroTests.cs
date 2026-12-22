using System.Globalization;
using System.Xml.Linq;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Reporting;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md E17 (#822): the file has whole euros, stated with <c>decimals="0"</c>, that still add up; the
/// statements stay in cents. EE23-EE25 with every figure written out by hand, and EE27 over random amounts.
/// NewDay.Conformance.EE.Tests validates EE23's and EE24's files with Arelle (EE26).
/// </summary>
public sealed class EeAnnualReportWholeEuroTests
{
    /// <summary>
    /// Asserts that these are all the facts of a file, in its order, and that each is stated to the euro. A null is an amount
    /// the file does not have: a zero on a line that is not required, or no such column.
    /// </summary>
    internal static void AssertFacts(string xml, params (string Line, int? Current, int? Prior)[] lines)
    {
        var expected = lines.SelectMany(l =>
        {
            var row = EeAnnualReportTable.Row(l.Line);
            var (now, before) = row.Statement == "BS" ? ("CY_END", "PY_END") : ("CY", "PY");
            return new[] { (Context: now, Amount: l.Current), (Context: before, Amount: l.Prior) }
                .Where(f => f.Amount is not null)
                .Select(f => string.Create(CultureInfo.InvariantCulture, $"et-gaap:{row.Element}@{f.Context}={f.Amount}"));
        });
        Assert.Equal(string.Join(Environment.NewLine, expected), string.Join(Environment.NewLine, Facts(xml)));
        Assert.All(XDocument.Parse(xml).Root!.Elements().Where(e => e.Name.NamespaceName == Namespace), f => Assert.Equal("0", (string?)f.Attribute("decimals")));
    }

    [Fact]
    public async Task EE23_the_statements_stay_in_cents_and_the_file_has_whole_euros_that_add_up()
    {
        // [SCENARIO] EE23, the table of E17. Rounding each amount by itself would give 900 + 2140 for assets of 3041.
        var preview = await Report(WithCents());

        Assert.Empty(Codes(preview.Errors));
        AssertColumn(preview, CentsMapped);
        Assert.Equal((3040.50m, 3040.50m, 320.05m), (Current(preview, "ASSETS"), Current(preview, "LIAB_EQUITY"), Current(preview, "PROFIT")));
        AssertFacts(
            preview.File!.Content,
            ("CASH", 1520, null),
            ("ST_RECEIVABLES", 620, null),
            ("CURRENT_ASSETS", 2140, null),
            ("PPE", 901, null),
            ("NONCURRENT_ASSETS", 901, null),
            ("ASSETS", 3041, null),
            ("ST_PAYABLES", 221, null),
            ("CURRENT_LIABILITIES", 221, null),
            ("LIABILITIES", 221, null),
            ("ISSUED_CAPITAL", 2500, null),
            ("YEAR_RESULT", 320, null),
            ("EQUITY", 2820, null),
            ("LIAB_EQUITY", 3041, null),
            ("REVENUE", 500, null),
            ("MATERIALS", -100, null),
            ("OTHER_OPEX", -80, null), // lost as much as MATERIALS, which comes first
            ("OPERATING_PROFIT", 320, null),
            ("PROFIT_BEFORE_TAX", 320, null), // and no fact for OTHER_FINANCE: -0.35 is 0 in the file
            ("PROFIT", 320, null));
    }

    [Fact]
    public async Task EE24_each_column_is_rounded_by_itself_so_the_prior_one_is_last_years_file()
    {
        // [SCENARIO] EE24: 900.45 is 901 in the 2026 file and 900 in the 2027 one.
        var preview = await Report(WithCents2027(), Y2027, new DateOnly(2028, 3, 15));

        Assert.Empty(Codes(preview.Errors));
        AssertColumn(preview, CentsMapped, prior: true);
        AssertColumn(preview, new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["CASH"] = 1530.40m,
            ["ST_RECEIVABLES"] = 620.25m,
            ["PPE"] = 900.45m,
            ["ST_PAYABLES"] = 220.45m,
            ["ISSUED_CAPITAL"] = 2500.00m,
            ["RETAINED"] = 320.05m,
            ["REVENUE"] = 10.60m,
        });
        AssertFacts(
            preview.File!.Content,
            ("CASH", 1531, 1520),
            ("ST_RECEIVABLES", 620, 620),
            ("CURRENT_ASSETS", 2151, 2140),
            ("PPE", 900, 901),
            ("NONCURRENT_ASSETS", 900, 901),
            ("ASSETS", 3051, 3041),
            ("ST_PAYABLES", 220, 221),
            ("CURRENT_LIABILITIES", 220, 221),
            ("LIABILITIES", 220, 221),
            ("ISSUED_CAPITAL", 2500, 2500),
            ("RETAINED", 320, null),
            ("YEAR_RESULT", 11, 320),
            ("EQUITY", 2831, 2820),
            ("LIAB_EQUITY", 3051, 3041),
            ("REVENUE", 11, 500),
            ("MATERIALS", null, -100),
            ("OTHER_OPEX", null, -80),
            ("OPERATING_PROFIT", 11, 320),
            ("PROFIT_BEFORE_TAX", 11, 320),
            ("PROFIT", 11, 320));
    }

    [Fact]
    public async Task EE25_a_loss_of_a_few_cents_is_a_zero_and_the_share_capital_stays_whole()
    {
        // [SCENARIO] EE25(a): the profit is required, so it is written, as 0 and not as -0.
        var kernel = NewCompany();
        Run(
            kernel,
            Entry(D(1, 12), "CAP-1", new("1020", 2500.00m), new("2800", -2500.00m)),
            Entry(D(12, 31), "FEE-1", new("4500", 0.20m), new("1020", -0.20m)));

        AssertFacts(
            (await Report(kernel)).File!.Content,
            ("CASH", 2500, null),
            ("CURRENT_ASSETS", 2500, null),
            ("ASSETS", 2500, null),
            ("ISSUED_CAPITAL", 2500, null),
            ("EQUITY", 2500, null),
            ("LIAB_EQUITY", 2500, null),
            ("PROFIT", 0, null));
    }

    [Fact]
    public async Task EE25_a_company_with_nothing_posted_has_the_three_required_zeros()
    {
        // [SCENARIO] EE25(b).
        AssertFacts((await Report(NewCompany())).File!.Content, ("ASSETS", 0, null), ("LIAB_EQUITY", 0, null), ("PROFIT", 0, null));
    }

    [Fact]
    public async Task EE25_half_a_euro_is_rounded_away_from_zero()
    {
        // [SCENARIO] EE25(c): -3.50 on every line.
        var kernel = NewCompany();
        Run(kernel, Entry(D(10, 1), "OFF-1", new("4100", 3.50m), new("1020", -3.50m)));

        AssertFacts(
            (await Report(kernel)).File!.Content,
            ("CASH", -4, null),
            ("CURRENT_ASSETS", -4, null),
            ("ASSETS", -4, null),
            ("YEAR_RESULT", -4, null),
            ("EQUITY", -4, null),
            ("LIAB_EQUITY", -4, null),
            ("OTHER_OPEX", -4, null),
            ("OPERATING_PROFIT", -4, null),
            ("PROFIT_BEFORE_TAX", -4, null),
            ("PROFIT", -4, null));
    }

    [Fact]
    public async Task EE25_a_report_whose_result_does_not_match_gets_the_reads_error_not_a_failure_of_the_format()
    {
        // [SCENARIO] EE25(d): YEAR_RESULT 3720.00 and PROFIT 1220.00, so the euros to share out are far more than the lines.
        var kernel = Givens();
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput("2800", "YEAR_RESULT")]));

        var preview = await Report(kernel);

        Assert.Equal((3720.00m, 1220.00m), (Current(preview, "YEAR_RESULT"), Current(preview, "PROFIT")));
        var error = Assert.Single(preview.Errors);
        Assert.Equal((AnnualReportErrors.CheckFailed, "result-matches", "current"), (error.Code, Arg(error, "check"), Arg(error, "column")));
        Assert.Null(preview.File);
    }

    /// <summary>Amounts in cents. Whole ones, halves and equal cents are frequent, for the ties and for what must not change.</summary>
    private static readonly Gen<decimal> Amount = Gen.Select(
        Gen.Int[-3000, 3000],
        Gen.Frequency((4, Gen.OneOf(0, 0, 25, 50, 75)), (3, Gen.Int[0, 99])),
        (euros, cents) => euros + (cents / 100m));

    /// <summary>A column's mapped lines, some of them zero; RETAINED makes the balance sheet balance.</summary>
    private static readonly Gen<IReadOnlyDictionary<string, decimal>> Column =
        Gen.Frequency((1, Gen.Const(0m)), (2, Amount)).Array[EeAnnualReportTable.Mapped.Count].Select(amounts =>
        {
            var mapped = EeAnnualReportTable.Mapped.Select((row, i) => (row.Code, Amount: amounts[i])).ToDictionary(x => x.Code, x => x.Amount, StringComparer.Ordinal);
            var totals = EeAnnualReportTable.Amounts(mapped);
            mapped["RETAINED"] += totals["ASSETS"] - totals["LIAB_EQUITY"];
            return (IReadOnlyDictionary<string, decimal>)mapped;
        });

    [Fact]
    public async Task EE27_in_whole_euros_every_total_still_adds_up_and_no_figure_moves_by_a_euro()
    {
        // [INVARIANT] E17 "What holds in the file", for both columns, given straight to the format.
        var definition = await OfferedDefinition();
        var format = new EstonianAnnualReportFormat(TestPortal);
        Gen.Select(Column, Column, Column).Sample(
            (current, prior, other) =>
            {
                var file = Write(current, prior);

                AssertWhole(current, FileColumn(file, prior: false));
                AssertWhole(prior, FileColumn(file, prior: true));

                // A column does not depend on the other one, and the same input gives the same bytes.
                Assert.Equal(FileColumn(file, prior: false), FileColumn(Write(current, other), prior: false));
                Assert.Equal(FileColumn(file, prior: false), FileColumn(Write(current, null), prior: false));
                Assert.Equal(FileColumn(file, prior: true), FileColumn(Write(other, prior), prior: true));
                Assert.Equal(file, Write(current, prior));
            },
            iter: 200);

        string Write(IReadOnlyDictionary<string, decimal> current, IReadOnlyDictionary<string, decimal>? prior)
        {
            var result = format.Write(Input(definition, current, prior));
            Assert.Empty(Codes(result.Errors));
            return result.File!.Content;
        }
    }

    private static void AssertWhole(IReadOnlyDictionary<string, decimal> mapped, IReadOnlyDictionary<string, decimal> file)
    {
        var exact = EeAnnualReportTable.Amounts(mapped);
        foreach (var row in EeAnnualReportTable.Rows)
        {
            Assert.True(Math.Abs(file[row.Code] - exact[row.Code]) < 1m, $"{row.Code}: {exact[row.Code]} is {file[row.Code]} in the file.");
            Assert.True(exact[row.Code] != Math.Floor(exact[row.Code]) || file[row.Code] == exact[row.Code], $"{row.Code}: {exact[row.Code]} has no cents and is {file[row.Code]} in the file.");
            Assert.True(row.Operands.Count == 0 || row.Operands.Sum(o => file[o]) == file[row.Code], $"{row.Code}: {file[row.Code]} is not the sum of its lines in the file, {row.Operands.Sum(o => file[o])}.");
        }

        Assert.Equal(Math.Round(exact["ASSETS"], 0, MidpointRounding.AwayFromZero), file["ASSETS"]);
        Assert.Equal(file["ASSETS"], file["LIAB_EQUITY"]);
        Assert.Equal(file["YEAR_RESULT"], file["PROFIT"]);
        // Which line gets the missing euros: E17's rule, calculated by the tests themselves.
        Assert.Equal(EeAnnualReportTable.WholeEuros(exact).Select(a => $"{a.Key} {a.Value:0}").Order(StringComparer.Ordinal), file.Select(a => $"{a.Key} {a.Value:0}").Order(StringComparer.Ordinal));
    }

    /// <summary>Every line's amount in a column of the file, zero where the file has no fact; each must be written as a whole number.</summary>
    private static Dictionary<string, decimal> FileColumn(string xml, bool prior)
    {
        var facts = Facts(xml).Select(f => f.Split('@', '=')).ToDictionary(f => (Element: f[0], Context: f[1]), f => f[2]);
        return EeAnnualReportTable.Rows.ToDictionary(
            row => row.Code,
            row =>
            {
                var context = (row.Statement == "BS", prior) switch { (true, false) => "CY_END", (true, true) => "PY_END", (false, false) => "CY", _ => "PY" };
                if (!facts.TryGetValue(("et-gaap:" + row.Element, context), out var value))
                {
                    Assert.False(row.Required, $"{row.Code} is required and has no fact.");
                    return 0m;
                }

                Assert.Matches("^(0|-?[1-9][0-9]*)$", value);
                Assert.True(value != "0" || row.Required, $"{row.Code} is zero and not required, so it has no fact.");
                return decimal.Parse(value, CultureInfo.InvariantCulture);
            },
            StringComparer.Ordinal);
    }
}
