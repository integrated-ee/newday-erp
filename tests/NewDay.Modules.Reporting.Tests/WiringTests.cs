using NewDay.Kernel;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// The module ships (so its command reaches the generated contracts, REST and the UI), and the test helpers the
/// scenarios compare with behave as the scenarios assume.
/// </summary>
public sealed class WiringTests
{
    [Fact]
    public void The_server_distribution_installs_reporting_after_finance_and_payments()
    {
        var modules = NewDay.Server.Distribution.Modules();
        var names = modules.Select(m => m.Name).ToList();

        Assert.Contains(ReportingModule.ModuleName, names);
        Assert.True(names.IndexOf(ReportingModule.ModuleName) > names.IndexOf("finance"), string.Join(", ", names));
        Assert.True(names.IndexOf(ReportingModule.ModuleName) > names.IndexOf("payments"), string.Join(", ", names));
        Assert.Contains("reporting.define-report", ModuleCatalog.Build([.. modules]).Commands.Values);
    }

    [Fact]
    public void The_reporting_module_needs_only_finance_to_install()
    {
        // The framework scenarios run without sales, purchases or payments installed.
        var catalog = ModuleCatalog.Build(AllModules());
        Assert.Contains("reporting.define-report", catalog.Commands.Values);
    }

    [Theory]
    [InlineData("1240.00", "1240")]
    [InlineData("8.325", "8.325")]
    [InlineData("0.00", "0")]
    [InlineData("-300.00", "-300")]
    [InlineData("-0.10", "-0.1")]
    public void Amounts_compare_without_trailing_zeros_but_with_every_significant_digit(string amount, string expected) =>
        Assert.Equal(expected, Plain(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
}
