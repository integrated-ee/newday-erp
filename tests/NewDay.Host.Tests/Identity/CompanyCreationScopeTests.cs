using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The gateway runs a single command that creates a company in the new company's context (ADR 0007 item 11).
/// That is only safe while such a command is authorized tenant-wide: a company-level command marked
/// <see cref="ICreatesCompany"/> would run in a company its caller was never authorized for. No Docker.
/// </summary>
public sealed class CompanyCreationScopeTests
{
    [Fact]
    public void Every_command_that_creates_a_company_is_authorized_tenant_wide()
    {
        var catalog = ModuleCatalog.Build([new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        var creating = catalog.Commands.Where(c => typeof(ICreatesCompany).IsAssignableFrom(c.Key)).Select(c => c.Value).ToArray();

        Assert.Contains("company.create", creating);
        Assert.All(creating, name => Assert.True(ScopeCatalog.Default.IsTenantLevel(name), $"{name} creates a company but is not tenant-level."));
    }
}
