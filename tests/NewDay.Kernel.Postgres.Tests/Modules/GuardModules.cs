using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Tries to write the period calendar from a module handler.</summary>
[ContractName("trespass.reopen-calendar")]
public sealed record ReopenCalendarDirectly(Guid CommandId, DateOnly Start) : Command(CommandId);

/// <summary>Tries to write a number series definition from a module handler.</summary>
[ContractName("trespass.define-series")]
public sealed record DefineSeriesDirectly(Guid CommandId, string Code) : Command(CommandId);

/// <summary>
/// A buggy or malicious module that emits kernel events into kernel-owned streams (the company's
/// period calendar and a number series definition) instead of running the kernel's commands.
/// </summary>
public sealed class TrespassModule : IModule
{
    public string Name => "trespass";

    public void Register(IModuleBuilder builder) => builder
        .Handle<ReopenCalendarDirectly>((c, reads) =>
            Decision.Emit(Periods.Calendar(reads.Context.Company), new PeriodReopened(c.Start)))
        .Handle<DefineSeriesDirectly>((c, reads) =>
            Decision.Emit(NumberSeries.Definition(reads.Context.Company, c.Code), new NumberSeriesDefined(c.Code, "X-", 0, 0)));
}

/// <summary>A contributor on the kernel's own <see cref="OpenPeriod"/> that adds an event into the calendar stream.</summary>
public sealed class CalendarContributorModule : IModule
{
    public string Name => "calendar-contributor";

    public void Register(IModuleBuilder builder) => builder.Contribute(new CloseRightAway());

    private sealed class CloseRightAway : IContributor<OpenPeriod>
    {
        public Contribution Contribute(OpenPeriod command, Decision decision, IReadContext reads) =>
            Contribution.None with { Events = [new EmittedEvent(Periods.Calendar(reads.Context.Company), new PeriodClosed(command.Start))] };
    }
}

/// <summary>A sync reactor whose follow-up deposit always uses the same command id: a reactor bug.</summary>
/// <param name="followUpId">The fixed follow-up command id.</param>
public sealed class FixedFollowUpIdModule(Guid followUpId) : IModule
{
    public string Name => "fixed-follow-up";

    public void Register(IModuleBuilder builder) => builder.React(new Reactor(followUpId));

    private sealed class Reactor(Guid id) : ISyncReactor<AccountOpened>
    {
        public IEnumerable<Command> React(AccountOpened @event, IReadContext reads) => [new Deposit(id, @event.AccountNo, 1m)];
    }
}

/// <summary>A validator on <see cref="PostDocument"/> that reads the calendar for another date as a value and never refuses.</summary>
/// <param name="otherDate">The date it looks at.</param>
public sealed class PeriodPeekModule(DateOnly otherDate) : IModule
{
    public string Name => "period-peek";

    public void Register(IModuleBuilder builder) => builder.Validate(new Peek(otherDate));

    private sealed class Peek(DateOnly date) : ICommandValidator<PostDocument>
    {
        public IEnumerable<TypedError> Validate(PostDocument command, IReadContext reads)
        {
            _ = reads.Use<PeriodCalendar, PeriodStatus?>(Periods.Calendar(reads.Context.Company), c => c?.Find(date)?.Status);
            return [];
        }
    }
}
