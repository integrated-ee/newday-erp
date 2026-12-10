using System.Net;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/slice-4/list-usability.md LU38 (#245) over REST on the real host with identity and the PostgreSQL kernel:
/// search, sort, status and posting date filters of the sales invoice list reach the list indexes on PostgreSQL, page
/// with X-Next-After, follow a credit memo in its commit, and refuse what the list cannot do. Each test has its own
/// database. Needs Docker.
/// </summary>
public sealed class ListUsabilityRestTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid Puit = new("00000000-0000-4000-8000-0000002451c1");
    private static readonly Guid Aknad = new("00000000-0000-4000-8000-0000002451c2");

    /// <summary>
    /// The demo company; Põhja Puit OÜ with SI-1 (1 Nov), SI-3 (3 Nov), SI-5 (5 Nov); Aknad ja Uksed AS with SI-2 (2 Nov),
    /// SI-4 (4 Nov).
    /// </summary>
    private async Task<(IdentityTestHost Host, string Token)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, global::NewDay.Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, Customer(Puit, "Põhja Puit OÜ", "10002451"), Customer(Aknad, "Aknad ja Uksed AS", "10002452"));
        for (var day = 1; day <= 5; day++)
        {
            await GivenAsync(kernel, Demo, new NewInvoice(Guid.NewGuid(), day % 2 == 1 ? Puit : Aknad, new DateOnly(2026, 11, day), [Line(1m, 10m * day)]));
        }

        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        return (host, token);
    }

    private static async Task<string?[]> NumbersAsync(IdentityTestHost host, string token, string path)
    {
        var numbers = new List<string?>();
        string? after = null;
        for (var guard = 0; guard < 20; guard++)
        {
            var url = after is null ? path : path + "&after=" + Uri.EscapeDataString(after);
            using var response = await GetAsync(host, url, token, DemoId);
            numbers.AddRange(Column(await OkBodyAsync(response, url), "number"));
            if (!response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next))
            {
                return [.. numbers];
            }

            after = Assert.Single(next);
        }

        throw new InvalidOperationException(path + " did not end within 20 pages.");
    }

    [Fact]
    public async Task LU38_search_sort_status_and_dates_page_on_postgresql_and_follow_a_credit_memo_at_once()
    {
        // [SCENARIO] LU38 (LU10, LU21, LU22, LU30, LU32, LU36 on PostgreSQL): every answer paged by 1 or 2 through the
        // X-Next-After header; the credit memo moves SI-3 from posted to credited in its own commit.
        var (host, token) = await StartAsync();
        await using var _ = host;
        const string List = "/queries/sales.invoice-list?limit=2";

        Assert.Equal(["SI-5", "SI-3", "SI-1"], await NumbersAsync(host, token, List + "&q=puit"));
        Assert.Equal(["SI-1", "SI-2", "SI-3", "SI-4", "SI-5"], await NumbersAsync(host, token, List + "&sort=postingDate"));
        Assert.Equal(["SI-2", "SI-4", "SI-1", "SI-3", "SI-5"], await NumbersAsync(host, token, "/queries/sales.invoice-list?limit=1&sort=customerName"));
        Assert.Equal(["SI-4", "SI-3", "SI-2"], await NumbersAsync(host, token, List + "&postingDateFrom=2026-11-02&postingDateTo=2026-11-04"));
        Assert.Equal(["SI-3"], await NumbersAsync(host, token, List + "&q=si-3&postingDateFrom=2026-11-03&status=posted"));

        await GivenAsync(KernelOf(host), Demo, new PostSalesCreditMemo(Guid.NewGuid(), "SI-3", new DateOnly(2026, 11, 6)));

        Assert.Equal(["SI-3"], await NumbersAsync(host, token, List + "&status=credited"));
        Assert.Equal(["SI-5", "SI-4", "SI-2", "SI-1"], await NumbersAsync(host, token, List + "&status=posted"));
        Assert.Equal(["SI-5", "SI-1"], await NumbersAsync(host, token, List + "&status=posted&customerId=" + Puit.ToString("D")));
    }

    [Fact]
    public async Task LU38_the_list_refuses_a_sort_or_status_it_cannot_do_on_the_real_host()
    {
        var (host, token) = await StartAsync();
        await using var _ = host;

        var sort = await RefusedAsync(host, "/queries/sales.invoice-list?sort=total", token, DemoId, HttpStatusCode.BadRequest);
        var status = await RefusedAsync(host, "/queries/sales.invoice-list?status=paid", token, DemoId, HttpStatusCode.BadRequest);
        // Amended by docs/specs/list-usability-2.md LV7 (#364): account.list now searches; a related-only list does not.
        var search = await RefusedAsync(host, "/queries/account.journal-line-list?q=12", token, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal((ContractErrorCodes.QueryInvalidSort, "sort"), (sort.Code, sort.Field));
        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, "status"), (status.Code, status.Field));
        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, "q"), (search.Code, search.Field));
    }
}
