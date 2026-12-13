using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

// Commands of docs/specs/sales-assistant.md (#582), "Commands". Stubs of increment A, tests first.

/// <summary>
/// Sets a customer's sales account (decision 2): owner and key flag. Null keeps a value; <paramref name="ClearOwner"/>
/// removes the owner. The owner must be a company member. Setting the values already saved saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="OwnerId">The salesperson, or null to keep.</param>
/// <param name="Key">Key customer, or null to keep.</param>
/// <param name="ClearOwner">True to remove the owner.</param>
[ContractName("sales-account.set")]
[Label("en", "Set salesperson")]
[Label("et", "Määra müügiesindaja")]
public sealed record SetSalesAccount(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient")] Guid CustomerId,
    [Label("en", "Salesperson"), Label("et", "Müügiesindaja")] string? OwnerId = null,
    [Label("en", "Key customer"), Label("et", "Võtmeklient")] bool? Key = null,
    [Label("en", "Clear salesperson"), Label("et", "Eemalda müügiesindaja")] bool ClearOwner = false) : Command(CommandId);

/// <summary>Saves the whole sales assistant settings (person only, with a reason).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Settings">The settings.</param>
[ContractName("follow-up.set-settings")]
[RequiresReason]
[Label("en", "Sales assistant settings")]
[Label("et", "Müügiabi seaded")]
public sealed record SetFollowUpSettings(
    Guid CommandId,
    [Label("en", "Settings"), Label("et", "Seaded")] FollowUpSettings Settings) : Command(CommandId), IPersonCommitRule
{
    /// <inheritdoc />
    public TypedError? PersonRequired() => throw new NotImplementedException();
}

/// <summary>
/// Records the day's list for the whole company (decision 12): opens, refreshes and resolves follow-ups.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="AsOf">The evaluated day.</param>
/// <param name="Signals">At most 5000 signals.</param>
/// <param name="Source">The source; must be the company's <c>recordSource</c>.</param>
/// <param name="ExternalRef">An outside app's run label: 1 to 200 of <c>A-Z a-z 0-9 . _ : -</c>.</param>
/// <param name="On">The kernel's UTC date.</param>
[ContractName("follow-up.record")]
[Label("en", "Record follow-ups")]
[Label("et", "Salvesta järelkontaktid")]
public sealed record RecordFollowUps(
    Guid CommandId,
    [Label("en", "As of"), Label("et", "Seisuga")] DateOnly AsOf,
    [Label("en", "Signals"), Label("et", "Signaalid")] IReadOnlyList<FollowUpSignal> Signals,
    [Label("en", "Source"), Label("et", "Allikas"), RequiredInContract] string Source = "",
    [Label("en", "External reference"), Label("et", "Väline viide")] string? ExternalRef = null,
    [ServerFilled, ClockDate] DateOnly? On = null) : Command(CommandId);

/// <summary>Marks follow-ups of one target done with the interaction that was logged (decision 15).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FollowUpIds">The follow-ups; open, of one target.</param>
/// <param name="InteractionId">A call, meeting or email with the target, on or after each follow-up was opened.</param>
/// <param name="On">The kernel's UTC date.</param>
[ContractName("follow-up.complete")]
[Label("en", "Done")]
[Label("et", "Tehtud")]
public sealed record CompleteFollowUps(
    Guid CommandId,
    [Label("en", "Follow-ups"), Label("et", "Järelkontaktid")] IReadOnlyList<Guid> FollowUpIds,
    [Label("en", "Interaction"), Label("et", "Suhtlus")] Guid InteractionId,
    [ServerFilled, ClockDate] DateOnly? On = null) : Command(CommandId);

/// <summary>Hides open follow-ups until a day; they stay open.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FollowUpIds">The follow-ups.</param>
/// <param name="Until">After <paramref name="On"/>, at most 365 days after it.</param>
/// <param name="On">The kernel's UTC date.</param>
[ContractName("follow-up.snooze")]
[Label("en", "Snooze")]
[Label("et", "Lükka edasi")]
public sealed record SnoozeFollowUps(
    Guid CommandId,
    [Label("en", "Follow-ups"), Label("et", "Järelkontaktid")] IReadOnlyList<Guid> FollowUpIds,
    [Label("en", "Until"), Label("et", "Kuni")] DateOnly Until,
    [ServerFilled, ClockDate] DateOnly? On = null) : Command(CommandId);

/// <summary>Closes a follow-up as not relevant, with a reason code (decision 13).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="Reason">The reason code.</param>
/// <param name="On">The kernel's UTC date.</param>
[ContractName("follow-up.dismiss")]
[Label("en", "Not relevant")]
[Label("et", "Pole asjakohane")]
public sealed record DismissFollowUp(
    Guid CommandId,
    [Label("en", "Follow-up"), Label("et", "Järelkontakt")] Guid FollowUpId,
    [Label("en", "Reason"), Label("et", "Põhjus")] DismissReason Reason,
    [ServerFilled, ClockDate] DateOnly? On = null) : Command(CommandId);

/// <summary>Undoes a done, a not relevant or a snooze of the key's newest follow-up (design rule 4).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FollowUpId">The follow-up.</param>
[ContractName("follow-up.reopen")]
[Label("en", "Reopen")]
[Label("et", "Ava uuesti")]
public sealed record ReopenFollowUp(
    Guid CommandId,
    [Label("en", "Follow-up"), Label("et", "Järelkontakt")] Guid FollowUpId) : Command(CommandId);
