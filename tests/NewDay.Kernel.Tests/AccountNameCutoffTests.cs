namespace NewDay.Kernel.Tests;

/// <summary>
/// #270 (spec docs/specs/kernel-ids-audit.md §3, ADR 0013 item 4): <see cref="AccountNameCutoff.ForStep"/> and
/// <see cref="AccountNameCutoff.Includes"/> as pure functions. A plan's steps carry their first and last event position;
/// a plan without events is placed by <see cref="PlanLogPositions.Before"/>, and on PostgreSQL a listed stream by its
/// version in <see cref="PlanLogPositions.StreamsBefore"/>, which wins over the position wherever the two disagree.
/// </summary>
public sealed class AccountNameCutoffTests
{
    private static readonly StreamId Receivables = new("toy.ledger-account", "1200");
    private static readonly StreamId Revenue = new("toy.ledger-account", "3000");
    private static readonly DateTimeOffset Committed = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private sealed record Renamed : Event;

    private static RecordedEvent At(StreamId stream, long version, long position, DateTimeOffset? committedAt = null) =>
        new(stream, version, position, Guid.NewGuid(), "toy.renamed", new Renamed(), committedAt ?? Committed);

    private static PlanStepPositions Step(long? first = null, long? last = null) => new(Guid.NewGuid(), first, last);

    private static PlanLogPositions Plan(long? before, IReadOnlyDictionary<StreamId, long>? streams, params PlanStepPositions[] steps) =>
        new(steps, before, Committed, streams);

    [Fact]
    public void A_step_with_events_is_cut_off_at_its_last_event()
    {
        var plan = Plan(null, null, Step(10, 12), Step(13, 15), Step());

        Assert.Equal(new AccountNameCutoff(12, default), AccountNameCutoff.ForStep(plan, 0));
        Assert.Equal(new AccountNameCutoff(15, default), AccountNameCutoff.ForStep(plan, 1));
    }

    [Fact]
    public void A_step_without_events_is_cut_off_at_the_last_event_of_an_earlier_step_not_a_later_one()
    {
        // [SCENARIO] K21 + K22: plan [rename (10–11), post without events, rename (12)]: the posting saw the first rename.
        var plan = Plan(null, null, Step(10, 11), Step(), Step(12, 12));

        var cutoff = AccountNameCutoff.ForStep(plan, 1);

        Assert.Equal(new AccountNameCutoff(11, default), cutoff);
        Assert.True(cutoff.Includes(At(Receivables, 2, 11)));
        Assert.False(cutoff.Includes(At(Receivables, 3, 12)));
    }

    [Fact]
    public void A_first_step_without_events_is_cut_off_just_before_the_plans_first_event()
    {
        // [SCENARIO] K22: plan [post without events, rename (20–21)].
        var plan = Plan(null, null, Step(), Step(20, 21));

        Assert.Equal(new AccountNameCutoff(19, default), AccountNameCutoff.ForStep(plan, 0));
    }

    [Fact]
    public void A_plan_without_events_is_cut_off_at_the_position_before_it()
    {
        var cutoff = AccountNameCutoff.ForStep(Plan(7, null, Step(), Step()), 1);

        Assert.Equal(new AccountNameCutoff(7, default), cutoff);
        Assert.True(cutoff.Includes(At(Receivables, 1, 7, Committed.AddDays(1))));
        Assert.False(cutoff.Includes(At(Receivables, 2, 8, Committed.AddDays(-1))));
    }

    [Fact]
    public void A_plan_without_events_with_nothing_before_it_names_nothing()
    {
        var cutoff = AccountNameCutoff.ForStep(Plan(0, null, Step()), 0);

        Assert.False(cutoff.Includes(At(Receivables, 1, 1)));
    }

    [Fact]
    public void A_listed_streams_version_wins_over_the_position_both_ways()
    {
        // [SCENARIO] PostgreSQL, overlapping commits: Before (by tx_id, then position) is 50, but 1200's version 3 at
        // position 60 belongs to an earlier transaction and its version 4 at position 40 to a later one.
        var versions = new Dictionary<StreamId, long> { [Receivables] = 3 };
        var cutoff = AccountNameCutoff.ForStep(Plan(50, versions, Step()), 0);

        Assert.True(cutoff.Includes(At(Receivables, 3, 60)));
        Assert.False(cutoff.Includes(At(Receivables, 4, 40)));
    }

    [Fact]
    public void A_listed_stream_with_version_0_names_nothing_however_early_its_events()
    {
        var cutoff = AccountNameCutoff.ForStep(Plan(50, new Dictionary<StreamId, long> { [Receivables] = 0 }, Step()), 0);

        Assert.False(cutoff.Includes(At(Receivables, 1, 1)));
    }

    [Fact]
    public void A_stream_not_listed_falls_back_to_the_position_before_the_plan()
    {
        var cutoff = AccountNameCutoff.ForStep(Plan(50, new Dictionary<StreamId, long> { [Receivables] = 3 }, Step()), 0);

        Assert.True(cutoff.Includes(At(Revenue, 1, 50)));
        Assert.False(cutoff.Includes(At(Revenue, 2, 51)));
    }

    [Fact]
    public void Stream_versions_are_ignored_for_a_plan_that_appended_events()
    {
        // StreamsBefore is only for a plan without events; a plan with events is placed by its own positions.
        var cutoff = AccountNameCutoff.ForStep(Plan(null, new Dictionary<StreamId, long> { [Receivables] = 1 }, Step(), Step(30, 31)), 0);

        Assert.Equal(new AccountNameCutoff(29, default), cutoff);
        Assert.True(cutoff.Includes(At(Receivables, 5, 29)));
    }

    [Fact]
    public void A_plan_the_log_cannot_place_falls_back_to_its_commit_time_except_for_listed_streams()
    {
        var cutoff = AccountNameCutoff.ForStep(Plan(null, new Dictionary<StreamId, long> { [Receivables] = 2 }, Step()), 0);

        Assert.Null(cutoff.Position);
        Assert.True(cutoff.Includes(At(Revenue, 1, 99, Committed)));
        Assert.False(cutoff.Includes(At(Revenue, 2, 100, Committed.AddTicks(1))));
        Assert.True(cutoff.Includes(At(Receivables, 2, 500, Committed.AddDays(1))));
        Assert.False(cutoff.Includes(At(Receivables, 3, 1, Committed.AddDays(-1))));
    }

    [Fact]
    public void A_plan_without_steps_falls_back_to_its_commit_time()
    {
        var cutoff = AccountNameCutoff.ForStep(Plan(null, null), 0);

        Assert.Equal(new AccountNameCutoff(null, Committed), cutoff);
    }
}
