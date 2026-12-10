using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/ui-polish.md section 2 (#267): the open-item picker takes filters, so the payment and settlement forms offer
/// only the party's own open items. Before, a lookup had no filters and the picker offered every party's items (the
/// command then refused them; paged-read-models open question 8).
/// </summary>
public sealed class PartyScopedPickerTests
{
    private static LookupDefinition OpenItemLookup(InMemoryKernel kernel) => Assert.Single(kernel.Catalog.Lookups, l => l.Entity == PaymentReadNames.OpenItem);

    private static async Task<string[]> SearchAsync(InMemoryKernel kernel, string text, string filter, string value, int limit = LookupDefinition.MaxLimit, IStateStore? store = null)
    {
        var options = await OpenItemLookup(kernel).SearchAsync(
            OpenItemReads.Scope(kernel, store ?? kernel),
            new LookupRequest(text, limit, new Dictionary<string, string> { [filter] = value }),
            Ct);
        return [.. options.Select(o => o.Id)];
    }

    /// <summary>U31: C has SI-1, SI-2 and PR-1 open (and SI-4 credited), D has SI-3, vendor V has PI-1.</summary>
    private static InMemoryKernel U31Kernel() =>
        NewKernel(
            NewCustomer(),
            NewCustomer(CustomerD, CustomerDName),
            NewVendor(),
            V1Invoice(),
            Invoice124(),
            Invoice124(CustomerD),
            Invoice124(),
            CreditMemo("SI-4", Nov5),
            Receive(50m),
            PurchaseInvoice("PI-1", 100m));

    // ---- U30 ---------------------------------------------------------------------------------------------------

    [Fact]
    public void U30_the_open_item_lookup_declares_the_filters_partyId_and_partyOf()
    {
        var lookup = OpenItemLookup(NewKernel());

        Assert.Equal(["partyId", "partyOf"], lookup.Filters);
        Assert.NotNull(lookup.FilteredSearch);
    }

    // ---- U31 ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task U31_partyId_offers_only_that_partys_open_items_in_number_order()
    {
        // [SCENARIO] U31 / #267: "paying customer A never offers customer B's invoices". SI-4 is C's but credited (closed).
        var kernel = U31Kernel();
        var c = CustomerC.ToString("D");

        Assert.Equal(["PR-1", "SI-1", "SI-2"], await SearchAsync(kernel, "", "partyId", c));
        Assert.Equal(["SI-1", "SI-2"], await SearchAsync(kernel, "si", "partyId", c));
        Assert.Equal(["SI-3"], await SearchAsync(kernel, "", "partyId", CustomerD.ToString("D")));
        Assert.Equal(["PI-1"], await SearchAsync(kernel, "", "partyId", VendorV.ToString("D")));
    }

    [Theory]
    [InlineData("00000000-0000-4000-8000-0000000000ff")]
    [InlineData("not-a-party")]
    [InlineData("")]
    public async Task U31_a_party_without_open_items_or_no_party_at_all_gets_no_options(string party)
    {
        var kernel = U31Kernel();

        Assert.Empty(await SearchAsync(kernel, "", "partyId", party));
    }

    [Fact]
    public async Task U31_the_limit_still_applies_and_the_first_options_in_number_order_are_kept()
    {
        var kernel = U31Kernel();

        Assert.Equal(["PR-1", "SI-1"], await SearchAsync(kernel, "", "partyId", CustomerC.ToString("D"), limit: 2));
    }

    [Fact]
    public async Task U31_without_filters_SearchAsync_answers_as_the_company_wide_picker()
    {
        // [SCENARIO] U31: the request without filters is today's picker (paged-read-models L36): every party's open items.
        var kernel = U31Kernel();

        var options = await OpenItemLookup(kernel).SearchAsync(OpenItemReads.Scope(kernel, kernel), new LookupRequest("si", 20, new Dictionary<string, string>()), Ct);
        var plain = await OpenItemLookup(kernel).Search(OpenItemReads.Scope(kernel, kernel), "si", 20, Ct);

        Assert.Equal(["SI-1", "SI-2", "SI-3"], options.Select(o => o.Id));
        Assert.Equal(plain.Select(o => o.Id), options.Select(o => o.Id));
    }

    [Fact]
    public async Task U31_a_filter_the_lookup_does_not_declare_is_refused_naming_it()
    {
        var kernel = U31Kernel();

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            OpenItemLookup(kernel).SearchAsync(OpenItemReads.Scope(kernel, kernel), new LookupRequest("", 20, new Dictionary<string, string> { ["customerId"] = CustomerC.ToString("D") }), Ct));

        Assert.Equal("customerId", error.ParamName);
    }

    // ---- U32 ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task U32_partyOf_offers_the_other_open_items_of_the_documents_party()
    {
        // [SCENARIO] U32: the settlement form's Applies to, when the payment is PR-1 (C's): C's invoices, never PR-1
        // itself, never D's.
        var kernel = U31Kernel();

        Assert.Equal(["SI-1", "SI-2"], await SearchAsync(kernel, "", "partyOf", "PR-1"));
        Assert.Equal(["SI-2"], await SearchAsync(kernel, "si-2", "partyOf", "PR-1"));
        Assert.Empty(await SearchAsync(kernel, "", "partyOf", "SI-3"));
        Assert.Empty(await SearchAsync(kernel, "", "partyOf", "NO-SUCH"));
        Assert.Equal(["PR-1", "SI-2"], await SearchAsync(kernel, "", "partyOf", "SI-1"));
    }

    [Fact]
    public async Task U32_partyOf_a_closed_document_still_names_its_party()
    {
        // [SCENARIO] U32 (open question 6): SI-4 is credited, but it is still C's document.
        var kernel = U31Kernel();

        Assert.Equal(["PR-1", "SI-1", "SI-2"], await SearchAsync(kernel, "", "partyOf", "SI-4"));
    }

    // ---- U33 ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task U33_a_partys_picker_reads_only_its_own_options_however_many_items_other_parties_have()
    {
        var kernel = NewKernel(NewCustomer(), NewCustomer(CustomerD, CustomerDName));
        for (var i = 0; i < 300; i++)
        {
            Run(kernel, Invoice124(CustomerD));
        }

        Run(kernel, Invoice124());
        Run(kernel, Invoice124());
        var store = new CountingStateStore(kernel);

        var options = await SearchAsync(kernel, "", "partyId", CustomerC.ToString("D"), LookupDefinition.DefaultLimit, store);

        Assert.Equal(["SI-301", "SI-302"], options);
        Assert.True(store.StatesRead <= OpenItemReads.Bound(LookupDefinition.DefaultLimit), $"read {store.StatesRead} states; D's 300 items must not be read.");
    }

    // ---- U34 (property) ----------------------------------------------------------------------------------------

    [Fact]
    public void U34_a_party_scoped_picker_offers_exactly_the_partys_open_items_matching_the_text() =>
        KernelProperties.Check(PaymentsPropertyTests.NewPaymentsKernel, PaymentsPropertyTests.Commands, PartyInvariant, iterations: 40, maxLength: 12);

    private static void PartyInvariant(InMemoryKernel kernel)
    {
        var items = kernel.Streams()
            .Where(s => s.Key.Category == PaymentStreams.OpenItemCategory)
            .Select(s => Assert.IsType<OpenItemState>(s.Value.State))
            .ToArray();
        var parties = new[] { (CustomerC, C), (CustomerD, SalesStreams.Party(CustomerD)), (VendorV, V) };

        foreach (var (id, party) in parties)
        {
            foreach (var text in new[] { "", "si", "PR-", "pi-1" })
            {
                var expected = items
                    .Where(i => i.IsOpen && i.Item.Party == party && i.Item.DocumentNo.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                    .Select(i => i.Item.DocumentNo)
                    .Order(OpenItemReads.NumberOrder)
                    .ToArray();
                Assert.Equal(expected, SearchAsync(kernel, text, "partyId", id.ToString("D")).GetAwaiter().GetResult());
            }

            foreach (var item in items.Where(i => i.Item.Party == party))
            {
                var others = items
                    .Where(i => i.IsOpen && i.Item.Party == party && i.Item.DocumentNo != item.Item.DocumentNo)
                    .Select(i => i.Item.DocumentNo)
                    .Order(OpenItemReads.NumberOrder)
                    .ToArray();
                Assert.Equal(others, SearchAsync(kernel, "", "partyOf", item.Item.DocumentNo).GetAwaiter().GetResult());
            }
        }
    }

    // ---- U36 the shipped forms say where the party comes from ------------------------------------------------

    [Theory]
    [InlineData(PaymentReadNames.ReceiveView, "partyId", "$customerId")]
    [InlineData(PaymentReadNames.PayView, "partyId", "$vendorId")]
    [InlineData(PaymentReadNames.ApplyView, "partyOf", "$paymentNo")]
    public void U36_the_payment_and_settlement_forms_scope_the_applies_to_picker_to_the_party(string viewId, string filter, string source)
    {
        var view = NewKernel().Catalog.Views.Select(v => JsonElement.Parse(v)).Single(v => v.GetProperty("id").GetString() == viewId);

        var hint = view.GetProperty("fieldHints").GetProperty("applications[].documentNo");
        var lookupFilter = hint.GetProperty("lookupFilter");

        Assert.Equal([filter], lookupFilter.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(source, lookupFilter.GetProperty(filter).GetString());
    }
}
