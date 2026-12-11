using NewDay.Kernel;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// <c>toy.series-step</c>: a command whose sync reactor follows it with <c>number-series.define</c> of its code, prefix and
/// last sequence (width 0), as a pack's steps do (RDN104).
/// </summary>
[ContractName("toy.series-step")]
public sealed record SeriesStep(Guid CommandId, string Code, string Prefix, long LastSequence) : Command(CommandId);

/// <summary>The step happened; its reactor defines the series.</summary>
[ContractName("toy.series-stepped")]
public sealed record SeriesStepped(Guid StepId, string Code, string Prefix, long LastSequence) : Event;

/// <summary><c>toy.series-draw</c>: draws the next number of the series it names (a test module names its series directly).</summary>
[ContractName("toy.series-draw")]
public sealed record DrawFromSeries(Guid CommandId, string Series) : Command(CommandId);

/// <summary>A number was drawn by <see cref="DrawFromSeries"/>.</summary>
[ContractName("toy.series-drawn")]
public sealed record SeriesDrawn(string Series, string Number) : Event;

/// <summary>
/// The test module <c>toy.series-steps</c> of docs/specs/reservation-due-date-numbering-rules.md RDN104: its sync reactor
/// follows <c>toy.series-step</c> with <c>number-series.define</c>, so a define reaches the kernel as a follow-up, not as a
/// submitted command. It also draws from any series (<c>toy.series-draw</c>), so a scenario can show "the first draw from RC
/// is RC-1" (RDN97) and "RC's first draw is RC-42" (RDN101) without a shipped document.
/// </summary>
public sealed class SeriesStepsToy : IModule
{
    public const string ModuleName = "toy.series-steps";

    public const string StepCategory = "toy-series-step";

    public const string DrawCategory = "toy-series-draw";

    public string Name => ModuleName;

    public static StreamId Step(Guid stepId) => StreamId.For(StepCategory, stepId);

    public static StreamId Draws(string series) => StreamId.For(DrawCategory, series);

    /// <summary>The derived id of the define a step's reactor returns.</summary>
    public static Guid DefineId(TenantId tenant, Guid stepId) => DerivedIds.For(tenant, "toy-series-step-define", stepId.ToString("D"));

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var reactor = new Reactor();
        builder
            .Event<SeriesStepped>()
            .Event<SeriesDrawn>()
            .Projection<SeriesStepped>(StepCategory, (_, e) => e as SeriesStepped)
            .Projection<SeriesDrawn>(DrawCategory, (_, e) => e as SeriesDrawn)
            .Handle<SeriesStep>((c, _) => Decision.Emit(Step(c.CommandId), new SeriesStepped(c.CommandId, c.Code, c.Prefix, c.LastSequence)))
            .Handle<DrawFromSeries>((c, _) => Decision.WithNumber(c.Series, no => Decision.Emit(Draws(c.Series), new SeriesDrawn(c.Series, no.Value))))
            .React<SeriesStepped>(reactor);
    }

    private sealed class Reactor : ISyncReactor<SeriesStepped>
    {
        public IEnumerable<Command> React(SeriesStepped @event, IReadContext reads) =>
            [new DefineNumberSeries(DefineId(reads.Context.Tenant, @event.StepId), @event.Code, @event.Prefix, 0, @event.LastSequence)];
    }
}
