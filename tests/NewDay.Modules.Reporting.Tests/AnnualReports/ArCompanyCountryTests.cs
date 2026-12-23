using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArFilingData;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>Spec <c>docs/specs/slice-4/parties.md</c> section 9 (#1017), the annual report's part: P79.</summary>
public sealed class ArCompanyCountryTests
{
    [Fact]
    public async Task P79_a_filed_annual_report_stands_in_the_way()
    {
        var kernel = Givens();
        Assert.True(kernel.Simulate(DefaultContext, CommandPlan.Of(new SetCompanyCountry(Id(), "NZ"))).Succeeded);
        Filed(SimulateThenFile(kernel, FilingOf((await CurrentFileAsync(kernel)).Sha256)));

        var result = SimulateThenFile(kernel, new SetCompanyCountry(Id(), "NZ"));

        var error = Assert.Single(result.Errors);
        Assert.Equal((AnnualReportErrors.CountryReportFiled, "country", "no-annual-report-filed"), (error.Code, error.Field, error.Rule));
        Assert.Equal((Definition, ErrorArgs.Date(Y2026)), (error.Args!["definition"], error.Args["fiscalYearStart"]));
        Assert.True(SimulateThenFile(kernel, new SetCompanyCountry(Id(), kernel.State<CompanyState>(FinanceStreams.Company(Company))!.Country)).Succeeded);
    }
}

/// <summary>P80 for a filed annual report, on PostgreSQL. Needs Docker.</summary>
public sealed class ArCompanyCountryPostgresTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task P80_a_report_filed_before_this_change_stands_in_the_way_from_the_first_start()
    {
        // Books of an earlier version: they have neither the row nor the record that it was built.
        var setup = new ArSetup();
        var connection = await postgres.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connection, ArModules(setup), cancellationToken: Ct))
        {
            async Task GivenAsync(Command command) => Assert.True((await before.ExecuteAsync(DefaultContext, CommandPlan.Of(command), Ct)).Committed);
            foreach (var command in SetupCommands(setup, DefaultContext).Concat(Entries()))
            {
                await GivenAsync(command);
            }

            var scope = new ReadScope(TestContexts.Default.Tenant, Company, before, before.ReadModels, new ExplainService(before.Catalog, before))
            {
                Committed = before,
                Rules = ReadSideRules.For(before.Catalog, before, TestContexts.Default),
                Today = On,
            };
            await GivenAsync(FilingOf((await new AnnualReportReader(scope).GetAsync(Definition, Y2026, On, null, Ct)).File!.Sha256));
        }

        await using (var db = NpgsqlDataSource.Create(connection))
        {
            foreach (var sql in new[] { "DELETE FROM stream WHERE category = $1", "DELETE FROM sync_projection WHERE category = $1" })
            {
                await using var remove = db.CreateCommand(sql);
                remove.Parameters.AddWithValue(AnnualReportStreams.FiledCategory);
                Assert.Equal(1, await remove.ExecuteNonQueryAsync(Ct));
            }
        }

        await using var kernel = await PostgresKernel.CreateAsync(connection, ArModules(setup), cancellationToken: Ct);
        var result = await kernel.ExecuteAsync(DefaultContext, CommandPlan.Of(new SetCompanyCountry(Id(), "NZ")), Ct);

        Assert.Equal(AnnualReportErrors.CountryReportFiled, Assert.Single(result.Errors).Code);
    }
}
