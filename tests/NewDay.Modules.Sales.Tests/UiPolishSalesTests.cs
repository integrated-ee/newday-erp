using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/ui-polish.md section 1 (#246): credit memos have a list, the credit memo picker offers only invoices that
/// can still be credited (with date and total), a credit memo carries an optional reason and a status tag, and the
/// invoice's credit memo is a link. U46 (number series) is here too because only the sales module draws numbers in
/// these tests.
/// </summary>
public sealed class UiPolishSalesTests
{
    private static ReadScope Scope(InMemoryKernel kernel, IStateStore? store = null) => new(TestContexts.Default.Tenant, Company, store ?? kernel, kernel, kernel.Explainer());

    private static Dictionary<string, JsonElement> Views(InMemoryKernel kernel) =>
        kernel.Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static string? Str(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static PostSalesInvoice Invoice124() => new(Id(), CustomerC, Nov5, [Line(1m, 100m)]);

    private static PostSalesCreditMemo CreditWithReason(string invoiceNo, string? reason) => new(Id(), invoiceNo, Nov5, Reason: reason);

    private static async Task<IReadOnlyList<LookupOption>> InvoicePicker(InMemoryKernel kernel, string text, IStateStore? store = null, int limit = LookupDefinition.DefaultLimit) =>
        await Assert.Single(kernel.Catalog.Lookups, l => l.Entity == SalesReadNames.Invoice).Search(Scope(kernel, store), text, limit, Ct);

    private static async Task<RecordSnapshot> RecordAsync(InMemoryKernel kernel, string entity, string id) =>
        await Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity).Read(Scope(kernel), id, Ct)
        ?? throw new InvalidOperationException($"{entity}/{id} has no record.");

    // ---- U10 the credit memo list --------------------------------------------------------------------------------

    [Fact]
    public void U10_the_sales_module_ships_a_grid_view_of_the_posted_credit_memos_after_the_invoice_list()
    {
        // [SCENARIO] U10: "There is no credit memo list": the query existed, no grid view used it. The view is a list of
        // the sales section (no setup section), titled in both languages, with the columns a person reads first.
        var kernel = NewKernel(null);
        var views = Views(kernel);

        Assert.True(views.TryGetValue(SalesReadNames.CreditMemoList, out var list), "sales.credit-memo-list must be a shipped view.");
        Assert.Equal(("grid", SalesReadNames.CreditMemoList), (Str(list, "kind"), Str(list, "query")));
        Assert.Equal(("Sales credit memos", "Müügi kreeditarved"), (Str(list.GetProperty("title"), "en"), Str(list.GetProperty("title"), "et")));
        // Amended by docs/specs/issued-numbers-and-annex-warnings.md IN18 (#409): the issued number follows the number.
        Assert.Equal(
            ["number", "issuedNo", "invoiceNo", "customerName", "postingDate", "total"],
            list.GetProperty("columns").EnumerateArray().Select(c => Str(c, "field")).ToArray());
        // Amended by docs/specs/reports-and-navigation-ui.md RN60 (#365): the sales lists are the Sales section, and the
        // order in it is navOrder (the credit memo list right after the invoice list), not the order of GET /views.
        Assert.True(list.TryGetProperty("section", out var section), "the credit memo list must name its section (RN60).");
        Assert.Equal("sales", section.GetProperty("id").GetString());
        Assert.Equal(views[SalesReadNames.InvoiceList].GetProperty("navOrder").GetInt32() + 10, list.GetProperty("navOrder").GetInt32());
    }

    // ---- U11, U12 the credit memo picker -------------------------------------------------------------------------

    [Fact]
    public async Task U11_the_credit_memo_picker_offers_only_invoices_not_yet_credited_with_customer_date_and_total()
    {
        // [SCENARIO] U11: SI-1 (434.00) credited by SC-1; SI-2 and SI-3 (124.00) posted. The old picker offered SI-1 and
        // the refusal came after picking; now SI-1 is never offered, by any text.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), Invoice124(), Invoice124(), CreditMemo("SI-1", Nov5));

        var all = await InvoicePicker(kernel, "");
        var si1 = await InvoicePicker(kernel, "si-1");

        Assert.Equal(["SI-2", "SI-3"], all.Select(o => o.Id).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(si1);
        var si2 = Assert.Single(all, o => o.Id == "SI-2");
        Assert.Equal("SI-2", si2.Label);
        Assert.Equal("Acme OÜ · 2026-11-05 · 124.00 EUR", si2.Detail);
    }

    [Fact]
    public async Task U11_an_invoice_leaves_the_picker_in_the_commit_that_credits_it_and_a_simulated_credit_leaves_it_there()
    {
        // [SCENARIO] U11 with paged-read-models L25 (read your writes) and L37 (simulate writes nothing).
        var kernel = NewKernel(null, NewCustomer(), Invoice124(), Invoice124());

        kernel.Simulate(TestContexts.Default, CommandPlan.Of(CreditMemo("SI-1", Nov5)));
        var afterSimulate = await InvoicePicker(kernel, "");
        Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov5));
        var afterCredit = await InvoicePicker(kernel, "");

        Assert.Equal(["SI-1", "SI-2"], afterSimulate.Select(o => o.Id).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["SI-2"], afterCredit.Select(o => o.Id).ToArray());
    }

    [Fact]
    public async Task U12_with_300_credited_invoices_the_picker_reads_only_the_options_it_returns()
    {
        // [SCENARIO] U12: filtering credited invoices out after reading them would read all 300; the picker must read
        // O(limit) (a list index of the invoices that can be credited).
        var kernel = NewKernel(null, NewCustomer());
        for (var i = 1; i <= 300; i++)
        {
            Run(kernel, TestContexts.Default, Invoice124());
            Run(kernel, TestContexts.Default, CreditMemo("SI-" + i.ToString(CultureInfo.InvariantCulture), Nov5));
        }

        Run(kernel, TestContexts.Default, Invoice124());
        Run(kernel, TestContexts.Default, Invoice124());
        var store = new CountingStateStore(kernel);

        var options = await InvoicePicker(kernel, "", store);

        Assert.Equal(["SI-301", "SI-302"], options.Select(o => o.Id).Order(StringComparer.Ordinal).ToArray());
        var bound = (4 * (LookupDefinition.DefaultLimit + 1)) + 20;
        Assert.True(store.StatesRead <= bound, $"the picker read {store.StatesRead} states (bound {bound}); it must not read the credited invoices.");
    }

    // ---- U13, U14 the reason -------------------------------------------------------------------------------------

    [Fact]
    public async Task U13_a_reason_is_trimmed_onto_the_posted_event_and_shown_on_the_credit_memo_record()
    {
        // [SCENARIO] U13. The scenario DSL also checks simulate and execute give the same events (invariant).
        var result = WithCustomer().GivenExecuted(V1Invoice()).When(CreditWithReason("SI-1", "  Wrong unit price  "));

        var posted = Assert.IsType<SalesCreditMemoPosted>(Assert.Single(result.Executed.Events, e => e.Event is SalesCreditMemoPosted).Event);
        Assert.Equal("Wrong unit price", posted.Reason);
        var simulated = Assert.IsType<SalesCreditMemoPosted>(Assert.Single(result.Simulated.Events, e => e.Event is SalesCreditMemoPosted).Event);
        Assert.Equal("Wrong unit price", simulated.Reason);

        var view = Assert.IsType<SalesCreditMemoView>((await RecordAsync(result.Kernel, SalesReadNames.CreditMemo, "SC-1")).Values);
        Assert.Equal("Wrong unit price", view.Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task U13_no_reason_or_only_spaces_is_a_null_reason(string? reason)
    {
        var result = WithCustomer().GivenExecuted(V1Invoice()).When(CreditWithReason("SI-1", reason));

        var posted = Assert.IsType<SalesCreditMemoPosted>(Assert.Single(result.Executed.Events, e => e.Event is SalesCreditMemoPosted).Event);
        Assert.Null(posted.Reason);
        var view = Assert.IsType<SalesCreditMemoView>((await RecordAsync(result.Kernel, SalesReadNames.CreditMemo, "SC-1")).Values);
        Assert.Null(view.Reason);
    }

    [Fact]
    public void U13_a_credit_memo_event_stored_before_reasons_reads_back_with_a_null_reason()
    {
        // [SCENARIO] U13: the event contract grew an optional member; the stored JSON of an older event has none.
        var withReason = WithCustomer().GivenExecuted(V1Invoice()).When(CreditWithReason("SI-1", "Wrong price"));
        var posted = (SalesCreditMemoPosted)Assert.Single(withReason.Executed.Events, e => e.Event is SalesCreditMemoPosted).Event;
        var json = JsonNode.Parse(KernelJson.Serialize(posted))!.AsObject();
        Assert.True(json.Remove("reason"), "the stored event names the member 'reason'.");

        var old = JsonSerializer.Deserialize<SalesCreditMemoPosted>(json.ToJsonString(), KernelJson.Options);

        Assert.NotNull(old);
        Assert.Null(old.Reason);
        Assert.Equal(Json(posted with { Reason = null }), Json(old));
    }

    [Fact]
    public void U14_a_reason_of_251_characters_is_refused_on_the_reason_field_and_nothing_posts()
    {
        // [SCENARIO] U14: the DSL runs simulate first; both must refuse the same way.
        var result = WithCustomer().GivenExecuted(V1Invoice()).When(CreditWithReason("SI-1", new string('x', 251)))
            .ThenRefused(SalesErrors.CreditMemoReasonTooLong, "reason");

        Assert.Contains(result.Simulated.Errors, e => e.Code == SalesErrors.CreditMemoReasonTooLong && e.Field == "reason");
        Assert.Empty(result.Executed.Events);
        Assert.DoesNotContain(result.Kernel.Journal, e => e.Entry.DocumentNo is { } no && no.StartsWith("SC-", StringComparison.Ordinal));
        Assert.Equal("credit-memo.reason-too-long", SalesErrors.CreditMemoReasonTooLong);
    }

    [Fact]
    public void U14_a_reason_of_exactly_250_characters_posts_and_counts_after_trimming()
    {
        var reason = new string('x', 250);

        var result = WithCustomer().GivenExecuted(V1Invoice()).When(CreditWithReason("SI-1", "  " + reason + "  ")).ThenNumbers("SC-1");

        Assert.Equal(reason, ((SalesCreditMemoPosted)Assert.Single(result.Executed.Events, e => e.Event is SalesCreditMemoPosted).Event).Reason);
    }

    [Fact]
    public void U13_the_reason_is_an_optional_labelled_member_of_the_command_in_both_languages()
    {
        // [SCENARIO] U13: one contract; the form, REST and MCP get the field from the record (design rule 5).
        var member = Assert.Single(ReadMembers.Of(typeof(PostSalesCreditMemo)), m => m.Name == "reason");
        Assert.Equal(typeof(string), member.Property.PropertyType);
        var labels = member.All<LabelAttribute>().ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);
        Assert.Equal("Reason", labels["en"]);
        Assert.Equal("Põhjus", labels["et"]);
        Assert.Null(new PostSalesCreditMemo(Id(), "SI-1", Nov5).Reason);
    }

    // ---- U15, U16, U17 records and the form ----------------------------------------------------------------------

    [Fact]
    public void U15_the_invoices_credit_memo_number_is_a_reference_to_the_credit_memo_record()
    {
        // [SCENARIO] U15: "Credit memo: SC-2 in the details is plain text, not a link".
        var member = Assert.Single(ReadMembers.Of(typeof(SalesInvoiceView)), m => m.Name == "creditMemoNo");

        Assert.Equal(SalesReadNames.CreditMemo, member.Get<ReferenceAttribute>()?.Entity);
    }

    [Fact]
    public async Task U16_a_credit_memo_record_has_a_posted_status_tag()
    {
        // [SCENARIO] U16: "A credit memo record has no status tag". Amended by standalone credit memos SCM14/SCM20
        // (#405): a standalone credit memo can be reversed, so the status also offers reversed.
        var result = WithCustomer().GivenExecuted(V1Invoice()).When(CreditMemo("SI-1", Nov5));
        var record = Assert.Single(result.Kernel.Catalog.RecordReads, r => r.Entity == SalesReadNames.CreditMemo);

        Assert.Equal("status", record.StatusField);
        var view = Assert.IsType<SalesCreditMemoView>((await RecordAsync(result.Kernel, SalesReadNames.CreditMemo, "SC-1")).Values);
        Assert.Equal("posted", view.Status);
        var options = Assert.Single(ReadMembers.Of(typeof(SalesCreditMemoView)), m => m.Name == "status").All<OptionAttribute>()
            .Select(o => (o.Value, o.Language, o.Text)).Order().ToArray();
        Assert.Equal([("posted", "en", "Posted"), ("posted", "et", "Kinnitatud"), ("reversed", "en", "Reversed"), ("reversed", "et", "Tühistatud")], options);
    }

    [Fact]
    public void U17_the_credit_memo_form_has_the_reason_field()
    {
        var form = Views(NewKernel(null))["sales.credit-memo"];

        var fields = form.GetProperty("sections").EnumerateArray()
            .SelectMany(s => s.GetProperty("fields").EnumerateArray())
            .Select(f => Str(f, "field"))
            .ToList();

        Assert.Contains("reason", fields);
        Assert.True(fields.IndexOf("reason") > fields.IndexOf("postingDate"), "the reason comes after the dates.");
        Assert.All(form.GetProperty("totals").EnumerateArray(), t => Assert.Equal("sales.credit-memo-posted", Str(t, "event")));
    }

    // ---- U46 number series ---------------------------------------------------------------------------------------

    [Fact]
    public async Task U46_the_number_series_list_shows_the_last_committed_and_the_next_number()
    {
        // [SCENARIO] U46: SI-1 and SI-2 committed, a third invoice only simulated: last SI-2, next SI-3. SC was never
        // drawn from: last none, next SC-1. The record of SI has the same values.
        var kernel = NewKernel(null, NewCustomer(), Invoice124(), Invoice124());
        kernel.Simulate(TestContexts.Default, CommandPlan.Of(Invoice124()));

        var rows = await PagedReadProbe.AllAsync<NumberSeriesRow>(kernel, FinanceReadNames.NumberSeriesList, null, QueryDefinition.DefaultLimit, Ct);

        var si = Assert.Single(rows, r => r.Code == SalesNumberSeries.Invoice);
        Assert.Equal(("SI", "SI-", 0, "SI-2", "SI-3"), (si.Id, si.Prefix, si.Width, si.LastNumber, si.NextNumber));
        var sc = Assert.Single(rows, r => r.Code == SalesNumberSeries.CreditMemo);
        Assert.Null(sc.LastNumber);
        Assert.Equal("SC-1", sc.NextNumber);
        Assert.Equal(rows.Select(r => r.Code).Order(StringComparer.Ordinal), rows.Select(r => r.Code));

        var record = await RecordAsync(kernel, FinanceReadNames.NumberSeries, "SI");
        Assert.Equal(si, record.Values);
        Assert.Equal(NumberSeries.Definition(Company, "SI"), record.Stream);
        Assert.Equal(2L, await ((IStateStore)kernel).LastNumberAsync(TestContexts.Default.Tenant, Company, "SI", Ct));
    }
}
