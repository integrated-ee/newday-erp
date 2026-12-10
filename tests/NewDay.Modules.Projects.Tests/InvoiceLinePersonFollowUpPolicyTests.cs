using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.Il;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/reactor-follow-up-policy.md (#562) FP55 (in memory, with personal-data keys): a company rule on
/// <c>sales.post-invoice</c> holds a person's project billing; the approval stores the decided follow-up, whose person
/// text names resource R1 (#508, decision 7); after R1's erasure the approval's read shows the erased placeholder, and
/// approving is refused <c>approval.follow-ups-changed</c> because the texts the reactor composes now differ.
/// </summary>
public sealed class InvoiceLinePersonFollowUpPolicyTests
{
    private const string FollowUpsChanged = "approval.follow-ups-changed";

    [Fact]
    public void FP55_an_approval_holding_a_follow_up_that_names_an_erased_person_shows_the_placeholder_and_is_stale()
    {
        // [SCENARIO] FP55
        var clock = new IlClock(Start);
        var kernel = Erasable(clock, AllModules(), InvoiceLinePerson.Name);
        Given(kernel, Ann with { SignedInAt = clock.Now }, new UpdatePolicy(Id(), [new PolicyRule("inv-approve", ActorKind.Person, "sales.post-invoice", AutonomyLevel.ApprovalRequired)]));
        var bill = InvoiceWeb1();

        var simulated = kernel.Simulate(Ann, CommandPlan.Of(bill));
        var held = kernel.Execute(Ann, CommandPlan.Of(bill));

        Assert.False(held.Committed);
        Assert.Equal(Json(simulated.Policy?.FollowUp), Json(held.Policy?.FollowUp));
        var approvalId = held.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"The billing was not held for approval: {Json(held.Errors)}");
        Assert.Equal("sales.post-invoice", held.Policy?.FollowUp?.Command);
        Assert.Equal("project.invoice-time-and-expenses", held.Policy?.FollowUp?.FollowUpOf);
        var stream = Approvals.Stream(Company, approvalId);
        var before = kernel.State<ApprovalState>(stream) ?? throw new Xunit.Sdk.XunitException("No approval.");
        var stored = Assert.Single(before.FollowUps ?? [], f => f.Command == "sales.post-invoice");
        Assert.Contains(R1Name, stored.Input.GetRawText(), StringComparison.Ordinal);

        clock.Now = Feb2027;
        Erase(kernel, clock, R1);

        var after = kernel.State<ApprovalState>(stream) ?? throw new Xunit.Sdk.XunitException("No approval.");
        var erasedJson = Assert.Single(after.FollowUps ?? [], f => f.Command == "sales.post-invoice").Input.GetRawText();
        Assert.DoesNotContain("Mari", erasedJson, StringComparison.Ordinal);
        Assert.Contains(ErasedPersonalData.Placeholder, erasedJson, StringComparison.Ordinal);
        Assert.Contains("Jaan Tamm", erasedJson, StringComparison.Ordinal);

        var ben = TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = clock.Now };
        var approved = kernel.Execute(ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

        Assert.False(approved.Committed);
        var error = Assert.Single(approved.Errors);
        Assert.Equal((FollowUpsChanged, "approvalId"), (error.Code, error.Field));
        Assert.Equal(("sales.post-invoice", "changed"), (error.Args?["command"], error.Args?["change"]));
        Assert.Equal(ApprovalStatus.Pending, kernel.State<ApprovalState>(stream)?.Status);
        Assert.DoesNotContain(kernel.Log, e => e.Event is SalesInvoicePosted);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }
}
