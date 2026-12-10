using System.Globalization;
using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> decision 4 and ADR 0023: the kernel's warnings, on the shared warning fixture
/// (<see cref="WarningFixtureModule"/>, spec <c>docs/specs/command-warnings.md</c> "Test data", moved here from the toy
/// <c>toywarn</c> module). A decision may carry warnings, typed like errors; the step result returns them in order, in
/// simulate exactly as in execute; they never refuse a command and never change what is committed; a refused step has
/// none; a decision that waits for a number adds them in its continuation; each step keeps its own. Since
/// <c>command-warnings.md</c> (#324) they are stored on the audit record and a duplicate returns them (CW1–CW3, in
/// memory; both kernels in <c>NewDay.Kernel.Postgres.Tests</c>).
/// </summary>
public sealed class DecisionWarningTests
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static Guid Id() => Guid.NewGuid();

    /// <summary>The fixture's large-deposit warning as CW1 names it: field <c>amount</c>, rule <c>large-amount</c>, args <c>amount</c> and, with a receipt, <c>receipt</c>.</summary>
    private static void AssertLarge(TypedError warning, decimal amount, string? receipt)
    {
        Assert.Equal((WarningFixtureErrors.LargeDeposit, "amount", "large-amount"), (warning.Code, warning.Field, warning.Rule));
        Assert.NotNull(warning.Args);
        Assert.Equal(amount.ToString(CultureInfo.InvariantCulture), warning.Args!["amount"]);
        if (receipt is null)
        {
            Assert.False(warning.Args.ContainsKey("receipt"), "Without a receipt the arg is left out.");
        }
        else
        {
            Assert.Equal(receipt, warning.Args["receipt"]);
        }
    }

    /// <summary>A1 opened with 0 and the receipt series WR (R-1, R-2, …).</summary>
    private static InMemoryKernel Kernel()
    {
        var kernel = new InMemoryKernel(new WarningFixtureModule());
        foreach (var given in new Command[] { WarningFixture.DefineSeries(), new WarnOpenAccount(Id(), "A1", 0m) })
        {
            var result = kernel.Execute(Ctx, CommandPlan.Of(given));
            Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        }

        return kernel;
    }

    [Fact]
    public void A_warning_is_returned_with_the_step_and_the_command_commits_as_without_it()
    {
        var warned = Kernel();
        var quiet = Kernel();

        var result = warned.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 5000m)));
        quiet.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 5000m)));

        Assert.True(result.Committed && result.Succeeded);
        AssertLarge(Assert.Single(Assert.Single(result.Steps).Warnings), 5000m, null);
        Assert.Equal(KernelJson.Canonical(result.Steps[0].Warnings), KernelJson.Canonical(result.Warnings));
        Assert.Empty(result.Errors);
        Assert.Equal(KernelJson.Canonical(quiet.Streams()), KernelJson.Canonical(warned.Streams()));
    }

    [Fact]
    public void Warnings_keep_their_order_and_a_command_without_any_has_none()
    {
        var kernel = Kernel();

        var two = kernel.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 20000m)));
        var none = kernel.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 10m)));

        Assert.Equal(new[] { WarningFixtureErrors.LargeDeposit, WarningFixtureErrors.VeryLarge }, two.Warnings.Select(w => w.Code).ToArray());
        Assert.Equal(("amount", "very-large"), (two.Warnings[1].Field, two.Warnings[1].Rule));
        Assert.Empty(none.Warnings);
        Assert.Empty(Assert.Single(none.Steps).Warnings);
    }

    [Fact]
    public void A_simulation_returns_the_same_warnings_and_writes_nothing()
    {
        var kernel = Kernel();
        var command = new WarnDeposit(Id(), "A1", 5000m, Receipt: true);
        var log = kernel.Log.Count;
        var audited = kernel.Audit.Count;

        var simulated = kernel.Simulate(Ctx, CommandPlan.Of(command));
        Assert.Equal((log, audited), (kernel.Log.Count, kernel.Audit.Count));
        var executed = kernel.Execute(Ctx, CommandPlan.Of(command));

        Assert.Equal(KernelJson.Canonical(simulated.Warnings), KernelJson.Canonical(executed.Warnings));
        AssertLarge(Assert.Single(executed.Warnings), 5000m, "R-1");
    }

    [Fact]
    public void A_warning_added_in_a_number_continuation_names_the_number_drawn()
    {
        var kernel = Kernel();

        var first = kernel.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 5000m, Receipt: true)));
        var second = kernel.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 5000m, Receipt: true)));

        Assert.Equal("R-1", Assert.Single(first.Warnings).Args!["receipt"]);
        Assert.Equal("R-2", Assert.Single(second.Warnings).Args!["receipt"]);
        Assert.Equal("R-2", Assert.Single(second.Numbers).Value);
    }

    [Fact]
    public void A_refused_step_carries_no_warnings_and_a_refused_plan_commits_nothing()
    {
        var kernel = Kernel();
        var log = kernel.Log.Count;
        var audited = kernel.Audit.Count;

        var refused = kernel.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 5000m), new WarnDeposit(Id(), "NOPE", 5000m)));

        Assert.False(refused.Committed);
        Assert.Equal((log, audited), (kernel.Log.Count, kernel.Audit.Count));
        Assert.Empty(refused.Steps[^1].Warnings);
        Assert.Equal(WarningFixtureErrors.AccountNotFound, Assert.Single(refused.Steps[^1].Errors).Code);
    }

    [Fact]
    public void Each_step_of_a_plan_keeps_its_own_warnings()
    {
        var kernel = Kernel();

        var result = kernel.Execute(Ctx, CommandPlan.Of(
            new WarnDeposit(Id(), "A1", 10m),
            new WarnDeposit(Id(), "A1", 2000m),
            new WarnDeposit(Id(), "A1", 30000m)));

        Assert.Equal(new[] { 0, 1, 2 }, result.Steps.Select(s => s.Warnings.Count).ToArray());
        Assert.Equal(3, result.Warnings.Count);
    }

    [Fact]
    public void AndWarn_refuses_a_null_warning_a_refused_decision_and_a_decision_still_waiting_for_a_number()
    {
        var large = new TypedError(WarningFixtureErrors.LargeDeposit, "A large deposit.", "amount", "large-amount");
        var notFound = new TypedError(WarningFixtureErrors.AccountNotFound, "No account.", "accountNo", "account-exists");

        Assert.Throws<ArgumentNullException>(() => Decision.None.AndWarn(null!));
        Assert.Throws<InvalidOperationException>(() => Decision.Refuse(notFound).AndWarn(large));
        Assert.Throws<InvalidOperationException>(() => Decision.WithNumber(WarningFixture.Series, _ => Decision.None).AndWarn(large));
        Assert.Equal([large], Decision.None.AndWarn(large).Warnings);
        Assert.Empty(Decision.None.Warnings);
    }

    // --- command-warnings.md: stored with the commit (in-memory kernel; both kernels in NewDay.Kernel.Postgres.Tests) ----

    [Fact]
    public void CW1_the_audit_record_of_a_warned_step_holds_exactly_its_warnings()
    {
        // [SCENARIO] CW1 (in-memory): the audit record's Warnings equal the step's, every member (code, message, field,
        // rule, args, suggestion).
        var kernel = Kernel();
        var w1 = new WarnDeposit(Id(), "A1", 1500m);

        var result = kernel.Execute(Ctx, CommandPlan.Of(w1));

        var step = Assert.Single(result.Steps);
        AssertLarge(Assert.Single(step.Warnings), 1500m, null);
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == w1.CommandId);
        Assert.Equal(KernelJson.Canonical(step.Warnings), KernelJson.Canonical(audit.Warnings));
    }

    [Fact]
    public void CW2_a_step_without_warnings_has_an_empty_list_on_its_audit_record()
    {
        // [SCENARIO] CW2 (in-memory).
        var kernel = Kernel();
        var n = new WarnDeposit(Id(), "A1", 50m);

        kernel.Execute(Ctx, CommandPlan.Of(n));

        var audit = Assert.Single(kernel.Audit, a => a.CommandId == n.CommandId);
        Assert.NotNull(audit.Warnings);
        Assert.Empty(audit.Warnings);
    }

    [Fact]
    public void CW3_a_duplicate_returns_the_stored_warnings_and_writes_nothing()
    {
        // [SCENARIO] CW3 (in-memory). Was: "a duplicate's stored result may have none" (ADR 0023 item 5, superseded).
        var kernel = Kernel();
        var w1 = new WarnDeposit(Id(), "A1", 1500m);
        var first = kernel.Execute(Ctx, CommandPlan.Of(w1));
        var (log, audited, journal) = (kernel.Log.Count, kernel.Audit.Count, kernel.Journal.Count);

        var again = kernel.Execute(Ctx, CommandPlan.Of(w1));

        Assert.True(again.Duplicate && again.Committed);
        Assert.Equal(KernelJson.Canonical(first.Steps[0].Warnings), KernelJson.Canonical(Assert.Single(again.Steps).Warnings));
        Assert.Equal(KernelJson.Canonical(first.Warnings), KernelJson.Canonical(again.Warnings));
        Assert.Single(again.Warnings);
        Assert.Equal((log, audited, journal), (kernel.Log.Count, kernel.Audit.Count, kernel.Journal.Count));
    }

    [Fact]
    public void Warnings_never_reach_an_event_or_a_stream_state()
    {
        // Decision 3: a warning is advice about a decision, not a business fact.
        var kernel = Kernel();

        kernel.Execute(Ctx, CommandPlan.Of(new WarnDeposit(Id(), "A1", 12000m, Receipt: true)));

        Assert.DoesNotContain(WarningFixtureErrors.LargeDeposit, KernelJson.Canonical(kernel.Log.Select(e => e.Event).ToArray()), StringComparison.Ordinal);
        Assert.DoesNotContain(WarningFixtureErrors.LargeDeposit, KernelJson.Canonical(kernel.Streams()), StringComparison.Ordinal);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }
}
