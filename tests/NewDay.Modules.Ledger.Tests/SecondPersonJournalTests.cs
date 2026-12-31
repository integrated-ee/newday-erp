using NewDay.Kernel;
using static NewDay.Modules.Ledger.Tests.AgentJournalKit;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec docs/specs/second-person-setting.md SP9 and SP18 (#1107) with the shipped journal: a rule that makes people's journals wait keeps
/// an agent's journal from its person (agent-journals AJ20) only while the company needs a second person.
/// </summary>
public sealed class SecondPersonJournalTests
{
    private static readonly PolicyRule PeoplesJournals = Rule(ActorKind.Person, "journal.post", AutonomyLevel.ApprovalRequired);

    [Fact]
    public void SP18_the_person_posts_their_agents_journal_under_a_rule_for_people_once_no_second_person_is_needed()
    {
        // [SCENARIO] SP18; AJ20 first, on the same request.
        var (kernel, journal) = (Start(PeoplesJournals), J());
        var approval = Waits(kernel, Bot, journal).Approval;
        IsSelfApproval(CannotApprove(kernel, Ann, approval));

        Commits(kernel, Ann, new SetSecondPerson(Id(), false));
        Approves(kernel, Ann, approval);

        Assert.Equal("GJ-1", Assert.Single(kernel.Journal).Entry.DocumentNo);
        Assert.Equal(0m, Assert.Single(kernel.Journal).Entry.Lines.Sum(l => l.Amount.Amount));
        AssertAudit(kernel, journal, AnnActor);
    }

    [Fact]
    public void SP9_a_persons_own_journal_still_waits_and_is_then_posted_by_themselves()
    {
        // [SCENARIO] SP9 with journal.post.
        var (kernel, journal) = (Start(PeoplesJournals), J());
        Commits(kernel, Ann, new SetSecondPerson(Id(), false));

        var approval = Waits(kernel, Ann, journal).Approval;
        Approves(kernel, Ann, approval);

        Assert.Single(Posted(kernel));
        var audit = AuditOf(kernel, journal);
        Assert.Equal((AnnActor, (Actor?)null, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }
}
