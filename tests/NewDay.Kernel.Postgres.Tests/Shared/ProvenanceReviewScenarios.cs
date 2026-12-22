using CsCheck;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md section 7 (review of #368) on both kernels: a source an agent claims
/// never satisfies a policy condition on <c>sources</c> (only vouched sources do), claimed sources can only tighten
/// (PV90-PV92); an approved agent command is audited with the stored provenance (PV94).
/// </summary>
public abstract class ProvenanceReviewScenarios(IKernelFactory factory, PolicyClock clock)
{
    private async Task<IKernelUnderTest> StartAsync(params PolicyRule[] rules)
    {
        clock.Now = PolicyKit.At;
        var kernel = await factory.StartPolicyKernelAsync();
        await kernel.SetPolicyAsync(rules);
        return kernel;
    }

    private static Task<ExecutionResult> RunAsync(IKernelUnderTest kernel, CommandContext context, Command command) =>
        kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);

    [Fact]
    public async Task PV90_a_claimed_bank_entry_never_satisfies_a_rule_on_sources_and_a_vouched_one_does()
    {
        // [SCENARIO] PV90: an agent cannot unlock an auto-run rule by naming the source the rule asks for.
        await using var kernel = await StartAsync(
            Rule("wide", ActorKind.Agent, "pay-test.*", AutonomyLevel.ApprovalRequired),
            Rule("bank", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent, "'bank-entry' in sources"),
            Rule("iban", ActorKind.Agent, "pay-test.change-bank", AutonomyLevel.AutoRunSilent, "'bank-entry' in sources"));

        var claimedPay = await RunAsync(kernel, Bot.From("bank-entry", "Paid per bank entry E1"), PayA(10m));
        var vouchedPay = await RunAsync(kernel, Bot.Vouched("bank-entry"), PayA(11m));
        var claimedIban = await RunAsync(kernel, Bot.From("bank-entry", "IBAN from bank entry E1"), new ChangeBank(Id(), "V", "EE382200221020145685"));
        var vouchedIban = await RunAsync(kernel, Bot.Vouched("bank-entry"), new ChangeBank(Id(), "W", "EE382200221020145685"));

        Assert.False(claimedPay.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "wide"), (claimedPay.Policy?.Level, claimedPay.Policy?.Rule));
        Assert.True(vouchedPay.Committed, Canon.Json(vouchedPay.Errors));
        Assert.Equal("bank", vouchedPay.Policy?.Rule);
        Assert.False(claimedIban.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (claimedIban.Policy?.Level, claimedIban.Policy?.ConsequenceClass));
        Assert.True(vouchedIban.Committed, Canon.Json(vouchedIban.Errors));
    }

    [Fact]
    public async Task PV91_claimed_sources_can_tighten_a_decision()
    {
        // [SCENARIO] PV91: a claimed e-mail makes the stricter rule a candidate; equal specificity, most restrictive wins.
        await using var kernel = await StartAsync(
            Rule("pay", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent),
            Rule("claims", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired, "'email' in claimedSources"));

        var claimed = await RunAsync(kernel, Bot.From("email", "The customer e-mailed"), PayA(10m));
        var plain = await RunAsync(kernel, Bot, PayA(12m));

        Assert.False(claimed.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "claims"), (claimed.Policy?.Level, claimed.Policy?.Rule));
        Assert.True(plain.Committed, Canon.Json(plain.Errors));
    }

    [Theory]
    [InlineData(AutonomyLevel.AutoRunSilent)]
    [InlineData(AutonomyLevel.AutoRunWithNotice)]
    public async Task PV92_a_rule_on_claimed_sources_may_only_tighten(AutonomyLevel level)
    {
        // [SCENARIO] PV92 (test author's choice): a loosening rule on caller-claimed sources is refused when saved.
        clock.Now = PolicyKit.At;
        await using var kernel = await factory.StartPolicyKernelAsync();

        var loose = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), [Rule("loose", ActorKind.Agent, "pay-test.pay", level, "'bank-entry' in claimedSources")]));
        var strict = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), [Rule("strict", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired, "'bank-entry' in claimedSources")]));

        var error = Assert.Single(loose.Errors);
        Assert.Equal(("policy.condition-not-allowed", "rules[0].condition", "claimed-sources-tighten-only"), (error.Code, error.Field, error.Rule));
        Assert.True(strict.Committed, Canon.Json(strict.Errors));
    }

    [Fact]
    public async Task PV100_a_claim_never_loosens_a_negated_condition_on_claimed_sources()
    {
        // [SCENARIO] PV100 (#368 re-review M-A): without claims `chk` applies (approval required); claiming a bank entry
        // makes its condition false, but a rule on claims is evaluated with and without them and the stricter wins.
        await using var kernel = await StartAsync(
            Rule("chk", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired, "!('bank-entry' in claimedSources)"),
            Rule("all", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent));

        var claimed = await RunAsync(kernel, Bot.From("bank-entry", "Paid per bank entry E1"), PayA(10m));
        var plain = await RunAsync(kernel, Bot, PayA(11m));

        Assert.False(claimed.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "chk"), (claimed.Policy?.Level, claimed.Policy?.Rule));
        Assert.Equal(AutonomyLevel.ApprovalRequired, plain.Policy?.Level);
    }

    /// <summary>Conditions a rule on <c>pay-test.pay</c> may have: none, on the payload, or on claims (negated ones too).</summary>
    private static readonly string?[] Conditions =
    [
        null,
        "payload.amount >= 2000.0",
        "'bank-entry' in claimedSources",
        "!('bank-entry' in claimedSources)",
        "size(claimedSources) == 0",
        "'email' in claimedSources && payload.amount < 2000.0",
        "!('email' in claimedSources) || payload.amount >= 2000.0",
    ];

    private static readonly string[] ClaimKinds = ["bank-entry", "email", "event"];

    /// <summary>The decided level; no decision is the auto-run silent of today. Lower is stricter.</summary>
    private static int Level(ExecutionResult result) => (int)(result.Policy?.Level ?? AutonomyLevel.AutoRunSilent);

    [Fact]
    public Task PV101_for_random_rules_and_claims_a_claim_never_makes_the_decision_looser() =>
        Check.SampleAsync(
            Gen.Select(
                Gen.Select(Gen.Int[0, Conditions.Length - 1], Gen.Int[0, 3], Gen.Bool).Array[1, 4],
                Gen.Int[0, 7],
                Gen.Int[1, 400_000]),
            async sample =>
            {
                // [SCENARIO] PV101 (#368 re-review M-A, PE-P1 style): for any rule set the policy accepts and any claims,
                // the level with claims is never looser than the level without them.
                var (specs, claimMask, cents) = sample;
                var rules = new List<PolicyRule>();
                for (var i = 0; i < specs.Length; i++)
                {
                    var (condition, level, wide) = (Conditions[specs[i].Item1], (AutonomyLevel)specs[i].Item2, specs[i].Item3);
                    var onClaims = condition?.Contains("claimedSources", StringComparison.Ordinal) == true;

                    // Only an exact command takes a condition; a condition on claims only tightens (PV92).
                    rules.Add(condition is null && wide
                        ? Rule("r" + i, ActorKind.Agent, "pay-test.*", level)
                        : Rule("r" + i, ActorKind.Agent, "pay-test.pay", onClaims && level > AutonomyLevel.ApprovalRequired ? AutonomyLevel.ApprovalRequired : level, condition));
                }

                await using var kernel = await StartAsync([.. rules]);
                var claims = ClaimKinds.Where((_, i) => (claimMask & (1 << i)) != 0).Select(k => new SourceReference(k, "src-" + k)).ToArray();
                var pay = PayA(cents / 100m);

                var without = await kernel.Kernel.SimulateAsync(Bot, CommandPlan.Of(pay), Ct);
                var with = await kernel.Kernel.SimulateAsync(Bot with { Provenance = new Provenance("claims", claims) }, CommandPlan.Of(pay), Ct);

                Assert.True(Level(with) <= Level(without), $"Claims {string.Join(",", claims.Select(c => c.Kind))} loosened {Level(without)} to {Level(with)} under {Canon.Json(rules)}.");
            },
            iter: Iterations,
            threads: 1);

    /// <summary>How many random rule sets PV101 tries.</summary>
    protected virtual long Iterations => 60;

    [Fact]
    public async Task PV94_an_approved_agent_command_is_audited_with_the_stored_reason_not_the_approvers()
    {
        // [SCENARIO] PV94: Cy (who gives the shared test reason) approves Bot's payment; the payment's audit keeps "pay rent".
        await using var kernel = await StartAsync(Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);
        var proposed = await RunAsync(kernel, Bot.From("event", "pay rent"), pay);
        Assert.Equal(AutonomyLevel.ApprovalRequired, proposed.Policy?.Level);

        var approved = await RunAsync(kernel, Cy, new ApproveApproval(Id(), proposed.Policy!.ApprovalId!.Value));

        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct));
        Assert.Equal((BotActor, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf));
        Assert.Equal("pay rent", audit.Provenance.Reason);
        Assert.Equal([new SourceReference("event", "src-event")], audit.Provenance.Sources);
    }
}

public sealed class InMemoryProvenanceReviewScenarios() : ProvenanceReviewScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresProvenanceReviewScenarios(PostgresServer server) : ProvenanceReviewScenarios(Build(server, out var clock), clock)
{
    /// <summary>Every sample gets its own database, so the budget is small.</summary>
    protected override long Iterations => 4;

    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}

/// <summary>
/// Spec PV93 on both kernels: the provenance of a plan waiting for approval is sealed with the document keys of the
/// subjects its steps name; on PostgreSQL no table holds the reason or the label in plaintext; after the person's
/// erasure the approval's state, its <c>approval.requested</c> event and the <c>approval.request</c> audit record read
/// the placeholder.
/// </summary>
public abstract class ApprovalProvenanceSealingScenarios(IPdKernelFactory factory)
{
    private const string Reason = "Mari Maasikas asked to be invoiced";

    private const string Label = "Mari Maasikas <mari@example.test>";

    private readonly PdClock _clock = new();

    private static CommandContext Agent => Ctx with
    {
        Actor = BotActor,
        OnBehalfOf = AnnActor,
        SignedInAt = null,
        Provenance = new Provenance(Reason, [new SourceReference("email", "msg-93@example.test", Label: Label)]),
    };

    [Fact]
    public async Task PV93_a_pending_approvals_reason_and_labels_are_sealed_and_erased_with_the_person()
    {
        // [SCENARIO] PV93.
        _clock.Now = PdData.Nov5;
        await using var kernel = await factory.StartAsync(_clock);
        await kernel.Under.GivenAsync(PdData.RegisterP());
        await kernel.Under.GivenAsync(PdData.Person(_clock), new UpdatePolicy(PdData.Id(), [new PolicyRule("sales", ActorKind.Agent, "pd-test.post-sale", AutonomyLevel.ApprovalRequired)]));
        var sale = PdData.SaleS1();

        var proposed = await kernel.Under.ExecuteAsync(Agent, sale);

        Assert.False(proposed.Committed);
        Assert.Equal(AutonomyLevel.ApprovalRequired, proposed.Policy?.Level);
        var approvalId = proposed.Policy!.ApprovalId!.Value;
        var requestId = Approvals.RequestId(Ctx.Tenant, Ctx.Company, sale.CommandId);
        Assert.Equal((Reason, Label), await ReadAsync(kernel, approvalId, requestId));
        if (kernel.Under is PostgresUnderTest postgres)
        {
            var hits = await HitsAsync(postgres.ConnectionString, ["Mari Maasikas asked", "mari@example.test"]);
            Assert.True(hits.Count == 0, "Plaintext at rest while the approval is pending:\n" + string.Join("\n", hits));
        }

        _clock.Now = PdData.ErasureDay;
        var erased = await kernel.Under.ExecuteAsync(PdData.Person(_clock), PdData.Erase(PdData.P));

        Assert.True(erased.Committed, Canon.Json(erased.Errors));
        Assert.Equal((ErasedPersonalData.Placeholder, ErasedPersonalData.Placeholder), await ReadAsync(kernel, approvalId, requestId));
    }

    /// <summary>The reason and first source label as the approval's state, its event and its request's audit record read them; they must agree.</summary>
    private static async Task<(string? Reason, string? Label)> ReadAsync(PdKernel kernel, Guid approvalId, Guid requestId)
    {
        var state = await kernel.Under.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId));
        Assert.NotNull(state?.Provenance);
        var requested = Assert.Single((await kernel.Under.LogAsync()).Select(e => e.Event).OfType<ApprovalRequested>());
        Assert.NotNull(requested.Provenance);
        var audit = Assert.Single(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [requestId], Ct));

        var fromState = (state.Provenance.Reason, state.Provenance.Sources.Single().Label);
        Assert.Equal(fromState, (requested.Provenance.Reason, requested.Provenance.Sources.Single().Label));
        Assert.Equal(fromState, (audit.Provenance.Reason, audit.Provenance.Sources.Single().Label));
        return fromState;
    }

    /// <summary>Every base table of the tenant database whose row text contains one of the texts (case-insensitive).</summary>
    private static async Task<List<string>> HitsAsync(string connectionString, IEnumerable<string> texts)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "select format('%I.%I', table_schema, table_name) from information_schema.tables where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema') order by 1",
            connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var hits = new List<string>();
        foreach (var text in texts)
        {
            foreach (var table in tables)
            {
                await using var count = new NpgsqlCommand($"select count(*) from {table} t where strpos(lower(t::text), lower(@n)) > 0", connection);
                count.Parameters.AddWithValue("n", text);
                if ((long)(await count.ExecuteScalarAsync(Ct))! > 0)
                {
                    hits.Add($"'{text}' in {table}");
                }
            }
        }

        return hits;
    }
}

public sealed class InMemoryApprovalProvenanceSealingScenarios() : ApprovalProvenanceSealingScenarios(new InMemoryPdKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresApprovalProvenanceSealingScenarios(PostgresServer server) : ApprovalProvenanceSealingScenarios(new PostgresPdKernelFactory(server));

/// <summary>
/// Spec PV103 and PV104 (#368 re-review M-C and minor 1) on both kernels: a posting that names person P only through a
/// journal line party seals its reason with P's document key (no plaintext at rest on PostgreSQL), and it reads the
/// placeholder after P's erasure; a reader never sees ciphertext, and erasing a person the step does not name never
/// hides its reason.
/// </summary>
public abstract class JournalPartySealingScenarios(IPdKernelFactory factory)
{
    private const string RefundReason = "Refund to Mari Maasikas";

    private const string SaleReason = "Mari Maasikas asked to be invoiced";

    private readonly PdClock _clock = new();

    private static CommandContext Because(string reason) => Ctx with { Provenance = new Provenance(reason) };

    /// <summary>P and Q registered; S-1 to P with <see cref="SaleReason"/>; PAY-1 (a line party P, nothing sealed) with <see cref="RefundReason"/>.</summary>
    private async Task<(PdKernel Kernel, Guid Sale, Guid Payment)> GivenAsync()
    {
        _clock.Now = PdData.Nov5;
        var kernel = await factory.StartAsync(_clock);
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        var sale = PdData.SaleS1();
        var payment = PdData.PayS1();
        await kernel.Under.GivenAsync(Because(SaleReason), sale);
        await kernel.Under.GivenAsync(Because(RefundReason), payment);
        return (kernel, sale.CommandId, payment.CommandId);
    }

    private static async Task<string?> ReasonAsync(PdKernel kernel, Guid command) =>
        Assert.Single(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [command], Ct)).Provenance.Reason;

    private Task<ExecutionResult> EraseAsync(PdKernel kernel, Guid person) =>
        kernel.Under.ExecuteAsync(PdData.Person(_clock) with { Provenance = new Provenance("Erasure request by the data subject") }, PdData.Erase(person));

    /// <summary>No audit record's reason or source label is ever ciphertext (the <c>pd1:</c> format, ADR 0024, or <c>pd2:</c>, #811).</summary>
    private static async Task AssertNoCiphertextAsync(PdKernel kernel)
    {
        var log = await kernel.Under.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, ActivityQuery.MaxLimit, null, Ct);
        foreach (var entry in log.Entries)
        {
            Assert.False(entry.Audit.Provenance.Reason?.StartsWith("pd1:", StringComparison.Ordinal) ?? false, $"{entry.Audit.CommandName}'s reason reads as ciphertext.");
            Assert.All(entry.Audit.Provenance.Sources, s => Assert.False(s.Label?.StartsWith("pd1:", StringComparison.Ordinal) ?? false));
            Assert.False(entry.Audit.Provenance.Reason?.StartsWith("pd2:", StringComparison.Ordinal) ?? false, $"{entry.Audit.CommandName}'s reason reads as ciphertext.");
            Assert.All(entry.Audit.Provenance.Sources, s => Assert.False(s.Label?.StartsWith("pd2:", StringComparison.Ordinal) ?? false));
        }
    }

    [Fact]
    public async Task PV103_a_posting_naming_a_person_only_by_a_line_party_seals_its_reason_with_the_persons_document_key()
    {
        // [SCENARIO] PV103: the journal-party case of section 6. On PostgreSQL the reason is at rest only sealed.
        var (kernel, _, payment) = await GivenAsync();
        await using var _k = kernel;

        Assert.Equal(RefundReason, await ReasonAsync(kernel, payment));
        if (kernel.Under is PostgresUnderTest postgres)
        {
            await using var connection = new NpgsqlConnection(postgres.ConnectionString);
            await connection.OpenAsync(Ct);
            await using var count = new NpgsqlCommand("select count(*) from audit_record a where strpos(lower(a::text), lower(@t)) > 0", connection);
            count.Parameters.AddWithValue("t", "Refund to Mari");
            Assert.Equal(0L, (long)(await count.ExecuteScalarAsync(Ct))!);
        }

        _clock.Now = PdData.ErasureDay;
        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);

        Assert.Equal(ErasedPersonalData.Placeholder, await ReasonAsync(kernel, payment));
        await AssertNoCiphertextAsync(kernel);
    }

    [Fact]
    public async Task PV104_erasing_a_person_the_step_does_not_name_never_hides_its_reason_and_no_reader_sees_ciphertext()
    {
        // [SCENARIO] PV104 (minor 1): Q's erasure leaves P's reasons readable; P's erasure during retention shows the
        // placeholder (the document key is restricted, not gone), never ciphertext.
        var (kernel, sale, payment) = await GivenAsync();
        await using var _k = kernel;
        _clock.Now = PdData.InRetention;

        Assert.True((await EraseAsync(kernel, PdData.Q)).Committed);
        Assert.Equal((SaleReason, RefundReason), (await ReasonAsync(kernel, sale), await ReasonAsync(kernel, payment)));
        await AssertNoCiphertextAsync(kernel);

        Assert.True((await EraseAsync(kernel, PdData.P)).Committed);
        Assert.Equal((ErasedPersonalData.Placeholder, ErasedPersonalData.Placeholder), (await ReasonAsync(kernel, sale), await ReasonAsync(kernel, payment)));
        await AssertNoCiphertextAsync(kernel);
    }
}

public sealed class InMemoryJournalPartySealingScenarios() : JournalPartySealingScenarios(new InMemoryPdKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresJournalPartySealingScenarios(PostgresServer server) : JournalPartySealingScenarios(new PostgresPdKernelFactory(server));
