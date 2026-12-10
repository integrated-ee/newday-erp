using System.Globalization;
using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The warning fixture's givens and checks shared by the command-warnings scenarios (spec
/// <c>docs/specs/command-warnings.md</c>, "Test data"): A1 opened with 0 and the receipt series WR; W1 = deposit 1 500
/// (one warning), W2 = deposit 12 000 with a receipt (two warnings, the first naming the receipt), N = deposit 50 (none).
/// </summary>
public static class WarningKit
{
    public static Guid Id() => Guid.NewGuid();

    public static WarnDeposit W1(Guid? commandId = null) => new(commandId ?? Id(), "A1", 1500m);

    public static WarnDeposit W2(Guid? commandId = null) => new(commandId ?? Id(), "A1", 12000m, Receipt: true);

    public static WarnDeposit N(Guid? commandId = null) => new(commandId ?? Id(), "A1", 50m);

    /// <summary>The series WR and A1 (opened with 0), each its own plan.</summary>
    public static Command[] Givens() => [WarningFixture.DefineSeries(), new WarnOpenAccount(Id(), "A1", 0m)];

    /// <summary>Canonical JSON of warnings: every member compared (code, message, field, rule, args, suggestion).</summary>
    public static string Json(IEnumerable<TypedError> warnings) => Canon.Json(warnings.ToArray());

    /// <summary>The single audit record of a command (fails unless exactly one).</summary>
    public static async Task<AuditRecord> AuditAsync(IKernelUnderTest kernel, Guid commandId) =>
        Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [commandId], Ct));

    /// <summary>The large-deposit warning of CW1: field <c>amount</c>, rule <c>large-amount</c>, <c>amount</c>, and <c>receipt</c> only with one.</summary>
    public static void AssertLarge(TypedError warning, decimal amount, string? receipt)
    {
        Assert.Equal((WarningFixtureErrors.LargeDeposit, "amount", "large-amount"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(amount.ToString(CultureInfo.InvariantCulture), warning.Args!["amount"]);
        Assert.Equal(receipt, warning.Args.TryGetValue("receipt", out var r) ? r : null);
        Assert.Null(warning.Suggestion);
    }

    /// <summary>
    /// The invariant "stored warnings are the decided warnings" for one executed result: every step of a fresh commit has
    /// one audit record holding exactly its warnings, in order, and a <c>receipt</c> arg is the number the step drew.
    /// </summary>
    public static async Task AssertStoredAsDecidedAsync(IKernelUnderTest kernel, ExecutionResult executed)
    {
        foreach (var step in executed.Steps)
        {
            var audit = await AuditAsync(kernel, step.Command.CommandId);
            Assert.Equal(Json(step.Warnings), Json(audit.Warnings));
            foreach (var warning in step.Warnings.Where(w => w.Args?.ContainsKey("receipt") == true))
            {
                Assert.Equal(Assert.Single(step.Numbers).Value, warning.Args!["receipt"]);
            }
        }
    }
}

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> sections 2 and 3 on both kernels (the PostgreSQL-only scenarios, CW2's
/// column value, CW19, CW23–CW26 and CW31–CW33, are in <see cref="CommandWarningPostgresTests"/>): the warnings of each
/// committed step are stored on its audit record and every path that returns a stored result returns them (a plan
/// retried, a command id retried alone, a follow-up, a legacy id, a simulated duplicate); a retry returns what was
/// stored, never a new decision; refused plans and simulations store nothing; replay never sees a warning; an approval
/// request stores the proposal's warnings and an approved command its own; the activity log filters on them. The
/// property "stored warnings are the decided warnings" runs on both.
/// </summary>
public abstract class CommandWarningScenarios(IKernelFactory factory, PolicyClock clock)
{
    private static readonly Actor Agent = new("agent-1", ActorKind.Agent);

    /// <summary>The command id the fixture cursor below continues after.</summary>
    private static readonly Guid CursorCommand = new("00000000-0000-4000-8000-000000032445");

    /// <summary>
    /// An unfiltered activity cursor made by the kernel before this change (main at e009514, <c>ActivityLog.Cursor</c> for
    /// company <c>…00c1</c>, <see cref="ActivityQuery.All"/>, command <see cref="CursorCommand"/>): decision 7 keeps it valid.
    /// </summary>
    private const string CursorBeforeThisChange =
        "YTF8MDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwYzF8NmJiYzhhZDczYjJiMTE4OXwwMDAwMDAwMDAwMDA0MDAwODAwMDAwMDAwMDAzMjQ0NQ";

    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = PolicyKit.At;
        var kernel = await factory.StartAsync(new WarningFixtureModule());
        await kernel.GivenAsync(WarningKit.Givens());
        return kernel;
    }

    private static Task<AuditRecord> AuditAsync(IKernelUnderTest kernel, Guid commandId) => WarningKit.AuditAsync(kernel, commandId);

    private static async Task<int> AuditCountAsync(IKernelUnderTest kernel) =>
        (await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, ActivityQuery.MaxLimit, null, Ct)).Entries.Count;

    private static async Task<(int Events, long Receipts, int Audits)> WrittenAsync(IKernelUnderTest kernel) =>
        ((await kernel.LogAsync()).Count, await kernel.LastSequenceAsync(Ctx.Company, WarningFixture.Series), await AuditCountAsync(kernel));

    // --- section 2: stored with the commit ----------------------------------------------------------------------------

    [Fact]
    public async Task CW1_the_step_and_its_audit_record_carry_the_large_deposit_warning()
    {
        // [SCENARIO] CW1
        await using var kernel = await StartAsync();
        var w1 = WarningKit.W1();

        var result = await kernel.ExecuteAsync(w1);

        Assert.True(result.Committed && !result.Duplicate, Canon.Json(result.Errors));
        var step = Assert.Single(result.Steps);
        WarningKit.AssertLarge(Assert.Single(step.Warnings), 1500m, null);
        Assert.Equal(WarningKit.Json(step.Warnings), WarningKit.Json((await AuditAsync(kernel, w1.CommandId)).Warnings));
    }

    [Fact]
    public async Task CW2_a_step_without_warnings_stores_an_empty_list()
    {
        // [SCENARIO] CW2 (the column's '[]' on PostgreSQL: CommandWarningPostgresTests.CW2_CW32).
        await using var kernel = await StartAsync();
        var n = WarningKit.N();

        var result = await kernel.ExecuteAsync(n);

        Assert.True(result.Committed);
        Assert.Empty(result.Warnings);
        var audit = await AuditAsync(kernel, n.CommandId);
        Assert.NotNull(audit.Warnings);
        Assert.Empty(audit.Warnings);
    }

    [Fact]
    public async Task CW3_a_retry_of_the_same_command_returns_the_stored_warning_and_writes_nothing()
    {
        // [SCENARIO] CW3
        await using var kernel = await StartAsync();
        var w1 = WarningKit.W1();
        var first = await kernel.ExecuteAsync(w1);
        var written = await WrittenAsync(kernel);

        var again = await kernel.ExecuteAsync(w1);

        Assert.True(again.Duplicate && again.Committed);
        Assert.Equal(WarningKit.Json(first.Steps[0].Warnings), WarningKit.Json(Assert.Single(again.Steps).Warnings));
        Assert.Equal(WarningKit.Json(first.Warnings), WarningKit.Json(again.Warnings));
        Assert.Single(again.Warnings);
        Assert.Equal(written, await WrittenAsync(kernel));
    }

    [Fact]
    public async Task CW4_a_retry_returns_the_stored_receipt_while_a_new_simulation_previews_the_next()
    {
        // [SCENARIO] CW4: a retry never decides again.
        await using var kernel = await StartAsync();
        var w2 = WarningKit.W2();
        await kernel.ExecuteAsync(w2);

        var retried = await kernel.ExecuteAsync(w2);
        var simulated = await kernel.SimulateAsync(w2 with { CommandId = WarningKit.Id() });

        Assert.True(retried.Duplicate);
        Assert.Equal([WarningFixtureErrors.LargeDeposit, WarningFixtureErrors.VeryLarge], retried.Warnings.Select(w => w.Code));
        WarningKit.AssertLarge(retried.Warnings[0], 12000m, "R-1");
        WarningKit.AssertLarge(simulated.Warnings[0], 12000m, "R-2");
    }

    [Fact]
    public async Task CW5_CW6_a_plan_stores_each_steps_warnings_and_a_retry_of_the_plan_returns_them_in_order()
    {
        // [SCENARIO] CW5, CW6
        await using var kernel = await StartAsync();
        var (w1, n, w2) = (WarningKit.W1(), WarningKit.N(), WarningKit.W2());
        var plan = new CommandPlan(WarningKit.Id(), [w1, n, w2]);

        var result = await kernel.ExecuteAsync(plan);
        var retried = await kernel.ExecuteAsync(plan);

        Assert.True(result.Committed && !result.Duplicate, Canon.Json(result.Errors));
        Assert.Equal(
            new string[][] { [WarningFixtureErrors.LargeDeposit], [], [WarningFixtureErrors.LargeDeposit, WarningFixtureErrors.VeryLarge] },
            result.Steps.Select(s => s.Warnings.Select(w => w.Code).ToArray()).ToArray());
        Assert.Equal(WarningKit.Json(result.Steps.SelectMany(s => s.Warnings)), WarningKit.Json(result.Warnings));
        foreach (var step in result.Steps)
        {
            Assert.Equal(WarningKit.Json(step.Warnings), WarningKit.Json((await AuditAsync(kernel, step.Command.CommandId)).Warnings));
        }

        Assert.True(retried.Duplicate);
        Assert.Equal([w1.CommandId, n.CommandId, w2.CommandId], retried.Steps.Select(s => s.Command.CommandId));
        Assert.Equal(result.Steps.Select(s => WarningKit.Json(s.Warnings)), retried.Steps.Select(s => WarningKit.Json(s.Warnings)));
    }

    [Fact]
    public async Task CW7_one_command_of_a_plan_retried_alone_returns_only_its_own_step_and_warnings()
    {
        // [SCENARIO] CW7
        await using var kernel = await StartAsync();
        var (w1, n, w2) = (WarningKit.W1(), WarningKit.N(), WarningKit.W2());
        var committed = await kernel.ExecuteAsync(new CommandPlan(WarningKit.Id(), [w1, n, w2]));

        var alone = await kernel.ExecuteAsync(CommandPlan.Of(w2));

        Assert.True(alone.Duplicate);
        var step = Assert.Single(alone.Steps);
        Assert.Equal(w2.CommandId, step.Command.CommandId);
        Assert.Equal(WarningKit.Json(committed.Steps[2].Warnings), WarningKit.Json(step.Warnings));
        Assert.Equal(2, step.Warnings.Count);
    }

    [Fact]
    public async Task CW8_a_follow_up_step_keeps_its_own_warning_stored_and_retried()
    {
        // [SCENARIO] CW8 (services J51: a follow-up is a step of its own with its own audit record).
        await using var kernel = await StartAsync();
        var deposit = new WarnDeposit(WarningKit.Id(), "A1", 2000m, FollowUp: 1500m);

        var result = await kernel.ExecuteAsync(deposit);
        var retried = await kernel.ExecuteAsync(deposit);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(2, result.Steps.Count);
        WarningKit.AssertLarge(Assert.Single(result.Steps[0].Warnings), 2000m, null);
        WarningKit.AssertLarge(Assert.Single(result.Steps[1].Warnings), 1500m, null);
        Assert.NotEqual(deposit.CommandId, result.Steps[1].Command.CommandId);
        await WarningKit.AssertStoredAsDecidedAsync(kernel, result);

        Assert.True(retried.Duplicate);
        Assert.Equal(result.Steps.Select(s => s.Command.CommandId), retried.Steps.Select(s => s.Command.CommandId));
        Assert.Equal(result.Steps.Select(s => WarningKit.Json(s.Warnings)), retried.Steps.Select(s => WarningKit.Json(s.Warnings)));
    }

    [Fact]
    public async Task CW9_simulating_a_committed_plan_returns_the_stored_steps_with_their_warnings()
    {
        // [SCENARIO] CW9: a simulated duplicate.
        await using var kernel = await StartAsync();
        var plan = new CommandPlan(WarningKit.Id(), [WarningKit.W1(), WarningKit.N(), WarningKit.W2()]);
        var committed = await kernel.ExecuteAsync(plan);
        var written = await WrittenAsync(kernel);

        var simulated = await kernel.SimulateAsync(plan);

        Assert.True(simulated.Duplicate);
        Assert.False(simulated.Committed);
        Assert.Equal(ExecutionMode.Simulate, simulated.Mode);
        Assert.Equal(committed.Steps.Select(s => WarningKit.Json(s.Warnings)), simulated.Steps.Select(s => WarningKit.Json(s.Warnings)));
        Assert.Equal(written, await WrittenAsync(kernel));
    }

    [Fact]
    public async Task CW10_a_refused_deposit_has_no_warnings_and_stores_nothing()
    {
        // [SCENARIO] CW10
        await using var kernel = await StartAsync();
        var refused = new WarnDeposit(WarningKit.Id(), "A9", 5000m);
        var written = await WrittenAsync(kernel);

        var result = await kernel.ExecuteAsync(refused);

        Assert.False(result.Committed);
        Assert.Equal(WarningFixtureErrors.AccountNotFound, Assert.Single(result.Errors).Code);
        Assert.Empty(Assert.Single(result.Steps).Warnings);
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [refused.CommandId], Ct));
        Assert.Equal(written, await WrittenAsync(kernel));
    }

    [Fact]
    public async Task CW11_simulate_execute_and_storage_agree()
    {
        // [SCENARIO] CW11 (design rule 3).
        await using var kernel = await StartAsync();
        var w1 = WarningKit.W1();

        var simulated = await kernel.SimulateAsync(w1);
        var executed = await kernel.ExecuteAsync(w1);

        Assert.Equal(WarningKit.Json(simulated.Warnings), WarningKit.Json(executed.Warnings));
        Assert.Equal(WarningKit.Json(executed.Warnings), WarningKit.Json((await AuditAsync(kernel, w1.CommandId)).Warnings));
        Assert.Single(executed.Warnings);
    }

    [Fact]
    public async Task CW12_an_agent_without_a_reason_sees_the_reason_warning_in_a_simulation_and_is_refused_on_execute()
    {
        // [SCENARIO] CW12 (PV20 unchanged): a simulation's warnings are never stored.
        await using var kernel = await StartAsync();
        var agent = Ctx with { Actor = Agent, OnBehalfOf = new Actor("ann", ActorKind.Person), Provenance = null };
        var w1 = WarningKit.W1();
        var written = await WrittenAsync(kernel);

        var simulated = await kernel.Kernel.SimulateAsync(agent, CommandPlan.Of(w1), Ct);
        var executed = await kernel.ExecuteAsync(agent, w1);

        Assert.Equal([KernelErrorCodes.ReasonRequired, WarningFixtureErrors.LargeDeposit], simulated.Warnings.Select(w => w.Code));
        Assert.False(executed.Committed);
        Assert.Equal(KernelErrorCodes.ReasonRequired, Assert.Single(executed.Errors).Code);
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [w1.CommandId], Ct));
        Assert.Equal(written, await WrittenAsync(kernel));
    }

    [Fact]
    public async Task CW13_a_plan_committed_under_its_legacy_id_returns_its_stored_warning()
    {
        // [SCENARIO] CW13 (kernel-ids-audit K9): the stored step is read from its audit record like any other.
        await using var kernel = await StartAsync();
        var legacy = WarningKit.Id();
        var w1 = WarningKit.W1();
        var original = await kernel.ExecuteAsync(new CommandPlan(legacy, [w1]));
        Assert.True(original.Committed);

        var again = await kernel.ExecuteAsync(new CommandPlan(WarningKit.Id(), [w1]) { LegacyId = legacy });

        Assert.True(again.Duplicate);
        Assert.Equal(legacy, again.PlanId);
        WarningKit.AssertLarge(Assert.Single(Assert.Single(again.Steps).Warnings), 1500m, null);
    }

    [Fact]
    public async Task CW18_replay_and_rebuilds_give_the_same_state_and_never_see_a_warning()
    {
        // [SCENARIO] CW18
        await using var kernel = await StartAsync();
        var (w1, n) = (WarningKit.W1(), WarningKit.N());
        await kernel.GivenAsync(w1, n);
        var live = Canon.Json(await kernel.StreamsAsync());

        Assert.Equal(live, Canon.Json(await kernel.ReplayAsync()));
        if (kernel is PostgresUnderTest pg)
        {
            await pg.Inner.RebuildProjectionsAsync(Ct);
            Assert.Equal(live, Canon.Json(await kernel.StreamsAsync()));
        }

        Assert.DoesNotContain(WarningFixtureErrors.LargeDeposit, Canon.Json((await kernel.LogAsync()).Select(e => e.Event).ToArray()), StringComparison.Ordinal);
        Assert.DoesNotContain(WarningFixtureErrors.LargeDeposit, live, StringComparison.Ordinal);
        WarningKit.AssertLarge(Assert.Single((await AuditAsync(kernel, w1.CommandId)).Warnings), 1500m, null);
        Assert.Empty((await AuditAsync(kernel, n.CommandId)).Warnings);
    }

    // --- section 3: approval and waiting ------------------------------------------------------------------------------

    /// <summary>CW27's givens: Ann's rule that an agent's deposit above 1 000 needs approval, and the bot's W1 waiting.</summary>
    private async Task<(IKernelUnderTest Kernel, WarnDeposit W1, ExecutionResult Waiting)> PendingAsync()
    {
        var kernel = await StartAsync();
        await kernel.SetPolicyAsync(PolicyKit.Rule("big", ActorKind.Agent, "warnfx.deposit", AutonomyLevel.ApprovalRequired, "payload.amount > 1000.0"));
        var w1 = WarningKit.W1();
        var waiting = await kernel.Kernel.ExecuteAsync(PolicyKit.Bot, CommandPlan.Of(w1), Ct);
        return (kernel, w1, waiting);
    }

    private static async Task<IReadOnlyList<ActivityEntry>> RequestsAsync(IKernelUnderTest kernel) =>
        (await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { CommandName = "approval.request" }, 50, null, Ct)).Entries;

    [Fact]
    public async Task CW27_a_waiting_plan_shows_the_proposals_warning_and_its_approval_request_stores_it()
    {
        // [SCENARIO] CW27
        var (kernel, w1, waiting) = await PendingAsync();
        await using var _ = kernel;

        Assert.False(waiting.Committed);
        Assert.NotNull(waiting.Policy?.ApprovalId);
        var proposed = Assert.Single(waiting.Steps);
        Assert.Equal(w1.CommandId, proposed.Command.CommandId);
        WarningKit.AssertLarge(Assert.Single(proposed.Warnings), 1500m, null);
        var request = Assert.Single(await RequestsAsync(kernel));
        Assert.Equal(WarningKit.Json(proposed.Warnings), WarningKit.Json(request.Audit.Warnings));
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [w1.CommandId], Ct));
    }

    [Fact]
    public async Task CW28_a_retry_while_pending_waits_again_with_the_proposal_decided_fresh()
    {
        // [SCENARIO] CW28 (PlanPolicy.Retried): no second request, the same warning.
        var (kernel, w1, waiting) = await PendingAsync();
        await using var _ = kernel;

        var again = await kernel.Kernel.ExecuteAsync(PolicyKit.Bot, CommandPlan.Of(w1), Ct);

        Assert.False(again.Committed);
        Assert.Equal(waiting.Policy!.ApprovalId, again.Policy?.ApprovalId);
        Assert.Equal(WarningKit.Json(waiting.Warnings), WarningKit.Json(Assert.Single(again.Steps).Warnings));
        Assert.Single(await RequestsAsync(kernel));
    }

    [Fact]
    public async Task CW29_CW30_the_approved_command_is_decided_again_stores_its_own_warning_and_a_retry_returns_it()
    {
        // [SCENARIO] CW29, CW30
        var (kernel, w1, waiting) = await PendingAsync();
        await using var _ = kernel;
        var approve = new ApproveApproval(WarningKit.Id(), waiting.Policy!.ApprovalId!.Value);

        var approved = await kernel.Kernel.ExecuteAsync(PolicyKit.Ben, CommandPlan.Of(approve), Ct);

        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        Assert.Equal([approve.CommandId, w1.CommandId], approved.Steps.Select(s => s.Command.CommandId));
        Assert.Empty(approved.Steps[0].Warnings);
        WarningKit.AssertLarge(Assert.Single(approved.Steps[1].Warnings), 1500m, null);
        Assert.Empty((await AuditAsync(kernel, approve.CommandId)).Warnings);
        Assert.Equal(WarningKit.Json(approved.Steps[1].Warnings), WarningKit.Json((await AuditAsync(kernel, w1.CommandId)).Warnings));

        var retried = await kernel.Kernel.ExecuteAsync(PolicyKit.Bot, CommandPlan.Of(w1), Ct);

        Assert.True(retried.Duplicate);
        Assert.Equal(WarningKit.Json(approved.Steps[1].Warnings), WarningKit.Json(Assert.Single(retried.Steps, s => s.Command.CommandId == w1.CommandId).Warnings));
    }

    // --- the activity log (kernel half of CW44, CW45; decision 7) ------------------------------------------------------

    private static Guid[] Ids(IEnumerable<ActivityEntry> entries) => [.. entries.Select(e => e.Audit.CommandId)];

    private static async Task<IReadOnlyList<ActivityEntry>> AllAsync(IKernelUnderTest kernel, ActivityQuery query, int limit)
    {
        var entries = new List<ActivityEntry>();
        string? after = null;
        for (var guard = 0; guard < 200; guard++)
        {
            var page = await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, query, limit, after, Ct);
            Assert.True(page.Entries.Count <= limit);
            entries.AddRange(page.Entries);
            if (page.Next is null)
            {
                return entries;
            }

            after = page.Next;
        }

        throw new InvalidOperationException("The activity log did not end within 200 pages.");
    }

    [Fact]
    public async Task CW44_hasWarnings_keeps_exactly_the_warned_commands_newest_first_with_their_warnings()
    {
        // [SCENARIO] CW44 (kernel half, on the fixture): true lists W2 and W1, false the rest; combined with another filter.
        await using var kernel = await StartAsync();
        var givens = Ids((await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 50, null, Ct)).Entries);
        var (w1, n, w2) = (WarningKit.W1(), WarningKit.N(), WarningKit.W2());
        await kernel.GivenAsync(w1, n, w2);

        var warned = await AllAsync(kernel, new ActivityQuery { HasWarnings = true }, 1);
        var quiet = Ids(await AllAsync(kernel, new ActivityQuery { HasWarnings = false }, 2));
        var warnedDeposits = Ids(await AllAsync(kernel, new ActivityQuery { HasWarnings = true, CommandName = "warnfx.deposit" }, 5));
        var quietOpenings = Ids(await AllAsync(kernel, new ActivityQuery { HasWarnings = false, CommandName = "warnfx.open-account" }, 5));

        Assert.Equal([w2.CommandId, w1.CommandId], Ids(warned));
        Assert.Equal(2, warned[0].Audit.Warnings.Count);
        WarningKit.AssertLarge(Assert.Single(warned[1].Audit.Warnings), 1500m, null);
        Assert.Equal([n.CommandId, .. givens], quiet);
        Assert.Equal([w2.CommandId, w1.CommandId], warnedDeposits);
        Assert.Single(quietOpenings);
    }

    [Fact]
    public async Task CW45_a_hasWarnings_cursor_does_not_continue_another_query_and_an_old_unfiltered_cursor_still_does()
    {
        // [SCENARIO] CW45 (kernel half): the fingerprint includes HasWarnings only when it is set (decision 7).
        await using var kernel = await StartAsync();
        var w1 = WarningKit.W1();
        await kernel.GivenAsync(w1, WarningKit.N(CursorCommand), WarningKit.W2());
        var older = Ids((await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 50, null, Ct)).Entries)
            .SkipWhile(id => id != CursorCommand).Skip(1).ToArray();

        var filtered = await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { HasWarnings = true }, 1, null, Ct);
        Assert.NotNull(filtered.Next);
        await Assert.ThrowsAsync<FormatException>(() => kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 1, filtered.Next, Ct));
        await Assert.ThrowsAsync<FormatException>(() => kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { HasWarnings = false }, 1, filtered.Next, Ct));

        var continued = await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 50, CursorBeforeThisChange, Ct);

        Assert.Equal(older, Ids(continued.Entries));
        Assert.Equal(w1.CommandId, older[0]);
        Assert.Null(continued.Next);
    }

    [Fact]
    public async Task Random_histories_page_exactly_the_audit_records_with_and_without_warnings() =>
        await Check.SampleAsync(
            Gen.Select(Gen.Select(Gen.Int[0, Amounts.Length - 1], Gen.Bool, Gen.Bool).Array[1, 12], Gen.Int[0, 3], Gen.Int[1, 4]),
            async sample =>
            {
                // [SCENARIO] PV78 extended with hasWarnings (spec "Tests that change"): every matching audit record once,
                // newest first, through random page sizes; a refused deposit is never listed.
                var (steps, filter, limit) = sample;
                await using var kernel = await StartAsync();
                var expected = new List<(Guid Id, bool Warned, string Command)>();
                foreach (var e in (await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 50, null, Ct)).Entries.Reverse())
                {
                    expected.Add((e.Audit.CommandId, false, e.Audit.CommandName));
                }

                foreach (var (amount, receipt, refused) in steps)
                {
                    var deposit = new WarnDeposit(WarningKit.Id(), refused ? "A9" : "A1", Amounts[amount], Receipt: receipt);
                    var result = await kernel.ExecuteAsync(deposit);
                    Assert.Equal(!refused, result.Committed);
                    if (result.Committed)
                    {
                        expected.Add((deposit.CommandId, result.Warnings.Count > 0, "warnfx.deposit"));
                    }
                }

                var (query, keep) = filter switch
                {
                    0 => (new ActivityQuery { HasWarnings = true }, (Func<(Guid Id, bool Warned, string Command), bool>)(e => e.Warned)),
                    1 => (new ActivityQuery { HasWarnings = false }, e => !e.Warned),
                    2 => (new ActivityQuery { HasWarnings = false, CommandName = "warnfx.deposit" }, e => !e.Warned && e.Command == "warnfx.deposit"),
                    _ => (ActivityQuery.All, _ => true),
                };

                var listed = Ids(await AllAsync(kernel, query, limit));
                Assert.Equal([.. Enumerable.Reverse(expected).Where(keep).Select(e => e.Id)], listed);
            },
            iter: Iterations,
            threads: 1);

    // --- the invariant "stored warnings are the decided warnings" (sequential, with retries) ---------------------------

    /// <summary>Amounts around the thresholds: none, one warning (above 1 000), two (above 10 000).</summary>
    private static readonly decimal[] Amounts = [50m, 999.99m, 1000m, 1000.01m, 1500m, 9999.99m, 10000m, 10000.01m, 12000m];

    /// <summary>One move of a history: a new plan, or a retry of something earlier (by plan, by command id, as a simulation).</summary>
    /// <param name="Kind">0–2 a new plan of 1–3 deposits; 3 a retry of a plan; 4 a command id retried alone; 5 a simulated duplicate.</param>
    /// <param name="Amount">Index into <see cref="Amounts"/>.</param>
    /// <param name="Receipt">Draw a receipt.</param>
    /// <param name="FollowUp">0 none, else a follow-up of <see cref="Amounts"/>[FollowUp].</param>
    /// <param name="Pick">Which earlier plan or command a retry picks; with <c>Pick % 7 == 0</c> a new plan's last deposit goes to the unknown A9 (refused).</param>
    public readonly record struct Move(int Kind, int Amount, bool Receipt, int FollowUp, int Pick);

    private static readonly Gen<Move> Moves =
        Gen.Select(Gen.Int[0, 5], Gen.Int[0, Amounts.Length - 1], Gen.Bool, Gen.Int[0, 3], Gen.Int[0, 99], (k, a, r, f, p) => new Move(k, a, r, f, p));

    /// <summary>A history that reaches every path: two warnings with a receipt, a follow-up, a refusal, and each retry.</summary>
    private static readonly Move[] Scripted =
    [
        new(0, 8, true, 0, 1), new(1, 4, false, 2, 3), new(2, 0, false, 0, 7), new(3, 0, false, 0, 0), new(4, 0, false, 0, 2), new(5, 0, false, 0, 1),
        new(0, 5, true, 1, 4), new(4, 0, false, 0, 9), new(3, 0, false, 0, 5),
    ];

    /// <summary>What a history reached, so the coverage below does not depend on the seed.</summary>
    private sealed class Reached
    {
        public int Warned { get; set; }

        public int Receipts { get; set; }

        public int FollowUps { get; set; }

        public int Refused { get; set; }

        public int PlanRetries { get; set; }

        public int CommandRetries { get; set; }

        public int SimulatedDuplicates { get; set; }
    }

    private async Task RunHistoryAsync(Move[] moves, Reached reached)
    {
        await using var kernel = await StartAsync();
        var plans = new List<(CommandPlan Plan, ExecutionResult Result)>();
        var steps = new List<StepResult>();
        foreach (var move in moves)
        {
            if (move.Kind <= 2 || plans.Count == 0)
            {
                var size = move.Kind % 3 + 1;
                var commands = Enumerable.Range(0, size).Select(i => (Command)new WarnDeposit(
                    WarningKit.Id(),
                    i == size - 1 && move.Pick % 7 == 0 ? "A9" : "A1",
                    Amounts[(move.Amount + i) % Amounts.Length],
                    Receipt: move.Receipt && i == 0,
                    FollowUp: move.FollowUp == 0 || i > 0 ? null : Amounts[move.FollowUp + 3])).ToArray();
                var plan = new CommandPlan(WarningKit.Id(), commands);

                // A simulation just before (nothing in between) returns the same warnings.
                var simulated = await kernel.SimulateAsync(plan);
                var executed = await kernel.ExecuteAsync(plan);

                Assert.Equal(executed.Succeeded, simulated.Succeeded);
                Assert.Equal(executed.Steps.Select(s => WarningKit.Json(s.Warnings)), simulated.Steps.Select(s => WarningKit.Json(s.Warnings)));
                if (!executed.Committed)
                {
                    reached.Refused++;
                    Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [.. commands.Select(c => c.CommandId)], Ct));
                    Assert.All(executed.Steps.Where(s => !s.Succeeded), s => Assert.Empty(s.Warnings));
                    continue;
                }

                await WarningKit.AssertStoredAsDecidedAsync(kernel, executed);
                reached.Warned += executed.Warnings.Count > 0 ? 1 : 0;
                reached.Receipts += executed.Warnings.Count(w => w.Args?.ContainsKey("receipt") == true);
                reached.FollowUps += executed.Steps.Count > commands.Length ? 1 : 0;
                plans.Add((plan, executed));
                steps.AddRange(executed.Steps);
                continue;
            }

            var (earlierPlan, earlierResult) = plans[move.Pick % plans.Count];
            switch (move.Kind)
            {
                case 3:
                {
                    var retried = await kernel.ExecuteAsync(earlierPlan);
                    Assert.True(retried.Duplicate && retried.Committed);
                    Assert.Equal(earlierResult.Steps.Select(s => WarningKit.Json(s.Warnings)), retried.Steps.Select(s => WarningKit.Json(s.Warnings)));
                    reached.PlanRetries++;
                    break;
                }

                case 4:
                {
                    var step = steps[move.Pick % steps.Count];
                    var retried = await kernel.ExecuteAsync(CommandPlan.Of(step.Command));
                    Assert.True(retried.Duplicate);
                    Assert.Equal(WarningKit.Json(step.Warnings), WarningKit.Json(Assert.Single(retried.Steps, s => s.Command.CommandId == step.Command.CommandId).Warnings));
                    reached.CommandRetries++;
                    break;
                }

                default:
                {
                    var simulated = await kernel.SimulateAsync(earlierPlan);
                    Assert.True(simulated.Duplicate);
                    Assert.Equal(earlierResult.Steps.Select(s => WarningKit.Json(s.Warnings)), simulated.Steps.Select(s => WarningKit.Json(s.Warnings)));
                    reached.SimulatedDuplicates++;
                    break;
                }
            }
        }

        // Replay gives the same state whatever was stored (CW18).
        Assert.Equal(Canon.Json(await kernel.StreamsAsync()), Canon.Json(await kernel.ReplayAsync()));
    }

    [Fact]
    public async Task Stored_warnings_are_the_decided_warnings_for_random_histories_with_retries()
    {
        // [SCENARIO] Invariant "stored warnings are the decided warnings" (sequential half; concurrency in
        // CommandWarningPostgresTests). The scripted history runs first, so every path is reached whatever the seed.
        var reached = new Reached();
        await RunHistoryAsync(Scripted, reached);
        Assert.True(
            reached is { Warned: > 0, Receipts: > 0, FollowUps: > 0, Refused: > 0, PlanRetries: > 0, CommandRetries: > 0, SimulatedDuplicates: > 0 },
            "The scripted history must reach every path: " + Canon.Json(reached));

        await Moves.Array[1, 12].SampleAsync(async moves => await RunHistoryAsync(moves, reached), iter: Iterations, threads: 1);
    }

    /// <summary>How many random histories the properties try.</summary>
    protected abstract int Iterations { get; }
}

public sealed class InMemoryCommandWarningScenarios() : CommandWarningScenarios(Build(out var clock), clock)
{
    protected override int Iterations => 40;

    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresCommandWarningScenarios(PostgresServer server) : CommandWarningScenarios(Build(server, out var clock), clock)
{
    protected override int Iterations => 4;

    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
