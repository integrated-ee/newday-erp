namespace NewDay.Kernel;

/// <summary>
/// Accounting periods, kept by the kernel per company. A period is a date range in one of three
/// states: open; soft-closed (only listed commands may post into it); closed. The kernel refuses
/// every journal entry whose posting date falls in a closed period, in a soft-closed period the
/// command is not listed for, or (once the company has any period) outside every period. A company
/// with no periods at all has no period restriction.
/// <para>
/// The calendar of a company is one stream, <see cref="Calendar"/>; it changes only through the
/// <c>period.*</c> commands, which the kernel always installs. Modules read it with
/// <see cref="IReadContext.Use{TState, TValue}"/>, e.g. to find the first open date for a reversal
/// with <see cref="PeriodCalendar.FirstOpenOnOrAfter"/>.
/// </para>
/// </summary>
public static class Periods
{
    /// <summary>The stream category of period calendars.</summary>
    public const string Category = "period";

    /// <summary>The calendar stream of a company.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Calendar(CompanyId company) => StreamId.For(Category, company.Value);
}

/// <summary>Error codes of the period rules and commands.</summary>
public static class PeriodErrorCodes
{
    /// <summary>The posting date falls in a closed period. Suggests <c>period.reopen</c>.</summary>
    [Text("en", "The period {from:date}–{to:date} is closed; nothing can be posted on {date:date}.")]
    [Text("et", "Periood {from:date}–{to:date} on suletud; kuupäevale {date:date} ei saa midagi kirjendada.")]
    [NextStep("en", "Reopen the period {from:date}–{to:date}[, or use {firstOpen:date}, the first open date after it].")]
    [NextStep("et", "Ava periood {from:date}–{to:date} uuesti[ või kasuta kuupäeva {firstOpen:date}, mis on esimene avatud kuupäev pärast seda].")]
    public const string Closed = "period.closed";

    /// <summary>The posting date falls in a soft-closed period that does not list the command. Suggests <c>period.reopen</c>.</summary>
    [Text("en", "The period {from:date}–{to:date} is partly closed, and this action cannot post on {date:date}.")]
    [Text("et", "Periood {from:date}–{to:date} on osaliselt suletud ja see toiming ei saa kuupäevale {date:date} kirjendada.")]
    [NextStep("en", "Reopen the period {from:date}–{to:date}[, or use {firstOpen:date}, the first open date after it].")]
    [NextStep("et", "Ava periood {from:date}–{to:date} uuesti[ või kasuta kuupäeva {firstOpen:date}, mis on esimene avatud kuupäev pärast seda].")]
    public const string SoftClosed = "period.soft-closed";

    /// <summary>The company has periods, but none covers the posting date. Suggests <c>period.open</c>.</summary>
    [Text("en", "No open accounting period covers {date:date}.")]
    [Text("et", "Kuupäeva {date:date} jaoks pole avatud raamatupidamisperioodi.")]
    [NextStep("en", "Open the fiscal year that covers {date:date}[, or use {firstOpen:date}, the first open date after it].")]
    [NextStep("et", "Ava majandusaasta, mis hõlmab kuupäeva {date:date}[ või kasuta kuupäeva {firstOpen:date}, mis on esimene avatud kuupäev pärast seda].")]
    public const string NotOpen = "period.not-open";

    /// <summary><c>period.open</c> with an end before its start.</summary>
    [Text("en", "The period ends before it starts.")]
    [Text("et", "Periood lõpeb enne, kui algab.")]
    public const string InvalidRange = "period.invalid-range";

    /// <summary><c>period.open</c> with a range that overlaps an existing period.</summary>
    [Text("en", "The period overlaps an existing period.")]
    [Text("et", "Periood kattub olemasoleva perioodiga.")]
    public const string Overlaps = "period.overlaps";

    /// <summary>No period starts on the given date. Suggests the catalog's period opener (finance: <c>company.open-fiscal-year</c>).</summary>
    [Text("en", "No period starts on {date:date}.")]
    [Text("et", "Kuupäeval {date:date} ei alga ühtegi perioodi.")]
    [NextStep("en", "Give the first day of an existing period, or open the fiscal year that covers {date:date}.")]
    [NextStep("et", "Sisesta olemasoleva perioodi esimene päev või ava majandusaasta, mis hõlmab kuupäeva {date:date}.")]
    public const string NotFound = "period.not-found";

    /// <summary>The period is already closed. Suggests <c>period.reopen</c>.</summary>
    [Text("en", "The period {from:date}–{to:date} is already closed.")]
    [Text("et", "Periood {from:date}–{to:date} on juba suletud.")]
    [NextStep("en", "Reopen the period {from:date}–{to:date} first.")]
    [NextStep("et", "Ava periood {from:date}–{to:date} kõigepealt uuesti.")]
    public const string AlreadyClosed = "period.already-closed";

    /// <summary>The period is already open.</summary>
    [Text("en", "The period {from:date}–{to:date} is already open.")]
    [Text("et", "Periood {from:date}–{to:date} on juba avatud.")]
    public const string AlreadyOpen = "period.already-open";

    /// <summary>
    /// <c>period.close</c> while a hard close blocker remains (spec docs/specs/slice-4/period-close.md). Field <c>start</c>;
    /// rule and suggestion of the first hard blocker; args <c>from</c>, <c>to</c>, <c>count</c>, <c>blockers</c> (codes,
    /// comma-separated) and <c>warnings</c> (codes, when any). The blockers' own errors follow it.
    /// </summary>
    [Text("en", "The period {from:date}–{to:date} cannot be closed yet: {count} close step(s) are not done.")]
    [Text("et", "Perioodi {from:date}–{to:date} ei saa veel sulgeda: {count} sulgemise sammu on tegemata.")]
    [NextStep("en", "Do the steps listed with it, then close the period again.")]
    [NextStep("et", "Tee koos sellega loetletud sammud ja sulge siis periood uuesti.")]
    public const string CloseBlocked = "period.close-blocked";
}

/// <summary>The state of an accounting period.</summary>
public enum PeriodStatus
{
    /// <summary>Any command may post.</summary>
    Open,

    /// <summary>Only the commands listed on the period may post.</summary>
    SoftClosed,

    /// <summary>Nothing may post.</summary>
    Closed,
}

/// <summary>One accounting period of a company.</summary>
/// <param name="Start">First day, inclusive.</param>
/// <param name="End">Last day, inclusive.</param>
/// <param name="Status">Open, soft-closed or closed.</param>
/// <param name="AllowedCommands">Contract names of the commands that may still post while soft-closed; empty otherwise.</param>
public sealed record AccountingPeriod(DateOnly Start, DateOnly End, PeriodStatus Status, IReadOnlyList<string> AllowedCommands);

/// <summary>
/// The result of checking a posting date against a calendar: whether a command may post on it and,
/// when it may not, why and where it could post instead. It has value equality, so the kernel
/// records it as a value read: closing another period does not invalidate a decision.
/// </summary>
/// <param name="Allowed">True when the command may post on the date.</param>
/// <param name="Status">The status of the period covering the date; null when no period covers it.</param>
/// <param name="Start">Start of the covering period, or null.</param>
/// <param name="End">End of the covering period, or null.</param>
/// <param name="FirstOpenOnOrAfter">When not allowed: the first date on or after the posting date in an open period, or null if there is none. Null when allowed.</param>
public sealed record PeriodVerdict(bool Allowed, PeriodStatus? Status, DateOnly? Start, DateOnly? End, DateOnly? FirstOpenOnOrAfter);

/// <summary>The period calendar of a company: its periods, ordered by start date, never overlapping.</summary>
/// <param name="Periods">The periods, ordered by start.</param>
public sealed record PeriodCalendar(IReadOnlyList<AccountingPeriod> Periods)
{
    /// <summary>The period covering <paramref name="date"/>, or null.</summary>
    /// <param name="date">The date.</param>
    public AccountingPeriod? Find(DateOnly date) => Periods.FirstOrDefault(p => p.Start <= date && date <= p.End);

    /// <summary>
    /// The date a cost command's entry posts on (<c>cost.adjust</c>, <c>production.adjust-cost</c>): <paramref name="date"/>
    /// if the command may post on it (open, or soft-closed allowing it), else the first later day on which it may; null when
    /// there is none. A company without periods posts on the date.
    /// </summary>
    /// <param name="calendar">The company's calendar, or null when it has no periods.</param>
    /// <param name="date">The cost date.</param>
    /// <param name="commandName">The contract name of the posting command.</param>
    public static DateOnly? EntryDate(PeriodCalendar? calendar, DateOnly date, string commandName)
    {
        ArgumentNullException.ThrowIfNull(commandName);
        if (calendar is null || calendar.Periods.Count == 0)
        {
            return date;
        }

        foreach (var period in calendar.Periods.Where(p => p.End >= date).OrderBy(p => p.Start))
        {
            if (period.Status == PeriodStatus.Open || (period.Status == PeriodStatus.SoftClosed && period.AllowedCommands.Contains(commandName, StringComparer.Ordinal)))
            {
                return period.Start > date ? period.Start : date;
            }
        }

        return null;
    }

    /// <summary>
    /// Checks whether the command named <paramref name="commandName"/> may post on
    /// <paramref name="postingDate"/>. A null calendar (a company with no periods) allows everything.
    /// </summary>
    /// <param name="calendar">The company's calendar, or null when it has no periods.</param>
    /// <param name="postingDate">The posting date.</param>
    /// <param name="commandName">The contract name of the posting command.</param>
    public static PeriodVerdict Check(PeriodCalendar? calendar, DateOnly postingDate, string commandName)
    {
        ArgumentNullException.ThrowIfNull(commandName);
        if (calendar is null || calendar.Periods.Count == 0)
        {
            return new PeriodVerdict(true, null, null, null, null);
        }

        var period = calendar.Find(postingDate);
        var allowed = period is not null
            && (period.Status == PeriodStatus.Open
                || (period.Status == PeriodStatus.SoftClosed && period.AllowedCommands.Contains(commandName, StringComparer.Ordinal)));
        return new PeriodVerdict(allowed, period?.Status, period?.Start, period?.End, allowed ? null : FirstOpenOnOrAfter(calendar, postingDate));
    }

    /// <summary>
    /// The first date on or after <paramref name="date"/> that lies in an open period: the date itself
    /// when its period is open, otherwise the start of the next open period. With a null calendar the
    /// date itself; null when no open period follows. Use it to date a reversal of an entry whose
    /// period is closed ("the reversal posts in the first open period").
    /// </summary>
    /// <param name="calendar">The company's calendar, or null when it has no periods.</param>
    /// <param name="date">The preferred date.</param>
    public static DateOnly? FirstOpenOnOrAfter(PeriodCalendar? calendar, DateOnly date)
    {
        if (calendar is null || calendar.Periods.Count == 0)
        {
            return date;
        }

        var next = calendar.Periods
            .Where(p => p.Status == PeriodStatus.Open && p.End >= date)
            .OrderBy(p => p.Start)
            .FirstOrDefault();
        return next is null ? null : next.Start > date ? next.Start : date;
    }

    /// <summary>The projection of the calendar stream: folds one period event into the calendar.</summary>
    /// <param name="calendar">The calendar so far, or null.</param>
    /// <param name="event">The event.</param>
    public static PeriodCalendar? Apply(PeriodCalendar? calendar, Event @event) => @event switch
    {
        PeriodOpened o => new PeriodCalendar(
            [.. (calendar?.Periods ?? []).Append(new AccountingPeriod(o.Start, o.End, PeriodStatus.Open, [])).OrderBy(p => p.Start)]),
        PeriodSoftClosed s => Change(calendar, s.Start, p => p with { Status = PeriodStatus.SoftClosed, AllowedCommands = [.. s.AllowedCommands ?? []] }),
        PeriodClosed c => Change(calendar, c.Start, p => p with { Status = PeriodStatus.Closed, AllowedCommands = [] }),
        PeriodReopened r => Change(calendar, r.Start, p => p with { Status = PeriodStatus.Open, AllowedCommands = [] }),
        _ => calendar,
    };

    private static PeriodCalendar? Change(PeriodCalendar? calendar, DateOnly start, Func<AccountingPeriod, AccountingPeriod> change) =>
        calendar is null ? null : new PeriodCalendar([.. calendar.Periods.Select(p => p.Start == start ? change(p) : p)]);
}

/// <summary>Opens a new period for the command's company. Refused if the range is invalid or overlaps an existing period.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">First day.</param>
/// <param name="End">Last day; not before <paramref name="Start"/>.</param>
[ContractName("period.open")]
[Label("en", "Open period"), Label("et", "Ava periood")]
public sealed record OpenPeriod(Guid CommandId, DateOnly Start, DateOnly End) : Command(CommandId);

/// <summary>Soft-closes the period starting on <paramref name="Start"/>: only the listed commands may still post into it.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">Start of the period.</param>
/// <param name="AllowedCommands">Contract names of the commands that may still post.</param>
[ContractName("period.soft-close")]
[Label("en", "Soft-close period"), Label("et", "Sulge periood osaliselt")]
public sealed record SoftClosePeriod(Guid CommandId, DateOnly Start, IReadOnlyList<string> AllowedCommands) : Command(CommandId);

/// <summary>Closes the period starting on <paramref name="Start"/>: nothing may post into it.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">Start of the period.</param>
[ContractName("period.close")]
[Label("en", "Close period")]
[Label("et", "Sulge periood")]
public sealed record ClosePeriod(
    Guid CommandId,
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly Start) : Command(CommandId);

/// <summary>Reopens a soft-closed or closed period.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">Start of the period.</param>
[ContractName("period.reopen")]
[RequiresReason]
[Label("en", "Reopen period")]
[Label("et", "Ava periood uuesti")]
public sealed record ReopenPeriod(
    Guid CommandId,
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly Start) : Command(CommandId);

/// <summary>A period was opened.</summary>
/// <param name="Start">First day.</param>
/// <param name="End">Last day.</param>
[ContractName("period.opened")]
[Label("en", "Period opened"), Label("et", "Periood avatud")]
public sealed record PeriodOpened(DateOnly Start, DateOnly End) : Event;

/// <summary>A period was soft-closed.</summary>
/// <param name="Start">Start of the period.</param>
/// <param name="AllowedCommands">Commands that may still post.</param>
[ContractName("period.soft-closed")]
[Label("en", "Period soft-closed"), Label("et", "Periood osaliselt suletud")]
public sealed record PeriodSoftClosed(DateOnly Start, IReadOnlyList<string> AllowedCommands) : Event;

/// <summary>A period was closed.</summary>
/// <param name="Start">Start of the period.</param>
/// <param name="Warnings">
/// The close warnings left open when it closed (sorted by code, then subject; spec docs/specs/slice-4/period-close.md),
/// or null when there were none. Events from before #70 have none.
/// </param>
[ContractName("period.closed")]
[Label("en", "Period closed"), Label("et", "Periood suletud")]
public sealed record PeriodClosed(DateOnly Start, IReadOnlyList<TypedError>? Warnings = null) : Event;

/// <summary>A period was reopened.</summary>
/// <param name="Start">Start of the period.</param>
[ContractName("period.reopened")]
[Label("en", "Period reopened"), Label("et", "Periood uuesti avatud")]
public sealed record PeriodReopened(DateOnly Start) : Event;

/// <summary>
/// The refusals of a date the period calendar does not allow: <c>period.not-open</c> (with <c>args.date</c>, suggesting
/// the command that opens periods), <c>period.closed</c> and <c>period.soft-closed</c> (with <c>args.date</c>,
/// <c>args.from</c> and <c>args.to</c>, the period, suggesting <c>period.reopen</c>); each also with
/// <c>args.firstOpen</c>, the first open date after the refused one, when there is one; spec
/// <c>docs/specs/explain-palette-et.md</c> decisions 5 and 12. The message stays English, for logs and agents.
/// </summary>
public static class PeriodRefusals
{
    /// <summary>The refusal of <paramref name="date"/> for a verdict that does not allow it.</summary>
    /// <param name="date">The refused date.</param>
    /// <param name="verdict">The calendar's verdict on it (not allowed).</param>
    /// <param name="opener">The contract name of the command that opens periods (the catalog's period opener).</param>
    /// <param name="settling">True when the refused command settles (payments) rather than posts.</param>
    public static TypedError Of(DateOnly date, PeriodVerdict verdict, string opener, bool settling = false)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentException.ThrowIfNullOrWhiteSpace(opener);
        var day = Day(date);
        var instead = verdict.FirstOpenOnOrAfter is { } open ? $", or {(settling ? "use" : "post on")} {Day(open)}, the first open date after it" : "";
        var range = $"{Day(verdict.Start)}–{Day(verdict.End)}";
        var period = new Dictionary<string, string>(StringComparer.Ordinal) { ["date"] = day, ["from"] = Day(verdict.Start), ["to"] = Day(verdict.End) };
        var notOpen = new Dictionary<string, string>(StringComparer.Ordinal) { ["date"] = day };
        if (verdict.FirstOpenOnOrAfter is { } firstOpen)
        {
            // The optional part of the next step ("[, or use {firstOpen:date}, …]") is shown only with it.
            period["firstOpen"] = Day(firstOpen);
            notOpen["firstOpen"] = Day(firstOpen);
        }

        var reopen = ContractNameAttribute.Of(typeof(ReopenPeriod))!;
        return verdict.Status switch
        {
            null => new TypedError(
                PeriodErrorCodes.NotOpen,
                settling ? $"No accounting period covers {day}." : $"No accounting period covers the posting date {day}.",
                "postingDate",
                "period-open",
                new SuggestedCommand(opener, $"Open a period covering {day}{instead}."),
                notOpen),
            PeriodStatus.Closed => new TypedError(
                PeriodErrorCodes.Closed,
                settling ? $"The period {range} is closed; nothing can be settled on {day}." : $"The period {range} is closed; nothing can post on {day}.",
                "postingDate",
                "period-open",
                new SuggestedCommand(reopen, $"Reopen the period {range}{instead}."),
                period),
            _ => new TypedError(
                PeriodErrorCodes.SoftClosed,
                settling ? $"The period {range} is soft-closed and this command may not settle on {day}." : $"The period {range} is soft-closed and this command may not post on {day}.",
                "postingDate",
                "period-open",
                new SuggestedCommand(reopen, $"Reopen the period {range}{instead}."),
                period),
        };
    }

    private static string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "";
}
