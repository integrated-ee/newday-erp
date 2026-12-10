using System.Reflection;
using NewDay.Kernel.Postgres;

namespace NewDay.Architecture.Tests;

/// <summary>
/// A record sink writes tables inside the kernel's commit transaction (ADR 0014 item 1), outside the module rules
/// that keep handlers pure. Security review of PR #261: the identity projection is the only one; a new sink must be
/// added here on purpose, with its review.
/// </summary>
public sealed class RecordSinkTests
{
    private static readonly Assembly[] Product =
    [
        typeof(PostgresKernel).Assembly,
        typeof(NewDay.Host.NewDayHost).Assembly,
        typeof(NewDay.Contracts.ContractSet).Assembly,
        typeof(NewDay.Modules.Finance.FinanceModule).Assembly,
        typeof(NewDay.Modules.Sales.SalesModule).Assembly,
        typeof(NewDay.Modules.Purchasing.PurchasingModule).Assembly,
        typeof(NewDay.Modules.Crm.CrmModule).Assembly,
        typeof(NewDay.Modules.Payments.PaymentsModule).Assembly,
    ];

    [Fact]
    public void Only_the_identity_projection_implements_a_record_sink()
    {
        var sinks = Product
            .SelectMany(a => a.GetTypes())
            .Where(t => typeof(IRecordCommitSink).IsAssignableFrom(t) && !t.IsInterface)
            .Select(t => t.FullName)
            .ToArray();

        Assert.Equal(["NewDay.Host.Identity.IdentityRecordProjection"], sinks);
    }
}
