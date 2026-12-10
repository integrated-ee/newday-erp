using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Spec D1–D8: templates, activation, party settings and the company profile are versioned records set by commands.</summary>
public sealed class TemplateCommandTests
{
    private static TemplateContent Plain => new(PlainBody);

    // --- D1 ---------------------------------------------------------------------------------------

    [Fact]
    public void D1_defining_a_template_saves_version_1_of_its_record_and_simulate_writes_nothing()
    {
        // [SCENARIO] D1: documents.define-template inv-plain (sales-invoice, en) saves record
        // documents.template/{company}:inv-plain version 1 with the content and contract version 1.0.0.
        var command = Template("inv-plain", PlainBody);
        var result = WithCompany().When(command);

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(DocumentStreams.Template(Company, "inv-plain"), saved.Record);
        Assert.Equal(1, saved.Version);
        Assert.Equal(
            Json(new DocumentTemplateState("inv-plain", DocumentTypes.SalesInvoice, DocumentLanguages.En, "Plain inv-plain", Plain, DocumentContract.Version, 1)),
            Json(saved.State));
        result.ThenState(DocumentStreams.Template(Company, "inv-plain"), new DocumentTemplateState("inv-plain", DocumentTypes.SalesInvoice, DocumentLanguages.En, "Plain inv-plain", Plain, DocumentContract.Version, 1));

        // Simulate (run by the scenario DSL before execute) showed the same record version.
        Assert.Equal(Json(result.Executed.Records), Json(result.Simulated.Records));
        Assert.False(result.Simulated.Committed);
    }

    [Fact]
    public void D1_simulating_a_define_alone_leaves_no_record()
    {
        var kernel = NewKernel();
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Template("inv-plain", PlainBody)));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Single(simulated.Records);
        Assert.Null(kernel.State<DocumentTemplateState>(DocumentStreams.Template(Company, "inv-plain")));
    }

    // --- D2 ---------------------------------------------------------------------------------------

    [Fact]
    public void D2_a_changed_define_saves_version_2_and_keeps_version_1_and_an_identical_define_saves_nothing()
    {
        var kernel = NewKernel(null, Template("inv-plain", PlainBody));
        var v2Body = "<h1>Invoice {{ document.number }}</h1>";

        Given(kernel, Template("inv-plain", v2Body));
        var same = Run(kernel, Template("inv-plain", v2Body));

        var current = kernel.State<DocumentTemplateState>(DocumentStreams.Template(Company, "inv-plain"));
        Assert.NotNull(current);
        Assert.Equal(2, current.Version);
        Assert.Equal(v2Body, current.Content.Body);
        Assert.True(same.Succeeded, Json(same.Errors));
        Assert.Empty(same.Records);
        var versions = kernel.RecordVersions.Where(v => v.Record == DocumentStreams.Template(Company, "inv-plain")).ToArray();
        Assert.Equal([1L, 2L], versions.Select(v => v.Version).ToArray());
        Assert.Equal(PlainBody, Assert.IsType<DocumentTemplateState>(versions[0].State).Content.Body);
    }

    // --- D3 ---------------------------------------------------------------------------------------

    [Fact]
    public void D3_a_liquid_syntax_error_is_refused_with_the_field_and_the_line()
    {
        var body = "<h1>{{ document.number }}</h1>\n<p>\n{% if document.number %}open";
        var result = WithCompany().When(Template("inv-bad", body)).ThenRefused(DocumentErrors.TemplateSyntax, "body");

        var error = Assert.Single(result.Executed.Errors);
        Assert.Contains("3", error.Message, StringComparison.Ordinal);
        Assert.Empty(result.Executed.Records);
    }

    [Theory]
    [InlineData("header")]
    [InlineData("footer")]
    public void D3_syntax_errors_in_header_and_footer_name_that_field(string part)
    {
        var broken = "{{ document.number ";
        var command = part == "header"
            ? Template("inv-bad", PlainBody, header: broken)
            : Template("inv-bad", PlainBody, footer: broken);

        WithCompany().When(command).ThenRefused(DocumentErrors.TemplateSyntax, part);
    }

    // --- D4 ---------------------------------------------------------------------------------------

    [Fact]
    public void D4_an_unknown_field_is_refused_naming_the_path_never_rendered_as_empty()
    {
        var result = WithCompany()
            .When(Template("inv-bad", "<p>{{ document.customer.vat_no }}</p>"))
            .ThenRefused(DocumentErrors.TemplateUnknownField, "body");

        Assert.Equal("document.customer.vat_no", Assert.Single(result.Executed.Errors).Rule);
    }

    [Theory]
    [InlineData("{{ invoice.number }}", "invoice.number")]
    [InlineData("{% for line in document.lines %}{{ line.unit_cost }}{% endfor %}", "line.unit_cost")]
    [InlineData("{% assign c = document.company %}{{ c.iban }}", "c.iban")]
    [InlineData("{{ render.printed_at }}", "render.printed_at")]
    [InlineData("{{ document.credited_invoice_number }}", "document.credited_invoice_number")]
    public void D4_unknown_paths_through_roots_loops_and_assigns_are_refused(string body, string path)
    {
        // credited_invoice_number exists on the credit memo contract only, so it is unknown for an invoice.
        var result = WithCompany().When(Template("inv-bad", body)).ThenRefused(DocumentErrors.TemplateUnknownField, "body");

        Assert.Contains(result.Executed.Errors, e => e.Rule == path);
    }

    [Fact]
    public void D4_known_paths_through_loops_assigns_forloop_and_render_are_accepted()
    {
        var body = """
            {% assign c = document.company %}{{ c.name }} {{ c.bank_accounts[0].iban }}
            {% for line in document.lines %}{{ forloop.index }} {{ line.description }} {{ line.unit_price | money }} {{ line.quantity | quantity }}{% endfor %}
            {% for tax in document.tax_lines %}{{ tax.rate | percent }} {{ tax.base | money }} {{ tax.amount_base_currency | money }} {{ tax.note }}{% endfor %}
            {{ document.totals.total | money }} {{ document.due_date | date }} {{ document.supply_date | date }} {{ document.customer.vat_number }}
            {% if render.is_draft %}DRAFT{% endif %} {{ render.language }} {{ render.time }} {{ render.template_code }} {{ render.template_version }}
            """;

        var result = WithCompany().When(Template("inv-full", body));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
    }

    [Fact]
    public void D4_credit_memo_templates_check_against_the_credit_memo_contract()
    {
        var result = WithCompany().When(Template(
            "cm-plain",
            "{{ document.number }} {{ document.credited_invoice_number }} {{ document.credited_invoice_date | date }}",
            documentType: DocumentTypes.SalesCreditMemo));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
    }

    [Fact]
    public void D4_an_unknown_field_in_the_footer_names_the_footer()
    {
        var result = WithCompany()
            .When(Template("inv-bad", PlainBody, footer: "{{ document.company.fax }}"))
            .ThenRefused(DocumentErrors.TemplateUnknownField, "footer");

        Assert.Equal("document.company.fax", Assert.Single(result.Executed.Errors).Rule);
    }

    // --- D5 ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Bad Code")]
    [InlineData("")]
    [InlineData("UPPER")]
    [InlineData("a/b")]
    public void D5_a_malformed_code_is_refused(string code) =>
        WithCompany().When(Template(code, PlainBody)).ThenRefused(DocumentErrors.TemplateCodeInvalid, "code");

    [Fact]
    public void D5_a_code_longer_than_64_characters_is_refused() =>
        WithCompany().When(Template(new string('a', 65), PlainBody)).ThenRefused(DocumentErrors.TemplateCodeInvalid, "code");

    [Fact]
    public void D5_an_unknown_document_type_is_refused() =>
        WithCompany().When(Template("po", PlainBody, documentType: "purchase-order")).ThenRefused(DocumentErrors.TemplateUnknownDocumentType, "documentType");

    [Theory]
    [InlineData("xx")]
    [InlineData("EN")]
    [InlineData("")]
    public void D5_an_unsupported_language_is_refused(string language) =>
        WithCompany().When(Template("inv-x", PlainBody, language)).ThenRefused(DocumentErrors.TemplateLanguageUnsupported, "language");

    [Fact]
    public void D5_an_empty_name_is_refused() =>
        WithCompany().When(Template("inv-x", PlainBody) with { Name = " " }).ThenRefused(DocumentErrors.TemplateNameRequired, "name");

    [Fact]
    public void D5_an_empty_body_is_refused() =>
        WithCompany().When(Template("inv-x", "  ")).ThenRefused(DocumentErrors.TemplateBodyRequired, "body");

    [Fact]
    public void D5_an_unsupported_contract_version_is_refused() =>
        WithCompany().When(Template("inv-x", PlainBody) with { ContractVersion = "2.0.0" }).ThenRefused(DocumentErrors.TemplateContractVersionUnsupported, "contractVersion");

    // --- D6 ---------------------------------------------------------------------------------------

    [Fact]
    public void D6_activating_a_version_selects_it_for_its_type_and_language_with_a_copy_of_its_content()
    {
        var v2Body = "<h1>v2 {{ document.number }}</h1>";
        var kernel = NewKernel(null, Template("inv-plain", PlainBody), Template("inv-plain", v2Body));

        var result = Run(kernel, new ActivateTemplateVersion(Id(), "inv-plain", 1));
        Given(kernel, Template("inv-plain", "<h1>v3 {{ document.number }}</h1>"));

        Assert.True(result.Committed, Json(result.Errors));
        var selection = kernel.State<TemplateSelectionState>(DocumentStreams.TemplateSelection(Company, DocumentTypes.SalesInvoice, DocumentLanguages.En));
        Assert.NotNull(selection);
        Assert.Equal(("inv-plain", 1L, PlainBody), (selection.TemplateCode, selection.TemplateVersion, selection.Content.Body));
        Assert.Equal(DocumentContract.Version, selection.ContractVersion);
    }

    [Fact]
    public void D6_activating_a_later_version_replaces_the_selection_and_an_earlier_one_sets_it_back()
    {
        var kernel = NewKernel(null, Template("inv-plain", PlainBody), Template("inv-plain", "<b>{{ document.number }}</b>"));

        Given(kernel, new ActivateTemplateVersion(Id(), "inv-plain", 2), new ActivateTemplateVersion(Id(), "inv-plain", 1));

        var selection = kernel.State<TemplateSelectionState>(DocumentStreams.TemplateSelection(Company, DocumentTypes.SalesInvoice, DocumentLanguages.En))!;
        Assert.Equal(1, selection.TemplateVersion);
        Assert.Equal(2, selection.Version);
    }

    [Fact]
    public void D6_an_unknown_version_or_code_is_refused()
    {
        WithCompany().GivenExecuted(Template("inv-plain", PlainBody))
            .When(new ActivateTemplateVersion(Id(), "inv-plain", 9))
            .ThenRefused(DocumentErrors.TemplateVersionNotFound, "version");
        WithCompany()
            .When(new ActivateTemplateVersion(Id(), "nope", 1))
            .ThenRefused(DocumentErrors.TemplateNotFound, "code");
    }

    // --- D7 ---------------------------------------------------------------------------------------

    [Fact]
    public void D7_a_party_template_pins_the_current_version_and_the_language()
    {
        var v2Body = "<h1>v2 {{ document.number }}</h1>";
        var kernel = NewKernel(null, Template("inv-plain", PlainBody), Template("inv-plain", v2Body));

        var result = Run(kernel, new SetTemplateForParty(Id(), CustomerC, DocumentTypes.SalesInvoice, DocumentLanguages.Et, "inv-plain"));

        Assert.True(result.Committed, Json(result.Errors));
        var party = kernel.State<PartyTemplateState>(DocumentStreams.PartyTemplate(Company, CustomerC, DocumentTypes.SalesInvoice));
        Assert.NotNull(party);
        Assert.Equal((DocumentLanguages.Et, "inv-plain", (long?)2, v2Body), (party.Language, party.TemplateCode, party.TemplateVersion, party.Content?.Body));
    }

    [Fact]
    public void D7_a_language_alone_is_a_valid_party_setting()
    {
        var kernel = NewKernel();

        Given(kernel, new SetTemplateForParty(Id(), CustomerC, DocumentTypes.SalesInvoice, DocumentLanguages.En));

        var party = kernel.State<PartyTemplateState>(DocumentStreams.PartyTemplate(Company, CustomerC, DocumentTypes.SalesInvoice))!;
        Assert.Equal(DocumentLanguages.En, party.Language);
        Assert.Null(party.TemplateCode);
        Assert.Null(party.Content);
    }

    [Fact]
    public void D7_an_unknown_customer_or_a_template_of_another_type_is_refused()
    {
        WithCompany()
            .When(new SetTemplateForParty(Id(), Guid.NewGuid(), DocumentTypes.SalesInvoice, DocumentLanguages.Et))
            .ThenRefused(DocumentErrors.UnknownCustomer, "customerId");
        WithCompany().GivenExecuted(Template("cm-plain", PlainBody, documentType: DocumentTypes.SalesCreditMemo))
            .When(new SetTemplateForParty(Id(), CustomerC, DocumentTypes.SalesInvoice, null, "cm-plain"))
            .ThenRefused(DocumentErrors.TemplateWrongDocumentType, "templateCode");
    }

    // --- D8 ---------------------------------------------------------------------------------------

    [Fact]
    public void D8_the_company_profile_is_a_versioned_record()
    {
        // #282 (spec seller-master-data decision 7): the profile holds only document settings; the seller is the finance
        // company details, and IBANs are checked by the bank module (bank B2) and company.set-details (SM3).
        var result = Scenario.For(AllModules()).GivenExecuted(NewCompany()).When(Profile());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        result.ThenState(
            DocumentStreams.CompanyProfile(Company),
            new CompanyDocumentProfile(DocumentLanguages.Et, null, null, null, null, null, [], 1));
    }

    [Fact]
    public void D8_an_unsupported_default_language_is_refused() =>
        Scenario.For(AllModules()).GivenExecuted(NewCompany())
            .When(Profile("fi"))
            .ThenRefused(DocumentErrors.ProfileLanguageUnsupported, "defaultLanguage");
}
