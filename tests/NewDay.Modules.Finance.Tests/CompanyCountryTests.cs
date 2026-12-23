using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Spec <c>docs/specs/slice-4/parties.md</c> section 9 (#1017): <c>company.set-country</c>, P70–P76 and the invariant.</summary>
public sealed class CompanyCountryTests
{
    private static readonly StreamId Stream = FinanceStreams.Company(Company);

    private static SetCompanyCountry To(string country, long? expectedVersion = null) => new(Id(), country, expectedVersion);

    private static CompanyCreated Created(string country) =>
        new(Company.Value, "Demo Ltd", "12345678", "EUR", 2, country, new DateOnly(2026, 1, 1), "Europe/Berlin");

    private static CompanyState State(string country, long version) =>
        new(Company.Value, "Demo Ltd", "12345678", "EUR", 2, country, new DateOnly(2026, 1, 1), version, "Europe/Berlin");

    private static Scenario CompanyIn(string country, params IModule[] more) => FinanceScenario(more).Given(Stream, Created(country));

    private static SetupPack PackOf(string code, string? country) => new SetupPackBuilder(code, 1, country).Account("1900", "Clearing", AccountCategory.Liability).Build();

    private static IModule Packs() => new TestPackModule(PackOf("XX", "XX"), PackOf("YY", "YY"), TestPacks.Regional());

    [Fact]
    public void P70_another_country_is_a_new_company_version() =>
        CompanyIn("XX")
            .When(To("YY"))
            .ThenEvents(new CompanyCountryChanged(Company.Value, "YY", "XX"))
            .ThenEventsIn(Stream, new CompanyCountryChanged(Company.Value, "YY", "XX"))
            .ThenState(Stream, State("YY", 2));

    [Theory]
    [InlineData("XX")]
    [InlineData("UK")]
    public void P71_the_country_the_company_has_saves_nothing_even_an_unknown_one(string country) =>
        CompanyIn(country).When(To(country)).ThenNoEvents().ThenState(Stream, State(country, 1));

    [Theory]
    [InlineData("UK", "GB")]
    [InlineData("nz", "NZ")]
    [InlineData("QQ", null)]
    [InlineData("", null)]
    public void P72_no_known_country_is_refused_with_the_right_code_when_there_is_one(string country, string? instead)
    {
        var result = CompanyIn("XX").When(To(country)).ThenRefused(FinanceErrors.CompanyCountryInvalid, "country").ThenState(Stream, State("XX", 1));

        var error = Error(result, FinanceErrors.CompanyCountryInvalid);
        Assert.Equal(("country-code", instead), (error.Rule, error.Args?.GetValueOrDefault("instead")));
    }

    [Fact]
    public void P72_a_stored_unknown_country_is_corrected() =>
        CompanyIn("UK").When(To("GB")).ThenEvents(new CompanyCountryChanged(Company.Value, "GB", "UK"));

    [Fact]
    public void P73_a_change_made_against_an_older_version_is_refused()
    {
        CompanyIn("XX").GivenExecuted(To("YY")).When(To("ZZ", 1))
            .ThenRefused(FinanceErrors.CompanyVersionConflict, "expectedVersion")
            .ThenState(Stream, State("YY", 2));
        CompanyIn("XX").GivenExecuted(To("YY")).When(To("ZZ", 2)).ThenState(Stream, State("ZZ", 3));
    }

    [Fact]
    public void P74_the_command_needs_a_company_that_exists()
    {
        CompanyIn("XX").As(TenantLevel).When(To("YY")).ThenRefused(FinanceErrors.CompanyContextRequired);
        FinanceScenario().When(To("YY")).ThenRefused(FinanceErrors.CompanyNotFound);
    }

    [Theory]
    [InlineData(ActorKind.Agent, false)]
    [InlineData(ActorKind.Agent, true)]
    [InlineData(ActorKind.Plugin, false)]
    public void P74_only_a_person_corrects_the_country(ActorKind kind, bool forAPerson)
    {
        var context = TestContexts.Default with { Actor = new Actor("someone-else", kind), OnBehalfOf = forAPerson ? TestContexts.Default.Actor : null };

        var result = CompanyIn("XX").As(context).When(To("YY")).ThenRefused(FinanceErrors.CompanyCountryNeedsPerson).ThenState(Stream, State("XX", 1));

        Assert.Equal("person-required", Error(result, FinanceErrors.CompanyCountryNeedsPerson).Rule);
        Assert.Equal([ConsequenceClass.Address], typeof(SetCompanyCountry).GetCustomAttributes(typeof(ConsequenceClassAttribute), false).Cast<ConsequenceClassAttribute>().Select(a => a.Class));
    }

    [Theory]
    [InlineData("YY", "XX", false, FinanceErrors.SetupPackCountryMismatch)]
    [InlineData("YY", "XX", true, FinanceErrors.CompanyCountryPackApplied)]
    [InlineData("YY", "YY", false, null)]
    public void P75_a_correction_and_a_pack_in_one_plan(string country, string pack, bool packFirst, string? refusal)
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries(), Packs());
        kernel.Seed(Stream, Created("XX"));
        Command[] steps = [To(country), new ApplyCountryPack(Id(), pack)];

        var result = kernel.Execute(TestContexts.Default, new CommandPlan(Id(), packFirst ? [steps[1], steps[0]] : steps));

        Assert.Equal((refusal is null, refusal), (result.Committed, result.Errors.SingleOrDefault()?.Code));
        Assert.Equal(refusal is null ? country : "XX", kernel.State<CompanyState>(Stream)!.Country);
    }

    [Theory]
    [InlineData("XX", "XX")]
    [InlineData("XR", "XR")]
    [InlineData("XR, XX", "XX", "XR")]
    public void P75_an_applied_pack_stands_in_the_way(string named, params string[] applied)
    {
        Scenario Given() => CompanyIn("XX", Packs()).GivenExecuted([.. applied.Select(code => new ApplyCountryPack(Id(), code))]);

        var result = Given().When(To("YY")).ThenRefused(FinanceErrors.CompanyCountryPackApplied, "country").ThenState(Stream, State("XX", 1));

        var error = Error(result, FinanceErrors.CompanyCountryPackApplied);
        Assert.Equal(("no-country-pack", named), (error.Rule, error.Args!["packs"]));
        Given().When(To("XX")).ThenNoEvents();
    }

    [Fact]
    public void P76_own_accounts_and_tax_categories_do_not_stand_in_the_way() =>
        CompanyIn("XX")
            .GivenExecuted(
                NewAccount("2400", AccountCategory.Liability),
                new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [new TaxRate(new DateOnly(2026, 1, 1), 20m)], new TaxPointRule(TaxPointBasis.DocumentDate), "2400", "2400"))
            .When(To("YY"))
            .ThenEvents(new CompanyCountryChanged(Company.Value, "YY", "XX"));

    [Fact]
    public void A_company_with_a_pack_keeps_the_country_it_had_when_the_first_was_applied()
    {
        // [INVARIANT] Section 9.
        var step = Gen.OneOf(
            Gen.OneOf("XX", "YY", "ZZ", "UK").Select(c => (Func<Command>)(() => To(c))),
            Gen.OneOf("XX", "YY", "XR").Select(c => (Func<Command>)(() => new ApplyCountryPack(Id(), c))));
        step.Array[1, 8].Sample(
            steps =>
            {
                var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries(), Packs());
                kernel.Seed(Stream, Created("XX"));
                string? kept = null;
                foreach (var make in steps)
                {
                    var command = make();
                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    var country = kernel.State<CompanyState>(Stream)!.Country;
                    if (command is ApplyCountryPack && result.Committed)
                    {
                        kept ??= country;
                    }

                    Assert.Equal(kept ?? country, country);
                    if (command is SetCompanyCountry { Country: not "UK" } set && kept is null)
                    {
                        Assert.Equal(set.Country, country);
                    }
                }
            },
            iter: 200);
    }
}

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class CompanyCountryPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>P80 on PostgreSQL. Needs Docker.</summary>
public sealed class CompanyCountryPostgresTests(CompanyCountryPostgres postgres) : IClassFixture<CompanyCountryPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<PostgresKernel> KernelAsync()
    {
        var kernel = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), [new FinanceModule(), new MadeUpCountries(), new TestPackModule(TestPacks.Version1())], cancellationToken: Ct);
        Assert.True((await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(NewCompany()), Ct)).Committed);
        return kernel;
    }

    private static Task<ExecutionResult[]> AtOnceAsync(PostgresKernel kernel, params Command[] commands) =>
        Task.WhenAll(commands.Select(c => Task.Run(() => kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct), Ct)));

    [Fact]
    public async Task P80_corrections_against_the_same_version_commit_once()
    {
        await using var kernel = await KernelAsync();

        var results = await AtOnceAsync(kernel, [.. new[] { "YY", "XQ", "ZZ", "NZ" }.Select(c => new SetCompanyCountry(Id(), c, ExpectedVersion: 1))]);

        Assert.Single(results, r => r.Committed);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == FinanceErrors.CompanyVersionConflict));
    }

    [Fact]
    public async Task P80_of_a_correction_and_a_pack_at_once_one_commits()
    {
        for (var i = 0; i < 5; i++)
        {
            await using var kernel = await KernelAsync();

            var results = await AtOnceAsync(kernel, new SetCompanyCountry(Id(), "YY"), new ApplyCountryPack(Id(), TestPacks.Code));

            var corrected = results[0].Committed;
            Assert.NotEqual(corrected, results[1].Committed);
            Assert.Equal(corrected ? FinanceErrors.SetupPackCountryMismatch : FinanceErrors.CompanyCountryPackApplied, Assert.Single(results[corrected ? 1 : 0].Errors).Code);
            var company = (CompanyState)(await kernel.GetStateAsync(TestContexts.Default.Tenant, FinanceStreams.Company(Company), Ct))!.State!;
            Assert.Equal(corrected ? "YY" : "XX", company.Country);
        }
    }

    [Fact]
    public async Task P80_a_pack_applied_before_this_change_stands_in_the_way_from_the_first_start()
    {
        // Books of an earlier version: they have neither the row nor the record that it was built.
        const string AppliedCategory = "finance.applied-packs";
        IModule[] modules = [new FinanceModule(), new MadeUpCountries(), new TestPackModule(TestPacks.Version1())];
        var connection = await postgres.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connection, modules, cancellationToken: Ct))
        {
            foreach (var command in new Command[] { NewCompany(), new ApplyCountryPack(Id(), TestPacks.Code) })
            {
                Assert.True((await before.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
            }
        }

        await using (var db = NpgsqlDataSource.Create(connection))
        {
            foreach (var sql in new[] { "DELETE FROM stream WHERE category = $1", "DELETE FROM sync_projection WHERE category = $1" })
            {
                await using var remove = db.CreateCommand(sql);
                remove.Parameters.AddWithValue(AppliedCategory);
                Assert.Equal(1, await remove.ExecuteNonQueryAsync(Ct));
            }
        }

        await using var kernel = await PostgresKernel.CreateAsync(connection, modules, cancellationToken: Ct);
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new SetCompanyCountry(Id(), "YY")), Ct);

        Assert.Equal(FinanceErrors.CompanyCountryPackApplied, Assert.Single(result.Errors).Code);
    }
}
