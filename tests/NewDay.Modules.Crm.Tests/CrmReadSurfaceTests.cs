using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R44–R47: the CRM read surface (records, queries, lookups), its views (screens as data) and the
/// commands offered on its records. The web app opens these by name, so a missing or renamed one is a
/// broken screen. Reads run on the in-memory kernel (it is an <see cref="IStateStore"/> and an
/// <see cref="IReadModelStore"/>); rows are read by their wire (camelCase) names, as the web app reads them.
/// </summary>
public sealed class CrmReadSurfaceTests
{
    private static ModuleCatalog Catalog => ModuleCatalog.Build(AllModules());

    private static QueryDefinition Query(string name) => Assert.Single(Catalog.Queries, q => q.Name == name);

    private static RecordReadDefinition Record(string entity) => Assert.Single(Catalog.RecordReads, r => r.Entity == entity);

    private static ReadScope Scope(InMemoryKernel kernel, CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? Company, kernel, kernel, kernel.Explainer());

    private static async Task<JsonElement[]> RowsAsync(InMemoryKernel kernel, string query, params (string Name, string Value)[] filters)
    {
        var definition = Assert.Single(kernel.Catalog.Queries, q => q.Name == query);
        var page = await definition.Read(Scope(kernel), new QueryRequest(filters.ToDictionary(f => f.Name, f => f.Value), null, 100), Ct);
        return [.. page.Rows.Select(Wire)];
    }

    private static async Task<JsonElement> ValuesAsync(InMemoryKernel kernel, string entity, string id)
    {
        var definition = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);
        var snapshot = await definition.Read(Scope(kernel), id, Ct);
        Assert.NotNull(snapshot);
        return Wire(snapshot.Values);
    }

    private static string? Text(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.Object && value.TryGetProperty("id", out var id) ? id.GetString() : value.ToString()
            : null;

    private static Dictionary<string, JsonElement> Views() =>
        Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    // --- R44: registration -------------------------------------------------------------------------

    [Fact]
    public void R44_the_crm_module_registers_its_records_with_their_categories()
    {
        var crm = Catalog.RecordReads.Where(r => r.ViewType.Assembly == typeof(CrmModule).Assembly).ToDictionary(r => r.Entity, r => r.Category, StringComparer.Ordinal);

        Assert.Equal(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CrmReadNames.Contact] = CrmStreams.ContactCategory,
                [CrmReadNames.Opportunity] = CrmStreams.OpportunityCategory,
                [CrmReadNames.Interaction] = CrmStreams.InteractionCategory,
                [CrmReadNames.Quote] = CrmStreams.QuoteCategory,
            },
            crm);
    }

    [Fact]
    public void R44_the_crm_queries_have_their_filters()
    {
        Assert.Equal(["companyContactId", "kind"], Query(CrmReadNames.ContactList).Filters.Order(StringComparer.Ordinal));
        Assert.Equal(["contactId", "ownerId", "stage", "status"], Query(CrmReadNames.OpportunityList).Filters.Order(StringComparer.Ordinal));
        Assert.Equal(["contactId", "opportunityId"], Query(CrmReadNames.InteractionList).Filters.Order(StringComparer.Ordinal));
        Assert.Equal(["customerId", "opportunityId", "status"], Query(CrmReadNames.QuoteList).Filters.Order(StringComparer.Ordinal));
        Assert.Equal(
            (CrmReadNames.Contact, CrmReadNames.Opportunity, CrmReadNames.Interaction, CrmReadNames.Quote),
            (Query(CrmReadNames.ContactList).Entity, Query(CrmReadNames.OpportunityList).Entity, Query(CrmReadNames.InteractionList).Entity, Query(CrmReadNames.QuoteList).Entity));
        Assert.All(new[] { CrmReadNames.ContactList, CrmReadNames.OpportunityList, CrmReadNames.InteractionList, CrmReadNames.QuoteList }, q => Assert.Equal(ReadScopeKind.Company, Query(q).Scope));
    }

    [Fact]
    public void R44_the_crm_lookups_are_registered_and_the_slice_1_ones_are_kept()
    {
        var lookups = Catalog.Lookups.Select(l => l.Entity).ToHashSet(StringComparer.Ordinal);

        Assert.Superset(new HashSet<string>([CrmReadNames.Contact, CrmReadNames.Opportunity, CrmReadNames.Stage, CrmReadNames.Quote], StringComparer.Ordinal), lookups);
        Assert.Contains(SalesReadNames.Customer, lookups);
    }

    // --- R45: rows and records ---------------------------------------------------------------------

    [Fact]
    public async Task R45_the_contact_list_shows_companies_and_persons_and_filters_persons_by_company()
    {
        var kernel = NewKernel(NewCompanyContact(), NewPerson(), new CreateContact(Id(), Guid.NewGuid(), ContactKind.Person, "Jaan Tamm"));

        var all = await RowsAsync(kernel, CrmReadNames.ContactList);
        var ofK = await RowsAsync(kernel, CrmReadNames.ContactList, ("companyContactId", ContactK.ToString("D")));
        var companies = await RowsAsync(kernel, CrmReadNames.ContactList, ("kind", "company"));

        Assert.Equal(["Jaan Tamm", "Mari Maasikas", "Põhja Puit OÜ"], all.Select(r => Text(r, "name")).Order(StringComparer.Ordinal));
        var mari = Assert.Single(ofK);
        Assert.Equal((PersonP.ToString("D"), "person", "mari@pohjapuit.ee"), (Text(mari, "id"), Text(mari, "kind"), Text(mari, "email")));
        Assert.Equal("Põhja Puit OÜ", Text(mari, "companyName"));
        Assert.Equal(ContactK.ToString("D"), Text(Assert.Single(companies), "id"));
    }

    [Fact]
    public async Task R45_the_contact_record_shows_its_kind_company_and_linked_parties()
    {
        var kernel = NewKernel(NewCompanyContact(), NewPerson(), new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC));

        var k = await ValuesAsync(kernel, CrmReadNames.Contact, ContactK.ToString("D"));
        var p = await ValuesAsync(kernel, CrmReadNames.Contact, PersonP.ToString("D"));

        Assert.Equal(("Põhja Puit OÜ", "company"), (Text(k, "name"), Text(k, "kind")));
        Assert.Contains(CustomerC.ToString("D"), k.GetProperty("parties").ToString(), StringComparison.Ordinal);
        Assert.Equal(ContactK.ToString("D"), Text(p, "company"));
    }

    [Fact]
    public async Task R45_the_opportunity_list_filters_by_stage_status_and_contact()
    {
        var other = Guid.NewGuid();
        var kernel = NewKernel(
            NewCompanyContact(), NewPerson(),
            NewOpportunity(), NewOpportunity(other, stage: "PROPOSAL", contactId: PersonP, amount: 5_000m),
            new LoseOpportunity(Id(), other, Nov30, "Price"));

        var all = await RowsAsync(kernel, CrmReadNames.OpportunityList);
        var open = await RowsAsync(kernel, CrmReadNames.OpportunityList, ("status", "open"));
        var inQualify = await RowsAsync(kernel, CrmReadNames.OpportunityList, ("stage", "QUALIFY"));
        var ofP = await RowsAsync(kernel, CrmReadNames.OpportunityList, ("contactId", PersonP.ToString("D")));

        Assert.Equal(2, all.Length);
        var o = Assert.Single(open);
        Assert.Equal((OpportunityO.ToString("D"), "Website rebuild", "QUALIFY", "Qualification"), (Text(o, "id"), Text(o, "name"), Text(o, "stage"), Text(o, "stageName")));
        Assert.Equal(12_000.00m, o.GetProperty("amount").GetDecimal());
        Assert.Equal(OpportunityO.ToString("D"), Text(Assert.Single(inQualify), "id"));
        var lost = Assert.Single(ofP);
        Assert.Equal((other.ToString("D"), "lost"), (Text(lost, "id"), Text(lost, "status")));
    }

    [Fact]
    public async Task R45_the_interaction_list_shows_an_opportunitys_and_a_contacts_interactions()
    {
        var call = Guid.NewGuid();
        var task = Guid.NewGuid();
        var kernel = NewKernel(
            NewCompanyContact(), NewPerson(), NewOpportunity(),
            new LogInteraction(Id(), call, InteractionKind.Call, "Intro call", new DateTimeOffset(2026, 11, 5, 9, 30, 0, TimeSpan.Zero), PersonP, OpportunityO),
            new LogInteraction(Id(), task, InteractionKind.Task, "Send the offer", ContactId: ContactK, DueDate: Nov30));

        var ofO = await RowsAsync(kernel, CrmReadNames.InteractionList, ("opportunityId", OpportunityO.ToString("D")));
        var ofK = await RowsAsync(kernel, CrmReadNames.InteractionList, ("contactId", ContactK.ToString("D")));

        var c = Assert.Single(ofO);
        Assert.Equal((call.ToString("D"), "call", "Intro call"), (Text(c, "id"), Text(c, "kind"), Text(c, "subject")));
        var t = Assert.Single(ofK);
        Assert.Equal((task.ToString("D"), "task", "open"), (Text(t, "id"), Text(t, "kind"), Text(t, "status")));
    }

    [Fact]
    public async Task R45_the_quote_record_shows_the_display_number_status_totals_and_invoice()
    {
        var kernel = NewKernel(NewQuote(), Issue(), new ReviseSalesQuote(Id(), QuoteQ), Issue(), Accept(Nov5), InvoiceFromQuote());

        var q = await ValuesAsync(kernel, CrmReadNames.Quote, QuoteQ.ToString("D"));

        Assert.Equal(("SQ-1/2", "accepted", "SI-1"), (Text(q, "number"), Text(q, "status"), Text(q, "invoiceNo")));
        Assert.Equal((350.00m, 84.00m, 434.00m), (q.GetProperty("net").GetDecimal(), q.GetProperty("tax").GetDecimal(), q.GetProperty("total").GetDecimal()));
        Assert.Equal(CustomerC.ToString("D"), Text(q, "customer"));
        Assert.Equal(2, q.GetProperty("lines").GetArrayLength());
    }

    [Fact]
    public async Task R45_the_quote_list_filters_by_customer_and_status_and_a_draft_has_no_number()
    {
        var kernel = NewKernel(NewCustomer(CustomerD, "Beta AS"), NewQuote(), Issue(), NewQuote(QuoteQ2, customerId: CustomerD));

        var sent = await RowsAsync(kernel, CrmReadNames.QuoteList, ("status", "sent"));
        var ofD = await RowsAsync(kernel, CrmReadNames.QuoteList, ("customerId", CustomerD.ToString("D")));

        var s = Assert.Single(sent);
        Assert.Equal((QuoteQ.ToString("D"), "SQ-1", CustomerName), (Text(s, "id"), Text(s, "number"), Text(s, "customerName")));
        Assert.Equal(434.00m, s.GetProperty("total").GetDecimal());
        var d = Assert.Single(ofD);
        Assert.Equal((QuoteQ2.ToString("D"), "draft"), (Text(d, "id"), Text(d, "status")));
        Assert.Null(Text(d, "number"));
    }

    [Fact]
    public async Task R45_lists_show_only_the_callers_company()
    {
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        var kernel = NewKernel(NewCompanyContact());
        Given(kernel, other, new Finance.CreateCompany(Id(), other.Company.Value, "Other OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)), ApplyPack(), NewCompanyContact(Guid.NewGuid(), "Other company's contact"));

        var definition = Assert.Single(kernel.Catalog.Queries, q => q.Name == CrmReadNames.ContactList);
        var ours = await definition.Read(Scope(kernel), new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);
        var theirs = await definition.Read(Scope(kernel, other.Company), new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);

        Assert.Equal("Põhja Puit OÜ", Text(Wire(Assert.Single(ours.Rows)), "name"));
        Assert.Equal("Other company's contact", Text(Wire(Assert.Single(theirs.Rows)), "name"));
    }

    [Fact]
    public async Task R45_the_stage_lookup_lists_the_current_pipeline_in_order()
    {
        var kernel = NewKernel();
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == CrmReadNames.Stage);

        var defaults = await lookup.Search(Scope(kernel), "", 20, Ct);
        Run(kernel, new DefinePipeline(Id(), [new("LEAD", "Lead", 5), new("PROPOSAL", "Proposal", 50)]));
        var defined = await lookup.Search(Scope(kernel), "", 20, Ct);

        Assert.Equal(["QUALIFY", "ANALYSIS", "PROPOSAL", "NEGOTIATION"], defaults.Select(o => o.Id));
        Assert.Equal("Qualification", defaults[0].Label);
        Assert.Equal(["LEAD", "PROPOSAL"], defined.Select(o => o.Id));
    }

    [Fact]
    public async Task R45_the_contact_lookup_finds_contacts_by_name()
    {
        var kernel = NewKernel(NewCompanyContact(), NewPerson());
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == CrmReadNames.Contact);

        var found = await lookup.Search(Scope(kernel), "Mari", 20, Ct);

        Assert.Equal(PersonP.ToString("D"), Assert.Single(found).Id);
        Assert.Equal("Mari Maasikas", found[0].Label);
    }

    // --- R46: views --------------------------------------------------------------------------------

    [Fact]
    public void R46_the_crm_module_ships_its_forms_and_lists()
    {
        var views = Views();

        Assert.Equal(("form", "contact.create"), (Str(views["contact.create"], "kind"), Str(views["contact.create"], "command")));
        Assert.Equal(("grid", CrmReadNames.ContactList), (Str(views["contact.list"], "kind"), Str(views["contact.list"], "query")));
        Assert.Equal(("form", "crm.create-opportunity"), (Str(views["crm.opportunity"], "kind"), Str(views["crm.opportunity"], "command")));
        Assert.Equal(("grid", CrmReadNames.OpportunityList), (Str(views["crm.opportunity-list"], "kind"), Str(views["crm.opportunity-list"], "query")));
        Assert.Equal(("form", "crm.log-interaction"), (Str(views["crm.interaction"], "kind"), Str(views["crm.interaction"], "command")));
        Assert.Equal(("form", "sales.create-quote"), (Str(views["sales.quote"], "kind"), Str(views["sales.quote"], "command")));
        Assert.Equal(("grid", CrmReadNames.QuoteList), (Str(views["sales.quote-list"], "kind"), Str(views["sales.quote-list"], "query")));
        Assert.Contains("stage", views["crm.opportunity-list"].GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("field").GetString()));
    }

    [Fact]
    public void R46_the_quote_form_shows_live_totals_from_the_simulated_quote_event_without_journal_lines()
    {
        var quote = Views()["sales.quote"];

        var totals = quote.GetProperty("totals").EnumerateArray().Select(t => (Str(t, "event"), Str(t, "field"))).ToArray();
        Assert.Equal(new (string?, string?)[] { ("sales.quote-created", "net"), ("sales.quote-created", "tax"), ("sales.quote-created", "total") }, totals);
        Assert.NotEqual("journal-lines", Str(quote, "preview"));
        var fields = quote.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("fields").EnumerateArray()).Select(f => f.GetProperty("field").GetString()).ToArray();
        Assert.Superset(new HashSet<string?>(["customerId", "quoteDate", "validUntil", "currency", "lines"]), fields.ToHashSet());
    }

    [Fact]
    public void R46_the_slice_1_views_are_still_there() =>
        Assert.Superset(new HashSet<string>(["sales.invoice", "sales.credit-memo", "customer.list", "sales.invoice-list"], StringComparer.Ordinal), Views().Keys.ToHashSet(StringComparer.Ordinal));

    // --- R47: record actions -----------------------------------------------------------------------

    [Fact]
    public void R47_an_accepted_quote_offers_create_invoice_with_the_quote_prefilled()
    {
        var actions = Record(CrmReadNames.Quote).Actions;

        var invoice = Assert.Single(actions, a => a.Command == "sales.post-invoice");
        Assert.Equal("$self", invoice.Prefill["quoteId"]);
        Assert.Equal("$today", invoice.Prefill["postingDate"]);
        Assert.Equal(("status", "accepted"), (invoice.WhenField, invoice.WhenEquals));
        Assert.Equal("en", invoice.Labels?.Keys.Order(StringComparer.Ordinal).First());
    }

    [Theory]
    [InlineData("sales.issue-quote", "draft")]
    [InlineData("sales.update-quote", "draft")]
    [InlineData("sales.accept-quote", "sent")]
    [InlineData("sales.decline-quote", "sent")]
    public void R47_quote_actions_follow_the_status(string command, string status)
    {
        var action = Assert.Single(Record(CrmReadNames.Quote).Actions, a => a.Command == command);

        Assert.Equal("$self", action.Prefill["quoteId"]);
        Assert.Equal(("status", status), (action.WhenField, action.WhenEquals));
    }

    [Theory]
    [InlineData("crm.move-opportunity")]
    [InlineData("crm.win-opportunity")]
    [InlineData("crm.lose-opportunity")]
    public void R47_an_open_opportunity_offers_move_win_and_lose(string command)
    {
        var action = Assert.Single(Record(CrmReadNames.Opportunity).Actions, a => a.Command == command);

        Assert.Equal("$self", action.Prefill["opportunityId"]);
        Assert.Equal(("status", "open"), (action.WhenField, action.WhenEquals));
    }

    [Fact]
    public void R47_an_opportunity_offers_a_new_quote_and_a_contact_offers_an_interaction_and_an_opportunity()
    {
        Assert.Equal("$self", Assert.Single(Record(CrmReadNames.Opportunity).Actions, a => a.Command == "sales.create-quote").Prefill["opportunityId"]);
        Assert.Equal("$self", Assert.Single(Record(CrmReadNames.Contact).Actions, a => a.Command == "crm.log-interaction").Prefill["contactId"]);
        Assert.Equal("$self", Assert.Single(Record(CrmReadNames.Contact).Actions, a => a.Command == "crm.create-opportunity").Prefill["contactId"]);
    }

    private static string? Str(JsonElement view, string property) =>
        view.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
