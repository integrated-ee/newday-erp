using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// docs/specs/sales-invoice-drafts.md DR55–DR58 (#350): an agent prepares drafts, a policy rule decides whether it may post
/// them, and an approval that waited is decided on the draft as it is then.
/// </summary>
public sealed class InvoiceDraftPolicyTests
{
    private static readonly CommandContext Agent = TestContexts.AgentForUser;

    /// <summary>The person who approves: not the one the agent acts for.</summary>
    private static readonly CommandContext Ben = TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person) };

    private static InMemoryKernel WithRule(AutonomyLevel level, params Command[] more)
    {
        var kernel = DraftBooks();
        Given(kernel, TestContexts.SignedIn(kernel.UtcNow), new UpdatePolicy(Id(), [new PolicyRule("agents-post", ActorKind.Agent, "sales.post-invoice", level)]));
        Given(kernel, Agent, more);
        return kernel;
    }

    /// <summary>The agent posts; the posting must wait for approval and change nothing but the queue.</summary>
    private static Guid Waiting(InMemoryKernel kernel, PostSalesInvoice post)
    {
        var result = kernel.Execute(Agent, CommandPlan.Of(post));
        Assert.False(result.Committed);
        Assert.True(result.Policy?.ApprovalId is not null, "The posting must wait for approval; got " + Json(result.Errors));
        return result.Policy.ApprovalId.Value;
    }

    private static ExecutionResult Approve(InMemoryKernel kernel, Guid approval) => kernel.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), approval)));

    private static ApprovalStatus StatusOf(InMemoryKernel kernel, Guid approval) => kernel.State<ApprovalState>(Approvals.Stream(Company, approval))!.Status;

    [Fact]
    public void DR54_an_agent_saves_and_changes_a_draft_and_the_record_of_it_names_the_agent()
    {
        // [SCENARIO] DR54, the kernel's part (MCP is in the host tests).
        var kernel = DraftBooks();
        var change = Resave(D, 1, first: 4m);

        Ok(kernel, Agent, SaveD());
        Ok(kernel, Agent, change);

        foreach (var id in new[] { D, change.CommandId })
        {
            var audit = Assert.Single(kernel.Audit, a => a.CommandId == id);
            Assert.Equal((Agent.Actor, Agent.OnBehalfOf), (audit.Actor, audit.OnBehalfOf));
        }
    }

    [Fact]
    public void DR54_an_agent_without_a_reason_saves_nothing()
    {
        // [SCENARIO] DR54 "with a reason": the rule every agent's command keeps (#368).
        var kernel = DraftBooks();

        var result = kernel.Execute(TestContexts.WithoutReason(Agent), CommandPlan.Of(SaveD()));

        Assert.False(result.Committed);
        Assert.Equal("provenance.reason", Assert.Single(result.Errors).Field);
        Assert.Null(kernel.State<SalesInvoiceDraftState>(Stream(D)));
    }

    [Fact]
    public void DR55_a_waiting_posting_changes_nothing_and_the_approval_posts_and_closes_together()
    {
        // [SCENARIO] DR55.
        var kernel = WithRule(AutonomyLevel.ApprovalRequired, SaveD());

        var approval = Waiting(kernel, PostX(D));
        AssertOpen(kernel, D);
        Assert.Empty(Invoices(kernel));
        Assert.Equal(0, kernel.LastSequence(Company, SalesNumberSeries.Invoice));

        var approved = Approve(kernel, approval);

        Assert.True(approved.Committed, Json(approved.Errors));
        var posting = Assert.Single(approved.Steps, s => s.Command is PostSalesInvoice);
        Assert.Contains(posting.Events, e => e.Event is SalesInvoicePosted { No: "SI-1", Net: 350.00m });
        Assert.Contains(posting.Events, e => e.Event.Equals(new SalesInvoiceDraftPosted(D, "SI-1")));
        Assert.Equal((SalesInvoiceDraftStatus.Posted, ApprovalStatus.Approved), (StateOf(kernel, D).Status, StatusOf(kernel, approval)));
    }

    [Fact]
    public void DR56_a_draft_changed_while_the_posting_waited_refuses_the_approval()
    {
        // [SCENARIO] DR56.
        var kernel = WithRule(AutonomyLevel.ApprovalRequired, SaveD());
        var approval = Waiting(kernel, PostX(D));
        Ok(kernel, Resave(D, 1, first: 4m));

        var refused = Approve(kernel, approval);

        Assert.False(refused.Committed);
        Conflict([.. refused.Errors.Where(e => e.Code.StartsWith("sales.", StringComparison.Ordinal))], 2);
        AssertOpen(kernel, D, version: 2, net: 450.00m);
        Assert.Empty(Invoices(kernel));
        Assert.Equal(ApprovalStatus.Pending, StatusOf(kernel, approval));

        // A person rejects it; the agent posts version 2 with a new command.
        Given(kernel, Ben, new RejectApproval(Id(), approval, RejectionReason.Incorrect));
        Assert.True(Approve(kernel, Waiting(kernel, PostX(D, 2, first: 4m))).Committed);
        Assert.Equal(450.00m, Assert.Single(Invoices(kernel)).Net);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DR56a_a_draft_closed_while_the_posting_waited_refuses_the_approval(bool posted)
    {
        // [SCENARIO] DR56a.
        var kernel = WithRule(AutonomyLevel.ApprovalRequired, SaveD());
        var approval = Waiting(kernel, PostX(D));
        Ok(kernel, posted ? PostX(D) : Discard(D));

        var refused = Approve(kernel, approval);

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == SalesErrors.InvoiceDraftClosed);
        Assert.Equal(posted ? "posted" : "discarded", error.Args!["status"]);
        Assert.Equal(posted ? 1 : 0, Invoices(kernel).Length);
        Assert.Equal(ApprovalStatus.Pending, StatusOf(kernel, approval));
        Given(kernel, Ben, new RejectApproval(Id(), approval, RejectionReason.Incorrect));
    }

    [Fact]
    public void DR56b_two_waiting_postings_of_one_draft_give_one_invoice()
    {
        // [SCENARIO] DR56b.
        var kernel = WithRule(AutonomyLevel.ApprovalRequired, SaveD());
        var first = Waiting(kernel, PostX(D));
        var second = Waiting(kernel, PostX(D));

        Assert.True(Approve(kernel, first).Committed);
        var refused = Approve(kernel, second);

        Assert.False(refused.Committed);
        Assert.Equal("SI-1", Assert.Single(refused.Errors, e => e.Code == SalesErrors.InvoiceDraftClosed).Args!["invoiceNo"]);
        Assert.Single(Invoices(kernel));
        Assert.Equal((ApprovalStatus.Approved, ApprovalStatus.Pending), (StatusOf(kernel, first), StatusOf(kernel, second)));
    }

    [Fact]
    public void DR57_an_agent_that_may_only_suggest_saves_drafts_a_person_posts()
    {
        // [SCENARIO] DR57.
        var kernel = WithRule(AutonomyLevel.SuggestOnly, SaveD());

        var refused = kernel.Execute(Agent, CommandPlan.Of(PostX(D)));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == PolicyErrorCodes.SuggestOnly);
        AssertOpen(kernel, D);
        Ok(kernel, PostX(D));
        Assert.Equal(SalesInvoiceDraftStatus.Posted, StateOf(kernel, D).Status);
    }

    [Fact]
    public async Task DR58_an_archived_company_takes_no_draft_command_and_its_drafts_can_be_read()
    {
        // [SCENARIO] DR58.
        var kernel = DraftBooks(SaveD());
        Given(kernel, TestContexts.SignedIn(kernel.UtcNow), new ArchiveCompany(Id()));

        foreach (var command in new Command[] { SaveX(E), Resave(D, 1, first: 4m), Discard(D), PostX(D) })
        {
            Assert.Equal("company.archived", Assert.Single(Refused(kernel, command)).Code);
        }

        Assert.Equal((350.00m, 1L), (Dec((await RecordAsync(kernel, D)).Values["net"]), (await RecordAsync(kernel, D)).Version));
        Assert.Equal([D], await ListedAsync(kernel));
    }
}
