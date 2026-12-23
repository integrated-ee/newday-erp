using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>Where an opportunity stands.</summary>
public enum OpportunityStatus
{
    /// <summary>In one of the pipeline's stages.</summary>
    Open,

    /// <summary>Won.</summary>
    Won,

    /// <summary>Lost.</summary>
    Lost,
}

/// <summary>
/// Opens an opportunity: a possible deal with a contact (spec R13–R15). Event-sourced
/// (<see cref="CrmStreams.Opportunity"/>); its history is its events.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OpportunityId">The new opportunity's id; not empty, unique in the company.</param>
/// <param name="Name">What the deal is about; required.</param>
/// <param name="ContactId">The contact the deal is with (a company or a person); must exist.</param>
/// <param name="Amount">The expected value, without tax, in <paramref name="Currency"/>; 0 or more, at the currency's precision.</param>
/// <param name="ExpectedCloseDate">When the deal is expected to close.</param>
/// <param name="Currency">ISO 4217 code; null means the company's base currency. Must exist; no exchange rate is needed.</param>
/// <param name="Stage">The stage code; null means the pipeline's first stage. Must be a stage of the current pipeline.</param>
/// <param name="OwnerId">The principal id of the person responsible; null means the person the command is for (the agent's on-behalf-of, else the actor).</param>
[ContractName("crm.create-opportunity")]
[Label("en", "New opportunity")]
[Label("et", "Uus müügivõimalus")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateOpportunity(
    Guid CommandId,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), NewId] Guid OpportunityId,
    [Label("en", "Name"), Label("et", "Nimetus")] string Name,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid ContactId,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Expected close date"), Label("et", "Eeldatav sulgemise kuupäev")] DateOnly ExpectedCloseDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Stage"), Label("et", "Etapp"), Reference(CrmReadNames.Stage)] string? Stage = null,
    [Label("en", "Owner"), Label("et", "Vastutaja")] string? OwnerId = null) : Command(CommandId);

/// <summary>
/// Changes an open opportunity's details (spec R21). Null keeps a field; the event carries the whole new
/// values; a change that changes nothing emits nothing. Stage changes are <see cref="MoveOpportunity"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OpportunityId">The opportunity; must be open.</param>
/// <param name="Name">The new name, or null.</param>
/// <param name="ContactId">The new contact, or null.</param>
/// <param name="Amount">The new amount, or null.</param>
/// <param name="Currency">The new currency, or null.</param>
/// <param name="ExpectedCloseDate">The new expected close date, or null.</param>
/// <param name="OwnerId">The new owner, or null.</param>
[ContractName("crm.update-opportunity")]
[Label("en", "Change opportunity")]
[Label("et", "Muuda müügivõimalust")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateOpportunity(
    Guid CommandId,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid OpportunityId,
    [Label("en", "Name"), Label("et", "Nimetus")] string? Name = null,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid? ContactId = null,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal? Amount = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Expected close date"), Label("et", "Eeldatav sulgemise kuupäev")] DateOnly? ExpectedCloseDate = null,
    [Label("en", "Owner"), Label("et", "Vastutaja")] string? OwnerId = null) : Command(CommandId);

/// <summary>Moves an open opportunity to another stage of the current pipeline (spec R16). Moving to its own stage emits nothing.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OpportunityId">The opportunity; must be open.</param>
/// <param name="Stage">The stage code; must be a stage of the current pipeline.</param>
[ContractName("crm.move-opportunity")]
[Label("en", "Move to stage")]
[Label("et", "Vii etappi")]
public sealed record MoveOpportunity(
    Guid CommandId,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid OpportunityId,
    [Label("en", "Stage"), Label("et", "Etapp"), Reference(CrmReadNames.Stage)] string Stage) : Command(CommandId);

/// <summary>Closes an open opportunity as won (spec R18).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OpportunityId">The opportunity; must be open.</param>
/// <param name="ClosedOn">The day it was won (given by the caller; handlers have no clock).</param>
/// <param name="Reason">Why it was won; optional.</param>
[ContractName("crm.win-opportunity")]
[Label("en", "Mark as won")]
[Label("et", "Märgi võidetuks")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record WinOpportunity(
    Guid CommandId,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid OpportunityId,
    [Label("en", "Closed on"), Label("et", "Suletud")] DateOnly ClosedOn,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>Closes an open opportunity as lost (spec R19); the reason is required.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OpportunityId">The opportunity; must be open.</param>
/// <param name="ClosedOn">The day it was lost.</param>
/// <param name="Reason">Why it was lost; required.</param>
[ContractName("crm.lose-opportunity")]
[Label("en", "Mark as lost")]
[Label("et", "Märgi kaotatuks")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record LoseOpportunity(
    Guid CommandId,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid OpportunityId,
    [Label("en", "Closed on"), Label("et", "Suletud")] DateOnly ClosedOn,
    [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>Opens a won or lost opportunity again (spec R20), the compensating command of win and lose.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OpportunityId">The opportunity; must be won or lost.</param>
/// <param name="Stage">The stage to reopen into; null means the pipeline's first stage.</param>
[ContractName("crm.reopen-opportunity")]
[Label("en", "Reopen opportunity")]
[Label("et", "Ava müügivõimalus uuesti")]
public sealed record ReopenOpportunity(
    Guid CommandId,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid OpportunityId,
    [Label("en", "Stage"), Label("et", "Etapp"), Reference(CrmReadNames.Stage)] string? Stage = null) : Command(CommandId);

/// <summary>An opportunity was opened.</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="Name">Its name.</param>
/// <param name="ContactId">The contact.</param>
/// <param name="Amount">The expected value.</param>
/// <param name="Currency">The currency code (the base currency's code when none was given).</param>
/// <param name="ExpectedCloseDate">The expected close date.</param>
/// <param name="Stage">The stage code.</param>
/// <param name="OwnerId">The owner's principal id.</param>
[ContractName("crm.opportunity-created")]
[Label("et", "Müügivõimalus loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityCreated(
    Guid OpportunityId,
    [Label("en", "Name"), Label("et", "Nimetus")] string Name,
    Guid ContactId,
    decimal Amount,
    string Currency,
    DateOnly ExpectedCloseDate,
    string Stage,
    string OwnerId) : Event;

/// <summary>An opportunity's details changed; the whole new values.</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="Name">The name.</param>
/// <param name="ContactId">The contact.</param>
/// <param name="Amount">The amount.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="ExpectedCloseDate">The expected close date.</param>
/// <param name="OwnerId">The owner.</param>
[ContractName("crm.opportunity-updated")]
[Label("et", "Müügivõimalus muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityUpdated(
    Guid OpportunityId,
    [Label("en", "Name"), Label("et", "Nimetus")] string Name,
    Guid ContactId,
    decimal Amount,
    string Currency,
    DateOnly ExpectedCloseDate,
    string OwnerId) : Event;

/// <summary>An opportunity moved to another stage.</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="From">The stage it left.</param>
/// <param name="To">The stage it is in now.</param>
[ContractName("crm.opportunity-stage-changed")]
[Label("et", "Müügivõimaluse etapp muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityStageChanged(Guid OpportunityId, [Label("en", "Previous stage"), Label("et", "Eelmine etapp")] string From, [Label("en", "New stage"), Label("et", "Uus etapp")] [NotPersonalData("a stage name, not an e-mail recipient")] string To) : Event;

/// <summary>An opportunity was won.</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="ClosedOn">The day.</param>
/// <param name="Reason">Why, or null.</param>
[ContractName("crm.opportunity-won")]
[Label("et", "Müügivõimalus võidetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityWon(Guid OpportunityId, DateOnly ClosedOn, string? Reason) : Event;

/// <summary>An opportunity was lost.</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="ClosedOn">The day.</param>
/// <param name="Reason">Why.</param>
[ContractName("crm.opportunity-lost")]
[Label("et", "Müügivõimalus kaotatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityLost(Guid OpportunityId, DateOnly ClosedOn, string Reason) : Event;

/// <summary>A won or lost opportunity was opened again.</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="Stage">The stage it is in now.</param>
[ContractName("crm.opportunity-reopened")]
[Label("et", "Müügivõimalus uuesti avatud")]
public sealed record OpportunityReopened(Guid OpportunityId, string Stage) : Event;

/// <summary>The state of an opportunity (stream <see cref="CrmStreams.Opportunity"/>).</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="Name">The name.</param>
/// <param name="ContactId">The contact.</param>
/// <param name="Amount">The expected value.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="ExpectedCloseDate">The expected close date.</param>
/// <param name="Stage">The stage code (kept while won or lost: the stage it closed from).</param>
/// <param name="OwnerId">The owner.</param>
/// <param name="Status">Open, won or lost.</param>
/// <param name="ClosedOn">The day it was won or lost; null while open.</param>
/// <param name="CloseReason">The win or loss reason; null while open.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityState(
    Guid OpportunityId,
    string Name,
    Guid ContactId,
    decimal Amount,
    string Currency,
    DateOnly ExpectedCloseDate,
    string Stage,
    string OwnerId,
    OpportunityStatus Status,
    DateOnly? ClosedOn,
    string? CloseReason);
