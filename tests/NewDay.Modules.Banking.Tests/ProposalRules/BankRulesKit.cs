using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>A kernel with G-BANK (and G-TOY-BANK when installed) and the spy of the toy providers.</summary>
public sealed record BankRuleWorld(InMemoryKernel Kernel, BankSpy Spy);

/// <summary>
/// The givens of docs/specs/bank-entry-rules.md: G-BANK (bank.md's givens: Demo OÜ with the Estonian pack, LHV, customer
/// C with SI-1 434.00 (reference 13) and SI-2 124.00 (reference 26), customer D, vendor V with IBAN A in effect and PI-1
/// 1000.00, PM-1 1000.00 to V from 1020 on 20 Nov unlinked; statements S1 and S3), G-TOY-BANK, G-CO and G-MATCHER.
/// </summary>
public static class BankRulesKit
{
    public const string Slot = "bank.entry-proposal";

    public const string S3Id = "LHV-2026-11-003";

    public const string S4Id = "LHV-2026-11-004";

    /// <summary>Company B of G-CO.</summary>
    public static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    /// <summary>The <c>acme-recon</c> service client of G-MATCHER (a service principal is an actor of kind plugin).</summary>
    public static readonly Actor AcmeRecon = new("5e1f0000-0000-4000-8000-00000000ac01", ActorKind.Plugin);

    public const string AcmeSource = "acme-recon";

    /// <summary>The texts of the slot's checks (*Model*, Checks), by check number.</summary>
    public static readonly IReadOnlyDictionary<int, string> CheckText = new Dictionary<int, string>
    {
        [1] = "A payment received needs money in; a payment made needs money out.",
        [2] = "The rule must be one of the built-in rule codes or 'custom'.",
        [3] = "A payment received needs a customer, a payment made a vendor.",
        [4] = "A link names one payment and nothing else; a payment to record names no payment.",
        [5] = "Each application names a different document and a positive amount at the currency's precision, and writes nothing off.",
        [6] = "The applications add up to more than the entry.",
    };

    /// <summary>The six rule codes a stored proposal may carry (BER109).</summary>
    public static readonly string[] RuleCodes =
        [BankProposalRules.Reference, BankProposalRules.RemittanceReference, BankProposalRules.EndToEndId, BankProposalRules.VendorIban, PendingBank.Custom, PendingBank.External];

    // ---- contexts ---------------------------------------------------------------------------------------------------------

    /// <summary>Person P in company B.</summary>
    public static CommandContext InB => P with { Company = CompanyB };

    /// <summary>The <c>acme-recon</c> service client in company A.</summary>
    public static CommandContext Acme => TestContexts.Default with { Actor = AcmeRecon, OnBehalfOf = null, SignedInAt = null };

    // ---- statements -------------------------------------------------------------------------------------------------------

    /// <summary>X1: +124.00 on 25 Nov, bank reference X1, no reference, no remittance text, no end-to-end id (B29: no built-in proposal).</summary>
    public static BankStatementLine X1Line => new(Nov25, 124.00m, Nov25, "X1", null, null, null, null, null);

    /// <summary>S3 (LHV-2026-11-003, 25 Nov, opening 555.50) with X1.</summary>
    public static ImportBankStatement S3(Guid? commandId = null) =>
        new(commandId ?? Id(), Lhv, LhvIban, S3Id, Nov25, Nov25, Eur, 555.50m, 679.50m, [X1Line]);

    public static Guid X1 => EntryId(S3Id, 1);

    public static Guid X1In(CompanyId company) => BankEntries.Id(Tenant, company, Lhv, S3Id, 1);

    // ---- worlds -----------------------------------------------------------------------------------------------------------

    /// <summary>G-BANK in <paramref name="company"/> (company A unless given), without V's IBAN (that needs the four-eyes flow).</summary>
    public static Command[] GBank(CompanyId? company = null) =>
    [
        new CreateCompany(Id(), (company ?? Company).Value, CompanyName, "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
        ApplyPack(), NewLhv(), NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor(),
        Si1(), Si2(), PurchaseInvoice(1000.00m), Pay(1000.00m),
    ];

    /// <summary>G-BANK (and G-TOY-BANK unless <paramref name="toys"/> is false, and <paramref name="extra"/> modules), then <paramref name="more"/> as P.</summary>
    public static BankRuleWorld World(bool toys = true, IModule[]? extra = null, TimeProvider? time = null, params Command[] more)
    {
        var spy = new BankSpy();
        IModule[] modules = [.. AllModules(), .. extra ?? [], .. toys ? new IModule[] { new BankRuleToys(spy) } : []];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), time);
        Given(kernel, P, GBank());
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, more);
        spy.Reset();
        return new BankRuleWorld(kernel, spy);
    }

    /// <summary>G-BANK without the toy module.</summary>
    public static BankRuleWorld Plain(params Command[] more) => World(false, null, null, more);

    /// <summary>G-CO: company B with the same G-BANK givens (run as P in B; V without an IBAN).</summary>
    public static void AddCompanyB(BankRuleWorld w)
    {
        Given(w.Kernel, InB, GBank(CompanyB));
        w.Spy.Reset();
    }

    /// <summary>P binds <c>bank.entry-proposal</c> to <paramref name="provider"/>; must commit.</summary>
    public static void Bind(BankRuleWorld w, string provider, CommandContext? context = null)
    {
        Given(w.Kernel, context ?? P, new SetRuleBinding(Id(), Slot, provider));
        w.Spy.Reset();
    }

    /// <summary>Saves <c>toy-bank-hint/{company}:{bankReference}</c>; must commit.</summary>
    public static void SetHint(BankRuleWorld w, string bankReference, BankProposedMatch match, CommandContext? context = null)
    {
        Given(w.Kernel, context ?? P, new SetToyBankHint(Id(), bankReference, match));
        w.Spy.Reset();
    }

    /// <summary>BER10's givens: bound to <c>toy.hint</c>, and the hint for X1: received from C, rule custom, [SI-2 124.00] (version 1).</summary>
    public static BankRuleWorld Ber10()
    {
        var w = World();
        Bind(w, BankRuleToys.Hint);
        SetHint(w, "X1", Received(PendingBank.Custom, Apply("SI-2", 124.00m)));
        return w;
    }

    // ---- matches and proposals --------------------------------------------------------------------------------------------

    public static BankProposedMatch Received(string rule, params PaymentApplication[] applications) =>
        new(BankProposalKind.RecordReceived, rule, C, null, applications);

    public static BankProposedMatch Link(string rule, string paymentNo) => new(BankProposalKind.LinkPayment, rule, null, paymentNo, []);

    /// <summary>B11's proposals of L1–L3 (L4 none), with <paramref name="provider"/> as the stored provider.</summary>
    public static BankEntryProposal?[] B11(string? provider = null) =>
    [
        PendingBank.Proposal(BankProposalKind.RecordReceived, BankProposalRules.Reference, C, null, [Apply("SI-1", 434.00m)], provider),
        PendingBank.Proposal(BankProposalKind.RecordReceived, BankProposalRules.RemittanceReference, C, null, [Apply("SI-2", 124.00m)], provider),
        PendingBank.Proposal(BankProposalKind.LinkPayment, BankProposalRules.EndToEndId, null, "PM-1", [], provider),
        null,
    ];

    /// <summary>The proposals of the imported entries, in line order.</summary>
    public static BankEntryProposal?[] Imported(ExecutionResult result) => [.. All<BankEntryImported>(result).OrderBy(e => e.Line).Select(e => e.Proposal)];

    /// <summary><c>bank-entry.propose</c> of X1 by <c>acme-recon</c> as BER40: received from C, [SI-2 124.00], source acme-recon, RUN-77.</summary>
    public static ProposeBankEntryMatch Ber40Propose(Guid? commandId = null, string? externalRef = "RUN-77") =>
        new(commandId ?? Id(), X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", 124.00m)], AcmeSource, externalRef);

    public static ProposeBankEntryMatch Propose(Guid entryId, BankProposalKind kind, Guid? partyId, string? paymentNo, PaymentApplication[]? applications, string source = AcmeSource, string? externalRef = null) =>
        new(Id(), entryId, kind, partyId, paymentNo, applications, source, externalRef);

    // ---- running ----------------------------------------------------------------------------------------------------------

    /// <summary>What simulate and execute must agree on: each step's command, events, numbers, errors, records and read streams.</summary>
    public static string Outcome(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        numbers = s.Numbers.Select(n => n.Value),
        errors = s.Errors,
        records = s.Records,
        reads = s.Reads.Select(r => r.Stream.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
    }));

    /// <summary>
    /// Simulates (which must write nothing), resets the spy, executes; both must agree, read sets included (design rule 3).
    /// The spy then holds the calls of the execute run only.
    /// </summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) Both(BankRuleWorld w, CommandContext context, Command command)
    {
        var before = Snapshot(w.Kernel);
        w.Spy.Reset();
        var simulated = w.Kernel.Simulate(context, CommandPlan.Of(command));
        Assert.Equal(before, Snapshot(w.Kernel));
        w.Spy.Reset();
        var executed = w.Kernel.Execute(context, CommandPlan.Of(command));
        Assert.Equal(Outcome(simulated), Outcome(executed));
        return (simulated, executed);
    }

    /// <summary>Simulates then executes; must commit.</summary>
    public static ExecutionResult Commit(BankRuleWorld w, Command command, CommandContext? context = null)
    {
        var (_, executed) = Both(w, context ?? P, command);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        return executed;
    }

    /// <summary>Simulates then executes; must be refused and write nothing.</summary>
    public static ExecutionResult Refuse(BankRuleWorld w, Command command, CommandContext? context = null)
    {
        var before = Snapshot(w.Kernel);
        var (_, executed) = Both(w, context ?? P, command);
        Assert.False(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.NotEmpty(executed.Errors);
        Assert.Equal(before, Snapshot(w.Kernel));
        return executed;
    }

    /// <summary>The error with <paramref name="code"/> on <paramref name="field"/>; fails listing every error when there is none.</summary>
    public static TypedError ErrorOf(ExecutionResult result, string code, string? field)
    {
        var error = result.Errors.FirstOrDefault(e => e.Code == code && e.Field == field);
        Assert.True(error is not null, $"Expected {code} on {field ?? "(no field)"}, got {Json(result.Errors)}");
        return error!;
    }

    public static string? ArgOf(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    /// <summary>A kernel rule refusal naming the slot and the provider, suggesting <c>rule-binding.set</c>.</summary>
    public static TypedError RuleRefusal(ExecutionResult result, string code, string provider, string? field = null)
    {
        var error = ErrorOf(result, code, field);
        Assert.Equal(Slot, ArgOf(error, "slot"));
        Assert.Equal(provider, ArgOf(error, "provider"));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        return error;
    }

    /// <summary>Nothing about statement <paramref name="statementId"/> was written.</summary>
    public static void NothingImported(InMemoryKernel kernel, string statementId)
    {
        Assert.Null(kernel.State<BankStatementState>(BankStreams.Statement(Company, Lhv, statementId)));
        Assert.Null(kernel.State<BankEntryState>(BankStreams.Entry(Company, EntryId(statementId, 1))));
    }

    public static bool HasRead(ExecutionResult result, StreamId stream, long? version = null) =>
        result.Steps.SelectMany(s => s.Reads).Any(r => r.Stream == stream && (version is null || (r is VersionRead v && v.Version == version)));

    public static string[] ReadStreams(ExecutionResult result) =>
        [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream.ToString()).Distinct(StringComparer.Ordinal)];
}
