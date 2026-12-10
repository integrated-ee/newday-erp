using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// docs/specs/slice-4/list-usability.md LU35 for the purchase lists (#245): any combination of search, sort, the equality
/// filters and a posting date range gives exactly the rows of the unfiltered list that satisfy every condition, in the
/// requested order (the default order without a sort), each once, with any limit; continuation pages included (LU14).
/// </summary>
public sealed class ListUsabilityPurchasePropertyTests
{
    private static readonly Guid[] Vendors = [VendorV, VendorW];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.OneOf(Vendors), Gen.Int[1, 8], Gen.Int[1, 99_999], Gen.Int[1, 900], (vendor, day, no, cents) =>
            (Command)new PostPurchaseInvoice(
                Guid.NewGuid(),
                vendor,
                (vendor == VendorV ? "A-" : "IE-") + no.ToString(CultureInfo.InvariantCulture),
                new DateOnly(2026, 11, day),
                new DateOnly(2026, 11, day),
                [Line(1m, cents)]));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Int[1, 12], Gen.Int[9, 12], (n, day) =>
            (Command)CreditMemo("PI-" + n.ToString(CultureInfo.InvariantCulture), new DateOnly(2026, 11, day), "KR-" + n.ToString(CultureInfo.InvariantCulture)));

    private static readonly Gen<Command[]> Histories = Gen.OneOf(InvoiceGen, InvoiceGen, CreditGen).Array[1, 18];

    private static readonly string[] Searches = ["", "pi-1", "kr-1", "a-1", "ie", "cloud", "kontoritarbed", "zz"];

    private static InMemoryKernel Build(Command[] commands)
    {
        var kernel = NewKernel(null, NewVendor(), NewVendorW());
        foreach (var command in commands)
        {
            _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        }

        return kernel;
    }

    private static QueryRequest Request(int limit, string? q = null, string? sort = null, IReadOnlyDictionary<string, string>? filters = null, DateOnly? from = null, DateOnly? to = null) =>
        new(filters ?? new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = from is null && to is null ? new Dictionary<string, QueryRange>() : new Dictionary<string, QueryRange> { ["postingDate"] = new(from, to) },
        };

    private static List<TRow> All<TRow>(InMemoryKernel kernel, string query, QueryRequest request)
    {
        var definition = Assert.Single(kernel.Catalog.Queries, x => x.Name == query);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var rows = new List<TRow>();
        for (var guard = 0; guard < 1000; guard++)
        {
            var page = definition.Read(scope, request, Ct).GetAwaiter().GetResult();
            Assert.True(page.Rows.Count <= request.Limit);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    private static int Number(string no) => int.Parse(no[(no.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    private static int CompareNames(string a, string b) => string.CompareOrdinal(a.ToUpperInvariant(), b.ToUpperInvariant());

    private static bool Matches(string q, params string?[] fields) =>
        ListKeys.SearchText(q).Length == 0 || fields.Any(f => f is not null && ListKeys.Matches(new LookupOption(f, f), q));

    private static string[] Sorted<T>(IEnumerable<T> rows, string sort, Func<T, string> number, Comparison<T> byColumn)
    {
        var list = rows.ToList();
        list.Sort((a, b) => byColumn(a, b) is var c && c != 0 ? c : Number(number(a)).CompareTo(Number(number(b))));
        if (sort.StartsWith('-'))
        {
            list.Reverse();
        }

        return [.. list.Select(number)];
    }

    private static readonly string[] InvoiceSorts = ["number", "-number", "vendorName", "-vendorName", "postingDate", "-postingDate", "dueDate", "-dueDate"];

    private static Comparison<PurchaseInvoiceListRow> InvoiceColumn(string sort) => sort.TrimStart('-') switch
    {
        "number" => (a, b) => 0,
        "vendorName" => (a, b) => CompareNames(a.VendorName, b.VendorName),
        "postingDate" => (a, b) => a.PostingDate.CompareTo(b.PostingDate),
        "dueDate" => (a, b) => a.DueDate.CompareTo(b.DueDate),
        _ => throw new ArgumentOutOfRangeException(nameof(sort)),
    };

    [Fact]
    public void LU35_any_combination_on_the_purchase_invoice_list_gives_exactly_the_matching_rows_in_order()
    {
        var conditions = Gen.Select(
            Gen.OneOf(Searches),
            Gen.Int[0, InvoiceSorts.Length],
            Gen.Int[0, 2],
            Gen.Int[0, Vendors.Length],
            Gen.Select(Gen.Int[0, 9], Gen.Int[0, 9], (from, to) => (from, to)));

        Gen.Select(Histories, conditions, Gen.Int[1, 4]).Sample((commands, c, limit) =>
        {
            var (q, sortIndex, statusIndex, vendorIndex, days) = c;
            var sort = sortIndex < InvoiceSorts.Length ? InvoiceSorts[sortIndex] : null;
            var status = statusIndex switch { 1 => "posted", 2 => "credited", _ => null };
            var vendor = vendorIndex < Vendors.Length ? Vendors[vendorIndex].ToString("D") : null;
            DateOnly? from = days.from == 0 ? null : new DateOnly(2026, 11, days.from);
            DateOnly? to = days.to == 0 ? null : new DateOnly(2026, 11, days.to);
            var filters = new Dictionary<string, string>();
            if (status is not null)
            {
                filters["status"] = status;
            }

            if (vendor is not null)
            {
                filters["vendorId"] = vendor;
            }

            var kernel = Build(commands);
            var all = All<PurchaseInvoiceListRow>(kernel, PurchaseReadNames.InvoiceList, Request(500));
            var kept = all.Where(r =>
                Matches(q, r.Number, r.VendorName, r.VendorInvoiceNo)
                && (status is null || r.Status == status)
                && (vendor is null || r.VendorId == vendor)
                && (from is null || r.PostingDate >= from)
                && (to is null || r.PostingDate <= to)).ToList();
            var expected = sort is null ? [.. kept.Select(r => r.Number)] : Sorted(kept, sort, r => r.Number, InvoiceColumn(sort));

            var rows = All<PurchaseInvoiceListRow>(kernel, PurchaseReadNames.InvoiceList, Request(limit, q, sort, filters, from, to));

            Assert.Equal(expected, rows.Select(r => r.Number).ToArray());
        }, iter: 80);
    }

    private static readonly string[] MemoSorts = ["number", "-number", "vendorName", "-vendorName", "postingDate", "-postingDate"];

    private static Comparison<PurchaseCreditMemoListRow> MemoColumn(string sort) => sort.TrimStart('-') switch
    {
        "number" => (a, b) => 0,
        "vendorName" => (a, b) => CompareNames(a.VendorName, b.VendorName),
        "postingDate" => (a, b) => a.PostingDate.CompareTo(b.PostingDate),
        _ => throw new ArgumentOutOfRangeException(nameof(sort)),
    };

    [Fact]
    public void LU35_any_combination_on_the_purchase_credit_memo_list_gives_exactly_the_matching_rows_in_order()
    {
        var conditions = Gen.Select(
            Gen.OneOf(Searches),
            Gen.Int[0, MemoSorts.Length],
            Gen.Int[0, 12],
            Gen.Int[0, Vendors.Length],
            Gen.Select(Gen.Int[0, 12], Gen.Int[0, 12], (from, to) => (from, to)));

        Gen.Select(Gen.OneOf(InvoiceGen, CreditGen, CreditGen).Array[1, 20], conditions, Gen.Int[1, 4]).Sample((commands, c, limit) =>
        {
            var (q, sortIndex, invoice, vendorIndex, days) = c;
            var sort = sortIndex < MemoSorts.Length ? MemoSorts[sortIndex] : null;
            var invoiceNo = invoice == 0 ? null : "PI-" + invoice.ToString(CultureInfo.InvariantCulture);
            var vendor = vendorIndex < Vendors.Length ? Vendors[vendorIndex].ToString("D") : null;
            DateOnly? from = days.from == 0 ? null : new DateOnly(2026, 11, days.from);
            DateOnly? to = days.to == 0 ? null : new DateOnly(2026, 11, days.to);
            var filters = new Dictionary<string, string>();
            if (invoiceNo is not null)
            {
                filters["invoiceNo"] = invoiceNo;
            }

            if (vendor is not null)
            {
                filters["vendorId"] = vendor;
            }

            var kernel = Build(commands);
            var all = All<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, Request(500));
            var kept = all.Where(r =>
                Matches(q, r.Number, r.InvoiceNo, r.VendorName, r.VendorCreditMemoNo)
                && (invoiceNo is null || r.InvoiceNo == invoiceNo)
                && (vendor is null || r.VendorId == vendor)
                && (from is null || r.PostingDate >= from)
                && (to is null || r.PostingDate <= to)).ToList();
            var expected = sort is null ? [.. kept.Select(r => r.Number)] : Sorted(kept, sort, r => r.Number, MemoColumn(sort));

            var rows = All<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, Request(limit, q, sort, filters, from, to));

            Assert.Equal(expected, rows.Select(r => r.Number).ToArray());
        }, iter: 80);
    }
}
