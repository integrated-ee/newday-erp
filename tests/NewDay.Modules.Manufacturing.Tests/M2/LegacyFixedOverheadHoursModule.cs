using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Test setup only: saves a fixed overhead hours row as one written before #623 (an order below 0 hours, no corrections).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Row">The whole row, saved as it is.</param>
[ContractName("testlegacy-overhead.save-hours-row")]
public sealed record SaveLegacyFixedOverheadHoursRow(Guid CommandId, FixedOverheadHoursRow Row) : Command(CommandId);

/// <summary>
/// Stands in for a database written before decision 97 (#623): the only way to get an hours row holding an order below
/// 0 hours, which MF324 gives "as the row". Never shipped; a test module like the sales tests' legacy modules.
/// </summary>
public sealed class LegacyFixedOverheadHoursModule : IModule
{
    public string Name => "testlegacy-overhead";

    public void Register(IModuleBuilder builder) => builder.Handle<SaveLegacyFixedOverheadHoursRow>((c, reads) =>
        Decision.Save(ProductionStreamsM2.FixedOverheadHours(reads.Context.Company, c.Row.RuleCode, c.Row.Period), c.Row));
}
