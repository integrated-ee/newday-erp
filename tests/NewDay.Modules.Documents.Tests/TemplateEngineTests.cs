using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Spec D14–D18 and D41 (neutral): the Liquid engine renders deterministically, encodes data, enforces limits and checks templates.</summary>
public sealed class TemplateEngineTests
{
    private static readonly TemplateContent Full = new(
        """
        <h1>{{ document.number }}</h1>
        <p>{{ document.customer.name }} {{ document.customer.vat_number }}</p>
        {% for line in document.lines %}<tr><td>{{ line.description }}</td><td>{{ line.quantity | quantity }}</td><td>{{ line.unit_price | money }}</td><td>{{ line.amount | money }}</td></tr>{% endfor %}
        <p>{{ document.totals.total | money }} {{ document.currency }}</p>
        <p>{{ document.due_date | date }}</p>
        """,
        Footer: "<span>{{ render.time }}</span>",
        Css: "body { font-family: 'NewDay Sans'; }");

    // --- D14 --------------------------------------------------------------------------------------

    [Fact]
    public void D14_the_same_model_template_and_time_render_byte_identical_html()
    {
        var first = RenderOk(Full, V1Model(), Settings());
        var second = RenderOk(Full, V1Model(), Settings());

        Assert.Equal(first.Html, second.Html);
        Assert.Equal(first.FooterHtml, second.FooterHtml);
        Assert.Contains("SI-1", first.Html, StringComparison.Ordinal);
        Assert.Contains("434.00", Text(first.Html), StringComparison.Ordinal);
        Assert.Contains("19 Nov 2026", Text(first.Html), StringComparison.Ordinal);
    }

    [Fact]
    public void D14_another_render_time_changes_only_what_prints_the_render_time()
    {
        var at = RenderOk(Full, V1Model(), Settings());
        var later = RenderOk(Full, V1Model(), Settings() with { RenderTime = RenderTime.AddDays(3) });

        Assert.Equal(at.Html, later.Html);
        Assert.NotEqual(at.FooterHtml, later.FooterHtml);
    }

    [Fact]
    public void D14_the_page_is_a_complete_html_document_with_the_css_and_the_embedded_font_assets()
    {
        var html = RenderOk(Full, V1Model(), Settings());

        Assert.StartsWith("<!DOCTYPE html>", html.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("font-family: 'NewDay Sans'", html.Html, StringComparison.Ordinal);
        Assert.Contains("<meta charset=\"utf-8\">", html.Html, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(html.Assets);
        Assert.All(html.Assets, a => Assert.True(a.Content.Length > 1000, $"{a.FileName} must be a real font file."));
        Assert.All(html.Assets, a => Assert.Contains(a.FileName, html.Html, StringComparison.Ordinal));
        Assert.Null(html.HeaderHtml);
        Assert.NotNull(html.FooterHtml);
    }

    [Fact]
    public void D14_rendering_never_reads_the_clock_render_time_is_what_is_passed_in()
    {
        var html = RenderOk(new TemplateContent("{{ render.time | date }}"), V1Model(), Settings() with { RenderTime = new DateTimeOffset(2001, 2, 3, 4, 5, 6, TimeSpan.Zero) });

        Assert.Contains("3 Feb 2001", Text(html.Html), StringComparison.Ordinal);
    }

    // --- D16 --------------------------------------------------------------------------------------

    [Fact]
    public void D16_data_is_html_encoded_so_a_description_cannot_inject_markup()
    {
        var hostile = "<script>alert(1)</script> & \"x\"";

        var html = RenderOk(Full, V1Model(hostile), Settings());

        Assert.DoesNotContain("<script>", html.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html.Html, StringComparison.Ordinal);
        Assert.Contains(hostile, Text(html.Html), StringComparison.Ordinal);
    }

    // --- D17 --------------------------------------------------------------------------------------

    [Fact]
    public void D17_a_template_beyond_the_step_limit_fails_with_a_typed_error_and_no_html()
    {
        var result = DocumentTemplateEngine.Render(new TemplateContent("{% for i in (1..10000000) %}x{% endfor %}"), V1Model(), Settings());

        Assert.False(result.Succeeded);
        Assert.Null(result.Html);
        var error = Assert.Single(result.Errors);
        Assert.Equal((DocumentErrors.TemplateLimitExceeded, "body"), (error.Code, error.Field));
    }

    [Fact]
    public void D17_the_limits_are_the_specified_ones() =>
        // Steps lowered to 100,000 by the second review of PR #260 (the shipped templates need a few thousand).
        Assert.Equal(new TemplateLimits(100_000, 32, 5_000_000), DocumentTemplateEngine.Limits);

    [Fact]
    public void D17_output_beyond_the_output_limit_fails()
    {
        var result = DocumentTemplateEngine.Render(
            new TemplateContent("{% for i in (1..300000) %}{{ document.company.name }}{{ document.company.address }}{% endfor %}"),
            V1Model(),
            Settings());

        Assert.Equal(DocumentErrors.TemplateLimitExceeded, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void D17_a_template_cannot_include_files()
    {
        var errors = DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent("{% include 'secrets.liquid' %}"));

        Assert.NotEmpty(errors);
    }

    // --- D18 --------------------------------------------------------------------------------------

    [Fact]
    public void D18_the_neutral_template_prints_its_draft_watermark_only_on_a_draft()
    {
        var template = Neutral(DocumentTypes.SalesInvoice);

        var draft = RenderOk(template.Content, V1Model(), Settings(draft: true));
        var final = RenderOk(template.Content, V1Model(), Settings());

        Assert.Contains("DRAFT", Text(draft.Html), StringComparison.Ordinal);
        Assert.DoesNotContain("DRAFT", Text(final.Html), StringComparison.Ordinal);
    }

    // --- D41 (neutral templates) and the neutral content ---------------------------------------

    [Theory]
    [InlineData(DocumentTypes.SalesInvoice)]
    [InlineData(DocumentTypes.SalesCreditMemo)]
    public void D41_the_neutral_system_templates_pass_the_template_check(string documentType) =>
        Assert.Empty(DocumentTemplateEngine.Check(documentType, Neutral(documentType).Content));

    [Fact]
    public void The_neutral_invoice_template_prints_the_invoice_facts_in_english()
    {
        var text = Text(RenderOk(Neutral(DocumentTypes.SalesInvoice).Content, V1Model(), Settings()).Html);

        foreach (var fact in new[]
        {
            "Invoice", "SI-1", "5 Nov 2026", "19 Nov 2026", CompanyName, CompanyRegNo, CompanyVatNo, CompanyAddress,
            CustomerName, CustomerRegNo, CustomerVatNo, CustomerAddress, "Consulting", "Travel", "100.00", "300.00", "50.00",
            "24%", "350.00", "84.00", "434.00", "EUR", Iban,
        })
        {
            Assert.Contains(fact, text, StringComparison.Ordinal);
        }

        Assert.Matches(@"Payment reference:? 13(\s|$)", text);
    }

    [Fact]
    public void The_neutral_invoice_template_leaves_out_a_missing_payment_reference_and_prints_dashes_for_a_missing_snapshot()
    {
        var model = V1Model() with { PaymentReference = null, Customer = new DocumentParty(CustomerC, CustomerName, null, null, null, null) };

        var text = Text(RenderOk(Neutral(DocumentTypes.SalesInvoice).Content, model, Settings()).Html);

        Assert.DoesNotContain("Payment reference", text, StringComparison.Ordinal);
        Assert.Contains(CustomerName, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerVatNo, text, StringComparison.Ordinal);
        Assert.True(text.Split('—').Length - 1 >= 3, "Registration number, VAT number and address each print a dash: " + text);
    }

    [Theory]
    [InlineData(DocumentTypes.SalesInvoice)]
    [InlineData(DocumentTypes.SalesCreditMemo)]
    public void D14a_the_neutral_templates_do_not_print_the_render_time(string documentType)
    {
        var template = Neutral(documentType);
        IDocumentModel model = documentType == DocumentTypes.SalesInvoice ? V1Model() : V1CreditMemoModel();

        var first = RenderOk(template.Content, model, new RenderSettings(DocumentLanguages.En, RenderTime));
        var later = RenderOk(template.Content, model, new RenderSettings(DocumentLanguages.En, RenderTime.AddDays(400).AddHours(7)));

        Assert.Equal((first.Html, first.HeaderHtml, first.FooterHtml), (later.Html, later.HeaderHtml, later.FooterHtml));
    }

    [Fact]
    public void The_neutral_templates_contain_no_country_specific_legal_text()
    {
        // Design rule 8: Estonian legal wording lives in Localization.EE's templates, never in the core's.
        foreach (var template in new[] { Neutral(DocumentTypes.SalesInvoice), Neutral(DocumentTypes.SalesCreditMemo) })
        {
            var source = template.Content.Body + template.Content.Header + template.Content.Footer + template.Content.Css;
            foreach (var word in new[] { "KMKR", "Käibemaks", "Viitenumber", "Registrikood", "Arve", "KMS", "RPS", "pöördmaksustamine" })
            {
                Assert.DoesNotContain(word, source, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_neutral_credit_memo_template_names_the_credited_invoice()
    {
        var text = Text(RenderOk(Neutral(DocumentTypes.SalesCreditMemo).Content, V1CreditMemoModel(), Settings()).Html);

        Assert.Contains("Credit memo", text, StringComparison.Ordinal);
        Assert.Contains("SC-1", text, StringComparison.Ordinal);
        Assert.Contains("SI-1", text, StringComparison.Ordinal);
        Assert.Contains("5 Nov 2026", text, StringComparison.Ordinal);
        Assert.Contains("-434.00", text, StringComparison.Ordinal);
        Assert.Contains("-84.00", text, StringComparison.Ordinal);
        Assert.DoesNotContain("-100.00", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_reports_every_problem_of_a_template_not_only_the_first()
    {
        var errors = DocumentTemplateEngine.Check(
            DocumentTypes.SalesInvoice,
            new TemplateContent("{{ document.nope }}", Header: "{{ document.also_nope }}", Footer: "{{ document.number }}"));

        Assert.Equal(
            [("body", "document.nope"), ("header", "document.also_nope")],
            errors.Select(e => (e.Field, e.Rule)).ToArray());
        Assert.All(errors, e => Assert.Equal(DocumentErrors.TemplateUnknownField, e.Code));
    }

    [Fact]
    public void A_null_optional_value_renders_as_empty_and_is_not_an_error()
    {
        var html = RenderOk(new TemplateContent("[{{ document.reference }}][{{ document.supply_date | date }}]"), V1Model(), Settings());

        Assert.Contains("[][]", html.Html, StringComparison.Ordinal);
    }
}
