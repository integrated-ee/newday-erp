using NewDay.Host.Scheduling;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests;

/// <summary>
/// Second review of PR #226 (minor 4): every command whose module declares a scheduled input must have one registered
/// in the host; the worker logs an error at start for each that is missing. No Docker.
/// </summary>
public sealed class ScheduleWorkerInputTests
{
    [Fact]
    public void A_declared_scheduled_input_without_a_registered_one_is_reported() =>
        Assert.Equal(["currency.import-rates"], ScheduleWorker.MissingScheduledInputs(ModuleCatalog.Build([new FinanceModule()]), []));

    [Fact]
    public void With_the_input_registered_nothing_is_missing() =>
        Assert.Empty(ScheduleWorker.MissingScheduledInputs(ModuleCatalog.Build([new FinanceModule()]), [new ExchangeRateImportInput([])]));
}
