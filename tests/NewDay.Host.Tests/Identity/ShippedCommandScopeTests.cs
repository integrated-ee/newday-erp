using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// A command no scope pattern covers has no scope and is refused (auth.unknown-command), so a new
/// command shipped without a scope would be silently locked out. Every command the finance module and
/// the country packs install is setup work, and so is the kernel's period and number series upkeep
/// they drive: all of it belongs to <see cref="NewDayScopes.SetupAdmin"/>. No Docker.
/// </summary>
public sealed class ShippedCommandScopeTests
{
    private static string[] ShippedCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule()])
            .Commands.Values
            .Order(StringComparer.Ordinal)];

    /// <summary>The shipped commands a person may call: internal commands (worker-only, no scope by design, IC1) are left out.</summary>
    private static string[] PublicCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule()])
            .Commands.Where(c => !InternalCommandAttribute.IsOn(c.Key)).Select(c => c.Value)
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void Every_shipped_setup_command_is_covered_by_the_setup_scope()
    {
        // #505: countrypack.apply-additions and countrypack.record-additions-refusal are internal and have no scope.
        var wrong = PublicCommands()
            .Select(name => (Name: name, Scope: ScopeCatalog.Default.ScopeFor(name)))
            .Where(c => c.Scope != NewDayScopes.SetupAdmin)
            .Select(c => $"{c.Name} -> {c.Scope ?? "no scope (refused as auth.unknown-command)"}")
            .ToArray();

        Assert.Empty(wrong);
    }

    [Fact]
    public void The_shipped_command_list_includes_the_finance_setup_commands()
    {
        // Guards the test above, so it cannot pass on an empty or partial list.
        var commands = ShippedCommands();

        Assert.Contains("company.create", commands);
        Assert.Contains("company.open-fiscal-year", commands);
        Assert.Contains("account.create", commands);
        Assert.Contains("tax.create-category", commands);
        Assert.Contains("countrypack.apply", commands);
    }

    [Theory]
    [InlineData("posting.create-product-group")]
    [InlineData("posting.update-product-group")]
    public void The_product_posting_group_commands_are_shipped_and_need_the_setup_scope(string contractName)
    {
        // [SCENARIO] ADR 0009 item 5: product posting group descriptions name revenue lines in the ledger, so only
        // setup.admin may change them (through posting.*), never a caller who can only post sales.
        Assert.Contains(contractName, ShippedCommands());
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(contractName));
    }

    [Theory]
    [InlineData("period.open")]
    [InlineData("period.soft-close")]
    [InlineData("period.close")]
    [InlineData("period.reopen")]
    [InlineData("number-series.define")]
    public void The_kernels_period_and_number_series_commands_are_setup_work(string contractName) =>
        // The setup scope covers "periods ... and numbering"; finance opens periods and packs define
        // series through these kernel commands, so they must not be refused as unknown either.
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(contractName));
}
