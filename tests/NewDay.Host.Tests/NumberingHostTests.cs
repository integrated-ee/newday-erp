using System.Diagnostics;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md Model §3 "Building it once" on the real host with the PostgreSQL
/// kernel (#549; needs Docker): the host runs <c>number-series.index-prefixes</c> right after <c>company.create</c> commits
/// (RDN74) and at start-up for every company whose record is absent or not indexed (RDN76). The record is read as JSON,
/// so this compiles before its type exists.
/// </summary>
public sealed class NumberingHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static StreamId PrefixesOf(Guid company) => StreamId.For("number-series.prefixes", new CompanyId(company).ToString());

    private static async Task<JsonObject?> PrefixesAsync(PostgresKernel kernel, Guid company)
    {
        var row = await kernel.GetStateAsync(new TenantId(DevTenant.TenantId), PrefixesOf(company), Ct);
        return row?.State is { } state ? JsonNode.Parse(KernelJson.Canonical(state))!.AsObject() : null;
    }

    /// <summary>Waits until the record is indexed and lists <paramref name="codes"/>; the host indexes in the background.</summary>
    private static async Task<JsonObject> IndexedAsync(PostgresKernel kernel, Guid company, params string[] codes)
    {
        var clock = Stopwatch.StartNew();
        JsonObject? record = null;
        while (clock.Elapsed < Patience)
        {
            record = await PrefixesAsync(kernel, company);
            if (record?["indexed"]?.GetValue<bool>() == true && codes.All(c => Codes(record).Contains(c)))
            {
                return record;
            }

            await Task.Delay(200, Ct);
        }

        throw new Xunit.Sdk.XunitException($"The host did not index {company} within {Patience}: {record?.ToJsonString() ?? "no record"}.");
    }

    private static string[] Codes(JsonObject record) =>
        [.. (record["series"] as JsonArray ?? []).Select(s => s!["code"]!.GetValue<string>())];

    private static string[] Kinds(JsonObject record) =>
        [.. (record["series"] as JsonArray ?? []).Select(s => s!["kind"]!.ToJsonString().Trim('"'))];

    [Fact]
    public async Task RDN74_the_host_indexes_a_company_created_while_it_runs_and_the_pack_series_are_Base()
    {
        // [SCENARIO] RDN74: company.create, then the pack's number-series.define commands.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: global::NewDay.Server.Distribution.Modules());
        var kernel = KernelOf(host);
        var company = Guid.NewGuid();

        await GivenAsync(kernel, company, CompanyPlan(company, "Numbrid OÜ", "14000001"));

        var record = await IndexedAsync(kernel, company, "SI", "SC", "PI");
        Assert.All(Kinds(record), k => Assert.Equal("base", k, ignoreCase: true));
        Assert.Equal(Codes(record).Length, Codes(record).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task RDN76_at_start_up_the_host_indexes_a_company_whose_record_is_not_indexed()
    {
        // [SCENARIO] RDN76: a company set up without a host (as before this change, or while it was down) has the pack's
        // bases in a record with Indexed false; the host indexes it when it starts.
        var database = await postgres.CreateDatabaseAsync();
        var company = Guid.NewGuid();
        await using (var bare = await PostgresKernel.CreateAsync(database, global::NewDay.Server.Distribution.Modules(), new PostgresKernelOptions(), Ct))
        {
            await GivenAsync(bare, company, CompanyPlan(company, "Vana OÜ", "14000002"));
            var before = await PrefixesAsync(bare, company);
            Assert.False(before?["indexed"]?.GetValue<bool>() ?? false);
        }

        await using var host = await IdentityTestHost.StartOnDatabaseAsync(database, modules: global::NewDay.Server.Distribution.Modules());

        var record = await IndexedAsync(KernelOf(host), company, "SI", "SC", "PI");
        Assert.All(Kinds(record), k => Assert.Equal("base", k, ignoreCase: true));
    }
}
