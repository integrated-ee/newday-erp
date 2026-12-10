namespace NewDay.Kernel.Postgres.Tests;

// Test modules of spec docs/specs/slice-4/policy-engine.md ("Test data"). Every handler accepts every actor, so a
// refusal or a pending approval can only come from the kernel's policy step or from the rules stated here.

/// <summary>Pays an amount from an account: draws a receipt number <c>R-n</c> and emits <see cref="Paid"/>.</summary>
[ContractName("pay-test.pay")]
public sealed record Pay(Guid CommandId, string Account, decimal Amount, string? Reference = null) : Command(CommandId);

/// <summary>Blocks an account: later payments from it are refused.</summary>
[ContractName("pay-test.block")]
public sealed record BlockAccount(Guid CommandId, string Account) : Command(CommandId);

/// <summary>Writes a note.</summary>
[ContractName("pay-test.note")]
public sealed record WriteNote(Guid CommandId, string Key, string Text) : Command(CommandId);

/// <summary>Changes a party's bank account: consequence class bank account.</summary>
[ContractName("pay-test.change-bank")]
[ConsequenceClass(ConsequenceClass.BankAccount)]
public sealed record ChangeBank(Guid CommandId, string Party, string Iban) : Command(CommandId);

/// <summary>Changes a party's address: consequence class address only (rule b: raised by a document source only).</summary>
[ContractName("pay-test.change-address")]
[ConsequenceClass(ConsequenceClass.Address)]
public sealed record ChangeAddress(Guid CommandId, string Party, string Address) : Command(CommandId);

/// <summary>A step-up command.</summary>
[ContractName("pay-test.sensitive")]
[RequiresRecentSignIn]
public sealed record DoSensitiveThing(Guid CommandId, string Key) : Command(CommandId);

[ContractName("pay-test.paid")]
public sealed record Paid(string Account, decimal Amount, string Receipt, string? Reference) : Event;

[ContractName("pay-test.blocked")]
public sealed record AccountBlocked(string Account) : Event;

[ContractName("pay-test.noted")]
public sealed record NoteWritten(string Key, string Text) : Event;

[ContractName("pay-test.bank-changed")]
public sealed record BankChanged(string Party, string Iban) : Event;

[ContractName("pay-test.address-changed")]
public sealed record AddressChanged(string Party, string Address) : Event;

[ContractName("pay-test.sensitive-done")]
public sealed record SensitiveDone(string Key) : Event;

/// <summary>An account's state: blocked or not, and what was paid from it.</summary>
public sealed record PayAccountState(string Account, bool Blocked, decimal Total, int Payments);

/// <summary>The <c>pay-test</c> module.</summary>
/// <param name="followUps">Whether to register the follow-up commands of spec reactor-follow-up-policy G-PAY (<see cref="PayFollowUps"/>).</param>
/// <param name="fees">Whether to register the fee record and <c>pay-test.set-fee</c> of spec policy-order-totals G-PAY (<see cref="PayFacts"/>).</param>
/// <param name="facts">Whether to declare the <c>pay-test.facts</c> policy facts on <c>pay-test.pay</c> (policy-order-totals G-PAY); implies <paramref name="fees"/>.</param>
/// <param name="factsV2">Whether to declare, instead, an upgraded <c>pay-test.facts</c> with one more member (POT58, review M4); implies <paramref name="fees"/>.</param>
/// <param name="refusingReactor">Whether to register the sync reactor on <c>pay-test.paid</c> that refuses payments from <see cref="PayFacts.Refused"/> (POTE11).</param>
public sealed class PayTestModule(bool followUps = false, bool fees = false, bool facts = false, bool factsV2 = false, bool refusingReactor = false) : IModule
{
    public const string ReceiptSeries = "pay-test-receipt";
    public const string AccountCategory = "pay-test.account";
    public const string NoteCategory = "pay-test.note";
    public const string PartyCategory = "pay-test.party";
    public const string AddressCategory = "pay-test.address";
    public const string SensitiveCategory = "pay-test.sensitive";
    public const string AmountNotPositive = "pay-test.amount-not-positive";
    public const string AccountIsBlocked = "pay-test.account-blocked";

    public string Name => "pay-test";

    public static StreamId Account(string account) => StreamId.For(AccountCategory, account);

    public static StreamId Note(string key) => StreamId.For(NoteCategory, key);

    public static StreamId Party(string party) => StreamId.For(PartyCategory, party);

    public static StreamId Address(string party) => StreamId.For(AddressCategory, party);

    public static StreamId Sensitive(string key) => StreamId.For(SensitiveCategory, key);

    public void Register(IModuleBuilder builder)
    {
        RegisterPayments(builder);
        if (followUps)
        {
            PayFollowUps.Register(builder);
        }

        if (fees || facts || factsV2)
        {
            PayFacts.RegisterFees(builder);
        }

        if (factsV2)
        {
            PayFacts.RegisterFactsV2(builder);
        }
        else if (facts)
        {
            PayFacts.RegisterFacts(builder);
        }

        if (refusingReactor)
        {
            PayFacts.RegisterRefusingReactor(builder);
        }
    }

    private static void RegisterPayments(IModuleBuilder builder) => builder
        .Event<Paid>()
        .Event<AccountBlocked>()
        .Event<NoteWritten>()
        .Event<BankChanged>()
        .Event<SensitiveDone>()
        .Event<AddressChanged>()
        .Projection<PayAccountState>(AccountCategory, Apply)
        .Projection<NoteWritten>(NoteCategory, (_, e) => e as NoteWritten)
        .Projection<BankChanged>(PartyCategory, (_, e) => e as BankChanged)
        .Projection<SensitiveDone>(SensitiveCategory, (_, e) => e as SensitiveDone)
        .Projection<AddressChanged>(AddressCategory, (_, e) => e as AddressChanged)
        .Handle<Pay>(HandlePay)
        .Handle<BlockAccount>((c, _) => Decision.Emit(Account(c.Account), new AccountBlocked(c.Account)))
        .Handle<WriteNote>((c, _) => Decision.Emit(Note(c.Key), new NoteWritten(c.Key, c.Text)))
        .Handle<ChangeBank>((c, _) => Decision.Emit(Party(c.Party), new BankChanged(c.Party, c.Iban)))
        .Handle<ChangeAddress>((c, _) => Decision.Emit(Address(c.Party), new AddressChanged(c.Party, c.Address)))
        .Handle<DoSensitiveThing>((c, _) => Decision.Emit(Sensitive(c.Key), new SensitiveDone(c.Key)));

    private static Decision HandlePay(Pay c, IReadContext reads)
    {
        if (c.Amount <= 0m)
        {
            return Decision.Refuse(new TypedError(AmountNotPositive, "The amount must be positive.", "amount", "amount-positive"));
        }

        var stream = Account(c.Account);
        if (reads.Get<PayAccountState>(stream) is { Blocked: true })
        {
            return Decision.Refuse(new TypedError(AccountIsBlocked, $"Account {c.Account} is blocked.", "account", "account-not-blocked"));
        }

        return Decision.WithNumber(ReceiptSeries, no => Decision.Emit(stream, new Paid(c.Account, c.Amount, no.Value, c.Reference)));
    }

    private static PayAccountState? Apply(PayAccountState? state, Event e) => e switch
    {
        Paid p => (state ?? new PayAccountState(p.Account, false, 0m, 0)) with { Total = (state?.Total ?? 0m) + p.Amount, Payments = (state?.Payments ?? 0) + 1 },
        AccountBlocked b => (state ?? new PayAccountState(b.Account, false, 0m, 0)) with { Blocked = true },
        _ => state,
    };
}

/// <summary>Writes a memo (a second module, for module patterns).</summary>
[ContractName("memo-test.write")]
public sealed record WriteMemo(Guid CommandId, string Key, string Text) : Command(CommandId);

[ContractName("memo-test.written")]
public sealed record MemoWritten(string Key, string Text) : Event;

/// <summary>The <c>memo-test</c> module.</summary>
public sealed class MemoTestModule : IModule
{
    public const string Category = "memo-test.memo";

    public string Name => "memo-test";

    public static StreamId Memo(string key) => StreamId.For(Category, key);

    public void Register(IModuleBuilder builder) => builder
        .Event<MemoWritten>()
        .Projection<MemoWritten>(Category, (_, e) => e as MemoWritten)
        .Handle<WriteMemo>((c, _) => Decision.Emit(Memo(c.Key), new MemoWritten(c.Key, c.Text)));
}

/// <summary>A clock fixed at <see cref="PolicyKit.At"/> that a test can move.</summary>
public sealed class PolicyClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = PolicyKit.At;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Actors, rules and givens of the policy engine tests (spec policy-engine "Test data").</summary>
public static class PolicyKit
{
    public static readonly DateTimeOffset At = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    public static readonly Actor AnnActor = new("ann", ActorKind.Person);

    public static readonly Actor BenActor = new("ben", ActorKind.Person);

    public static readonly Actor CyActor = new("cy", ActorKind.Person);

    public static readonly Actor BotActor = new("agent-1", ActorKind.Agent);

    public static readonly Actor Bot2Actor = new("agent-2", ActorKind.Agent);

    public static readonly Actor PlugActor = new("plugin-1", ActorKind.Plugin);

    public static readonly Actor SystemActor = new("system", ActorKind.System);

    private static CommandContext Base => KernelTestExtensions.Ctx;

    /// <summary>The reason the policy kit's persons, agents and plugin give (#368); the system gives none, as in production.</summary>
    private static Provenance TestReason => new(NewDay.Kernel.Testing.TestContexts.Reason);

    /// <summary>Ann, a person signed in at the clock's time.</summary>
    public static CommandContext Ann => Base with { Actor = AnnActor, OnBehalfOf = null, SignedInAt = At, Provenance = TestReason };

    /// <summary>Ben, a person signed in at the clock's time.</summary>
    public static CommandContext Ben => Base with { Actor = BenActor, OnBehalfOf = null, SignedInAt = At, Provenance = TestReason };

    /// <summary>Cy, a third person signed in at the clock's time (approves what Ann's and Ben's agents propose).</summary>
    public static CommandContext Cy => Base with { Actor = CyActor, OnBehalfOf = null, SignedInAt = At, Provenance = TestReason };

    /// <summary>Bot (agent-1) acting for Ann.</summary>
    public static CommandContext Bot => Base with { Actor = BotActor, OnBehalfOf = AnnActor, SignedInAt = null, Provenance = TestReason };

    /// <summary>Bot2 (agent-2) acting for Ben.</summary>
    public static CommandContext Bot2 => Base with { Actor = Bot2Actor, OnBehalfOf = BenActor, SignedInAt = null, Provenance = TestReason };

    /// <summary>A plugin.</summary>
    public static CommandContext Plug => Base with { Actor = PlugActor, OnBehalfOf = null, SignedInAt = null, Provenance = TestReason };

    /// <summary>The system.</summary>
    public static CommandContext Sys => Base with { Actor = SystemActor, OnBehalfOf = null, SignedInAt = null, Provenance = null };

    /// <summary>A context with a provenance naming one source of <paramref name="kind"/>.</summary>
    public static CommandContext From(this CommandContext context, string kind, string reason = "read from a document") =>
        context with { Provenance = new Provenance(reason, [new SourceReference(kind, "src-" + kind)]) };

    /// <summary>A context with a provenance a trusted in-process worker vouched for, naming one source of <paramref name="kind"/>.</summary>
    public static CommandContext Vouched(this CommandContext context, string kind, string reason = "derived by a trusted worker") =>
        context with { Provenance = new Provenance(reason, [new SourceReference(kind, "src-" + kind)]) { Vouched = true } };

    public static Guid Id() => Guid.NewGuid();

    public static PolicyRule Rule(string code, ActorKind kind, string command, AutonomyLevel level, string? condition = null, string? actorId = null) =>
        new(code, kind, command, level, condition, actorId);

    public static Pay PayA(decimal amount, string account = "A", string? reference = null) => new(Id(), account, amount, reference);

    /// <summary>The receipt series of the default company: R-1, R-2, ….</summary>
    public static DefineNumberSeries ReceiptSeries(long lastSequence = 0) => new(Id(), PayTestModule.ReceiptSeries, "R-", 0, lastSequence);

    /// <summary>A fresh kernel with both test modules and the receipt series in the default company.</summary>
    public static async Task<IKernelUnderTest> StartPolicyKernelAsync(this IKernelFactory factory)
    {
        var kernel = await factory.StartAsync(new PayTestModule(), new MemoTestModule());
        await kernel.GivenAsync(ReceiptSeries());
        return kernel;
    }

    /// <summary>Ann saves exactly these rules; the update must commit.</summary>
    public static async Task SetPolicyAsync(this IKernelUnderTest kernel, params PolicyRule[] rules)
    {
        var result = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(new UpdatePolicy(Id(), rules)), KernelTestExtensions.Ct);
        Assert.True(result.Committed && result.Succeeded, $"Given policy.update must commit, but got {Canon.Json(result.Errors)}.");
    }

    /// <summary>The policy decision without the proposal, as canonical JSON, for comparing simulate and execute.</summary>
    public static string Decision(PolicyDecision? decision) => decision is null
        ? "null"
        : Canon.Json(new { decision.Level, decision.Rule, decision.PolicyVersion, decision.ConsequenceClass, decision.ApprovalId, decision.NoticeId });

    /// <summary>Every committed event of type <typeparamref name="TEvent"/>, in commit order.</summary>
    public static async Task<IReadOnlyList<RecordedEvent>> EventsOfAsync<TEvent>(this IKernelUnderTest kernel)
        where TEvent : Event =>
        [.. (await kernel.LogAsync()).Where(e => e.Event is TEvent)];
}
