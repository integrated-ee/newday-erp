using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/list-usability-2.md section 7 (#327), LV101, on the real host with identity and the PostgreSQL kernel
/// (needs Docker): the Estonian demo company's customer list is in the Estonian alphabet on PostgreSQL (keys compared
/// <c>COLLATE "C"</c>), search and lookup are accent-insensitive, and the MCP <c>query</c> and <c>lookup</c> tools answer
/// exactly what the routes answer, page by page (API/MCP parity, MP101). Each test has its own database.
/// </summary>
public sealed class LanguageAwareListHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>The examples of section 7, in the Estonian order (LV94), and Põhja Puit OÜ.</summary>
    private static readonly (Guid Id, string Name)[] Examples =
    [
        (Fixed(1), "Aknad AS"), (Fixed(2), "Saar OÜ"), (Fixed(3), "Šokolaad OÜ"), (Fixed(4), "Zoja AS"), (Fixed(5), "Žanr OÜ"),
        (Fixed(6), "Tamm AS"), (Fixed(7), "Vaher OÜ"), (Fixed(8), "Õun AS"), (Fixed(9), "Ära OÜ"), (Fixed(10), "Ööbik AS"),
        (Fixed(11), "Ülle OÜ"), (Fixed(12), "Xenia AS"), (Fixed(13), "Yoga OÜ"),
    ];

    private static readonly Guid Puit = Fixed(20);

    private static Guid Fixed(int n) => new(FormattableString.Invariant($"00000000-0000-4000-8000-{327_100 + n:D12}"));

    private static readonly HashSet<string> Ours = [.. Examples.Select(e => e.Id.ToString("D")), Puit.ToString("D")];

    private async Task<(IdentityTestHost Host, string Token)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            var n = 0;
            foreach (var (id, name) in Examples)
            {
                await GivenAsync(kernel, Demo, Customer(id, name, FormattableString.Invariant($"100327{n++:D2}")));
            }

            await GivenAsync(kernel, Demo, Customer(Puit, "Põhja Puit OÜ", "10032799"));

            // The same caller on both surfaces: the accountant's agent, which reads its own company (MP20).
            var token = (await host.SignInMcpAsync(DevTenant.Accountant, "openid")).RequireAccessToken();
            return (host, token);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Every page of a REST path and of the tool with the same arguments; asserts each page is the same on both.</summary>
    private static async Task<string?[]> BothSurfacesAsync(IdentityTestHost host, string token, string path, JsonObject arguments)
    {
        await using var mcp = await ConnectAsync(host, token);
        var ids = new List<string?>();
        string? after = null;
        for (var guard = 0; guard < 40; guard++)
        {
            var url = after is null ? path : path + "&after=" + Uri.EscapeDataString(after);
            using var rest = await GetAsync(host, url, token);
            var call = arguments.DeepClone().AsObject();
            if (after is not null)
            {
                call["after"] = after;
            }

            var tool = await CallAsync(mcp, "query", call);
            await AssertSameAsRestAsync(rest, tool, $"query {url}");
            ids.AddRange(Column(Structured(tool)["items"], "id"));

            var next = rest.Headers.TryGetValues(ReadPaths.NextPageHeader, out var values) ? Assert.Single(values) : null;
            Assert.Equal(next, (string?)Structured(tool)["next"]);
            if (next is null)
            {
                return [.. ids];
            }

            after = next;
        }

        throw new InvalidOperationException(path + " did not end within 40 pages.");
    }

    private static string?[] OurNames(IEnumerable<string?> ids) =>
        [.. ids.Where(id => id is not null && Ours.Contains(id)).Select(id => id == Puit.ToString("D") ? "Põhja Puit OÜ" : Examples.Single(e => e.Id.ToString("D") == id).Name)];

    [Fact]
    public async Task LV101_the_customer_list_is_in_the_Estonian_alphabet_on_PostgreSQL_and_the_same_over_MCP()
    {
        // [SCENARIO] LV101: sort=name paged by 5 through X-Next-After, and the MCP query tool page by page with next.
        var (host, token) = await StartAsync();
        await using var _ = host;

        var ascending = OurNames(await BothSurfacesAsync(host, token, "/queries/customer.list?sort=name&limit=5", new JsonObject { ["name"] = "customer.list", ["sort"] = "name", ["limit"] = 5 }));
        var descending = OurNames(await BothSurfacesAsync(host, token, "/queries/customer.list?sort=-name&limit=5", new JsonObject { ["name"] = "customer.list", ["sort"] = "-name", ["limit"] = 5 }));

        Assert.Equal(
            ["Aknad AS", "Põhja Puit OÜ", "Saar OÜ", "Šokolaad OÜ", "Zoja AS", "Žanr OÜ", "Tamm AS", "Vaher OÜ", "Õun AS", "Ära OÜ", "Ööbik AS", "Ülle OÜ", "Xenia AS", "Yoga OÜ"],
            ascending);
        Assert.Equal(ascending.Reverse(), descending);
    }

    [Fact]
    public async Task LV101_search_without_the_tilde_finds_Pohja_on_REST_and_MCP()
    {
        // [SCENARIO] LV101: q=pohja on the list (a filtering scan on PostgreSQL) and on the lookup (folded word keys).
        var (host, token) = await StartAsync();
        await using var _ = host;

        var found = OurNames(await BothSurfacesAsync(host, token, "/queries/customer.list?q=pohja&limit=5", new JsonObject { ["name"] = "customer.list", ["q"] = "pohja", ["limit"] = 5 }));
        Assert.Equal(["Põhja Puit OÜ"], found);

        await using var mcp = await ConnectAsync(host, token);
        using var rest = await GetAsync(host, "/lookup/customer?q=pohja", token);
        var tool = await CallAsync(mcp, "lookup", new JsonObject { ["entity"] = "customer", ["q"] = "pohja" });
        await AssertSameAsRestAsync(rest, tool, "lookup customer q=pohja");
        Assert.Equal([Puit.ToString("D")], Column(Structured(tool)["items"], "id").Where(id => id is not null && Ours.Contains(id)));
    }
}
