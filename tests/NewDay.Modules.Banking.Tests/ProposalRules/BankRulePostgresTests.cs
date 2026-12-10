using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>A throwaway PostgreSQL 17 server for <see cref="BankRulePostgresTests"/> (Testcontainers; needs Docker).</summary>
public sealed class BankRulePostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// docs/specs/bank-entry-rules.md §5 and §6 on PostgreSQL (needs Docker; every test makes its own database): BER54 (an
/// outside proposal and a payment linked to the same entry race: exactly one commits first, a proposal that loses is rerun
/// and refused <c>bank-entry.not-open</c>, a payment that loses is rerun and commits), BER61 (the hint record the bound
/// provider read changes between the import's phases: the import reruns on the new hint), BER62 (the binding changes
/// between the phases: the import reruns under the new provider) and BER63 (unbound: an open item the built-in rule read
/// is settled between the phases: the import reruns and the line has no proposal; the other order keeps B11's). A second
/// kernel on the same database commits between phase 1 and phase 2 of the target's first attempt.
/// </summary>
public sealed class BankRulePostgresTests(BankRulePostgres postgres) : IClassFixture<BankRulePostgres>, IAsyncDisposable
{
    private readonly List<PostgresKernel> _kernels = [];
    private readonly Between _between = new();
    private readonly BankSpy _spy = new();

    /// <summary>Runs <see cref="Action"/> between the phases of <see cref="Target"/>'s first attempt.</summary>
    private sealed class Between
    {
        public Guid Target { get; set; }

        public Func<CancellationToken, Task>? Action { get; set; }

        public List<int> Attempts { get; } = [];

        public KernelTestHooks Hooks => new()
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != Target)
                {
                    return;
                }

                lock (Attempts)
                {
                    Attempts.Add(attempt);
                }

                if (attempt == 0 && Action is { } action)
                {
                    await action(ct);
                }
            },
        };
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private IModule[] Modules(bool toys) => [.. AllModules(), .. toys ? new IModule[] { new BankRuleToys(_spy) } : []];

    /// <summary>The kernel that runs the givens and the interfering commands, and the kernel under test (with the hook).</summary>
    private async Task<(PostgresKernel Other, PostgresKernel Target)> KernelsAsync(bool toys = true)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var other = await PostgresKernel.CreateAsync(connectionString, Modules(toys), new PostgresKernelOptions(), Ct);
        _kernels.Add(other);
        foreach (var command in GBank())
        {
            await OkAsync(other, P, command);
        }

        var target = await PostgresKernel.CreateAsync(connectionString, Modules(toys), new PostgresKernelOptions { Hooks = _between.Hooks }, Ct);
        _kernels.Add(target);
        return (other, target);
    }

    private static async Task<ExecutionResult> OkAsync(IKernel kernel, CommandContext context, Command command)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private Task<ExecutionResult> InterferedAsync(PostgresKernel kernel, CommandContext context, Command command, Func<CancellationToken, Task> between)
    {
        _between.Target = command.CommandId;
        _between.Action = between;
        return kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
    }

    /// <summary>
    /// "The kernel reruns it": the interference ran once, at attempt 0, and the kernel decided the plan again (inside phase 2
    /// on the locked view, or in a later attempt when it needs new locks; <see cref="PostgresKernel.Reruns"/> counts both).
    /// </summary>
    private void AssertRerun(PostgresKernel target, long rerunsBefore)
    {
        Assert.Equal(0, _between.Attempts[0]);
        Assert.True(target.Reruns > rerunsBefore, "A stream the decision read changed between the phases, so the kernel must decide the plan again.");
    }

    private static async Task<BankEntryState> EntryAsync(PostgresKernel kernel, Guid entryId) =>
        Assert.IsType<BankEntryState>((await kernel.GetStateAsync(Tenant, BankStreams.Entry(Company, entryId), Ct))?.State);

    private static async Task<OpenItemState?> ItemAsync(PostgresKernel kernel, string documentNo) =>
        (await kernel.GetStateAsync(Tenant, PaymentStreams.OpenItem(Company, documentNo), Ct))?.State as OpenItemState;

    /// <summary>BER10's givens on PostgreSQL: bound to toy.hint, X1's hint [SI-2 124.00] (version 1).</summary>
    private async Task<(PostgresKernel Other, PostgresKernel Target)> Ber10Async()
    {
        var (other, target) = await KernelsAsync();
        await OkAsync(other, P, new SetRuleBinding(Id(), Slot, BankRuleToys.Hint));
        await OkAsync(other, P, new SetToyBankHint(Id(), "X1", Received(PendingBank.Custom, Apply("SI-2", 124.00m))));
        return (other, target);
    }

    // ==== BER61 ===============================================================================================================

    [Fact]
    public async Task BER61_the_hint_moving_between_the_phases_conflicts_the_read_set_and_the_rerun_proposes_the_new_hint()
    {
        // [SCENARIO] BER61
        var (other, target) = await Ber10Async();
        var reruns = target.Reruns;
        var result = await InterferedAsync(target, P, S3(), ct =>
            OkAsync(other, P, new SetToyBankHint(Id(), "X1", Received(PendingBank.Custom, Apply("SI-2", 100.00m)))));

        Assert.True(result.Committed, Json(result.Errors));
        AssertRerun(target, reruns);
        Assert.True(HasRead(result, BankRuleToys.HintOf(Company, "X1"), 2), "The committed decision must have read the hint at version 2.");
        Assert.Equal(
            Json(PendingBank.Proposal(BankProposalKind.RecordReceived, PendingBank.Custom, C, null, [Apply("SI-2", 100.00m)], provider: BankRuleToys.Hint)),
            Json((await EntryAsync(target, X1)).Entry.Proposal));
    }

    // ==== BER62 ===============================================================================================================

    [Fact]
    public async Task BER62_a_binding_changed_between_the_phases_reruns_the_import_under_the_new_provider()
    {
        // [SCENARIO] BER62
        var (other, target) = await Ber10Async();

        var reruns = target.Reruns;
        var result = await InterferedAsync(target, P, S3(), ct => OkAsync(other, P, new SetRuleBinding(Id(), Slot, BankRuleToys.None)));

        Assert.True(result.Committed, Json(result.Errors));
        AssertRerun(target, reruns);
        Assert.True(HasRead(result, RuleBindings.RecordOf(Company, Slot), 2), "The committed decision must have read the binding at version 2.");
        Assert.Null((await EntryAsync(target, X1)).Entry.Proposal);
        Assert.Contains(_spy.Asks, a => a.Provider == BankRuleToys.None);
    }

    // ==== BER63 ===============================================================================================================

    [Fact]
    public async Task BER63_unbound_SI2_settled_between_the_phases_reruns_the_import_and_L2_has_no_proposal()
    {
        // [SCENARIO] BER63, the settlement committed first.
        var (other, target) = await KernelsAsync(toys: false);

        var reruns = target.Reruns;
        var result = await InterferedAsync(target, P, S1(), ct =>
            OkAsync(other, P, Receive(124.00m, Nov12, applications: [Apply("SI-2", 124.00m)])));

        Assert.True(result.Committed, Json(result.Errors));
        AssertRerun(target, reruns);
        Assert.Equal(0m, (await ItemAsync(target, "SI-2"))!.Remaining);
        Assert.Null((await EntryAsync(target, E2)).Entry.Proposal);
        Assert.Equal(Json(B11()[0]), Json((await EntryAsync(target, E1)).Entry.Proposal));
    }

    [Fact]
    public async Task BER63_unbound_the_import_committed_first_keeps_B11s_proposal_for_L2_and_the_settlement_commits_after()
    {
        // [SCENARIO] BER63, the import committed first: the settlement does not read the entries, so it commits as well.
        var (other, target) = await KernelsAsync(toys: false);
        var settle = Receive(124.00m, Nov12, applications: [Apply("SI-2", 124.00m)]);

        var result = await InterferedAsync(target, P, settle, ct => OkAsync(other, P, S1()));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(Json(B11()[1]), Json((await EntryAsync(target, E2)).Entry.Proposal));
        Assert.Equal(0m, (await ItemAsync(target, "SI-2"))!.Remaining);
    }

    // ==== BER54 ===============================================================================================================

    private static RecordReceivedPayment PayX1() => Receive(124.00m, Nov25, bankEntryId: X1, applications: [Apply("SI-2", 124.00m)]);

    [Fact]
    public async Task BER54_the_payment_committing_first_reruns_the_proposal_which_is_refused_not_open()
    {
        // [SCENARIO] BER54, the payment first.
        var (other, target) = await KernelsAsync(toys: false);
        await OkAsync(other, P, S3());

        var reruns = target.Reruns;
        var result = await InterferedAsync(target, Acme, Ber40Propose(), ct => OkAsync(other, P, PayX1()));

        Assert.False(result.Committed);
        AssertRerun(target, reruns);
        Assert.Equal(["bank-entry.not-open"], result.Errors.Select(e => e.Code));
        Assert.Equal("entryId", Assert.Single(result.Errors).Field);
        Assert.Equal(BankEntryStatus.Matched, (await EntryAsync(target, X1)).Status);
        Assert.DoesNotContain(await target.ReadLogAsync(Ct), e => e.Event is BankEntryProposed);
        Assert.Null(PendingBank.ReplacementOf(await EntryAsync(target, X1)));
    }

    [Fact]
    public async Task BER54_the_proposal_committing_first_lets_the_payment_commit_after_it_and_X1_is_matched()
    {
        // [SCENARIO] BER54, the proposal first.
        var (other, target) = await KernelsAsync(toys: false);
        await OkAsync(other, P, S3());

        var result = await InterferedAsync(target, P, PayX1(), ct => OkAsync(other, Acme, Ber40Propose()));

        Assert.True(result.Committed, Json(result.Errors));
        var entry = await EntryAsync(target, X1);
        Assert.Equal(BankEntryStatus.Matched, entry.Status);
        Assert.Single(await target.ReadLogAsync(Ct), e => e.Event is BankEntryProposed);
        Assert.Equal(0m, (await ItemAsync(target, "SI-2"))!.Remaining);
    }

    [Fact]
    public async Task BER54_racing_for_real_exactly_one_order_wins_and_X1_is_matched_once()
    {
        // [SCENARIO] BER54 without the hook: whichever commits first, the payment commits and the proposal either
        // committed before it or was refused not-open; X1 is matched by exactly one payment.
        for (var round = 0; round < 4; round++)
        {
            var (other, target) = await KernelsAsync(toys: false);
            await OkAsync(other, P, S3());

            var results = await Task.WhenAll(
                Task.Run(() => target.ExecuteAsync(Acme, CommandPlan.Of(Ber40Propose()), Ct), Ct),
                Task.Run(() => other.ExecuteAsync(P, CommandPlan.Of(PayX1()), Ct), Ct));

            var (proposal, payment) = (results[0], results[1]);
            Assert.True(payment.Committed, Json(payment.Errors));
            Assert.True(
                proposal.Committed || proposal.Errors.Select(e => e.Code).SequenceEqual(["bank-entry.not-open"]),
                $"The proposal must commit or be refused bank-entry.not-open only, got {Json(proposal.Errors)}");
            var log = await target.ReadLogAsync(Ct);
            Assert.Single(log, e => e.Event is BankEntryMatched m && m.EntryId == X1);
            Assert.Equal(proposal.Committed ? 1 : 0, log.Count(e => e.Event is BankEntryProposed));
            if (proposal.Committed)
            {
                var proposedAt = log.ToList().FindIndex(e => e.Event is BankEntryProposed);
                var matchedAt = log.ToList().FindIndex(e => e.Event is BankEntryMatched m && m.EntryId == X1);
                Assert.True(proposedAt < matchedAt, "A committed proposal must have committed before the payment matched X1.");
            }
        }
    }
}
