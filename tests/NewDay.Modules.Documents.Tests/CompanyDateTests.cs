using System.Text;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec company-time-zone section 7 (#316), documents part (Z34–Z38): a timestamp printed with the <c>date</c> filter is
/// the date in the company's zone (<c>CompanyTime.Today</c>), the UTC date without a zone; dates (<see cref="DateOnly"/>)
/// print as they are in every zone. The engine gets the zone in <see cref="RenderSettings.TimeZone"/>; the render worker
/// and the preview fill it from the company.
/// </summary>
public sealed class CompanyDateTests
{
    /// <summary>22:30 UTC on 9 Nov 2026: already 00:30 on 10 Nov in Tallinn (UTC+2 in winter).</summary>
    private static readonly DateTimeOffset LateEvening = new(2026, 11, 9, 22, 30, 0, TimeSpan.Zero);

    /// <summary>05:30 UTC on 10 Nov 2026: still 21:30 on 9 Nov in Los Angeles.</summary>
    private static readonly DateTimeOffset EarlyMorning = new(2026, 11, 10, 5, 30, 0, TimeSpan.Zero);

    private const string Tallinn = "Europe/Tallinn";

    private const string DatesBody =
        "<p>printed {{ render.time | date }}</p><p>dated {{ document.document_date | date }}</p><p>due {{ document.due_date | date }}</p>";

    private static readonly TemplateContent Dates = new(DatesBody);

    private static string Render(DateTimeOffset at, string? zone, string language = DocumentLanguages.En) =>
        Text(RenderOk(Dates, V1Model(), new RenderSettings(language, at, false, null, zone)).Html);

    // --- Z34: the date filter on render.time ---------------------------------------------------------------------

    [Fact]
    public void Z34_a_render_time_after_midnight_in_Tallinn_prints_the_Tallinn_date()
    {
        // [SCENARIO] Z34: 22:30 UTC on 9 Nov is 10 Nov in Tallinn; the UTC date (9 Nov) is what the engine printed before #316.
        Assert.Contains("printed 10 Nov 2026", Render(LateEvening, Tallinn), StringComparison.Ordinal);
        Assert.Contains("printed 10.11.2026", Render(LateEvening, Tallinn, DocumentLanguages.Et), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Mars/Olympus")]
    [InlineData("UTC")]
    public void Z34_without_a_known_zone_or_in_UTC_the_render_time_prints_the_UTC_date(string? zone)
    {
        // [SCENARIO] Z34, open question 4: no zone, a blank or an unknown one -> the UTC date, never the machine's zone.
        var text = Render(LateEvening, zone);

        Assert.Contains("printed 9 Nov 2026", text, StringComparison.Ordinal);
        Assert.DoesNotContain("10 Nov 2026", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Z34_west_of_UTC_the_render_time_prints_the_earlier_local_date()
    {
        // [SCENARIO] Z34: 05:30 UTC on 10 Nov is 21:30 on 9 Nov in Los Angeles; proves the zone, not a fixed "+1 day".
        Assert.Contains("printed 9 Nov 2026", Render(EarlyMorning, "America/Los_Angeles"), StringComparison.Ordinal);
        Assert.Contains("printed 10 Nov 2026", Render(EarlyMorning, null), StringComparison.Ordinal);
        Assert.Contains("printed 10 Nov 2026", Render(EarlyMorning, Tallinn), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-06-30T20:59:00Z", "30 Jun 2026")] // 23:59 in Tallinn (UTC+3 in summer)
    [InlineData("2026-06-30T21:00:00Z", "1 Jul 2026")] // midnight in summer is 21:00 UTC, not 22:00
    [InlineData("2026-11-09T21:59:00Z", "9 Nov 2026")] // 23:59 in winter
    [InlineData("2026-11-09T22:00:00Z", "10 Nov 2026")]
    [InlineData("2026-12-31T22:30:00Z", "1 Jan 2027")] // the year end
    [InlineData("2028-02-28T22:30:00Z", "29 Feb 2028")] // a leap day
    public void Z34_summer_time_the_year_end_and_29_February_follow_the_Tallinn_offset(string utc, string expected)
    {
        var at = DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Contains("printed " + expected, Render(at, Tallinn), StringComparison.Ordinal);
    }

    [Fact]
    public void Z34_the_zone_moves_only_the_render_time_line_of_the_page()
    {
        // Same model, same instant, two zones: everything but the printed date is identical.
        var utc = RenderOk(Dates, V1Model(), new RenderSettings(DocumentLanguages.En, LateEvening, false, null, null)).Html;
        var tallinn = RenderOk(Dates, V1Model(), new RenderSettings(DocumentLanguages.En, LateEvening, false, null, Tallinn)).Html;

        Assert.NotEqual(utc, tallinn);
        Assert.Equal(utc.Replace("printed 9 Nov 2026", "printed 10 Nov 2026", StringComparison.Ordinal), tallinn);
    }

    // --- Z35: dates are never shifted ----------------------------------------------------------------------------

    [Theory]
    [InlineData(Tallinn)]
    [InlineData("America/Los_Angeles")]
    [InlineData("America/New_York")]
    [InlineData("Pacific/Kiritimati")] // UTC+14
    [InlineData("Etc/GMT+12")] // UTC-12
    [InlineData(null)]
    public void Z35_document_dates_print_as_they_are_in_every_zone(string? zone)
    {
        // [SCENARIO] Z35: DateOnly values reach Liquid as midnight UTC; converting them to a zone west of UTC would
        // print the day before (4 Nov, 18 Nov). They must print as stored in every zone.
        var text = Render(LateEvening, zone);

        Assert.Contains("dated 5 Nov 2026", text, StringComparison.Ordinal);
        Assert.Contains("due 19 Nov 2026", text, StringComparison.Ordinal);
        var et = Render(LateEvening, zone, DocumentLanguages.Et);
        Assert.Contains("dated 05.11.2026", et, StringComparison.Ordinal);
        Assert.Contains("due 19.11.2026", et, StringComparison.Ordinal);
    }

    // --- Property ------------------------------------------------------------------------------------------------

    private static readonly string?[] Zones =
    [
        null, "", "Mars/Olympus", "UTC", Tallinn, "Europe/Helsinki", "Europe/Lisbon", "America/Los_Angeles", "America/St_Johns",
        "Asia/Kolkata", "Asia/Kathmandu", "Australia/Lord_Howe", "Pacific/Auckland", "Pacific/Kiritimati", "Etc/GMT+12", "Etc/GMT-2",
    ];

    [Fact]
    public void Property_the_date_filter_prints_CompanyTime_Today_of_the_render_time_and_never_moves_a_date()
    {
        // [INVARIANT] Section 7: for every instant (2000-2040, minute resolution) and zone (valid, missing, unknown), the
        // printed render time is CompanyTime.Today(instant, zone) and the document dates are the model's dates.
        var minutes = (long)(new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero) - new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalMinutes;
        Gen.Select(Gen.Long[0, minutes], Gen.Int[0, Zones.Length - 1], Gen.Int[0, 3650], Gen.Bool).Sample((minute, zoneIndex, documentDay, english) =>
        {
            var at = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(minute);
            var zone = Zones[zoneIndex];
            var language = english ? DocumentLanguages.En : DocumentLanguages.Et;
            var documentDate = new DateOnly(2020, 1, 1).AddDays(documentDay);
            var model = V1Model() with { DocumentDate = documentDate, DueDate = documentDate.AddDays(14) };

            var text = Text(RenderOk(Dates, model, new RenderSettings(language, at, false, null, zone)).Html);

            Assert.Contains("printed " + DocumentFormatting.Date(CompanyTime.Today(at, zone), language) + " ", text + " ", StringComparison.Ordinal);
            Assert.Contains("dated " + DocumentFormatting.Date(documentDate, language) + " ", text + " ", StringComparison.Ordinal);
            Assert.Contains("due " + DocumentFormatting.Date(documentDate.AddDays(14), language), text, StringComparison.Ordinal);
        }, iter: 300);
    }

    // --- Z36: the render worker ------------------------------------------------------------------------------------

    /// <summary>
    /// A kernel at <paramref name="clock"/> with the company (its zone from <paramref name="company"/>; or, when
    /// <paramref name="company"/> is null, the company as stored before #225, without a zone), the pack, customer C, the
    /// profile and the company template <c>inv-dates</c> (et) printing the render time and the document's dates.
    /// </summary>
    private static InMemoryKernel KernelWith(TimeProvider clock, CreateCompany? company, bool activate = true)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        if (company is null)
        {
            kernel.Seed(
                FinanceStreams.Company(Company),
                new CompanyCreated(Company.Value, CompanyName, CompanyRegNo, "EUR", 2, "EE", new DateOnly(2026, 1, 1)));
            Given(kernel, new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)));
        }
        else
        {
            Given(kernel, company);
        }

        Given(kernel, ApplyPack(), NewCustomer(), Profile(), Template("inv-dates", DatesBody, DocumentLanguages.Et));
        if (activate)
        {
            Given(kernel, new ActivateTemplateVersion(Id(), "inv-dates", 1));
        }

        return kernel;
    }

    private static async Task<string> RenderedTextAsync(InMemoryKernel kernel)
    {
        var rig = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        var outcome = await rig.Worker.HandleAsync(posted, Ct);

        Assert.Equal(RenderOutcomeKind.Rendered, outcome.Kind);
        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-dates", 1, DocumentLanguages.Et), outcome.Rendered!.Template);
        return Text(Assert.Single(rig.Pdf.Calls).Html);
    }

    [Fact]
    public async Task Z36_an_invoice_posted_after_midnight_in_Tallinn_prints_the_Tallinn_date()
    {
        // [SCENARIO] Z36: the demo company (EE -> Europe/Tallinn by the pack's default) posts SI-1 (dated 5 Nov) at
        // 22:30 UTC on 9 Nov; the render time is the posting's commit time, printed as 10 Nov in Tallinn.
        var kernel = KernelWith(new TestClock(LateEvening), NewCompany());
        Assert.Equal(Tallinn, kernel.State<CompanyState>(FinanceStreams.Company(Company))!.TimeZone);
        Given(kernel, V1Invoice());

        var text = await RenderedTextAsync(kernel);

        Assert.Contains("printed 10.11.2026", text, StringComparison.Ordinal);
        Assert.Contains("dated 05.11.2026", text, StringComparison.Ordinal);
        Assert.Contains("due 19.11.2026", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Z36_a_company_without_a_zone_prints_the_UTC_date()
    {
        // [SCENARIO] Z36 / Z31's documents twin: a company stored before #225 has no zone -> the UTC date (9 Nov).
        var kernel = KernelWith(new TestClock(LateEvening), null);
        Assert.Null(kernel.State<CompanyState>(FinanceStreams.Company(Company))!.TimeZone);
        Given(kernel, V1Invoice());

        var text = await RenderedTextAsync(kernel);

        Assert.Contains("printed 09.11.2026", text, StringComparison.Ordinal);
        Assert.Contains("dated 05.11.2026", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Z36_the_worker_uses_the_companys_own_zone_not_a_fixed_one()
    {
        // A company created in Los Angeles posting at 05:30 UTC on 10 Nov prints 9 Nov (the UTC date would be 10 Nov).
        var kernel = KernelWith(new TestClock(EarlyMorning), NewCompany() with { TimeZone = "America/Los_Angeles" });
        Given(kernel, V1Invoice());

        var text = await RenderedTextAsync(kernel);

        Assert.Contains("printed 09.11.2026", text, StringComparison.Ordinal);
        Assert.Contains("dated 05.11.2026", text, StringComparison.Ordinal);
    }

    // --- Z37, Z38: preview -----------------------------------------------------------------------------------------

    private static async Task<string> PreviewTextAsync(InMemoryKernel kernel, DateTimeOffset? renderTime = null)
    {
        var rig = new WorkerRig(kernel);

        var preview = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html, "inv-dates", null, renderTime), Ct);

        Assert.Empty(preview.Errors);
        return Text(Encoding.UTF8.GetString(preview.Content!));
    }

    [Fact]
    public async Task Z37_a_preview_of_a_never_rendered_document_west_of_UTC_prints_its_own_day()
    {
        // [SCENARIO] Z37: posted at 14:00 UTC on 5 Nov (09:00 in New York), never rendered; the preview's fallback
        // render time must print 5 Nov. A fallback of "the document date at midnight UTC" read in New York is 4 Nov.
        var kernel = KernelWith(new TestClock(new DateTimeOffset(2026, 11, 5, 14, 0, 0, TimeSpan.Zero)), NewCompany() with { TimeZone = "America/New_York" }, activate: false);
        Given(kernel, V1Invoice());

        var text = await PreviewTextAsync(kernel);

        Assert.Contains("printed 05.11.2026", text, StringComparison.Ordinal);
        Assert.Contains("dated 05.11.2026", text, StringComparison.Ordinal);
        Assert.Contains("due 19.11.2026", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Z38_a_preview_with_a_render_time_prints_its_date_in_the_company_zone()
    {
        // [SCENARIO] Z38: the demo company (Tallinn); a preview asked for 22:30 UTC on 9 Nov prints 10 Nov.
        var kernel = KernelWith(new TestClock(new DateTimeOffset(2026, 11, 5, 14, 0, 0, TimeSpan.Zero)), NewCompany(), activate: false);
        Given(kernel, V1Invoice());

        var text = await PreviewTextAsync(kernel, LateEvening);

        Assert.Contains("printed 10.11.2026", text, StringComparison.Ordinal);
        Assert.Contains("dated 05.11.2026", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Z38_a_preview_for_a_company_without_a_zone_prints_the_UTC_date()
    {
        var kernel = KernelWith(new TestClock(new DateTimeOffset(2026, 11, 5, 14, 0, 0, TimeSpan.Zero)), null, activate: false);
        Given(kernel, V1Invoice());

        var text = await PreviewTextAsync(kernel, LateEvening);

        Assert.Contains("printed 09.11.2026", text, StringComparison.Ordinal);
    }

    // --- Z41: a rendered version records its zone ------------------------------------------------------------------

    [Theory]
    [InlineData(true, Tallinn)]
    [InlineData(false, "UTC")]
    public async Task Z41_a_rendered_version_records_the_zone_it_was_rendered_in(bool withZone, string expected)
    {
        // [SCENARIO] Z41: documents.document-rendered carries the zone (UTC for a company without one), like HtmlSha256 a
        // fact of the render.
        var kernel = KernelWith(new TestClock(LateEvening), withZone ? NewCompany() : null);
        Given(kernel, V1Invoice());
        var rig = new WorkerRig(kernel);

        var outcome = await rig.Worker.HandleAsync(LoggedEvent<SalesInvoicePosted>(kernel), Ct);

        Assert.Equal(expected, outcome.Rendered!.TimeZone);
        Assert.Equal(expected, ((DocumentRendered)Assert.Single(kernel.Log, e => e.Event is DocumentRendered).Event).TimeZone);
        Assert.Equal(expected, kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Rendered!.TimeZone);
    }

    [Fact]
    public async Task Z41_a_preview_of_a_rendered_version_prints_what_was_stored_after_a_zone_change()
    {
        // [SCENARIO] Z41: SI-1 rendered in Tallinn at 22:30 UTC on 9 Nov prints 10.11; the company then moves to Los
        // Angeles (14:30 on 9 Nov there). A preview of the stored version uses the recorded zone and still prints 10.11.
        var kernel = KernelWith(new TestClock(LateEvening), NewCompany());
        Given(kernel, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.Worker.HandleAsync(LoggedEvent<SalesInvoicePosted>(kernel), Ct);
        Assert.Contains("printed 10.11.2026", Text(Assert.Single(rig.Pdf.Calls).Html), StringComparison.Ordinal);

        Given(kernel, new SetCompanyTimeZone(Id(), "America/Los_Angeles"));
        var preview = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html), Ct);

        Assert.Empty(preview.Errors);
        var text = Text(Encoding.UTF8.GetString(preview.Content!));
        Assert.Contains("printed 10.11.2026", text, StringComparison.Ordinal);
        Assert.DoesNotContain("09.11.2026", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Z41_a_preview_of_a_never_rendered_document_uses_the_companys_current_zone()
    {
        // Nothing was recorded yet, so the company's zone now applies: after the move to Los Angeles, 22:30 UTC on 9 Nov
        // prints 09.11.
        var kernel = KernelWith(new TestClock(LateEvening), NewCompany(), activate: false);
        Given(kernel, V1Invoice(), new SetCompanyTimeZone(Id(), "America/Los_Angeles"));

        var text = await PreviewTextAsync(kernel, LateEvening);

        Assert.Contains("printed 09.11.2026", text, StringComparison.Ordinal);
    }

    // --- Z42: no timestamps in a document's data contract --------------------------------------------------------

    /// <summary>A toy document model with a timestamp, a date and a nested timestamp (spec Z42).</summary>
    public sealed record ToyModel(string Number, DateTimeOffset IssuedAt, DateOnly IssueDate, ToyLine Line, IReadOnlyList<ToyLine> Lines);

    /// <summary>A toy line with a timestamp.</summary>
    public sealed record ToyLine(string Description, DateTimeOffset At);

    private static IReadOnlyList<TypedError> Check(string source) =>
        TemplateContractCheck.Run(Fluid.FluidParserExtensions.Parse(new Fluid.FluidParser(), source), typeof(ToyModel), typeof(RenderValues), "body");

    [Theory]
    [InlineData("{{ document.issued_at | date }}", "document.issued_at")]
    [InlineData("{{ document.issued_at }}", "document.issued_at")]
    [InlineData("{{ document.line.at | date }}", "document.line.at")]
    public void Z42_a_template_using_a_timestamp_of_the_model_is_refused(string source, string path)
    {
        // [SCENARIO] Z42 (coordinator after review): only render.time may be a timestamp, because only its zone is known;
        // a timestamp in a model would print its UTC date again (the bug of #316).
        var error = Assert.Single(Check(source));

        Assert.Equal((DocumentErrors.TemplateTimestampNotAllowed, "body", path), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public void Z42_a_timestamp_reached_through_a_loop_is_refused_too()
    {
        var errors = Check("{% for l in document.lines %}{{ l.description }} {{ l.at | date }}{% endfor %}");

        Assert.Contains(errors, e => e.Code == DocumentErrors.TemplateTimestampNotAllowed && e.Field == "body");
    }

    [Fact]
    public void Z42_render_time_dates_and_other_fields_are_allowed()
    {
        Assert.Empty(Check(
            "{{ render.time | date }} {{ render.time }} {{ document.issue_date | date }} {{ document.number }} {% for l in document.lines %}{{ l.description }}{% endfor %}"));
    }

    [Fact]
    public void Z42_the_shipped_document_models_have_no_timestamp_but_render_time()
    {
        // [INVARIANT] Z42 over the real contracts: every type a template can reach has no DateTimeOffset or DateTime
        // member, except RenderValues.Time.
        var offenders = TemplateContractCheck.ObjectTypes(typeof(SalesInvoiceDocument), typeof(SalesCreditMemoDocument), typeof(RenderValues))
            .SelectMany(t => t.GetProperties().Select(p => (Type: t, Property: p)))
            .Where(x => Nullable.GetUnderlyingType(x.Property.PropertyType) is { } inner
                ? inner == typeof(DateTimeOffset) || inner == typeof(DateTime)
                : x.Property.PropertyType == typeof(DateTimeOffset) || x.Property.PropertyType == typeof(DateTime))
            .Select(x => x.Type.Name + "." + x.Property.Name)
            .ToArray();

        Assert.Equal(["RenderValues.Time"], offenders);
    }
}
