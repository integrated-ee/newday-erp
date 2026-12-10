using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Server;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec slice-3/tax-returns §6 (K56, K62–K64): the distribution ships the module and only the local fake of the tax
/// authority's channel, the scope catalog lets people with <c>vat.file</c> file and amend while nobody but the worker
/// records results, and the tax period record carries the filed file to download. No Docker.
/// </summary>
public sealed class TaxReturnSurfaceTests
{
    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "NewDay.Modules.TaxReturns.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Testing", null, true)]
    [InlineData("Staging", null, false)]
    [InlineData("Production", null, false)]
    [InlineData("Production", "true", true)]
    [InlineData("Production", "false", false)]
    public void K56_the_server_registers_only_the_local_fake_of_the_tax_authority_and_only_where_allowed(string environment, string? useLocal, bool expected)
    {
        // [SCENARIO] K56: no real channel exists in this slice; outside Development and Testing the fake needs the flag.
        var configuration = useLocal is null ? Config() : Config((Distribution.UseLocalTaxAuthorityKey, useLocal));

        var channels = Distribution.TaxFilingChannels(configuration, new Environment(environment));

        if (expected)
        {
            Assert.Equal(KmdReturn.ChannelCode, Assert.IsType<LocalEmtaFilingChannel>(Assert.Single(channels)).Code);
        }
        else
        {
            Assert.Empty(channels);
        }
    }

    [Theory]
    [InlineData("vat.file-return", "vat.file")]
    [InlineData("vat.amend-return", "vat.file")]
    [InlineData("vat.set-first-period", "vat.file")]
    [InlineData("vat.record-filing-result", null)]
    public void K62_people_with_vat_file_file_and_amend_and_nobody_records_results(string command, string? scope) =>
        // [SCENARIO] K62: the worker calls the kernel directly as the system; no token reaches vat.record-filing-result.
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));

    [Fact]
    public void K62_the_vat_file_scope_exists_and_setup_admin_no_longer_covers_vat_commands()
    {
        var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == "vat.file");

        // vat-returns-history (#495) section 8: the scope covers vat.set-first-period too.
        Assert.Equal(["vat.amend-return", "vat.file-return", "vat.set-first-period"], scope.Commands.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(ScopeCatalog.Default.CommandsOf(NewDayScopes.SetupAdmin), p => p.StartsWith("vat.", StringComparison.Ordinal));
    }

    [Fact]
    public void K63_the_distribution_ships_the_tax_returns_module_after_purchasing()
    {
        // [SCENARIO] K63.
        var modules = Distribution.Modules();

        var taxReturns = modules.ToList().FindIndex(m => m is TaxReturnsModule);
        var purchasing = modules.ToList().FindIndex(m => m is PurchasingModule);
        Assert.True(taxReturns > purchasing && purchasing >= 0, $"tax-returns must come after purchasing; got {taxReturns} and {purchasing}.");
        var catalog = ModuleCatalog.Build(modules);
        Assert.Contains("vat.file-return", catalog.Commands.Values);
        Assert.Contains("vat.amend-return", catalog.Commands.Values);
    }

    [Fact]
    public async Task K64_the_tax_period_record_shows_the_filings_with_the_file_to_download()
    {
        // [SCENARIO] K64: GET /records/tax-period/TEST:2026-11-01.
        var kernel = NovemberKernel();
        var filed = Filed(Run(kernel, File(Test, November)));
        var late = Posted(Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m))));
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == TaxReturnReadNames.Period);
        Assert.Equal((TaxReturnStreams.PeriodCategory, typeof(TaxPeriodView)), (record.Category, record.ViewType));
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

        var snapshot = await record.Read(scope, "TEST:2026-11-01", Ct);
        var other = await record.Read(scope with { Company = new CompanyId(Guid.NewGuid()) }, "TEST:2026-11-01", Ct);
        var open = await record.Read(scope, "TEST:2026-10-01", Ct);

        var view = Assert.IsType<TaxPeriodView>(snapshot!.Values);
        Assert.Equal(TaxReturnStreams.Period(Company, Test, November), snapshot.Stream);
        Assert.Equal(("TEST:2026-11-01", Test, November, Nov(30), TaxPeriodStatus.Filed), (view.Id, view.ReturnCode, view.Start, view.End, view.Status));
        var filing = Assert.Single(view.Filings);
        Assert.Equal(Json(new TaxFilingView(1, TaxFilingKind.Original, TaxFilingChannels.Manual, TaxFilingStatus.FiledByHand, null, filed.File)), Json(filing));
        Assert.Equal(Json(filed.Return.Boxes), Json(view.Boxes));
        Assert.Equal([late], view.LateDocuments);
        Assert.Null(other);
        Assert.Null(open);
    }
}
