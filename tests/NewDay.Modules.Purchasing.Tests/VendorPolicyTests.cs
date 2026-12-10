using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md PE39 on the real purchasing module (design doc test strategy: "document-sourced
/// bank or VAT changes never auto-run"): a vendor address read from an email by an agent waits for a person, with or
/// without a policy that would let the agent run vendor changes by itself.
/// </summary>
public sealed class VendorPolicyTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static readonly Actor Agent = new("agent-1", ActorKind.Agent);

    private static readonly Actor Ann = new("ann", ActorKind.Person);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => At;
    }

    private static CommandContext AnnNow => TestContexts.Default with { Actor = Ann, OnBehalfOf = null, SignedInAt = At };

    /// <summary>Ben, another person: Ann may not approve what her own agent proposed (spec PE59).</summary>
    private static CommandContext BenNow => TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), OnBehalfOf = null, SignedInAt = At };

    /// <summary>The agent, working for Ann, with an email as its source: "please note our new address".</summary>
    private static CommandContext AgentFromEmail => TestContexts.Default with
    {
        Actor = Agent,
        OnBehalfOf = Ann,
        Provenance = new Provenance("Vendor wrote that they moved", [new SourceReference("email", "msg-42@vendor.example")]),
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PE39_an_agents_address_change_read_from_an_email_waits_for_a_person(bool withAutoRunPolicy)
    {
        // [SCENARIO] PE39
        var kernel = NewKernel(new FixedClock(), NewVendor());
        if (withAutoRunPolicy)
        {
            Run(kernel, AnnNow, new UpdatePolicy(Id(), [new PolicyRule("vendors", ActorKind.Agent, "vendor.update", AutonomyLevel.AutoRunSilent)]));
        }

        var change = new UpdateVendor(Id(), VendorV, Address: Optional.Of("Riia 1, Tartu"));

        var simulated = kernel.Simulate(AgentFromEmail, CommandPlan.Of(change));
        var proposed = kernel.Execute(AgentFromEmail, CommandPlan.Of(change));

        Assert.False(proposed.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (proposed.Policy?.Level, proposed.Policy?.ConsequenceClass));
        Assert.Equal(proposed.Policy?.ApprovalId, simulated.Policy?.ApprovalId);
        Assert.Equal(1L, kernel.Load(V).Version);
        Assert.Equal(VendorVAddress, kernel.State<VendorState>(V)!.Address);

        var approved = kernel.Execute(BenNow, CommandPlan.Of(new ApproveApproval(Id(), proposed.Policy!.ApprovalId!.Value)));

        Assert.True(approved.Committed, KernelJson.Canonical(approved.Errors));
        Assert.Equal(2L, kernel.Load(V).Version);
        Assert.Equal("Riia 1, Tartu", kernel.State<VendorState>(V)!.Address);
        var saved = Assert.Single(kernel.RecordVersions, v => v.Record == V && v.Version == 2);
        Assert.Equal(change.CommandId, saved.CommandId);
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == change.CommandId);
        Assert.Equal((Agent, (Actor?)Ann), (audit.Actor, audit.OnBehalfOf));
    }

    /// <summary>
    /// An agent as MCP and REST give it: acting for Ann, with its reason only (unvouched, no sources; since #368 an agent
    /// always gives a reason).
    /// </summary>
    private static CommandContext McpAgent => TestContexts.Default with { Actor = Agent, OnBehalfOf = Ann, Provenance = new Provenance(TestContexts.Reason) };

    [Fact]
    public void PE65_an_agents_bank_account_change_request_is_proposal_only_and_runs_even_from_an_email()
    {
        // [SCENARIO] PE65, decision 7 c: the request stays pending until a person confirms it with four-eyes
        // (slice-3 bank), so it is not marked and never raised, whatever its provenance.
        var kernel = NewKernel(new FixedClock(), NewVendor());

        var bare = kernel.Execute(AgentFromEmail, CommandPlan.Of(new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount("EE382200221020145685")])));

        Assert.True(bare.Committed, KernelJson.Canonical(bare.Errors));
        Assert.Null(bare.Policy);
        Assert.Equal(2L, kernel.Load(V).Version);
        Assert.Empty(kernel.State<VendorState>(V)!.BankAccounts);
        Assert.NotNull(kernel.State<VendorState>(V)!.PendingBankAccounts);
    }

    [Fact]
    public void PE65_an_agent_creating_a_vendor_with_a_bank_account_waits_but_without_one_runs()
    {
        // [SCENARIO] PE65, decision 7 a and b: the bankAccounts member decides whether vendor.create carries bank data.
        var kernel = NewKernel(new FixedClock());
        var withIban = NewVendor(bankAccounts: [new VendorBankAccount("EE382200221020145685")]);
        var without = NewVendor(vendorId: VendorW, bankAccounts: []);

        var waits = kernel.Execute(McpAgent, CommandPlan.Of(withIban));
        var runs = kernel.Execute(McpAgent, CommandPlan.Of(without));

        Assert.False(waits.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (waits.Policy?.Level, waits.Policy?.ConsequenceClass));
        Assert.Null(kernel.State<VendorState>(V));
        Assert.True(runs.Committed, KernelJson.Canonical(runs.Errors));
        Assert.Null(runs.Policy);
        Assert.NotNull(kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorW)));
    }

    [Fact]
    public void PE65_an_agents_address_change_without_a_document_runs_as_today()
    {
        // [SCENARIO] PE65, decision 7 b: agents keep updating vendors over MCP; only a document source raises it.
        var kernel = NewKernel(new FixedClock(), NewVendor());

        var result = kernel.Execute(McpAgent, CommandPlan.Of(new UpdateVendor(Id(), VendorV, Address: Optional.Of("Riia 1, Tartu"))));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        Assert.Null(result.Policy);
        Assert.Equal("Riia 1, Tartu", kernel.State<VendorState>(V)!.Address);
    }

    [Fact]
    public void PE65_a_vendor_with_an_iban_created_under_a_vouched_non_document_provenance_runs_as_today()
    {
        // [SCENARIO] PE65 and PE35 on the real module: a trusted in-process worker vouched for a non-document source, so
        // the create is recorded as today (its bank account pending until a person confirms it, slice-2 purchases P11).
        var kernel = NewKernel(new FixedClock());
        var agent = TestContexts.Default with
        {
            Actor = Agent,
            OnBehalfOf = Ann,
            Provenance = new Provenance("Bank account from the bank's own register", [new SourceReference("event", "bank-sync-7")]) { Vouched = true },
        };

        var result = kernel.Execute(agent, CommandPlan.Of(NewVendor(bankAccounts: [new VendorBankAccount("EE382200221020145685")])));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        Assert.Null(result.Policy);
        Assert.Equal(1L, kernel.Load(V).Version);
    }
}
