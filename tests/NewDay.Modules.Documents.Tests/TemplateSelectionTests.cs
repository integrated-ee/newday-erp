using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Spec D9: the variant order — party pin, company (party language), company (default language), system country, system neutral.</summary>
public sealed class TemplateSelectionTests
{
    private const string Invoice = DocumentTypes.SalesInvoice;

    private static readonly IReadOnlyDictionary<string, TemplateSelectionState> NoSelections = new Dictionary<string, TemplateSelectionState>();

    private static TemplateContent Body(string marker) => new($"<p>{marker} {{{{ document.number }}}}</p>");

    private static TemplateSelectionState Company(string code, string language, long version = 1) =>
        new(Invoice, language, code, version, Body(code), DocumentContract.Version, 1);

    private static CompanyDocumentProfile ProfileIn(string language) => new(language, null, null, null, null, null, [], 1);

    private static PartyTemplateState Party(string? language, string? code = null, long? version = null) =>
        new(CustomerC, Invoice, language, code, version, code is null ? null : Body(code), code is null ? null : DocumentContract.Version, 1);

    private static readonly SystemTemplate NeutralEn = new("system.sales-invoice.en", Invoice, DocumentLanguages.En, null, 1, Body("neutral-en"));

    private static readonly SystemTemplate CountryEt = new("cc.sales-invoice.et", Invoice, DocumentLanguages.Et, "EE", 1, Body("cc-et"));

    private static readonly SystemTemplate CountryEn = new("cc.sales-invoice.en", Invoice, DocumentLanguages.En, "EE", 1, Body("cc-en"));

    private static readonly SystemTemplate[] Systems = [NeutralEn, CountryEt, CountryEn];

    private static Dictionary<string, TemplateSelectionState> Selections(params TemplateSelectionState[] states) =>
        states.ToDictionary(s => s.Language, StringComparer.Ordinal);

    private static SelectedTemplate Select(string? country, CompanyDocumentProfile? profile, PartyTemplateState? party, IReadOnlyDictionary<string, TemplateSelectionState> selections) =>
        TemplateSelector.Select(Invoice, country, profile, party, selections, Systems) ?? throw new InvalidOperationException("No template selected.");

    [Fact]
    public void D9a_a_pinned_party_template_wins_over_everything()
    {
        var selected = Select("EE", ProfileIn(DocumentLanguages.Et), Party(DocumentLanguages.Et, "inv-c", 3), Selections(Company("inv-co", DocumentLanguages.Et)));

        Assert.Equal(new TemplateRef(TemplateSource.Party, "inv-c", 3, DocumentLanguages.Et), selected.Template);
        Assert.Equal(Body("inv-c"), selected.Content);
    }

    [Fact]
    public void D9b_the_company_template_in_the_party_language_comes_next()
    {
        var selected = Select("EE", ProfileIn(DocumentLanguages.En), Party(DocumentLanguages.Et), Selections(Company("inv-et", DocumentLanguages.Et, 2), Company("inv-en", DocumentLanguages.En)));

        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-et", 2, DocumentLanguages.Et), selected.Template);
        Assert.Equal(Body("inv-et"), selected.Content);
    }

    [Fact]
    public void D9c_without_party_settings_the_company_template_in_the_default_language_is_used()
    {
        var selected = Select("EE", ProfileIn(DocumentLanguages.En), null, Selections(Company("inv-en", DocumentLanguages.En)));

        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-en", 1, DocumentLanguages.En), selected.Template);
    }

    [Fact]
    public void D9d_a_party_language_without_a_company_template_falls_back_to_the_default_language_company_template()
    {
        var selected = Select("EE", ProfileIn(DocumentLanguages.En), Party(DocumentLanguages.Et), Selections(Company("inv-en", DocumentLanguages.En)));

        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-en", 1, DocumentLanguages.En), selected.Template);
    }

    [Fact]
    public void D9e_without_company_templates_the_country_system_template_in_the_language_is_used()
    {
        var selected = Select("EE", ProfileIn(DocumentLanguages.Et), null, NoSelections);

        Assert.Equal(new TemplateRef(TemplateSource.System, "cc.sales-invoice.et", 1, DocumentLanguages.Et), selected.Template);
        Assert.Equal(CountryEt.Content, selected.Content);
    }

    [Fact]
    public void D9e_the_party_language_picks_the_country_system_template_in_that_language()
    {
        var selected = Select("EE", ProfileIn(DocumentLanguages.Et), Party(DocumentLanguages.En), NoSelections);

        Assert.Equal("cc.sales-invoice.en", selected.Template.Code);
    }

    [Fact]
    public void D9f_a_company_of_a_country_without_templates_gets_the_neutral_english_template()
    {
        var selected = Select("LV", ProfileIn(DocumentLanguages.Et), null, NoSelections);

        Assert.Equal(new TemplateRef(TemplateSource.System, "system.sales-invoice.en", 1, DocumentLanguages.En), selected.Template);
    }

    [Fact]
    public void D9_without_a_profile_the_language_is_english()
    {
        var selected = Select("EE", null, null, NoSelections);

        Assert.Equal("cc.sales-invoice.en", selected.Template.Code);
    }

    [Fact]
    public void D9_a_neutral_template_in_the_language_beats_a_country_template_in_the_default_language()
    {
        SystemTemplate neutralEt = new("system.sales-invoice.et", Invoice, DocumentLanguages.Et, null, 1, Body("neutral-et"));
        var selected = TemplateSelector.Select(Invoice, "LV", ProfileIn(DocumentLanguages.En), Party(DocumentLanguages.Et), NoSelections, [NeutralEn, neutralEt, CountryEt]);

        Assert.Equal("system.sales-invoice.et", selected!.Template.Code);
    }

    [Fact]
    public void D9_templates_of_other_document_types_are_never_selected()
    {
        SystemTemplate creditMemo = new("system.sales-credit-memo.en", DocumentTypes.SalesCreditMemo, DocumentLanguages.En, null, 1, Body("cm"));

        var selected = TemplateSelector.Select(Invoice, "LV", null, null, NoSelections, [creditMemo]);

        Assert.Null(selected);
    }

    [Fact]
    public void System_templates_are_collected_from_every_module_that_ships_them_in_module_order()
    {
        // The documents module ships the neutral ones; the Estonian module its four; other modules none.
        var templates = TemplateSelector.SystemTemplatesOf(AllModules());

        Assert.Equal(
            ["system.sales-invoice.en", "system.sales-credit-memo.en", EstonianDocumentTemplates.SalesInvoiceEt, EstonianDocumentTemplates.SalesInvoiceEn, EstonianDocumentTemplates.SalesCreditMemoEt, EstonianDocumentTemplates.SalesCreditMemoEn],
            templates.Select(t => t.Code).ToArray());
        Assert.All(templates.Take(2), t => Assert.Null(t.Country));
        Assert.All(templates.Skip(2), t => Assert.Equal(EstonianLocalizationModule.PackCode, t.Country));
    }

    [Fact]
    public void The_neutral_templates_are_english_and_cover_both_document_types()
    {
        var neutral = new DocumentsModule().SystemTemplates();

        Assert.Equal(
            [(DocumentTypes.SalesInvoice, DocumentLanguages.En), (DocumentTypes.SalesCreditMemo, DocumentLanguages.En)],
            neutral.Select(t => (t.DocumentType, t.Language)).ToArray());
        Assert.All(neutral, t => Assert.Equal(DocumentContract.Version, t.ContractVersion));
        Assert.All(neutral, t => Assert.True(t.Version >= 1));
    }
}
