using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §8 "Numbering: the default and a bound provider" in memory: RDN80
/// (on the commands this project has: customers, vendors, sales and purchase orders and invoices, credit memos, stock),
/// RDN81–RDN84, RDN91–RDN94, and the request each kind asks with (Model §3, the sites table). Refusals are
/// <see cref="NumberingRefusalTests"/>; PostgreSQL is <see cref="NumberingPostgresTests"/>.
/// </summary>
public sealed class NumberingScenarioTests
{
    private static string Expected(InMemoryKernel kernel, string series, long sequence)
    {
        var definition = kernel.Find(series) ?? throw new Xunit.Sdk.XunitException($"No series {series}.");
        return NumberSeries.Format(definition.Prefix, definition.Width, sequence);
    }

    // ==== RDN80 ===============================================================================================================

    /// <summary>A command of each kind this project can run on G-NUM, with the series it draws by default.</summary>
    public static TheoryData<string> Kinds() => ["customer", "vendor", "sales.order", "purchase.order", "sales.invoice", "purchase.invoice", "sales.credit-memo", "stock.movement"];

    private static (Command Command, string Series) KindCommand(NumWorld w, string kind) => kind switch
    {
        "customer" => (NewCustomerC3(), "C"),
        "vendor" => (Vendor(Guid.NewGuid(), "Kolmas tarnija OÜ"), "V"),
        "sales.order" => (OrderAt(Main), "SO"),
        "purchase.order" => (CreatePo(V1, Nov(3), Main, PoLine(W, 1m, 10.00m)), "PO"),
        "sales.invoice" => (V1Invoice(), "SI"),
        "purchase.invoice" => (Invoice(OrdersTestData.V1, "A-1", Nov(5), Unmatched("Paper", 1m, 100.00m, OtherExpense)), "PI"),
        "sales.credit-memo" => (V4(No(Run(w.Kernel, V1Invoice()))), "SC"),
        "stock.movement" => (StockIn(Nov(2), Shop, W, 1m, 10.00m), "ST"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void RDN80_unbound_every_command_draws_its_default_series_as_today_and_reads_the_binding_at_version_0(string kind)
    {
        // [SCENARIO] RDN80. Decision 18: an unbound company never reads the prefixes record for a draw.
        var w = World(toys: false);
        var (command, series) = KindCommand(w, kind);
        var last = w.Kernel.LastSequence(Company, series);

        var result = Commit(w, command);

        var drawn = Drawn(result);
        Assert.Equal((series, last + 1, Expected(w.Kernel, series, last + 1)), (drawn.Series, drawn.Sequence, drawn.Value));
        Assert.Single(Reads(result), r => r == BindingOf(Company) + "@0");
        Assert.False(ReadsPrefixes(result, Company), "An unbound draw must not read number-series.prefixes.");
    }

    [Fact]
    public void RDN80_a_command_refused_before_it_draws_gains_no_binding_read()
    {
        // [SCENARIO] RDN80, last clause: V5 (no lines) is refused before it draws.
        var w = World(toys: false);

        var result = w.Kernel.Execute(Person, CommandPlan.Of(SalesInvoice(C1, Nov(5))));

        Assert.False(result.Committed);
        Assert.Empty(result.Numbers);
        Assert.DoesNotContain(BindingOf(Company) + "@0", Reads(result));
    }

    [Fact]
    public void RDN80_unbound_the_toy_providers_installed_are_never_asked()
    {
        // Rule-bindings decision 7: an unbound company runs the built-in rule only.
        var w = World();

        Commit(w, V1Invoice());
        Commit(w, OrderAt(Shop));

        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== RDN81 ===============================================================================================================

    [Fact]
    public void RDN81_toy_yearly_numbers_V1_SI_2026_1_from_the_member_and_reads_binding_and_prefixes()
    {
        // [SCENARIO] RDN81
        var w = Rdn81();
        var prefixesVersion = w.Kernel.Load(PendingNumbering.PrefixesOf(Company)).Version;

        var result = Commit(w, V1Invoice());

        var drawn = Drawn(result);
        Assert.Equal(("SI.2026", 1L, "SI-2026-1"), (drawn.Series, drawn.Sequence, drawn.Value));
        Assert.Equal("SI-2026-1", Assert.Single(Emitted<SalesInvoicePosted>(result)).No);
        var audit = Assert.Single(w.Kernel.Audit, a => a.CommandId == result.Steps[0].Command.CommandId);
        Assert.Equal([new DrawnNumber("SI.2026", 1, "SI-2026-1")], audit.Numbers);
        Assert.Contains(BindingOf(Company) + "@1", Reads(result));
        Assert.Contains(PendingNumbering.PrefixesOf(Company) + "@" + prefixesVersion, Reads(result));
        Assert.Contains(RuleBindings.RecordOf(Company, "finance.due-date") + "@0", Reads(result));
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI"));
        Assert.Equal(1L, w.Kernel.LastSequence(Company, "SI.2026"));
    }

    [Fact]
    public void RDN81_the_request_is_the_spec_request_for_a_sales_invoice()
    {
        // Model §3: kind sales.invoice, default SI, the command's contract name, DocumentDate = documentDate ?? postingDate,
        // PostingDate, the customer as a PartyRef, no location.
        var w = Rdn81();

        Commit(w, V1Invoice(posting: Nov(5), documentDate: Nov(4)));

        var ask = Assert.Single(w.Spy.Asks);
        Assert.Equal(NumberingToys.Yearly, ask.Provider);
        Assert.Equal(
            new NumberSeriesRequest(Company, "sales.invoice", "SI", "sales.post-invoice", Nov(4), Nov(5), CustomerParty(C1), null, ask.Request.Currency),
            ask.Request);
        Assert.Equal("SI.2026", ask.Result?.Series);
    }

    [Fact]
    public void RDN81_a_document_dated_in_another_year_asks_for_a_member_that_is_not_defined_and_is_refused()
    {
        // Decision 24's first reason: next year's member must be defined first, or the document is refused.
        var w = Rdn81();

        var result = Refuse(w, V1Invoice(posting: Nov(5), documentDate: new DateOnly(2025, 12, 30)));

        Assert.Equal(PendingNumbering.NotCheckedMember, ArgOf(RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, NumberingToys.Yearly), "problem"));
    }

    // ==== RDN82 ===============================================================================================================

    [Fact]
    public void RDN82_the_credit_memo_asks_for_SC_2026_which_is_not_defined_so_it_is_refused_until_SC_2026_is_defined()
    {
        // [SCENARIO] RDN82
        var w = Rdn81();
        Commit(w, V1Invoice());

        var refused = Refuse(w, V4("SI-2026-1"));
        Assert.Equal(PendingNumbering.NotCheckedMember, ArgOf(RuleRefusal(refused, KernelErrorCodes.RuleResultInvalid, NumberingToys.Yearly), "problem"));
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SC"));

        Commit(w, Define("SC.2026", "SC-2026-"));
        var committed = Commit(w, V4("SI-2026-1"));

        Assert.Equal(("SC.2026", "SC-2026-1"), (Drawn(committed).Series, Drawn(committed).Value));
        Assert.Equal("sales.credit-memo", w.Spy.Asks[^1].Request.DocumentKind);
        Assert.Equal("SC", w.Spy.Asks[^1].Request.DefaultSeries);
    }

    // ==== RDN83 ===============================================================================================================

    [Fact]
    public void RDN83_customer_create_has_no_date_so_toy_yearly_answers_previous_and_it_is_numbered_from_C()
    {
        // [SCENARIO] RDN83
        var w = Rdn81();
        var last = w.Kernel.LastSequence(Company, "C");

        var result = Commit(w, NewCustomerC3());

        Assert.Equal(("C", last + 1), (Drawn(result).Series, Drawn(result).Sequence));
        var ask = Assert.Single(w.Spy.Asks);
        Assert.Equal(("customer", "C", "customer.create", (DateOnly?)null, (DateOnly?)null), (ask.Request.DocumentKind, ask.Request.DefaultSeries, ask.Request.Command, ask.Request.DocumentDate, ask.Request.PostingDate));
        Assert.False(ReadsPrefixes(result, Company), "The answer is the default, so the prefixes record is not read.");
    }

    // ==== RDN84 ===============================================================================================================

    [Fact]
    public void RDN84_toy_by_location_numbers_the_SHOP_order_SO_SHOP_1_and_the_MAIN_order_SO_1()
    {
        // [SCENARIO] RDN84
        var w = Rdn84();

        var shop = Commit(w, OrderAt(Shop));
        var main = Commit(w, OrderAt(Main));

        Assert.Equal(("SO.SHOP", "SO-SHOP-1"), (Drawn(shop).Series, Drawn(shop).Value));
        Assert.Contains(NumberingToys.SeriesOf(Company, Shop) + "@1", Reads(shop));
        Assert.True(ReadsPrefixes(shop, Company));
        Assert.Equal(("SO", "SO-1"), (Drawn(main).Series, Drawn(main).Value));
        Assert.Contains(NumberingToys.SeriesOf(Company, Main) + "@0", Reads(main));
        Assert.False(ReadsPrefixes(main, Company), "The MAIN order's answer is the default, so no prefixes read.");
    }

    [Fact]
    public void RDN84_the_order_request_carries_the_location_the_order_date_and_the_customer()
    {
        // Model §3: DocumentDate is the order date (orderDate); a sales order has no posting date; LocationCode the header's.
        var w = Rdn84();

        Commit(w, OrderAt(Shop, Nov(3)));

        var request = Assert.Single(w.Spy.Asks).Request;
        Assert.Equal(
            ("sales.order", "SO", "sales.create-order", (DateOnly?)Nov(3), (DateOnly?)null, CustomerParty(C1), (string?)Shop),
            (request.DocumentKind, request.DefaultSeries, request.Command, request.DocumentDate, request.PostingDate, request.Party, request.LocationCode));
    }

    // ==== RDN91 ===============================================================================================================

    [Fact]
    public void RDN91_the_simulation_previews_SI_2026_1_writes_nothing_and_execute_draws_it()
    {
        // [SCENARIO] RDN91 (Both checks that the simulation wrote nothing and that it equals the execution, numbers included).
        var w = Rdn81();

        var (simulated, executed) = Both(w, V1Invoice());

        Assert.Equal("SI-2026-1", Drawn(simulated).Value);
        Assert.Equal("SI-2026-1", Drawn(executed).Value);
        Assert.Equal(1L, w.Kernel.LastSequence(Company, "SI.2026"));
    }

    // ==== RDN92 ===============================================================================================================

    [Fact]
    public void RDN92_company_B_is_unbound_numbers_SI_1_and_the_provider_never_runs_there()
    {
        // [SCENARIO] RDN92
        var w = Rdn81(withB: true);

        var result = Commit(w, V1Invoice(), InB);

        Assert.Equal(("SI", "SI-1"), (Drawn(result).Series, Drawn(result).Value));
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Contains(BindingOf(CompanyB) + "@0", Reads(result));
        Assert.DoesNotContain(Reads(result), r => r.StartsWith(BindingOf(Company), StringComparison.Ordinal));
    }

    // ==== RDN93 ===============================================================================================================

    [Theory]
    [InlineData("SI-2026-7")]
    [InlineData("si-2026-7")]
    public void RDN93_an_issued_number_SI_2026_could_draw_is_refused_naming_the_member(string issuedNo)
    {
        // [SCENARIO] RDN93 (decision 25): every member of the SI family, compared case-insensitive.
        var w = Rdn81();

        var result = Refuse(w, V1Invoice(issuedNo: issuedNo));

        var error = Assert.Single(result.Errors, e => e.Code == SalesErrors.IssuedNoSeriesNumber);
        Assert.Equal("SI.2026", ArgOf(error, "series"));
    }

    [Fact]
    public void RDN93_the_member_is_covered_without_any_binding_too()
    {
        // Decision 25 reads the prefixes record, not the binding: a member defined in an unbound company is covered.
        var w = Rdn70();

        var error = Assert.Single(Refuse(w, V1Invoice(issuedNo: "SI-2026-12")).Errors, e => e.Code == SalesErrors.IssuedNoSeriesNumber);

        Assert.Equal("SI.2026", ArgOf(error, "series"));
    }

    [Fact]
    public void RDN93_an_issued_credit_memo_number_a_member_of_SC_could_draw_is_refused()
    {
        // Decision 25: the SC family too.
        var w = World(more: Define("SC.2026", "SC-2026-"));
        var invoice = No(Run(w.Kernel, V1Invoice()));

        var result = Refuse(w, V4(invoice) with { IssuedNo = "SC-2026-3" });

        Assert.Equal("SC.2026", ArgOf(Assert.Single(result.Errors, e => e.Code == SalesErrors.IssuedNoSeriesNumber), "series"));
    }

    [Fact]
    public void RDN93_an_issued_number_no_series_of_the_family_can_draw_still_commits()
    {
        // The other side: SI-2026-X has a non-digit after the prefix, so neither SI nor SI.2026 can draw it.
        var w = Rdn81();

        var result = Commit(w, V1Invoice(issuedNo: "SI-2026-X"));

        Assert.Equal("SI-2026-1", Drawn(result).Value);
    }

    // ==== RDN94 ===============================================================================================================

    [Fact]
    public void RDN94_an_agent_may_not_bind_the_numbering_rule()
    {
        // [SCENARIO] RDN94
        var w = World();

        var result = w.Kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(new SetRuleBinding(Id(), Slot, NumberingToys.Yearly)));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == RuleBindingErrorCodes.NeedsPerson);
        Assert.Equal(0L, w.Kernel.Load(RuleBindings.RecordOf(Company, Slot)).Version);
    }

    // ==== the sites ===========================================================================================================

    [Theory]
    [InlineData("customer", "customer", "C", "customer.create")]
    [InlineData("vendor", "vendor", "V", "vendor.create")]
    [InlineData("sales.order", "sales.order", "SO", "sales.create-order")]
    [InlineData("purchase.order", "purchase.order", "PO", "purchase.create-order")]
    [InlineData("sales.invoice", "sales.invoice", "SI", "sales.post-invoice")]
    [InlineData("purchase.invoice", "purchase.invoice", "PI", "purchase.post-invoice")]
    [InlineData("sales.credit-memo", "sales.credit-memo", "SC", "sales.post-credit-memo")]
    [InlineData("stock.movement", "stock.movement", "ST", "stock.post-receipt")]
    public void Each_site_asks_once_with_its_document_kind_default_series_and_command(string kind, string documentKind, string series, string command)
    {
        // Model §3, the sites table (decision 16): every numbered command asks the slot, once, right before it draws.
        var w = World();
        Bind(w, NumberingToys.Pass);
        var (c, _) = KindCommand(w, kind);
        w.Spy.Reset();

        var result = Commit(w, c);

        var ask = Assert.Single(w.Spy.Asks);
        Assert.Equal((Company, documentKind, series, command), (ask.Request.Company, ask.Request.DocumentKind, ask.Request.DefaultSeries, ask.Request.Command));
        Assert.Equal(series, Drawn(result).Series);
        Assert.Contains(BindingOf(Company) + "@1", Reads(result));
    }

    [Fact]
    public void The_purchase_invoice_request_has_the_vendors_invoice_date_and_the_posting_date()
    {
        // Model §3 with decision 23 (review M3): DocumentDate and PostingDate are separate members.
        var w = World();
        Bind(w, NumberingToys.Pass);

        Commit(w, new PostPurchaseInvoice(Id(), OrdersTestData.V1, "A-9", Nov(3), Nov(5), [Unmatched("Paper", 1m, 100.00m, OtherExpense)]));

        var request = Assert.Single(w.Spy.Asks).Request;
        Assert.Equal(((DateOnly?)Nov(3), (DateOnly?)Nov(5), Party(OrdersTestData.V1)), (request.DocumentDate, request.PostingDate, request.Party));
    }
}
