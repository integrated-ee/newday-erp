using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Review of PR #526 (M4, minor 1): contributors run in module registration order, and Manufacturing's subcontract
/// difference contributor reads the receipt events Orders' matching contributors add to a purchase invoice or credit memo.
/// The shipped distribution must therefore register Orders before Manufacturing.
/// </summary>
public sealed class ModuleOrderTests
{
    [Fact]
    public void The_distribution_registers_Orders_before_Manufacturing()
    {
        var modules = global::NewDay.Server.Distribution.Modules().Select(m => m.GetType()).ToList();

        var orders = modules.IndexOf(typeof(OrdersModule));
        var manufacturing = modules.IndexOf(typeof(ManufacturingModule));

        Assert.True(orders >= 0, "The distribution ships Orders.");
        Assert.True(manufacturing >= 0, "The distribution ships Manufacturing.");
        Assert.True(orders < manufacturing, "Orders must be registered before Manufacturing: its matching contributors run first.");
    }
}
