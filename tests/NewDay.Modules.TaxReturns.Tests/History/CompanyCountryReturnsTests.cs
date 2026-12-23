using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Modules.TaxReturns.Tests.Reconciliation;
using Npgsql;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> section 9 (#1017) on books without a country pack: the tax returns' part (P77, P78)
/// and a posted invoice (P76).
/// </summary>
public sealed class CompanyCountryReturnsTests
{
    private const string Return = ReconciliationReturnsModule.Monthly;

    private static readonly DateOnly March = new(2026, 3, 1);

    private static readonly DateOnly April = new(2026, 4, 1);

    private static ExecutionResult To(InMemoryKernel kernel, string country)
    {
        var command = new SetCompanyCountry(Id(), country);
        var simulated = kernel.Simulate(DefaultContext, CommandPlan.Of(command));
        var executed = kernel.Execute(DefaultContext, CommandPlan.Of(command));
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        Assert.Equal(Json(simulated.Events), Json(executed.Events));
        return executed;
    }

    private static string Json(object value) => KernelJson.Canonical(value);

    private static void RefusedFor(InMemoryKernel kernel, DateOnly period)
    {
        var error = Assert.Single(To(kernel, "YY").Errors);
        Assert.Equal((TaxReturnErrors.CountryReturnFiled, "country", "no-return-filed"), (error.Code, error.Field, error.Rule));
        Assert.Equal((Return, ErrorArgs.Date(period)), (error.Args!["returnCode"], error.Args["periodStart"]));
        Assert.True(To(kernel, "XX").Succeeded);
    }

    [Fact]
    public async Task P76_a_posted_invoice_allows_the_correction_and_stays_as_it_is()
    {
        var kernel = await NeutralBooks.KernelAsync(NeutralBooks.Sold(NeutralBooks.Day(3, 5), 100m));
        var posted = Assert.Single(kernel.Log, e => e.Event is Sales.SalesInvoicePosted);
        var before = Json(kernel.State<Sales.SalesInvoiceState>(posted.Stream)!);

        var result = To(kernel, "YY");

        Assert.True(result.Committed);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal((FinanceErrors.SentEInvoicesKeepCountry, "country", "XX"), (warning.Code, warning.Field, warning.Args!["previousCountry"]));
        Assert.Equal(before, Json(kernel.State<Sales.SalesInvoiceState>(posted.Stream)!));
        Assert.Empty(To(kernel, "YY").Warnings);
    }

    [Fact]
    public async Task P77_a_filed_return_stands_in_the_way_and_the_last_period_is_named()
    {
        var kernel = await NeutralBooks.KernelAsync(new FileTaxReturn(Id(), Return, April), new FileTaxReturn(Id(), Return, March));

        RefusedFor(kernel, April);
    }

    [Fact]
    public async Task P77_a_return_the_authority_refused_does_not_stand_in_the_way()
    {
        var kernel = await NeutralBooks.KernelAsync(new FileTaxReturn(Id(), Return, March, ReconciliationReturnsModule.Wire));
        RefusedFor(kernel, March);

        await GivenAsync(kernel, Company, new RecordTaxFilingResult(Id(), Return, March, 1, TaxFilingOutcome.Rejected, null, ["x"]));
        Assert.True(kernel.Simulate(DefaultContext, CommandPlan.Of(new SetCompanyCountry(Id(), "YY"))).Succeeded);

        await GivenAsync(kernel, Company, new FileTaxReturn(Id(), Return, March));
        RefusedFor(kernel, March);
    }

    [Fact]
    public void P78_the_new_countrys_returns_get_the_first_period_a_company_created_there_has()
    {
        InMemoryKernel In(string country)
        {
            var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries(), new Sales.SalesModule(), new Purchasing.PurchasingModule(), new TaxReturnsModule(), new OnlyInYy());
            Assert.True(kernel.Execute(DefaultContext, CommandPlan.Of(NewCompany() with { Country = country, FiscalYearStart = new DateOnly(2026, 5, 1) })).Committed);
            return kernel;
        }

        var kernel = In("XX");
        var stream = TaxReturnStreams.Start(Company, OnlyInYy.Code);
        var created = Assert.Single(In("YY").State<TaxReturnStartState>(stream)!.Changes);
        Assert.Null(kernel.State<TaxReturnStartState>(stream));

        var corrected = To(kernel, "YY");
        var set = Assert.Single(corrected.Events, e => e.Event is TaxFirstPeriodSet);

        Assert.Equal(stream, set.Stream);
        Assert.Equal(new TaxFirstPeriodSet(OnlyInYy.Code, created.FirstPeriod, null, TaxFirstPeriodSources.CompanyCountryChanged), set.Event);
        Assert.Equal("company-country-changed", TaxFirstPeriodSources.CompanyCountryChanged);
        Assert.IsType<CompanyCountryChanged>(Assert.Single(To(kernel, "XX").Events).Event);
        Assert.IsType<CompanyCountryChanged>(Assert.Single(To(kernel, "YY").Events).Event);
    }

    /// <summary>One quarterly return, offered in YY only.</summary>
    private sealed class OnlyInYy : IModule, IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public const string Code = "TYY";

        private static readonly Dictionary<string, string> Name1 = new(StringComparer.Ordinal) { ["en"] = "Return", ["et"] = "Deklaratsioon" };

        public string Name => "only-in-yy";

        public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.Definitions, this);

        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            request.Country != "YY" ? previous :
            [
                .. previous,
                new TaxReturnDefinition(
                    Code,
                    Name1,
                    3,
                    new DateOnly(2026, 1, 1),
                    TestReturnModule.FormatCode,
                    [new TaxReturnBox("S", Name1, [new TaxReturnLineRule(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal])])],
                    []),
            ];
    }
}

/// <summary>P80 for a filed return, on PostgreSQL. Needs Docker.</summary>
public sealed class CompanyCountryReturnsPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    [Fact]
    public async Task P80_a_return_filed_before_this_change_stands_in_the_way_from_the_first_start()
    {
        // Books of an earlier version: they have neither the row nor the record that it was built.
        const string Return = ReconciliationReturnsModule.Monthly;
        var march = new DateOnly(2026, 3, 1);
        var connection = await postgres.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connection, NeutralBooks.Modules(), cancellationToken: Ct))
        {
            await GivenAsync(before, Company, [.. NeutralBooks.Setup(), new FileTaxReturn(Id(), Return, march)]);
        }

        await using (var db = NpgsqlDataSource.Create(connection))
        {
            foreach (var sql in new[] { "DELETE FROM stream WHERE category = $1", "DELETE FROM sync_projection WHERE category = $1" })
            {
                await using var remove = db.CreateCommand(sql);
                remove.Parameters.AddWithValue(TaxReturnStreams.FiledCategory);
                Assert.Equal(1, await remove.ExecuteNonQueryAsync(Ct));
            }
        }

        await using var kernel = await PostgresKernel.CreateAsync(connection, NeutralBooks.Modules(), cancellationToken: Ct);
        var result = await kernel.ExecuteAsync(DefaultContext, CommandPlan.Of(new SetCompanyCountry(Id(), "YY")), Ct);

        Assert.Equal(TaxReturnErrors.CountryReturnFiled, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task P80_of_a_correction_and_a_filing_at_once_one_commits()
    {
        for (var i = 0; i < 3; i++)
        {
            await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), [.. NeutralBooks.Modules(), new OnlyInXx()], cancellationToken: Ct);
            await GivenAsync(kernel, Company, NeutralBooks.Setup());
            Command[] commands = [new SetCompanyCountry(Id(), "YY"), new FileTaxReturn(Id(), ReconciliationReturnsModule.Monthly, new DateOnly(2026, 3, 1))];

            var results = await Task.WhenAll(commands.Select(c => Task.Run(() => kernel.ExecuteAsync(DefaultContext, CommandPlan.Of(c), Ct), Ct)));

            var corrected = results[0].Committed;
            Assert.NotEqual(corrected, results[1].Committed);
            Assert.Equal(corrected ? TaxReturnErrors.ReturnUnknown : TaxReturnErrors.CountryReturnFiled, Assert.Single(results[corrected ? 1 : 0].Errors).Code);
            var company = (CompanyState)(await kernel.GetStateAsync(TestContexts.Default.Tenant, FinanceStreams.Company(Company), Ct))!.State!;
            Assert.Equal(corrected ? "YY" : "XX", company.Country);
        }
    }

    /// <summary>Takes every return away outside XX.</summary>
    private sealed class OnlyInXx : IModule, IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public string Name => "only-in-xx";

        public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.Definitions, this);

        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            request.Country == "XX" ? previous : [];
    }
}
