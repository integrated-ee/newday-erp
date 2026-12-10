namespace NewDay.Kernel.Postgres.Tests;

// Test modules for the period close (spec docs/specs/slice-4/period-close.md §1). Module A owns a stream of raised close
// blockers per company and fills PeriodSlots.CloseBlockers with the ones raised as A's ("a") dated in the period asked;
// module B only fills the slot with the ones raised as B's ("b"). So the scenarios control exactly what each module
// reports, and prove the kernel combines the providers of several modules.

/// <summary>Raises (or replaces) a blocker with this code and subject, reported by <paramref name="Owner"/> ("a" or "b").</summary>
[ContractName("close-test.raise")]
public sealed record RaiseBlocker(
    Guid CommandId,
    string Owner,
    string Code,
    bool Hard,
    string Subject,
    DateOnly Date,
    string Rule = "step-done",
    string Suggestion = "close-test.clear") : Command(CommandId);

/// <summary>Clears the blocker with this code and subject.</summary>
[ContractName("close-test.clear")]
public sealed record ClearBlocker(Guid CommandId, string Code, string Subject) : Command(CommandId);

[ContractName("close-test.raised")]
public sealed record BlockerRaised(string Owner, string Code, bool Hard, string Subject, DateOnly Date, string Rule, string Suggestion) : Event;

[ContractName("close-test.cleared")]
public sealed record BlockerCleared(string Code, string Subject) : Event;

/// <summary>One raised blocker.</summary>
public sealed record RaisedBlocker(string Owner, string Code, bool Hard, string Subject, DateOnly Date, string Rule, string Suggestion)
{
    /// <summary>The typed error the test providers report for it: field <c>start</c>, its rule and suggestion, arg <c>subject</c>.</summary>
    public TypedError Error() => new(
        Code,
        $"Test blocker {Code} for {Subject}.",
        "start",
        Rule,
        new SuggestedCommand(Suggestion, $"Resolve {Subject}."),
        new Dictionary<string, string>(StringComparer.Ordinal) { ["subject"] = Subject });

    /// <summary>The close blocker the test providers report for it.</summary>
    public CloseBlocker Blocker() => new(Hard ? CloseBlockerSeverity.Hard : CloseBlockerSeverity.Warning, Subject, Error());
}

/// <summary>The raised blockers of a company, in raise order.</summary>
public sealed record RaisedBlockers(IReadOnlyList<RaisedBlocker> Items);

/// <summary>Module A: the raise and clear commands, the blocker stream and A's provider.</summary>
public sealed class CloseTestModule : IModule
{
    public const string Category = "close-test.blockers";

    public string Name => "close-test";

    public static StreamId Stream(CompanyId company) => StreamId.For(Category, company.Value.ToString("D"));

    public void Register(IModuleBuilder builder) => builder
        .Event<BlockerRaised>()
        .Event<BlockerCleared>()
        .Projection<RaisedBlockers>(Category, Fold)
        .Handle<RaiseBlocker>((c, reads) => Decision.Emit(
            Stream(reads.Context.Company),
            new BlockerRaised(c.Owner, c.Code, c.Hard, c.Subject, c.Date, c.Rule, c.Suggestion)))
        .Handle<ClearBlocker>((c, reads) => Decision.Emit(Stream(reads.Context.Company), new BlockerCleared(c.Code, c.Subject)))
        .Provide(PeriodSlots.CloseBlockers, new OwnerProvider("a"));

    public static RaisedBlockers? Fold(RaisedBlockers? state, Event @event) => @event switch
    {
        BlockerRaised r => new RaisedBlockers(
        [
            .. (state?.Items ?? []).Where(b => !(b.Code == r.Code && b.Subject == r.Subject)),
            new RaisedBlocker(r.Owner, r.Code, r.Hard, r.Subject, r.Date, r.Rule, r.Suggestion),
        ]),
        BlockerCleared c => new RaisedBlockers([.. (state?.Items ?? []).Where(b => !(b.Code == c.Code && b.Subject == c.Subject))]),
        _ => state,
    };

    /// <summary>Reports the blockers raised as <paramref name="owner"/>'s and dated in the period asked, after the ones before it.</summary>
    internal sealed class OwnerProvider(string owner) : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
    {
        public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
        {
            var raised = reads.Get<RaisedBlockers>(Stream(request.Company))?.Items ?? [];
            return
            [
                .. previous,
                .. raised.Where(b => b.Owner == owner && request.Start <= b.Date && b.Date <= request.End).Select(b => b.Blocker()),
            ];
        }
    }
}

/// <summary>Module B: only a provider, reporting the blockers raised as B's from module A's stream.</summary>
public sealed class CloseTestSecondModule : IModule
{
    public string Name => "close-test-b";

    public void Register(IModuleBuilder builder) => builder.Provide(PeriodSlots.CloseBlockers, new CloseTestModule.OwnerProvider("b"));
}
