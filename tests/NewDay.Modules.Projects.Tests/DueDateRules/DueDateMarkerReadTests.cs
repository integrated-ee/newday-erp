using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.DueDateRules.DueDateKit;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md, the #626 amendment (Model §4 "Record views", "The data (#626)"): the
/// <c>sales-invoice</c> and <c>purchase-invoice</c> records carry <c>dueDateRule</c>, the posted event's <c>dueDateRule</c>
/// (RDN58b). Records are read as <c>GET /records/{entity}/{number}</c> answers, by wire name. Every command is simulated before
/// it is executed (the kit).
/// </summary>
public sealed class DueDateMarkerReadTests
{
    private const string SalesInvoice = "sales-invoice";
    private const string PurchaseInvoice = "purchase-invoice";

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private static ReadScope Scope(InMemoryKernel kernel, CompanyId company) =>
        new(TestContexts.Default.Tenant, company, kernel, kernel, kernel.Explainer()) { Committed = kernel };

    /// <summary>The record's values as wire JSON.</summary>
    private static async Task<JsonObject> RecordAsync(InMemoryKernel kernel, string entity, string number, CompanyId? company = null)
    {
        var read = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);
        var snapshot = await read.Read(Scope(kernel, company ?? Company), number, Ct)
            ?? throw new Xunit.Sdk.XunitException($"{entity}/{number} must exist.");
        return JsonSerializer.SerializeToNode(snapshot.Values, snapshot.Values.GetType(), Wire)!.AsObject();
    }

    /// <summary>The record's <c>dueDateRule</c>; the member must be on the wire (null when not set).</summary>
    private static async Task<string?> MarkerAsync(InMemoryKernel kernel, string entity, string number, CompanyId? company = null)
    {
        var record = await RecordAsync(kernel, entity, number, company);
        Assert.True(record.ContainsKey("dueDateRule"), $"{entity}/{number} has no member dueDateRule: {record.ToJsonString()}");
        return record["dueDateRule"] is JsonValue v ? v.GetValue<string>() : null;
    }

    private static string DueDateOf(JsonObject record) => record["dueDate"]!.GetValue<string>();

    // ==== RDN58b ==============================================================================================================

    [Fact]
    public async Task RDN58b_V1_and_P21_in_A_bound_to_toy_month_end_carry_the_marker_on_their_records()
    {
        // [SCENARIO] RDN58b, the first two: V1 and P21 in A (bound as RDN50) read dueDateRule toy.month-end.
        var w = Rdn50(withB: true);
        var si = SalesPosted(Commit(w, V1())).No;
        var pi = PurchasePosted(Commit(w, P21())).No;

        Assert.Equal(DueDateToys.MonthEnd, await MarkerAsync(w.Kernel, SalesInvoice, si));
        Assert.Equal(DueDateToys.MonthEnd, await MarkerAsync(w.Kernel, PurchaseInvoice, pi));
        Assert.Equal("2026-11-30", DueDateOf(await RecordAsync(w.Kernel, SalesInvoice, si)));
        Assert.Equal("2026-11-30", DueDateOf(await RecordAsync(w.Kernel, PurchaseInvoice, pi)));
    }

    [Fact]
    public async Task RDN58b_an_explicit_due_date_in_A_and_every_invoice_of_unbound_B_read_null()
    {
        // [SCENARIO] RDN58b, the others: V1 with dueDate 20 Nov and P21 with dueDate 30 Nov in A (the rule is not asked, even
        // though 30 Nov is the date toy.month-end would give); V1 and P21 in B (unbound).
        var w = Rdn50(withB: true);
        var siExplicit = SalesPosted(Commit(w, V1(new DateOnly(2026, 11, 20)))).No;
        var piExplicit = PurchasePosted(Commit(w, P21(Nov30, "A-1002"))).No;
        var siB = SalesPosted(Commit(w, V1(), InB)).No;
        var piB = PurchasePosted(Commit(w, P21(), InB)).No;

        Assert.Null(await MarkerAsync(w.Kernel, SalesInvoice, siExplicit));
        Assert.Null(await MarkerAsync(w.Kernel, PurchaseInvoice, piExplicit));
        Assert.Equal("2026-11-20", DueDateOf(await RecordAsync(w.Kernel, SalesInvoice, siExplicit)));
        Assert.Equal("2026-11-30", DueDateOf(await RecordAsync(w.Kernel, PurchaseInvoice, piExplicit)));

        Assert.Null(await MarkerAsync(w.Kernel, SalesInvoice, siB, CompanyB));
        Assert.Null(await MarkerAsync(w.Kernel, PurchaseInvoice, piB, CompanyB));
        Assert.Equal("2026-11-19", DueDateOf(await RecordAsync(w.Kernel, SalesInvoice, siB, CompanyB)));
        Assert.Equal("2026-11-17", DueDateOf(await RecordAsync(w.Kernel, PurchaseInvoice, piB, CompanyB)));
    }

    [Fact]
    public async Task RDN58b_the_record_shows_the_name_of_the_provider_whatever_it_answered()
    {
        // [SCENARIO] RDN58b with G-TOY-DUE's toy.pass, which gives `previous` (the built-in date, 19 Nov), and the
        // record still names it, as decision 11 names the bound provider "whatever it answered".
        var w = World();
        Bind(w, DueDateToys.Pass);

        var si = SalesPosted(Commit(w, V1())).No;

        Assert.Equal(DueDateToys.Pass, await MarkerAsync(w.Kernel, SalesInvoice, si));
        Assert.Equal("2026-11-19", DueDateOf(await RecordAsync(w.Kernel, SalesInvoice, si)));
    }

    [Fact]
    public async Task RDN58b_RDN41s_invoice_without_a_binding_reads_null_and_a_later_binding_does_not_mark_it()
    {
        // [SCENARIO] RDN58 / RDN41: an invoice posted unbound has dueDateRule null, and binding afterwards changes no posted record.
        var w = World();
        var si = SalesPosted(Commit(w, V1())).No;
        var pi = PurchasePosted(Commit(w, P21())).No;

        Bind(w, DueDateToys.MonthEnd);

        Assert.Null(await MarkerAsync(w.Kernel, SalesInvoice, si));
        Assert.Null(await MarkerAsync(w.Kernel, PurchaseInvoice, pi));
    }

    [Fact]
    public async Task Replaying_the_log_rebuilds_the_same_invoice_records_with_their_markers()
    {
        // [INVARIANT] Replaying events rebuilds identical state (CLAUDE.md), for the invoices' dueDateRule.
        var w = Rdn50();
        var si = SalesPosted(Commit(w, V1())).No;
        var pi = PurchasePosted(Commit(w, P21())).No;
        var si2 = SalesPosted(Commit(w, V1(new DateOnly(2026, 11, 20)))).No;

        var replayed = w.Kernel.Replay();

        foreach (var (entity, number) in new[] { (SalesInvoice, si), (PurchaseInvoice, pi), (SalesInvoice, si2) })
        {
            Assert.Equal((await RecordAsync(w.Kernel, entity, number)).ToJsonString(), (await RecordAsync(replayed, entity, number)).ToJsonString());
        }

        Assert.Equal((DueDateToys.MonthEnd, (string?)null), (await MarkerAsync(replayed, SalesInvoice, si), await MarkerAsync(replayed, SalesInvoice, si2)));
    }
}
