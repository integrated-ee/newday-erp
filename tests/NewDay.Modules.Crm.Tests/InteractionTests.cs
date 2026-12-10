using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R22–R26: calls, meetings, email notes and tasks logged on a contact, an opportunity or both, with
/// who (the owner) and when (UTC). Tasks stay open until completed. Interactions are event-sourced.
/// </summary>
public sealed class InteractionTests
{
    private static readonly Guid I1 = new("00000000-0000-4000-8000-0000000001a1");
    private static readonly Guid T = new("00000000-0000-4000-8000-0000000001b1");
    private static readonly DateTimeOffset NineThirty = new(2026, 11, 5, 9, 30, 0, TimeSpan.Zero);

    private static LogInteraction Call(DateTimeOffset? at = null, Guid? contact = null, Guid? opportunity = null, string subject = "Intro call", DateOnly? due = null) =>
        new(Id(), I1, InteractionKind.Call, subject, at ?? NineThirty, contact ?? PersonP, opportunity, "Wants a quote by Friday.", due);

    private static LogInteraction Task(DateOnly? due = null) =>
        new(Id(), T, InteractionKind.Task, "Send the offer", ContactId: PersonP, DueDate: due ?? Day("2026-11-10"));

    [Fact]
    public void R22_a_call_with_a_person_is_logged_with_its_time_and_the_acting_person_as_owner()
    {
        var result = WithContacts()
            .When(Call())
            .ThenEvents(new InteractionLogged(I1, InteractionKind.Call, "Intro call", NineThirty, PersonP, null, "Wants a quote by Friday.", null, TestUser))
            .ThenState(CrmStreams.Interaction(Company, I1), new InteractionState(I1, InteractionKind.Call, "Intro call", NineThirty, PersonP, null, "Wants a quote by Friday.", null, TestUser, null, null));

        Assert.Empty(result.Executed.JournalEntries);
    }

    [Fact]
    public void R22_an_agent_logs_an_email_note_owned_by_the_person_it_acts_for() =>
        WithContacts()
            .As(TestContexts.AgentForUser)
            .When(new LogInteraction(Id(), I1, InteractionKind.Email, "Re: offer", NineThirty, PersonP))
            .ThenEvents(new InteractionLogged(I1, InteractionKind.Email, "Re: offer", NineThirty, PersonP, null, null, null, TestUser));

    [Fact]
    public void R22_a_given_owner_is_kept() =>
        WithContacts()
            .When(new LogInteraction(Id(), I1, InteractionKind.Meeting, "Workshop", NineThirty, ContactK, OwnerId: "colleague"))
            .ThenEvents(new InteractionLogged(I1, InteractionKind.Meeting, "Workshop", NineThirty, ContactK, null, null, null, "colleague"));

    [Fact]
    public void R23_a_meeting_on_an_opportunity_alone_is_logged() =>
        WithOpportunity()
            .When(new LogInteraction(Id(), I1, InteractionKind.Meeting, "Scope workshop", NineThirty, OpportunityId: OpportunityO))
            .ThenEvents(new InteractionLogged(I1, InteractionKind.Meeting, "Scope workshop", NineThirty, null, OpportunityO, null, null, TestUser));

    [Fact]
    public void R23_an_interaction_on_a_contact_and_an_opportunity_names_both() =>
        WithOpportunity()
            .When(Call(opportunity: OpportunityO))
            .ThenEvents(new InteractionLogged(I1, InteractionKind.Call, "Intro call", NineThirty, PersonP, OpportunityO, "Wants a quote by Friday.", null, TestUser));

    [Fact]
    public void R23_an_interaction_on_neither_a_contact_nor_an_opportunity_is_refused() =>
        WithContacts()
            .When(new LogInteraction(Id(), I1, InteractionKind.Call, "Who?", NineThirty))
            .ThenRefused(CrmErrors.InteractionContactOrOpportunityRequired, "contactId");

    [Fact]
    public void R23_an_unknown_contact_is_refused() =>
        WithContacts().When(Call(contact: Guid.NewGuid())).ThenRefused(CrmErrors.ContactNotFound, "contactId");

    [Fact]
    public void R23_an_unknown_opportunity_is_refused() =>
        WithContacts().When(Call(opportunity: Guid.NewGuid())).ThenRefused(CrmErrors.OpportunityNotFound, "opportunityId");

    [Fact]
    public void R23_an_interaction_can_be_logged_on_a_closed_opportunity() =>
        WithOpportunity()
            .GivenExecuted(new LoseOpportunity(Id(), OpportunityO, Day("2026-11-20"), "Price"))
            .When(Call(opportunity: OpportunityO))
            .ThenEvents(new InteractionLogged(I1, InteractionKind.Call, "Intro call", NineThirty, PersonP, OpportunityO, "Wants a quote by Friday.", null, TestUser));

    [Fact]
    public void R24_a_call_without_a_time_is_refused() =>
        WithContacts()
            .When(new LogInteraction(Id(), I1, InteractionKind.Call, "Intro call", null, PersonP))
            .ThenRefused(CrmErrors.InteractionOccurredAtRequired, "occurredAt");

    [Fact]
    public void R24_a_call_with_a_due_date_is_refused() =>
        WithContacts().When(Call(due: Day("2026-11-10"))).ThenRefused(CrmErrors.InteractionDueDateForTasksOnly, "dueDate");

    [Fact]
    public void R24_an_empty_subject_is_refused() =>
        WithContacts().When(Call(subject: "  ")).ThenRefused(CrmErrors.InteractionSubjectRequired, "subject");

    [Fact]
    public void R24_an_interaction_id_already_used_is_refused() =>
        WithContacts().GivenExecuted(Call()).When(Call()).ThenRefused(CrmErrors.InteractionExists, "interactionId");

    [Fact]
    public void R24_an_empty_interaction_id_is_refused() =>
        WithContacts()
            .When(new LogInteraction(Id(), Guid.Empty, InteractionKind.Call, "Intro call", NineThirty, PersonP))
            .ThenRefused(CrmErrors.InteractionIdRequired, "interactionId");

    [Fact]
    public void R25_a_task_without_a_time_is_open_with_its_due_date() =>
        WithContacts()
            .When(Task())
            .ThenEvents(new InteractionLogged(T, InteractionKind.Task, "Send the offer", null, PersonP, null, null, Day("2026-11-10"), TestUser));

    [Fact]
    public void R25_completing_a_task_records_when_and_the_outcome()
    {
        var done = new DateTimeOffset(2026, 11, 9, 15, 0, 0, TimeSpan.Zero);

        WithContacts()
            .GivenExecuted(Task())
            .When(new CompleteTask(Id(), T, done, "Sent the offer"))
            .ThenEvents(new TaskCompleted(T, done, "Sent the offer"))
            .ThenState(CrmStreams.Interaction(Company, T), new InteractionState(T, InteractionKind.Task, "Send the offer", null, PersonP, null, null, Day("2026-11-10"), TestUser, done, "Sent the offer"));
    }

    [Fact]
    public void R25_a_task_completed_twice_is_refused() =>
        WithContacts()
            .GivenExecuted(Task(), new CompleteTask(Id(), T, NineThirty))
            .When(new CompleteTask(Id(), T, NineThirty.AddHours(1)))
            .ThenRefused(CrmErrors.InteractionTaskAlreadyCompleted, "interactionId");

    [Fact]
    public void R25_only_a_task_can_be_completed() =>
        WithContacts().GivenExecuted(Call()).When(new CompleteTask(Id(), I1, NineThirty)).ThenRefused(CrmErrors.InteractionNotATask, "interactionId");

    [Fact]
    public void R25_completing_an_unknown_interaction_is_refused() =>
        WithContacts().When(new CompleteTask(Id(), Guid.NewGuid(), NineThirty)).ThenRefused(CrmErrors.InteractionNotFound, "interactionId");

    [Fact]
    public void R26_a_time_with_an_offset_is_stored_as_the_same_instant_in_utc()
    {
        var result = WithContacts().When(Call(at: new DateTimeOffset(2026, 11, 5, 11, 30, 0, TimeSpan.FromHours(2))));

        var logged = Assert.IsType<InteractionLogged>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(TimeSpan.Zero, logged.OccurredAt!.Value.Offset);
        Assert.Equal(NineThirty, logged.OccurredAt.Value);
    }

    [Fact]
    public void R26_a_completion_time_with_an_offset_is_stored_in_utc()
    {
        var result = WithContacts().GivenExecuted(Task()).When(new CompleteTask(Id(), T, new DateTimeOffset(2026, 11, 9, 17, 0, 0, TimeSpan.FromHours(2))));

        var completed = Assert.IsType<TaskCompleted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(TimeSpan.Zero, completed.CompletedAt.Offset);
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 15, 0, 0, TimeSpan.Zero), completed.CompletedAt);
    }
}
