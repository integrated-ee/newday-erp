using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using NewDay.Modules.Reporting;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md E14 (#822): the Estonian file is in euros, so a company that keeps its books in another
/// currency gets its statements and a typed refusal, never a file that calls its amounts euros. EE17 and EE18; EE17's file
/// route is in <see cref="EeAnnualReportRouteTests"/>.
/// </summary>
public sealed class EeAnnualReportCurrencyTests
{
    public const string CurrencyNotEur = "localization.ee.annual-report-currency-not-eur";

    /// <summary>EE17's company: the EE pack, books in SEK, and share capital, a cash sale and office costs.</summary>
    internal static InMemoryKernel SwedishBooks(bool asShipped = false, CommandContext? context = null)
    {
        var kernel = NewCompany(asShipped: asShipped, context: context, baseCurrency: "SEK");
        RunIn(
            kernel,
            context ?? TestContexts.Default,
            new PostJournal(Id(), D(1, 12), "Share capital", [new("1020", 2500.00m), new("2800", -2500.00m)]),
            new PostJournal(Id(), D(3, 10), "Cash sale", [new("1020", 1000.00m), new("3000", -1000.00m)]),
            new PostJournal(Id(), D(10, 1), "Office costs", [new("4100", 200.00m), new("1020", -200.00m)]));
        return kernel;
    }

    /// <summary>EE17's error, with everything the spec says about it.</summary>
    internal static void AssertCurrencyNotEur(TypedError error, string currency)
    {
        Assert.Equal((CurrencyNotEur, "baseCurrency", "base-currency-eur"), (error.Code, error.Field, error.Rule));
        Assert.Equal([$"currency={currency}"], (error.Args ?? new Dictionary<string, string>()).Select(a => $"{a.Key}={a.Value}"));
        Assert.Null(error.Suggestion);
    }

    [Fact]
    public async Task EE17_a_company_with_books_in_kronor_has_its_statements_but_no_file()
    {
        // [SCENARIO] EE17, the read: the statements in kronor, one error, no file.
        var preview = await Report(SwedishBooks());

        AssertColumn(preview, new Dictionary<string, decimal> { ["CASH"] = 3300.00m, ["ISSUED_CAPITAL"] = 2500.00m, ["REVENUE"] = 1000.00m, ["OTHER_OPEX"] = -200.00m });
        Assert.Equal((3300.00m, 800.00m), (Current(preview, "ASSETS"), Current(preview, "PROFIT")));
        AssertCurrencyNotEur(Assert.Single(preview.Errors), "SEK");
        Assert.Null(preview.File);
    }

    [Fact]
    public void EE17_the_filing_is_refused_in_simulate_and_execute_and_writes_nothing()
    {
        // [SCENARIO] EE17, annual-report.record-filing: the same refusal, whatever hash the person sends (K3).
        var kernel = SwedishBooks();
        var logged = kernel.Log.Count;
        var filing = CommandPlan.Of(new RecordAnnualReportFiling(Id(), Definition, Y2026, Today, "sha256:" + new string('0', 64)));

        var simulated = kernel.Simulate(TestContexts.SignedInNow, filing);
        var executed = kernel.Execute(TestContexts.SignedInNow, filing);

        Assert.False(executed.Committed);
        AssertCurrencyNotEur(Assert.Single(simulated.Errors), "SEK");
        Assert.Equal(KernelJson.Canonical(simulated.Errors), KernelJson.Canonical(executed.Errors));
        Assert.Equal(logged, kernel.Log.Count);
    }

    [Theory]
    [InlineData("SEK")]
    [InlineData("USD")]
    public async Task EE18_every_currency_but_the_euro_is_refused_by_the_format_itself(string currency)
    {
        // [SCENARIO] EE18, the currency alone. The same input in EUR has no error, so the currency is what refuses.
        var definition = await OfferedDefinition();
        var format = new EstonianAnnualReportFormat(TestPortal);

        Assert.Empty(Codes(format.Write(Input(definition, Ee2Mapped, currency: "EUR")).Errors));
        var refused = format.Write(Input(definition, Ee2Mapped, currency: currency));

        AssertCurrencyNotEur(Assert.Single(refused.Errors), currency);
        Assert.Null(refused.File);
    }

    [Fact]
    public async Task EE18_the_currency_is_reported_with_every_other_error_that_applies()
    {
        // [SCENARIO] EE18: no registry code, a year before the taxonomy, and SEK.
        var year = new AnnualReportYear(new DateOnly(2024, 1, 1), new DateOnly(2024, 12, 31));

        var result = new EstonianAnnualReportFormat(TestPortal).Write(Input(await OfferedDefinition(), Ee2Mapped, registryCode: null, year: year, currency: "SEK"));

        Assert.Equal([CurrencyNotEur, EeAnnualReportTests.RegistryCodeRequired, EeAnnualReportTests.YearBeforeTaxonomy], Codes(result.Errors));
        AssertCurrencyNotEur(Assert.Single(result.Errors, e => e.Code == CurrencyNotEur), "SEK");
        Assert.Null(result.File);
    }

    [Fact]
    public void E14_the_refusal_has_the_specs_texts_in_english_and_estonian() =>
        AssertTexts(
            CurrencyNotEur,
            "The annual report file is in euros, but the company keeps its books in {currency}.",
            "Majandusaasta aruande fail on eurodes, kuid ettevõtte arvestusvaluuta on {currency}.",
            "Convert the figures to euros and enter them by hand in the e-Business Register's portal.",
            "Arvuta arvud eurodesse ümber ja sisesta need käsitsi e-äriregistri portaalis.");

    /// <summary>Asserts the texts and next steps declared on the Estonian pack's constant for <paramref name="code"/>.</summary>
    internal static void AssertTexts(string code, string en, string et, string nextStepEn, string nextStepEt)
    {
        var constant = Assert.Single(
            typeof(EstonianLocalizationModule).Assembly.GetTypes().SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)),
            f => f is { IsLiteral: true } && f.FieldType == typeof(string) && (string?)f.GetRawConstantValue() == code);
        var texts = constant.GetCustomAttributes<TextAttribute>(false).ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);
        var steps = constant.GetCustomAttributes<NextStepAttribute>(false).ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);
        Assert.Equal((en, et), (texts["en"], texts["et"]));
        Assert.Equal((nextStepEn, nextStepEt), (steps["en"], steps["et"]));
    }
}
