using System.Globalization;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// The built-in rule of slot <c>follow-up.signals</c> and its check (docs/specs/sales-assistant.md decision 11, sections
/// 3 and 4). Pure: a request in, signals or a failure text out. The score is
/// <c>(base + min(late, 30) + (key ? 20 : 0)) &gt;&gt; d</c>, d the not-relevant closes of the kind for the target in the
/// window; three or more mute the kind.
/// </summary>
internal static class SignalRules
{
    /// <summary>The highest lateness that still raises the score.</summary>
    private const int LateCap = 30;

    /// <summary>What a key customer adds to every score.</summary>
    private const int KeyBonus = 20;

    /// <summary>The not-relevant closes of a kind that mute it for a target.</summary>
    private const int MuteAfter = 3;

    /// <summary>The days a rhythm's last date and the feedback window reach back.</summary>
    private const int YearDays = 365;

    /// <summary>The score at lateness 0 of each kind.</summary>
    public static int Base(FollowUpKind kind) => kind switch
    {
        FollowUpKind.QuoteFollowUp => 50,
        FollowUpKind.QuoteExpiring => 60,
        FollowUpKind.OpportunityOverdue => 40,
        FollowUpKind.OpportunityIdle => 30,
        FollowUpKind.OrderRhythm => 45,
        FollowUpKind.TurnoverDrop => 35,
        FollowUpKind.ProductGroupLost => 25,
        FollowUpKind.KeyCustomerNoMeeting => 40,
        FollowUpKind.Seasonal => 20,
        _ => 0,
    };

    /// <summary>True when the kind is about an opportunity (the only kinds a contact target has).</summary>
    public static bool IsOpportunityKind(FollowUpKind kind) => kind is FollowUpKind.OpportunityOverdue or FollowUpKind.OpportunityIdle;

    /// <summary>The kind's subject: <c>id</c> (a quote or an opportunity), <c>key</c> (a group or a reminder) or none.</summary>
    public static SubjectForm Subject(FollowUpKind kind) => kind switch
    {
        FollowUpKind.QuoteFollowUp or FollowUpKind.QuoteExpiring or FollowUpKind.OpportunityOverdue or FollowUpKind.OpportunityIdle => SubjectForm.Id,
        FollowUpKind.ProductGroupLost or FollowUpKind.Seasonal => SubjectForm.Key,
        _ => SubjectForm.None,
    };

    // ---- the built-in rule ------------------------------------------------------------------------------------------

    /// <summary>The built-in signals of one target (section 3), with the feedback of section 4 applied.</summary>
    public static FollowUpSignalsResult BuiltIn(FollowUpSignalsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = request.Settings;
        var asOf = request.AsOf;
        var customer = request.Target.Kind == TargetKind.Customer;
        var candidates = new List<(FollowUpKind Kind, Guid? SubjectId, string? SubjectKey, string? Owner, int Late, FollowUpFacts Facts)>();

        if (customer && settings.QuoteFollowUp)
        {
            foreach (var quote in request.Quotes)
            {
                var since = Later(quote.QuoteDate, quote.LastContactOn);
                var days = Days(since, asOf);
                if (asOf <= quote.ValidUntil && days >= settings.QuoteFollowUpDays)
                {
                    candidates.Add((FollowUpKind.QuoteFollowUp, quote.QuoteId, null, QuoteOwner(request, quote), days - settings.QuoteFollowUpDays, QuoteFollowUpFacts(quote)));
                }
            }
        }

        if (customer && settings.QuoteExpiring)
        {
            foreach (var quote in request.Quotes)
            {
                var left = Days(asOf, quote.ValidUntil);
                if (left >= 0 && left <= settings.QuoteExpiringDays)
                {
                    candidates.Add((FollowUpKind.QuoteExpiring, quote.QuoteId, null, QuoteOwner(request, quote), settings.QuoteExpiringDays - left, QuoteExpiringFacts(quote)));
                }
            }
        }

        if (settings.OpportunityOverdue)
        {
            foreach (var opportunity in request.Opportunities)
            {
                if (opportunity.ExpectedCloseDate < asOf)
                {
                    candidates.Add((FollowUpKind.OpportunityOverdue, opportunity.OpportunityId, null, opportunity.OwnerId, Days(opportunity.ExpectedCloseDate, asOf), OverdueFacts(opportunity)));
                }
            }
        }

        if (settings.OpportunityIdle)
        {
            foreach (var opportunity in request.Opportunities)
            {
                var days = Days(Later(opportunity.CreatedOn, opportunity.LastContactOn), asOf);
                if (days >= settings.OpportunityIdleDays)
                {
                    candidates.Add((FollowUpKind.OpportunityIdle, opportunity.OpportunityId, null, opportunity.OwnerId, days - settings.OpportunityIdleDays, IdleFacts(opportunity)));
                }
            }
        }

        if (customer && settings.OrderRhythm && Rhythm(request) is { } rhythm)
        {
            var threshold = Math.Max(settings.RhythmMinDays, (int)Math.Ceiling(rhythm.Usual * settings.RhythmFactor));
            var days = Days(rhythm.Last, asOf);
            if (days >= threshold)
            {
                candidates.Add((FollowUpKind.OrderRhythm, null, null, request.AccountOwnerId, days - threshold, rhythm.Facts));
            }
        }

        if (customer && settings.TurnoverDrop && Turnover(request) is { } turnover)
        {
            var drop = turnover.DropPercent!.Value;
            if (turnover.NetYearBefore!.Value > settings.TurnoverMinPrevious && drop >= settings.TurnoverDropPercent)
            {
                // A credit-heavy quarter can drop far past 100 percent: clamped before the cast, so it never overflows (#743 m4).
                var points = (int)Math.Floor(Math.Min(drop, 1000m));
                candidates.Add((FollowUpKind.TurnoverDrop, null, null, request.AccountOwnerId, points - settings.TurnoverDropPercent, turnover));
            }
        }

        if (customer && settings.ProductGroupLost)
        {
            var last = LastCompleteQuarter(asOf);
            foreach (var group in request.History.ProductGroups.Select(g => g.ProductGroup).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var entries = request.History.ProductGroups.Where(g => string.Equals(g.ProductGroup, group, StringComparison.Ordinal)).ToList();
                decimal Net(DateOnly quarter) => entries.Where(e => e.QuarterStart == quarter).Sum(e => e.Net);
                var bought = Enumerable.Range(1, 4).Count(i => Net(last.AddMonths(-3 * i)) > 0m);
                if (bought >= 3 && Net(last) <= 0m)
                {
                    candidates.Add((FollowUpKind.ProductGroupLost, null, group, request.AccountOwnerId, 0, GroupFacts(request, group)!));
                }
            }
        }

        if (customer && settings.KeyCustomerNoMeeting && request.Key)
        {
            var meeting = request.History.LastMeetingOn;
            if (meeting is null)
            {
                candidates.Add((FollowUpKind.KeyCustomerNoMeeting, null, null, request.AccountOwnerId, LateCap, MeetingFacts(request)));
            }
            else if (Days(meeting.Value, asOf) is var days && days >= settings.KeyCustomerMeetingDays)
            {
                candidates.Add((FollowUpKind.KeyCustomerNoMeeting, null, null, request.AccountOwnerId, days - settings.KeyCustomerMeetingDays, MeetingFacts(request)));
            }
        }

        if (customer)
        {
            foreach (var reminder in settings.Seasonal ?? [])
            {
                var eligible = reminder.KeyCustomersOnly ? request.Key : request.Key || request.AccountOwnerId is not null;
                var due = NextDue(reminder, asOf);
                var left = Days(asOf, due);
                if (eligible && left <= reminder.LeadDays)
                {
                    candidates.Add((FollowUpKind.Seasonal, null, SeasonalKey(reminder.Code, due), request.AccountOwnerId, reminder.LeadDays - left, SeasonalFacts(reminder.Code, due)));
                }
            }
        }

        var signals = new List<FollowUpSignal>();
        foreach (var c in candidates)
        {
            if (Muted(request, c.Kind, c.SubjectId, c.SubjectKey))
            {
                continue;
            }

            var halvings = NotRelevants(request, c.Kind);
            var score = (Base(c.Kind) + Math.Min(c.Late, LateCap) + (request.Key ? KeyBonus : 0)) >> halvings;
            signals.Add(new FollowUpSignal(request.Target, c.Kind, c.SubjectId, c.SubjectKey, c.Owner, score, c.Facts));
        }

        return new FollowUpSignalsResult(signals);
    }

    /// <summary>
    /// True when people's feedback keeps the signal away (decision 13): done for the same kind and subject while
    /// <c>asOf</c> &lt; the day + <c>doneCooldownDays</c>; not relevant for it while <c>asOf</c> &lt; the day +
    /// <c>dismissDays</c>; or three not-relevant closes of the kind in the window.
    /// </summary>
    public static bool Muted(FollowUpSignalsRequest request, FollowUpKind kind, Guid? subjectId, string? subjectKey)
    {
        var asOf = request.AsOf;
        foreach (var f in InWindow(request))
        {
            if (f.Kind != kind || f.SubjectId != subjectId || !string.Equals(f.SubjectKey, subjectKey, StringComparison.Ordinal))
            {
                continue;
            }

            var days = f.Reason == FollowUpCloseReason.Done ? request.Settings.DoneCooldownDays : request.Settings.DismissDays;
            if (f.Reason is FollowUpCloseReason.Done or FollowUpCloseReason.NotRelevant && asOf < f.ClosedOn.AddDays(days))
            {
                return true;
            }
        }

        return NotRelevants(request, kind) >= MuteAfter;
    }

    /// <summary>The not-relevant closes of the kind for the target in the window.</summary>
    private static int NotRelevants(FollowUpSignalsRequest request, FollowUpKind kind) =>
        InWindow(request).Count(f => f.Kind == kind && f.Reason == FollowUpCloseReason.NotRelevant);

    /// <summary>The feedback closed in the 365 days up to <c>asOf</c>: <c>asOf − 365 &lt; d ≤ asOf</c>.</summary>
    private static IEnumerable<FeedbackFact> InWindow(FollowUpSignalsRequest request) =>
        (request.Feedback ?? []).Where(f => f is not null && f.ClosedOn > request.AsOf.AddDays(-YearDays) && f.ClosedOn <= request.AsOf);

    // ---- the facts each kind derives from the request ----------------------------------------------------------------

    private static FollowUpFacts QuoteFollowUpFacts(QuoteFact q) =>
        new(QuoteId: q.QuoteId, QuoteNo: q.QuoteNo, QuoteDate: q.QuoteDate, ValidUntil: q.ValidUntil, LastContactOn: q.LastContactOn);

    private static FollowUpFacts QuoteExpiringFacts(QuoteFact q) => new(QuoteId: q.QuoteId, QuoteNo: q.QuoteNo, ValidUntil: q.ValidUntil);

    private static FollowUpFacts OverdueFacts(OpportunityFact o) => new(OpportunityId: o.OpportunityId, ExpectedCloseDate: o.ExpectedCloseDate);

    private static FollowUpFacts IdleFacts(OpportunityFact o) => new(OpportunityId: o.OpportunityId, CreatedOn: o.CreatedOn, LastContactOn: o.LastContactOn);

    private static FollowUpFacts MeetingFacts(FollowUpSignalsRequest request) => new(LastContactOn: request.History.LastMeetingOn);

    private static FollowUpFacts SeasonalFacts(string code, DateOnly due) => new(ReminderCode: code, DueOn: due);

    /// <summary>The product group's facts, or null when the request has no such group.</summary>
    private static FollowUpFacts? GroupFacts(FollowUpSignalsRequest request, string group)
    {
        var entries = request.History.ProductGroups.Where(g => string.Equals(g.ProductGroup, group, StringComparison.Ordinal)).ToList();
        return entries.Count == 0 ? null : new FollowUpFacts(ProductGroup: group, LastInvoicedOn: entries.Max(e => e.LastInvoicedOn));
    }

    /// <summary>The owner of a quote's signals (decision 3): its opportunity's owner, else the account owner.</summary>
    private static string? QuoteOwner(FollowUpSignalsRequest request, QuoteFact quote) => quote.OpportunityOwnerId ?? request.AccountOwnerId;

    /// <summary>The ordering rhythm (decisions 6 and 7), or null when the target has none.</summary>
    private static (DateOnly Last, int Usual, FollowUpFacts Facts)? Rhythm(FollowUpSignalsRequest request)
    {
        var asOf = request.AsOf;
        var yearAgo = asOf.AddDays(-YearDays);
        var history = request.History;
        var basis = request.Settings.RhythmBasis switch
        {
            RhythmBasis.Orders => RhythmBasis.Orders,
            RhythmBasis.Invoices => RhythmBasis.Invoices,
            _ => history.OrderDates.Any(d => d > yearAgo && d <= asOf) ? RhythmBasis.Orders : RhythmBasis.Invoices,
        };
        var dates = (basis == RhythmBasis.Orders ? history.OrderDates : history.InvoiceDates)
            .Where(d => d <= asOf)
            .Distinct()
            .Order()
            .TakeLast(13)
            .ToList();
        if (dates.Count < Math.Max(2, request.Settings.RhythmMinDates) || dates[^1] <= yearAgo)
        {
            return null;
        }

        var intervals = dates.Zip(dates.Skip(1), Days).Order().ToList();
        var middle = intervals.Count / 2;
        var usual = intervals.Count % 2 == 1 ? intervals[middle] : (intervals[middle - 1] + intervals[middle] + 1) / 2;
        return (dates[^1], usual, new FollowUpFacts(LastOrderOn: dates[^1], UsualIntervalDays: usual, Basis: basis));
    }

    /// <summary>
    /// The turnover facts (decision 8): the last complete quarter against the same quarter a year earlier, or null when
    /// the earlier quarter is not above 0 (no percentage).
    /// </summary>
    private static FollowUpFacts? Turnover(FollowUpSignalsRequest request)
    {
        var last = LastCompleteQuarter(request.AsOf);
        var before = last.AddYears(-1);
        decimal Net(DateOnly quarter) => request.History.Quarters.Where(q => q.QuarterStart == quarter).Sum(q => q.Net);
        var now = Net(last);
        var earlier = Net(before);
        if (earlier <= 0m)
        {
            return null;
        }

        var drop = decimal.Round((earlier - now) / earlier * 100m, 1, MidpointRounding.AwayFromZero) + 0.0m;
        return new FollowUpFacts(QuarterStart: last, NetNow: now, NetYearBefore: earlier, DropPercent: drop);
    }

    /// <summary>The first day of the last complete calendar quarter before <paramref name="asOf"/>.</summary>
    public static DateOnly LastCompleteQuarter(DateOnly asOf) => QuarterStart(asOf).AddMonths(-3);

    /// <summary>The first day of the calendar quarter of <paramref name="date"/>.</summary>
    public static DateOnly QuarterStart(DateOnly date) => new(date.Year, ((date.Month - 1) / 3 * 3) + 1, 1);

    /// <summary>The reminder's next day on or after <paramref name="asOf"/>.</summary>
    public static DateOnly NextDue(SeasonalReminder reminder, DateOnly asOf)
    {
        var day = Math.Min(reminder.Day, DateTime.DaysInMonth(asOf.Year, reminder.Month));
        var due = new DateOnly(asOf.Year, reminder.Month, day);
        return due >= asOf ? due : new DateOnly(asOf.Year + 1, reminder.Month, Math.Min(reminder.Day, DateTime.DaysInMonth(asOf.Year + 1, reminder.Month)));
    }

    /// <summary>A seasonal signal's subject key: <c>{code}:{year}</c>.</summary>
    public static string SeasonalKey(string code, DateOnly due) => code + ":" + due.Year.ToString(CultureInfo.InvariantCulture);

    private static DateOnly Later(DateOnly date, DateOnly? other) => other is { } o && o > date ? o : date;

    private static int Days(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber;

    // ---- the check ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The slot's check (decision 11): null when every signal is about the request's target, of a known kind, with a
    /// subject of the request as its kind needs, the facts the built-in rule derives, an owner among the candidates and a
    /// score of 0 to 1000; else the first failure's text.
    /// </summary>
    public static string? Check(FollowUpSignalsRequest request, FollowUpSignalsResult result)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (result?.Signals is not { } signals)
        {
            return "The result has no signals list.";
        }

        var owners = new HashSet<string>(StringComparer.Ordinal);
        if (request.AccountOwnerId is { } account)
        {
            owners.Add(account);
        }

        owners.UnionWith(request.Quotes.Select(q => q.OpportunityOwnerId).OfType<string>());
        owners.UnionWith(request.Opportunities.Select(o => o.OwnerId).OfType<string>());

        var keys = new HashSet<(FollowUpKind, Guid?, string?)>();
        for (var i = 0; i < signals.Count; i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"Signal {i}");
            var signal = signals[i];
            if (signal is null)
            {
                return at + " is empty.";
            }

            if (signal.Target != request.Target)
            {
                return at + " is about another target than the request's.";
            }

            if (!Enum.IsDefined(signal.Kind))
            {
                return at + " has an unknown kind.";
            }

            if (signal.Target.Kind == TargetKind.Contact && !IsOpportunityKind(signal.Kind))
            {
                return at + " is of a kind a contact does not have.";
            }

            if (signal.Score is < 0 or > 1000)
            {
                return at + " has a score outside 0 to 1000.";
            }

            if (signal.OwnerId is { } owner && !owners.Contains(owner))
            {
                return at + " names an owner who is not one of the request's owners.";
            }

            if (!keys.Add((signal.Kind, signal.SubjectId, signal.SubjectKey)))
            {
                return at + " repeats another signal's kind and subject.";
            }

            var derived = DerivedFacts(request, signal.Kind, signal.SubjectId, signal.SubjectKey, out var failure);
            if (derived is null)
            {
                return at + " " + failure;
            }

            if (signal.Facts != derived)
            {
                return at + " has facts that differ from the request's.";
            }
        }

        return null;
    }

    /// <summary>
    /// The facts the built-in rule derives for a signal of <paramref name="kind"/> about the subject, or null with the
    /// reason when the subject is missing, extra or not of the request.
    /// </summary>
    public static FollowUpFacts? DerivedFacts(FollowUpSignalsRequest request, FollowUpKind kind, Guid? subjectId, string? subjectKey, out string failure)
    {
        failure = "";
        var form = Subject(kind);
        if ((form == SubjectForm.Id) != (subjectId is not null) || (form == SubjectForm.Key) != (subjectKey is not null))
        {
            failure = "has a subject its kind does not take, or lacks one.";
            return null;
        }

        switch (kind)
        {
            case FollowUpKind.QuoteFollowUp or FollowUpKind.QuoteExpiring:
                if (request.Quotes.FirstOrDefault(q => q.QuoteId == subjectId) is not { } quote)
                {
                    failure = "names a quote that is not the request's.";
                    return null;
                }

                return kind == FollowUpKind.QuoteFollowUp ? QuoteFollowUpFacts(quote) : QuoteExpiringFacts(quote);

            case FollowUpKind.OpportunityOverdue or FollowUpKind.OpportunityIdle:
                if (request.Opportunities.FirstOrDefault(o => o.OpportunityId == subjectId) is not { } opportunity)
                {
                    failure = "names an opportunity that is not the request's.";
                    return null;
                }

                return kind == FollowUpKind.OpportunityOverdue ? OverdueFacts(opportunity) : IdleFacts(opportunity);

            case FollowUpKind.OrderRhythm:
                if (Rhythm(request) is not { } rhythm)
                {
                    failure = "is an ordering rhythm the request's dates do not have.";
                    return null;
                }

                return rhythm.Facts;

            case FollowUpKind.TurnoverDrop:
                if (Turnover(request) is not { } turnover)
                {
                    failure = "is a turnover change without an earlier quarter above 0.";
                    return null;
                }

                return turnover;

            case FollowUpKind.ProductGroupLost:
                if (GroupFacts(request, subjectKey!) is not { } group)
                {
                    failure = "names a product group the request's history does not have.";
                    return null;
                }

                return group;

            case FollowUpKind.KeyCustomerNoMeeting:
                return MeetingFacts(request);

            case FollowUpKind.Seasonal:
                var colon = subjectKey!.LastIndexOf(':');
                var code = colon > 0 ? subjectKey[..colon] : "";
                if ((request.Settings.Seasonal ?? []).FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.Ordinal)) is not { } reminder)
                {
                    failure = "names a seasonal reminder that is not in the settings.";
                    return null;
                }

                var due = NextDue(reminder, request.AsOf);
                if (!string.Equals(subjectKey, SeasonalKey(code, due), StringComparison.Ordinal))
                {
                    failure = "names another year than the reminder's next day.";
                    return null;
                }

                return SeasonalFacts(code, due);

            default:
                failure = "has an unknown kind.";
                return null;
        }
    }
}

/// <summary>What a kind's subject is.</summary>
internal enum SubjectForm
{
    /// <summary>No subject.</summary>
    None,

    /// <summary>A quote or an opportunity id (<c>subjectId</c>).</summary>
    Id,

    /// <summary>A product posting group or <c>{code}:{year}</c> (<c>subjectKey</c>).</summary>
    Key,
}
