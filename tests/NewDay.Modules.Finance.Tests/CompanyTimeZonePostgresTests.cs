using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class CompanyTimeZonePostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec company-time-zone invariants on PostgreSQL: concurrent changes against the same version commit once; the zone
/// (and its absence for a company stored before #225) survives a restart. Needs Docker.
/// </summary>
public sealed class CompanyTimeZonePostgresTests(CompanyTimeZonePostgres postgres) : IClassFixture<CompanyTimeZonePostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<CompanyState?> CompanyAsync(PostgresKernel kernel) =>
        (await kernel.GetStateAsync(TestContexts.Default.Tenant, FinanceStreams.Company(Company), Ct))?.State as CompanyState;

    private static async Task CommitAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit; got {Json(result.Errors)}");
    }

    [Fact]
    public async Task Concurrent_changes_against_the_same_version_commit_once()
    {
        // [INVARIANT] Four people change the zone at once, each against version 1: one commits (version 2), the others
        // are refused with company.version-conflict and change nothing.
        var connection = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connection, [new FinanceModule(), new MadeUpCountries()], cancellationToken: Ct);
        await CommitAsync(kernel, NewCompany() with { TimeZone = "Europe/Tallinn" });

        string[] zones = ["Europe/Helsinki", "Europe/Riga", "Europe/Vilnius", "UTC"];
        var results = await Task.WhenAll(zones.Select(z =>
            Task.Run(() => kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new SetCompanyTimeZone(Id(), z, ExpectedVersion: 1)), Ct), Ct)));

        var winner = Assert.Single(results, r => r.Committed);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == FinanceErrors.CompanyVersionConflict));
        var changed = Assert.IsType<CompanyTimeZoneChanged>(Assert.Single(winner.Events).Event);
        Assert.Equal("Europe/Tallinn", changed.PreviousTimeZone);
        var company = await CompanyAsync(kernel);
        Assert.NotNull(company);
        Assert.Equal((2L, changed.TimeZone), (company.Version, company.TimeZone));
    }

    [Fact]
    public async Task The_zone_and_its_absence_survive_a_restart()
    {
        // [INVARIANT] Replay on PostgreSQL: a company created without a zone loads with null after a restart; after
        // company.set-time-zone a fresh kernel over the same database has version 2 and the new zone.
        var connection = await postgres.CreateDatabaseAsync();
        await using (var first = await PostgresKernel.CreateAsync(connection, [new FinanceModule(), new MadeUpCountries()], cancellationToken: Ct))
        {
            await CommitAsync(first, NewCompany());
        }

        await using (var second = await PostgresKernel.CreateAsync(connection, [new FinanceModule(), new MadeUpCountries()], cancellationToken: Ct))
        {
            var before = await CompanyAsync(second);
            Assert.NotNull(before);
            Assert.Null(before.TimeZone);
            await CommitAsync(second, new SetCompanyTimeZone(Id(), "Europe/Tallinn"));
        }

        await using var third = await PostgresKernel.CreateAsync(connection, [new FinanceModule(), new MadeUpCountries()], cancellationToken: Ct);
        var after = await CompanyAsync(third);
        Assert.NotNull(after);
        Assert.Equal((2L, "Europe/Tallinn"), (after.Version, after.TimeZone));
    }
}
