using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R13–R21: opportunities are event-sourced; stage changes, wins, losses and reopenings are commands
/// whose events are the opportunity's history. An opportunity never posts to the ledger.
/// </summary>
public sealed class OpportunityTests
{
    private static readonly StreamId O = CrmStreams.Opportunity(Company, OpportunityO);

    private static OpportunityCreated Created(string stage = "QUALIFY", string owner = TestUser, decimal amount = 12_000.00m, string currency = Eur) =>
        new(OpportunityO, "Website rebuild", ContactK, amount, currency, Dec15, stage, owner);

    private static OpportunityState Open(string stage = "QUALIFY", decimal amount = 12_000.00m) =>
        new(OpportunityO, "Website rebuild", ContactK, amount, Eur, Dec15, stage, TestUser, OpportunityStatus.Open, null, null);

    // --- R13–R15: create ---------------------------------------------------------------------------

    [Fact]
    public void R13_an_opportunity_starts_in_the_first_stage_in_the_base_currency_owned_by_the_actor()
    {
        var result = WithContacts()
            .When(NewOpportunity())
            .ThenEventsIn(O, Created())
            .ThenState(O, Open());

        Assert.Single(result.Executed.Events);
        Assert.Empty(result.Executed.JournalEntries);
        Assert.Empty(result.Executed.Numbers);
    }

    [Fact]
    public void R13_an_opportunity_can_be_with_a_person_in_a_given_stage_and_currency()
    {
        WithContacts()
            .GivenExecuted(CreateUsd())
            .When(NewOpportunity(stage: "PROPOSAL", currency: Usd, contactId: PersonP, owner: "someone-else"))
            .ThenEvents(new OpportunityCreated(OpportunityO, "Website rebuild", PersonP, 12_000.00m, Usd, Dec15, "PROPOSAL", "someone-else"));
    }

    [Fact]
    public void R14_an_agent_creates_an_opportunity_owned_by_the_person_it_acts_for() =>
        WithContacts()
            .As(TestContexts.AgentForUser)
            .When(NewOpportunity())
            .ThenEvents(Created(owner: TestUser));

    [Fact]
    public void R15_an_unknown_contact_is_refused() =>
        WithContacts().When(NewOpportunity(contactId: Guid.NewGuid())).ThenRefused(CrmErrors.ContactNotFound, "contactId");

    [Theory]
    [InlineData("-1")]
    [InlineData("1.005")]
    public void R15_a_negative_amount_or_one_finer_than_the_currency_is_refused(string amount) =>
        WithContacts().When(NewOpportunity(amount: Dec(amount))).ThenRefused(CrmErrors.OpportunityAmountInvalid, "amount");

    [Fact]
    public void R15_an_amount_of_zero_is_accepted() =>
        WithContacts().When(NewOpportunity(amount: 0m)).ThenEvents(Created(amount: 0m));

    [Fact]
    public void R15_an_unknown_currency_is_refused_with_the_finance_code() =>
        WithContacts().When(NewOpportunity(currency: "XYZ")).ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

    [Fact]
    public void R15_a_foreign_currency_needs_no_exchange_rate()
    {
        // USD exists but has no rate: an opportunity has no base-currency amount.
        WithContacts().GivenExecuted(CreateUsd()).When(NewOpportunity(currency: Usd)).ThenEvents(Created(currency: Usd));
    }

    [Fact]
    public void R15_a_stage_outside_the_pipeline_is_refused() =>
        WithContacts().When(NewOpportunity(stage: "UNKNOWN")).ThenRefused(CrmErrors.OpportunityStageNotFound, "stage");

    [Fact]
    public void R15_an_empty_name_is_refused() =>
        WithContacts()
            .When(new CreateOpportunity(Id(), OpportunityO, " ", ContactK, 1m, Dec15))
            .ThenRefused(CrmErrors.OpportunityNameRequired, "name");

    [Fact]
    public void R15_an_opportunity_id_already_used_is_refused() =>
        WithOpportunity().When(NewOpportunity()).ThenRefused(CrmErrors.OpportunityExists, "opportunityId");

    [Fact]
    public void R15_an_empty_opportunity_id_is_refused() =>
        WithContacts().When(NewOpportunity(Guid.Empty)).ThenRefused(CrmErrors.OpportunityIdRequired, "opportunityId");

    // --- R16, R17: stages and history --------------------------------------------------------------

    [Fact]
    public void R16_moving_to_another_stage_records_from_and_to()
    {
        WithOpportunity()
            .When(new MoveOpportunity(Id(), OpportunityO, "PROPOSAL"))
            .ThenEvents(new OpportunityStageChanged(OpportunityO, "QUALIFY", "PROPOSAL"))
            .ThenState(O, Open("PROPOSAL"));
    }

    [Fact]
    public void R16_moving_back_to_an_earlier_stage_is_allowed() =>
        WithOpportunity()
            .GivenExecuted(new MoveOpportunity(Id(), OpportunityO, "NEGOTIATION"))
            .When(new MoveOpportunity(Id(), OpportunityO, "ANALYSIS"))
            .ThenEvents(new OpportunityStageChanged(OpportunityO, "NEGOTIATION", "ANALYSIS"));

    [Fact]
    public void R16_moving_to_the_stage_it_is_in_emits_nothing()
    {
        var result = WithOpportunity().GivenExecuted(new MoveOpportunity(Id(), OpportunityO, "PROPOSAL")).When(new MoveOpportunity(Id(), OpportunityO, "PROPOSAL"));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Empty(result.Executed.Events);
    }

    [Fact]
    public void R16_moving_to_an_unknown_stage_is_refused() =>
        WithOpportunity().When(new MoveOpportunity(Id(), OpportunityO, "UNKNOWN")).ThenRefused(CrmErrors.OpportunityStageNotFound, "stage");

    [Fact]
    public void R16_moving_an_unknown_opportunity_is_refused() =>
        WithOpportunity().When(new MoveOpportunity(Id(), Guid.NewGuid(), "PROPOSAL")).ThenRefused(CrmErrors.OpportunityNotFound, "opportunityId");

    [Fact]
    public async Task R17_the_history_lists_every_stage_change_with_its_command_and_actor()
    {
        var create = NewOpportunity();
        var toAnalysis = new MoveOpportunity(Id(), OpportunityO, "ANALYSIS");
        var toProposal = new MoveOpportunity(Id(), OpportunityO, "PROPOSAL");
        var win = new WinOpportunity(Id(), OpportunityO, Day("2026-11-20"), "Best offer");
        var kernel = NewKernel(NewCompanyContact(), create, toAnalysis);
        Run(kernel, TestContexts.AgentForUser, toProposal);
        Run(kernel, win);

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(O), Ct);

        Assert.Equal(
            new[] { "crm.create-opportunity", "crm.move-opportunity", "crm.move-opportunity", "crm.win-opportunity" },
            history.Changes.Select(c => c.CommandName).ToArray());
        Assert.Equal(new[] { create.CommandId, toAnalysis.CommandId, toProposal.CommandId, win.CommandId }, history.Changes.Select(c => c.CommandId).ToArray());
        Assert.Equal(
            new[] { "crm.opportunity-created", "crm.opportunity-stage-changed", "crm.opportunity-stage-changed", "crm.opportunity-won" },
            history.Changes.SelectMany(c => c.Events).ToArray());
        Assert.Equal(TestContexts.AgentForUser.Actor, history.Changes[2].Actor);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, history.Changes[2].OnBehalfOf);
        Assert.Contains(history.Changes[2].Fields, f => f.Field == "stage" && f.Before == "ANALYSIS" && f.After == "PROPOSAL");
    }

    // --- R18–R20: win, lose, reopen ----------------------------------------------------------------

    [Fact]
    public void R18_winning_closes_the_opportunity_with_the_day_and_reason()
    {
        WithOpportunity()
            .When(new WinOpportunity(Id(), OpportunityO, Day("2026-11-20"), "Best offer"))
            .ThenEvents(new OpportunityWon(OpportunityO, Day("2026-11-20"), "Best offer"))
            .ThenState(O, Open() with { Status = OpportunityStatus.Won, ClosedOn = Day("2026-11-20"), CloseReason = "Best offer" });
    }

    [Fact]
    public void R18_winning_needs_no_reason() =>
        WithOpportunity()
            .When(new WinOpportunity(Id(), OpportunityO, Day("2026-11-20")))
            .ThenEvents(new OpportunityWon(OpportunityO, Day("2026-11-20"), null));

    [Fact]
    public void R18_a_won_opportunity_cannot_be_moved_won_lost_or_changed()
    {
        var kernel = NewKernel(NewCompanyContact(), NewOpportunity(), new WinOpportunity(Id(), OpportunityO, Day("2026-11-20")));

        Refused(Try(kernel, new MoveOpportunity(Id(), OpportunityO, "PROPOSAL")), CrmErrors.OpportunityClosed, "opportunityId");
        Refused(Try(kernel, new WinOpportunity(Id(), OpportunityO, Day("2026-11-21"))), CrmErrors.OpportunityClosed, "opportunityId");
        Refused(Try(kernel, new LoseOpportunity(Id(), OpportunityO, Day("2026-11-21"), "Changed our minds")), CrmErrors.OpportunityClosed, "opportunityId");
        Refused(Try(kernel, new UpdateOpportunity(Id(), OpportunityO, Amount: 1m)), CrmErrors.OpportunityClosed, "opportunityId");
        Assert.Equal(OpportunityStatus.Won, State<OpportunityState>(kernel, O)!.Status);
    }

    [Fact]
    public void R19_losing_needs_a_reason() =>
        WithOpportunity()
            .When(new LoseOpportunity(Id(), OpportunityO, Day("2026-11-20"), "  "))
            .ThenRefused(CrmErrors.OpportunityReasonRequired, "reason");

    [Fact]
    public void R19_losing_closes_the_opportunity_and_keeps_the_reason() =>
        WithOpportunity()
            .When(new LoseOpportunity(Id(), OpportunityO, Day("2026-11-20"), "Price"))
            .ThenEvents(new OpportunityLost(OpportunityO, Day("2026-11-20"), "Price"))
            .ThenState(O, Open() with { Status = OpportunityStatus.Lost, ClosedOn = Day("2026-11-20"), CloseReason = "Price" });

    [Fact]
    public void R20_reopening_a_lost_opportunity_puts_it_into_the_first_stage_and_clears_the_close() =>
        WithOpportunity()
            .GivenExecuted(new MoveOpportunity(Id(), OpportunityO, "NEGOTIATION"), new LoseOpportunity(Id(), OpportunityO, Day("2026-11-20"), "Price"))
            .When(new ReopenOpportunity(Id(), OpportunityO))
            .ThenEvents(new OpportunityReopened(OpportunityO, "QUALIFY"))
            .ThenState(O, Open("QUALIFY"));

    [Fact]
    public void R20_reopening_a_won_opportunity_into_a_given_stage() =>
        WithOpportunity()
            .GivenExecuted(new WinOpportunity(Id(), OpportunityO, Day("2026-11-20")))
            .When(new ReopenOpportunity(Id(), OpportunityO, "NEGOTIATION"))
            .ThenEvents(new OpportunityReopened(OpportunityO, "NEGOTIATION"))
            .ThenState(O, Open("NEGOTIATION"));

    [Fact]
    public void R20_reopening_into_an_unknown_stage_is_refused() =>
        WithOpportunity()
            .GivenExecuted(new WinOpportunity(Id(), OpportunityO, Day("2026-11-20")))
            .When(new ReopenOpportunity(Id(), OpportunityO, "UNKNOWN"))
            .ThenRefused(CrmErrors.OpportunityStageNotFound, "stage");

    [Fact]
    public void R20_an_open_opportunity_cannot_be_reopened() =>
        WithOpportunity().When(new ReopenOpportunity(Id(), OpportunityO)).ThenRefused(CrmErrors.OpportunityNotClosed, "opportunityId");

    // --- R21: update -------------------------------------------------------------------------------

    [Fact]
    public void R21_an_update_carries_the_whole_new_values()
    {
        WithOpportunity()
            .When(new UpdateOpportunity(Id(), OpportunityO, Amount: 15_000.00m, ExpectedCloseDate: Day("2027-01-15")))
            .ThenEvents(new OpportunityUpdated(OpportunityO, "Website rebuild", ContactK, 15_000.00m, Eur, Day("2027-01-15"), TestUser))
            .ThenState(O, Open(amount: 15_000.00m) with { ExpectedCloseDate = Day("2027-01-15") });
    }

    [Fact]
    public void R21_an_update_that_changes_nothing_emits_nothing()
    {
        var result = WithOpportunity().When(new UpdateOpportunity(Id(), OpportunityO, Name: "Website rebuild", Amount: 12_000.00m));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Empty(result.Executed.Events);
    }

    [Fact]
    public void R21_an_update_is_checked_like_a_create()
    {
        var kernel = NewKernel(NewCompanyContact(), NewOpportunity());

        Refused(Try(kernel, new UpdateOpportunity(Id(), OpportunityO, Amount: -5m)), CrmErrors.OpportunityAmountInvalid, "amount");
        Refused(Try(kernel, new UpdateOpportunity(Id(), OpportunityO, ContactId: Guid.NewGuid())), CrmErrors.ContactNotFound, "contactId");
        Refused(Try(kernel, new UpdateOpportunity(Id(), OpportunityO, Name: "")), CrmErrors.OpportunityNameRequired, "name");
        Refused(Try(kernel, new UpdateOpportunity(Id(), OpportunityO, Currency: "XYZ")), FinanceErrors.CurrencyNotFound, "currency");
        Refused(Try(kernel, new UpdateOpportunity(Id(), Guid.NewGuid(), Amount: 1m)), CrmErrors.OpportunityNotFound, "opportunityId");
    }

    private static decimal Dec(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
