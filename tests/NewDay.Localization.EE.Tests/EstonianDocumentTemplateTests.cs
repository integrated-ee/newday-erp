using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec D34–D39 and D41: the Estonian system templates print every field KMS §37(7), §37(4), §37(8) and RPS §7(3)
/// require, in Estonian and English, and render the approved golden HTML. The models are built by hand here, so a
/// template is judged on its own, not through the model builder.
/// </summary>
public sealed class EstonianDocumentTemplateTests
{
    private const string Nbsp = " ";

    private static readonly DateOnly Nov2 = new(2026, 11, 2);
    private static readonly DateOnly Nov5 = new(2026, 11, 5);
    private static readonly DateOnly Nov6 = new(2026, 11, 6);
    private static readonly DateOnly Nov19 = new(2026, 11, 19);
    private static readonly DateTimeOffset RenderTime = new(2026, 11, 5, 9, 30, 0, TimeSpan.Zero);
    private static readonly Guid CustomerId = new("00000000-0000-4000-8000-00000000c0c1");

    private const string Iban = "EE382200221020145685";

    private static readonly DocumentCompany Seller = new(
        "Demo OÜ", "12345678", "EE123456780", "Narva mnt 5, 10117 Tallinn", "arved@demo.ee", "+372 600 0000", "demo.ee",
        [new DocumentBankAccount(Iban, "LHV Pank", "LHVBEE22")]);

    /// <summary>C's party snapshot as SI-1 was posted (record version 1).</summary>
    private static readonly DocumentParty Buyer = new(CustomerId, "Acme OÜ", "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1);

    /// <summary>An invoice posted before snapshots existed: the posted name only.</summary>
    private static readonly DocumentParty OldBuyer = new(CustomerId, "Acme OÜ", null, null, null, null);

    private static readonly DocumentLine[] V1Lines =
    [
        new(1, "Konsultatsioon", 3m, 100.00m, 300.00m, EstonianTaxCategories.Standard, 24m, 72.00m),
        new(2, "Sõidukulud", 1m, 50.00m, 50.00m, EstonianTaxCategories.Standard, 24m, 12.00m),
    ];

    private static readonly DocumentTaxLine[] V1Tax = [new(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, 350.00m, 84.00m, 84.00m, null)];

    /// <summary>SI-1 = spec V1 for an Estonian seller and buyer, with the EE-731 payment reference 13.</summary>
    private static SalesInvoiceDocument Invoice() => new(
        DocumentContract.Version, "SI-1", Nov5, Nov5, Nov5, null, Nov19, "EUR", "EUR", 1m, "PO-77", "13",
        Seller, Buyer, V1Lines, V1Tax, new DocumentTotals(350.00m, 84.00m, 434.00m, 84.00m, 434.00m), []);

    /// <summary>SC-1 crediting SI-1 in full: negative amounts as the model gives them (spec D12).</summary>
    private static SalesCreditMemoDocument CreditMemo() => new(
        DocumentContract.Version, "SC-1", Nov6, Nov6, Nov6, "SI-1", Nov5, "EUR", "EUR", 1m,
        Seller,
        Buyer,
        [
            new(1, "Konsultatsioon", -3m, 100.00m, -300.00m, EstonianTaxCategories.Standard, 24m, -72.00m),
            new(2, "Sõidukulud", -1m, 50.00m, -50.00m, EstonianTaxCategories.Standard, 24m, -12.00m),
        ],
        [new(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, -350.00m, -84.00m, -84.00m, null)],
        new DocumentTotals(-350.00m, -84.00m, -434.00m, -84.00m, -434.00m),
        []);

    /// <summary>An EU service, reverse charged, with the category's note.</summary>
    private static SalesInvoiceDocument ReverseCharge() => Invoice() with
    {
        Lines = [new(1, "Tarkvaraarendus", 10m, 80.00m, 800.00m, EstonianTaxCategories.EuServices, 0m, 0m)],
        TaxLines = [new(EstonianTaxCategories.EuServices, "Teenus teise liikmesriigi maksukohustuslasele", TaxTreatment.ReverseCharge, 0m, 800.00m, 0m, 0m, "pöördmaksustamine")],
        Totals = new DocumentTotals(800.00m, 0m, 800.00m, 0m, 800.00m),
        Notes = ["pöördmaksustamine"],
    };

    /// <summary>100.00 USD at 24%, rate 0.92: VAT 24.00 USD = 22.08 EUR.</summary>
    private static SalesInvoiceDocument Usd() => Invoice() with
    {
        Currency = "USD",
        ExchangeRate = 0.92m,
        Lines = [new(1, "Konsultatsioon", 1m, 100.00m, 100.00m, EstonianTaxCategories.Standard, 24m, 24.00m)],
        TaxLines = [new(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, 100.00m, 24.00m, 22.08m, null)],
        Totals = new DocumentTotals(100.00m, 24.00m, 124.00m, 22.08m, 114.08m),
    };

    private static SystemTemplate TemplateOf(string code) => Assert.Single(EstonianDocumentTemplates.All, t => t.Code == code);

    private static string Html(string code, IDocumentModel model, bool draft = false)
    {
        var template = TemplateOf(code);
        var result = DocumentTemplateEngine.Render(
            template.Content,
            model,
            new RenderSettings(template.Language, RenderTime, draft, new TemplateRef(TemplateSource.System, template.Code, template.Version, template.Language)));
        Assert.True(result.Succeeded, "The template must render: " + string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Field} {e.Rule} {e.Message}")));
        return result.Html!.Html + (result.Html.HeaderHtml ?? "") + (result.Html.FooterHtml ?? "");
    }

    /// <summary>The visible text: tags removed, entities decoded, whitespace (also U+00A0) collapsed to one space.</summary>
    private static string Text(string html)
    {
        var noStyle = Regex.Replace(html, "<(style|script)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var decoded = WebUtility.HtmlDecode(Regex.Replace(noStyle, "<[^>]+>", " "));
        return Regex.Replace(decoded, "[\\s\\u00A0]+", " ").Trim();
    }

    private static void ContainsAll(string text, params string[] facts)
    {
        var missing = facts.Where(f => !text.Contains(f.Replace(Nbsp, " ", StringComparison.Ordinal), StringComparison.Ordinal)).ToArray();
        Assert.True(missing.Length == 0, $"Missing: {string.Join(" | ", missing)}{Environment.NewLine}Text: {text}");
    }

    // --- shape of the shipped set ----------------------------------------------------------------

    [Fact]
    public void The_four_estonian_templates_are_shipped_for_country_EE()
    {
        Assert.Equal(
            [
                (EstonianDocumentTemplates.SalesInvoiceEt, DocumentTypes.SalesInvoice, DocumentLanguages.Et),
                (EstonianDocumentTemplates.SalesInvoiceEn, DocumentTypes.SalesInvoice, DocumentLanguages.En),
                (EstonianDocumentTemplates.SalesCreditMemoEt, DocumentTypes.SalesCreditMemo, DocumentLanguages.Et),
                (EstonianDocumentTemplates.SalesCreditMemoEn, DocumentTypes.SalesCreditMemo, DocumentLanguages.En),
            ],
            EstonianDocumentTemplates.All.Select(t => (t.Code, t.DocumentType, t.Language)).ToArray());
        Assert.All(EstonianDocumentTemplates.All, t => Assert.Equal(EstonianLocalizationModule.PackCode, t.Country));
        Assert.All(EstonianDocumentTemplates.All, t => Assert.Equal(DocumentContract.Version, t.ContractVersion));
        Assert.Equal(EstonianDocumentTemplates.All.Select(t => t.Code), new EstonianLocalizationModule().SystemTemplates().Select(t => t.Code));
    }

    // --- D41 --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEt)]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEn)]
    [InlineData(EstonianDocumentTemplates.SalesCreditMemoEt)]
    [InlineData(EstonianDocumentTemplates.SalesCreditMemoEn)]
    public void D41_every_estonian_template_passes_the_contract_check(string code)
    {
        var template = TemplateOf(code);

        Assert.Empty(DocumentTemplateEngine.Check(template.DocumentType, template.Content));
    }

    // --- D34 --------------------------------------------------------------------------------------

    [Fact]
    public void D34_the_estonian_invoice_prints_every_field_kms_37_7_requires()
    {
        var text = Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice()));

        ContainsAll(
            text,
            // number and date (KMS §37(7) 1-2), the title
            "Arve", "SI-1", "05.11.2026",
            // seller: name, address, registry code (RPS §7(3)), VAT number
            "Demo OÜ", "Narva mnt 5, 10117 Tallinn", "Registrikood", "12345678", "KMKR", "EE123456780",
            // buyer: name, address, registry code, VAT number
            "Acme OÜ", "Tartu mnt 1, Tallinn", "10000001", "EE100000001",
            // lines: description, quantity, unit price without VAT, amount
            "Konsultatsioon", "Sõidukulud", "100,00", "300,00", "50,00",
            // taxable amount per rate with the rate, VAT, total
            "350,00", "24%", "Käibemaks", "84,00", "Kokku", "434,00", "EUR",
            // payment: due date, bank account, the customer's reference
            "Maksetähtaeg", "19.11.2026", Iban, "LHV Pank", "PO-77");
        Assert.Matches(@"Viitenumber:? 13(\s|$)", text);
    }

    [Fact]
    public void D34_amounts_use_estonian_number_format_with_a_non_breaking_group_separator()
    {
        var big = Invoice() with { Totals = new DocumentTotals(350.00m, 84.00m, 1234567.89m, 84.00m, 1234567.89m) };

        var html = Html(EstonianDocumentTemplates.SalesInvoiceEt, big);

        Assert.Contains("1" + Nbsp + "234" + Nbsp + "567,89", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
    }

    [Fact]
    public void D34_a_final_invoice_carries_no_draft_watermark_and_a_draft_does()
    {
        Assert.DoesNotContain("MUSTAND", Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice())), StringComparison.Ordinal);
        Assert.Contains("MUSTAND / DRAFT", Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice(), draft: true)), StringComparison.Ordinal);
        Assert.Contains("MUSTAND / DRAFT", Text(Html(EstonianDocumentTemplates.SalesInvoiceEn, Invoice(), draft: true)), StringComparison.Ordinal);
    }

    // --- D35 --------------------------------------------------------------------------------------

    [Fact]
    public void D35_the_english_invoice_prints_the_same_facts_in_english()
    {
        var text = Text(Html(EstonianDocumentTemplates.SalesInvoiceEn, Invoice()));

        ContainsAll(
            text,
            "Invoice", "SI-1", "5 Nov 2026",
            "Demo OÜ", "Narva mnt 5, 10117 Tallinn", "Registry code", "12345678", "VAT number", "EE123456780",
            "Acme OÜ", "Tartu mnt 1, Tallinn", "10000001", "EE100000001",
            "Konsultatsioon", "100.00", "300.00", "350.00", "24%", "VAT", "84.00", "Total", "434.00", "EUR",
            "Due date", "19 Nov 2026", Iban);
        Assert.Matches(@"Reference number:? 13(\s|$)", text);
        Assert.DoesNotContain("Maksetähtaeg", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Viitenumber", text, StringComparison.Ordinal);
    }

    // --- D34a payment reference, D34b party snapshot ------------------------------------------------

    [Theory]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEt, "Viitenumber")]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEn, "Reference number")]
    public void D34a_without_a_payment_reference_no_reference_label_is_printed(string code, string label) =>
        Assert.DoesNotContain(label, Text(Html(code, Invoice() with { PaymentReference = null })), StringComparison.Ordinal);

    [Fact]
    public void D34a_an_rf_reference_is_printed_as_issued()
    {
        Assert.Matches(@"Viitenumber:? RF82SI1(\s|$)", Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice() with { PaymentReference = "RF82SI1" })));
    }

    [Theory]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEt, "Registrikood", "KMKR", "Aadress")]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEn, "Registry code", "VAT number", "Address")]
    public void D34b_an_invoice_without_a_snapshot_prints_a_dash_for_each_missing_buyer_field(string code, string regLabel, string vatLabel, string addressLabel)
    {
        var text = Text(Html(code, Invoice() with { Customer = OldBuyer }));

        var buyer = BuyerBlock(text, "Acme OÜ");
        Assert.Matches($"{regLabel}[^—]{{0,12}}—", buyer);
        Assert.Matches($"{vatLabel}[^—]{{0,12}}—", buyer);
        Assert.Matches($"{addressLabel}[^—]{{0,12}}—", buyer);
        Assert.DoesNotContain("10000001", text, StringComparison.Ordinal);
        Assert.DoesNotContain("EE100000001", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Tartu mnt 1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void D34b_a_buyer_with_every_field_prints_no_dash()
    {
        Assert.DoesNotContain("—", BuyerBlock(Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice())), "Acme OÜ"), StringComparison.Ordinal);
    }

    [Fact]
    public void D34b_a_credit_memo_without_a_snapshot_prints_dashes_too()
    {
        var text = Text(Html(EstonianDocumentTemplates.SalesCreditMemoEt, CreditMemo() with { Customer = OldBuyer }));

        Assert.Matches("KMKR[^—]{0,12}—", BuyerBlock(text, "Acme OÜ"));
    }

    /// <summary>The buyer's part of the text: from the buyer's name up to the first line's description.</summary>
    private static string BuyerBlock(string text, string buyerName)
    {
        var start = text.IndexOf(buyerName, StringComparison.Ordinal);
        Assert.True(start >= 0, "The buyer's name must be printed: " + text);
        var end = text.IndexOf("Konsultatsioon", start, StringComparison.Ordinal);
        if (end < 0)
        {
            end = text.IndexOf("Tarkvaraarendus", start, StringComparison.Ordinal);
        }

        Assert.True(end > start, "The buyer block must come before the lines: " + text);
        return text[start..end];
    }

    // --- D36 --------------------------------------------------------------------------------------

    [Fact]
    public void D36_the_estonian_credit_memo_names_the_invoice_it_credits()
    {
        var text = Text(Html(EstonianDocumentTemplates.SalesCreditMemoEt, CreditMemo()));

        ContainsAll(text, "Kreeditarve", "SC-1", "06.11.2026", "SI-1", "05.11.2026", "Demo OÜ", "Acme OÜ", "KMKR", "EE100000001");
        // a negative credit memo (design doc): totals, VAT and lines are printed with a minus sign; unit prices are not
        ContainsAll(text, "-434,00", "-84,00", "-350,00", "-300,00", "-50,00", "100,00");
        Assert.DoesNotContain("-100,00", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Viitenumber", text, StringComparison.Ordinal);
    }

    [Fact]
    public void D36_the_english_credit_memo_names_the_invoice_it_credits()
    {
        var text = Text(Html(EstonianDocumentTemplates.SalesCreditMemoEn, CreditMemo()));

        ContainsAll(text, "Credit memo", "SC-1", "6 Nov 2026", "SI-1", "5 Nov 2026", "-434.00", "-84.00", "100.00");
        Assert.DoesNotContain("-100.00", text, StringComparison.Ordinal);
    }

    // --- D37 --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEt)]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEn)]
    public void D37_a_reverse_charged_line_prints_the_categorys_note(string code) =>
        ContainsAll(Text(Html(code, ReverseCharge())), "pöördmaksustamine", "800,00".Replace(",", code.EndsWith(".en", StringComparison.Ordinal) ? "." : ",", StringComparison.Ordinal));

    [Fact]
    public void D37_without_notes_nothing_about_reverse_charge_is_printed() =>
        Assert.DoesNotContain("pöördmaksustamine", Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice())), StringComparison.Ordinal);

    [Fact]
    public void D37_a_foreign_currency_invoice_prints_the_vat_in_euros()
    {
        var text = Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Usd()));

        ContainsAll(text, "USD", "100,00", "24,00", "124,00", "22,08", "EUR");
    }

    // --- D38 --------------------------------------------------------------------------------------

    [Fact]
    public void D38_a_supply_date_other_than_the_invoice_date_is_printed()
    {
        var text = Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice() with { SupplyDate = Nov2 }));

        ContainsAll(text, "Tarne kuupäev", "02.11.2026");
    }

    [Fact]
    public void D38_without_a_supply_date_no_supply_date_label_is_printed()
    {
        Assert.DoesNotContain("Tarne kuupäev", Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice())), StringComparison.Ordinal);
        Assert.Contains("Supply date", Text(Html(EstonianDocumentTemplates.SalesInvoiceEn, Invoice() with { SupplyDate = Nov2 })), StringComparison.Ordinal);
    }

    // --- 60 lines and long names (the design doc's edge cases) -----------------------------------

    [Fact]
    public void Sixty_lines_and_long_names_all_render()
    {
        var lines = Enumerable.Range(1, 60).Select(i => new DocumentLine(i, $"Rida {i} " + new string('ž', 120), 1m, 1.00m, 1.00m, EstonianTaxCategories.Standard, 24m, 0.24m)).ToArray();
        var model = Invoice() with
        {
            Customer = Buyer with { Name = "Väga Pika Nimega Õigusbüroo ja Partnerid Osaühing " + new string('š', 100) },
            Lines = lines,
        };

        var text = Text(Html(EstonianDocumentTemplates.SalesInvoiceEt, model));

        var positions = lines.Select(l => text.IndexOf(l.Description, StringComparison.Ordinal)).ToArray();
        Assert.All(positions, p => Assert.True(p >= 0, "Every line's full description is printed, never cut."));
        Assert.Equal(positions.Order(), positions);
        Assert.Contains(model.Customer.Name, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Sixty_lines_keep_the_column_headings_in_a_table_head_so_every_page_repeats_them()
    {
        var lines = Enumerable.Range(1, 60).Select(i => new DocumentLine(i, $"Rida {i}", 1m, 1.00m, 1.00m, EstonianTaxCategories.Standard, 24m, 0.24m)).ToArray();

        var html = Html(EstonianDocumentTemplates.SalesInvoiceEt, Invoice() with { Lines = lines });

        var head = System.Text.RegularExpressions.Regex.Match(html, "<thead[^>]*>(.*?)</thead>", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(head.Success, "The lines table has a <thead>.");
        Assert.Contains("Kogus", Text(head.Groups[1].Value), StringComparison.Ordinal);
    }

    // --- D14a: a later version of the same document gives the same HTML ---------------------------

    [Theory]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEt)]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEn)]
    [InlineData(EstonianDocumentTemplates.SalesCreditMemoEt)]
    [InlineData(EstonianDocumentTemplates.SalesCreditMemoEn)]
    public void D14a_the_estonian_templates_do_not_print_the_render_time(string code)
    {
        var template = TemplateOf(code);
        IDocumentModel model = template.DocumentType == DocumentTypes.SalesInvoice ? Invoice() : CreditMemo();
        var at = (DateTimeOffset time) => DocumentTemplateEngine.Render(template.Content, model, new RenderSettings(template.Language, time)).Html!;

        var first = at(RenderTime);
        var later = at(RenderTime.AddDays(400).AddHours(7));

        Assert.Equal((first.Html, first.HeaderHtml, first.FooterHtml), (later.Html, later.HeaderHtml, later.FooterHtml));
    }

    // --- D39 --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEt)]
    [InlineData(EstonianDocumentTemplates.SalesInvoiceEn)]
    [InlineData(EstonianDocumentTemplates.SalesCreditMemoEt)]
    [InlineData(EstonianDocumentTemplates.SalesCreditMemoEn)]
    public void D39_each_estonian_template_renders_its_golden_html(string code)
    {
        var template = TemplateOf(code);
        IDocumentModel model = template.DocumentType == DocumentTypes.SalesInvoice ? Invoice() : CreditMemo();
        var result = DocumentTemplateEngine.Render(
            template.Content,
            model,
            new RenderSettings(template.Language, RenderTime, false, new TemplateRef(TemplateSource.System, template.Code, template.Version, template.Language)));
        Assert.True(result.Succeeded);

        GoldenFile.AssertMatches(code + ".html", result.Html!.Html);
    }
}

/// <summary>Golden HTML files under Golden/ (spec D39). <c>NEWDAY_ACCEPT_GOLDEN=1</c> writes a <c>.received.html</c> to review and rename; CI never writes.</summary>
internal static class GoldenFile
{
    public static void AssertMatches(string name, string actual, [System.Runtime.CompilerServices.CallerFilePath] string caller = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(caller)!, "Golden", name);
        var expected = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        if (expected == actual)
        {
            return;
        }

        var received = Path.ChangeExtension(path, ".received.html");
        if (Environment.GetEnvironmentVariable("NEWDAY_ACCEPT_GOLDEN") == "1")
        {
            File.WriteAllText(received, actual, new UTF8Encoding(false));
        }

        Assert.Fail(expected is null
            ? $"Golden file {path} is missing. Run with NEWDAY_ACCEPT_GOLDEN=1, review {Path.GetFileName(received)} and rename it."
            : $"Rendered HTML differs from {path}. If intended, run with NEWDAY_ACCEPT_GOLDEN=1 and review {Path.GetFileName(received)}.");
    }
}
