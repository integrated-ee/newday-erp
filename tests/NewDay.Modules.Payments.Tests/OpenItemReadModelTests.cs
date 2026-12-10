using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>Reads of the open items for the read model tests, through a <see cref="CountingStateStore"/>.</summary>
internal static class OpenItemReads
{
    /// <summary>The O(page) bound of docs/specs/paged-read-models.md.</summary>
    public static int Bound(int limit) => (4 * (limit + 1)) + 20;

    public static ReadScope Scope(InMemoryKernel kernel, IStateStore store) => new(TestContexts.Default.Tenant, Company, store, kernel, kernel.Explainer());

    public static Dictionary<string, string> Filters(Guid? party = null, string? status = null)
    {
        var filters = new Dictionary<string, string>();
        if (party is { } p)
        {
            filters["partyId"] = p.ToString("D");
        }

        if (status is not null)
        {
            filters["status"] = status;
        }

        return filters;
    }

    /// <summary>Every page of <c>open-item.list</c>; each page must read O(page).</summary>
    public static List<OpenItemListRow> All(InMemoryKernel kernel, Dictionary<string, string> filters, int limit = QueryDefinition.DefaultLimit)
    {
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == PaymentReadNames.OpenItemList);
        var store = new CountingStateStore(kernel);
        var rows = new List<OpenItemListRow>();
        string? after = null;
        for (var guard = 0; guard < 10_000; guard++)
        {
            store.Reset();
            var page = query.Read(Scope(kernel, store), new QueryRequest(filters, after, limit), Ct).GetAwaiter().GetResult();
            Assert.True(store.StatesRead <= Bound(limit), $"open-item.list: a page of {limit} read {store.StatesRead} states (category rows {store.CategoryRows}, index rows {store.IndexRows}).");
            rows.AddRange(page.Rows.Cast<OpenItemListRow>());
            if (page.Next is null)
            {
                return rows;
            }

            Assert.Equal(limit, page.Rows.Count);
            after = page.Next;
        }

        throw new InvalidOperationException("open-item.list did not end.");
    }

    public static (string Number, decimal Remaining)[] Open(InMemoryKernel kernel, Guid? party = null, int limit = QueryDefinition.DefaultLimit) =>
        [.. All(kernel, Filters(party), limit).Select(r => (r.Number, r.Remaining))];

    /// <summary>L31: series text, then the number numerically (SI-9 before SI-10), then the whole text.</summary>
    public static readonly IComparer<string> NumberOrder = Comparer<string>.Create((a, b) =>
    {
        var (pa, na) = Split(a);
        var (pb, nb) = Split(b);
        var c = string.CompareOrdinal(pa, pb);
        if (c != 0)
        {
            return c;
        }

        c = na.CompareTo(nb);
        return c != 0 ? c : string.CompareOrdinal(a, b);
    });

    private static (string Prefix, long Number) Split(string no)
    {
        var i = no.Length;
        while (i > 0 && char.IsAsciiDigit(no[i - 1]))
        {
            i--;
        }

        return i == no.Length ? (no, -1) : (no[..i], long.Parse(no[i..], CultureInfo.InvariantCulture));
    }

    /// <summary>The spec's open-item order over item states: due date, then number order.</summary>
    public static IEnumerable<OpenItemState> InListOrder(IEnumerable<OpenItemState> items) =>
        items.OrderBy(i => i.Item.DueDate).ThenBy(i => i.Item.DocumentNo, NumberOrder);
}

/// <summary>
/// docs/specs/paged-read-models.md section 3 (#251): the open items of a party are a read model of open items only,
/// by due date then number, changed in the same commit as the posting, settlement, unapply or reversal. Before, the
/// list read every item of the company (closed ones too) and stopped at 5000, so later items fell out of the
/// customer's open items and out of the settlement picker.
/// </summary>
public sealed class OpenItemReadModelTests
{
    private static readonly DateOnly Nov25 = new(2026, 11, 25);

    private static PostSalesInvoice InvoiceDue(Guid customer, DateOnly due, decimal price = 100m) =>
        new(Id(), customer, Nov5, [Line(1m, price)], DueDate: due);

    [Fact]
    public void L30_L31_a_partys_open_items_are_listed_at_once_by_due_date_then_number_in_number_order()
    {
        // [SCENARIO] L30, L31: C gets SI-2 (due 19 Nov), SI-3 (12 Nov), SI-10 (19 Nov) and an unapplied payment PR-1; the
        // others go to D. C's open items: by due date, and SI-2 before SI-10 on the same date (number order, not text
        // order, which would put SI-10 first). Paged one row at a time with the cursor, nothing is skipped or repeated.
        var kernel = NewKernel(NewCustomer(), NewCustomer(CustomerD, CustomerDName));
        var dues = new Dictionary<int, (Guid Customer, DateOnly Due)>
        {
            [2] = (CustomerC, Nov19), [3] = (CustomerC, Nov12), [10] = (CustomerC, Nov19),
        };
        for (var n = 1; n <= 10; n++)
        {
            var (customer, due) = dues.GetValueOrDefault(n, (CustomerD, Nov25));
            Run(kernel, InvoiceDue(customer, due));
        }

        Run(kernel, Receive(50m));

        var expected = OpenItemReads.InListOrder(new[] { "SI-2", "SI-3", "SI-10", "PR-1" }.Select(n => Item(kernel, n))).Select(i => i.Item.DocumentNo).ToArray();
        Assert.Equal(["SI-3", "SI-2", "SI-10"], expected.Where(n => n.StartsWith("SI", StringComparison.Ordinal)));
        Assert.Equal(expected, OpenItemReads.Open(kernel, CustomerC).Select(r => r.Number).ToArray());
        Assert.Equal(expected, OpenItemReads.Open(kernel, CustomerC, limit: 1).Select(r => r.Number).ToArray());
        Assert.Equal((-50m), OpenItemReads.Open(kernel, CustomerC).Single(r => r.Number == "PR-1").Remaining);
        Assert.Equal(7, OpenItemReads.Open(kernel, CustomerD).Length);
    }

    [Fact]
    public void L32_a_part_settlement_reduces_the_remaining_and_a_full_one_removes_both_items_in_the_same_commit()
    {
        // [SCENARIO] L32: PR-1 200.00 applied to SI-1: SI-1 stays with 234.00 and PR-1 (fully applied) leaves; PR-2
        // 234.00 applied: SI-1 and PR-2 leave; the customer has no open items.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        Assert.Equal([("SI-1", 434.00m)], OpenItemReads.Open(kernel, CustomerC));

        Run(kernel, ReceiveFor(200.00m, Apply("SI-1")));
        Assert.Equal([("SI-1", 234.00m)], OpenItemReads.Open(kernel, CustomerC));

        Run(kernel, ReceiveFor(234.00m, Apply("SI-1")));
        Assert.Empty(OpenItemReads.Open(kernel, CustomerC));
    }

    [Fact]
    public void L33_unapplying_puts_the_items_back_with_their_remaining()
    {
        // [SCENARIO] L33: the second settlement unapplied: SI-1 is open 234.00 again and PR-2 -234.00, in due-date order.
        var second = Receive(234.00m, applications: Apply("SI-1"));
        var kernel = NewKernel(NewCustomer(), V1Invoice(), ReceiveFor(200.00m, Apply("SI-1")), second);

        Run(kernel, Unapply(second.CommandId, Nov20));

        var expected = OpenItemReads.InListOrder([Item(kernel, "SI-1"), Item(kernel, "PR-2")]).Select(i => (i.Item.DocumentNo, i.Remaining)).ToArray();
        Assert.Equal(expected, OpenItemReads.Open(kernel, CustomerC));
        Assert.Contains(("SI-1", 234.00m), expected);
        Assert.Contains(("PR-2", -234.00m), expected);
    }

    [Fact]
    public void L34_reversing_a_payment_removes_its_item_and_brings_back_what_it_settled()
    {
        // [SCENARIO] L34 with Y48: PR-1 paid SI-1 in full. Reversing it while applied is refused (payment.applied) and
        // leaves the read model alone; once unapplied, SI-1 is back 434.00 next to PR-1 -434.00; reversed, PR-1 is not
        // open (it is reversed, not closed) and SI-1 stays open with its full remaining.
        var payment = ReceiveFor(434.00m, Apply("SI-1"));
        var kernel = NewKernel(NewCustomer(), V1Invoice(), payment);
        Assert.Empty(OpenItemReads.Open(kernel, CustomerC));

        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(new ReversePayment(Id(), "PR-1", Nov20)));
        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == PaymentErrors.PaymentApplied);
        Assert.Empty(OpenItemReads.Open(kernel, CustomerC));

        Run(kernel, Unapply(payment.CommandId, Nov20));
        Assert.Equal(
            OpenItemReads.InListOrder([Item(kernel, "SI-1"), Item(kernel, "PR-1")]).Select(i => (i.Item.DocumentNo, i.Remaining)),
            OpenItemReads.Open(kernel, CustomerC));
        Assert.Contains(("PR-1", -434.00m), OpenItemReads.Open(kernel, CustomerC));

        Run(kernel, new ReversePayment(Id(), "PR-1", Nov20));

        Assert.Equal([("SI-1", 434.00m)], OpenItemReads.Open(kernel, CustomerC));
        Assert.Equal(["PR-1"], OpenItemReads.All(kernel, OpenItemReads.Filters(CustomerC, OpenItemStatus.Reversed)).Select(r => r.Number));
        Assert.Empty(OpenItemReads.All(kernel, OpenItemReads.Filters(CustomerC, OpenItemStatus.Closed)));
    }

    [Fact]
    public void L35_without_a_party_the_companys_open_items_and_status_selects_closed_or_reversed_never_another_companys()
    {
        // [SCENARIO] L35 (amends Y81): no status = open items only; status=closed / reversed read their own index; the
        // other company of the tenant (with its own SI-1..SI-3 for the same customer id) never shows.
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-4000-8000-0000000c0f01")) };
        var kernel = NewKernel(NewCustomer(), NewCustomer(CustomerD, CustomerDName), V1Invoice(), Invoice124(CustomerD), Receive(124.00m, customerId: CustomerD, applications: Apply("SI-2")));
        Given(
            kernel,
            other,
            new CreateCompany(Id(), other.Company.Value, "Teine OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            NewCustomer(),
            Invoice124(),
            Invoice124(),
            Invoice124());

        Assert.Equal([("SI-1", 434.00m)], OpenItemReads.Open(kernel));
        Assert.Equal(["SI-1"], OpenItemReads.All(kernel, OpenItemReads.Filters(status: OpenItemStatus.Open)).Select(r => r.Number));
        Assert.Equal(
            OpenItemReads.InListOrder([Item(kernel, "SI-2"), Item(kernel, "PR-1")]).Select(i => i.Item.DocumentNo),
            OpenItemReads.All(kernel, OpenItemReads.Filters(status: OpenItemStatus.Closed)).Select(r => r.Number));
        Assert.Equal(["SI-1"], OpenItemReads.All(kernel, OpenItemReads.Filters(CustomerC)).Select(r => r.Number));
        Assert.Empty(OpenItemReads.All(kernel, OpenItemReads.Filters(status: OpenItemStatus.Reversed)));
    }

    [Fact]
    public void L37_simulating_a_settlement_leaves_the_open_items_as_they_were()
    {
        var kernel = NewKernel(NewCustomer(), V1Invoice());

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(ReceiveFor(434.00m, Apply("SI-1"))));

        Assert.True(simulated.Succeeded);
        Assert.Equal([("SI-1", 434.00m)], OpenItemReads.Open(kernel, CustomerC));
    }

    [Fact]
    public void L40_a_vendors_open_items_are_negative_by_due_date_and_a_payment_made_removes_the_one_it_pays()
    {
        // [SCENARIO] L40: PI-1 posted 5 Nov and PI-2 posted 3 Nov (14 days each): PI-2 is due first.
        var kernel = NewKernel(NewVendor(), PurchaseInvoice("PI-1", 200.00m, Nov5), PurchaseInvoice("PI-2", 50.00m, Nov3));

        var before = OpenItemReads.Open(kernel, VendorV);
        Run(kernel, Pay(200.00m, applications: Apply("PI-1")));

        Assert.Equal(OpenItemReads.InListOrder([Item(kernel, "PI-1"), Item(kernel, "PI-2")]).Select(i => i.Item.DocumentNo), before.Select(r => r.Number));
        Assert.Equal("PI-2", before[0].Number);
        Assert.Equal([("PI-2", -50.00m), ("PI-1", -200.00m)], before);
        Assert.Equal([("PI-2", -50.00m)], OpenItemReads.Open(kernel, VendorV));
    }
}

/// <summary>Customer C with SI-1..SI-3000 each credited in full (6000 closed items), then SI-3001..SI-3003 open; seeded once.</summary>
public sealed class SixThousandClosedItems
{
    public const int Credited = 3000;

    public SixThousandClosedItems()
    {
        Kernel = NewKernel(NewCustomer());
        for (var n = 1; n <= Credited; n++)
        {
            Run(Kernel, Invoice124());
            Run(Kernel, CreditMemo("SI-" + n.ToString(CultureInfo.InvariantCulture), Nov10));
        }

        for (var n = 0; n < 3; n++)
        {
            Run(Kernel, Invoice124());
        }
    }

    public InMemoryKernel Kernel { get; }
}

/// <summary>docs/specs/paged-read-models.md L36, L39 (#251): closed items cost nothing in the open-items list and the picker.</summary>
public sealed class OpenItemScaleTests(SixThousandClosedItems data) : IClassFixture<SixThousandClosedItems>
{
    [Fact]
    public void L39_a_customer_with_6000_settled_items_lists_its_3_open_ones_reading_only_them()
    {
        // [SCENARIO] L39: the old list read all 6003 items (and stopped at 5000); the read model holds the 3 open ones.
        Assert.Equal([("SI-3001", 124.00m), ("SI-3002", 124.00m), ("SI-3003", 124.00m)], OpenItemReads.Open(data.Kernel, CustomerC));
        Assert.Equal(3, OpenItemReads.Open(data.Kernel).Length);
    }

    [Fact]
    public void L35_the_closed_items_page_through_all_6000_once_each_page_reading_only_its_rows()
    {
        var closed = OpenItemReads.All(data.Kernel, OpenItemReads.Filters(CustomerC, OpenItemStatus.Closed), QueryDefinition.MaxLimit);

        Assert.Equal(2 * SixThousandClosedItems.Credited, closed.Count);
        Assert.Equal(closed.Count, closed.Select(r => r.Number).Distinct(StringComparer.Ordinal).Count());
        Assert.All(closed, r => Assert.Equal(0m, r.Remaining));
    }

    [Fact]
    public async Task L36_the_settlement_picker_offers_open_numbers_by_prefix_and_never_a_closed_one()
    {
        // [SCENARIO] L36: "si-300" matches SI-300, SI-3000 (closed: credited) and SI-3001..SI-3003 (open): only the open
        // ones are offered, in number order, reading O(limit).
        var lookup = Assert.Single(data.Kernel.Catalog.Lookups, l => l.Entity == PaymentReadNames.OpenItem);
        var store = new CountingStateStore(data.Kernel);

        var options = await lookup.Search(OpenItemReads.Scope(data.Kernel, store), "si-300", LookupDefinition.DefaultLimit, Ct);

        Assert.Equal(["SI-3001", "SI-3002", "SI-3003"], options.Select(o => o.Id));
        Assert.True(store.StatesRead <= OpenItemReads.Bound(LookupDefinition.DefaultLimit), $"read {store.StatesRead} states");
    }
}
