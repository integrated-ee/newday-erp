using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// <c>follow-up.record</c> (docs/specs/sales-assistant.md section 5, decisions 12, 13 and 16): checks the day's signals
/// against the books, ignores the ones people's feedback mutes (with a warning), opens, refreshes and resolves follow-ups,
/// and keeps the key, open-set and last-run records. Pure: nothing changes when nothing differs.
/// </summary>
internal static partial class RecordHandler
{
    /// <summary>The most signals one record carries.</summary>
    public const int MaxSignals = 5000;

    /// <summary>The feedback window: closes in the 365 days up to the day.</summary>
    public const int WindowDays = 365;

    /// <summary>The not-relevant closes of a kind that mute it for a target.</summary>
    public const int MuteAfter = 3;

    public static Decision Record(RecordFollowUps c, IReadContext reads)
    {
        var context = reads.Context;
        var company = context.Company;
        var settings = reads.Get<FollowUpSettings>(SalesAssistantStreams.Settings(company));
        if (settings is not { Enabled: true })
        {
            return Decision.Refuse(new TypedError(
                FollowUpErrors.Disabled,
                "The sales assistant is off for this company.",
                rule: "feature-enabled",
                suggestion: new SuggestedCommand("follow-up.set-settings", "Turn the sales assistant on in its settings.")));
        }

        var errors = new List<TypedError>();
        var signals = c.Signals ?? [];
        if (signals.Count > MaxSignals)
        {
            return Decision.Refuse(new TypedError(
                FollowUpErrors.TooManySignals,
                FormattableString.Invariant($"A record carries at most {MaxSignals} signals."),
                "signals",
                "max-signals",
                args: ErrorArgs.Of(("max", MaxSignals.ToString(CultureInfo.InvariantCulture)))));
        }

        if (string.IsNullOrWhiteSpace(c.Source))
        {
            errors.Add(new TypedError(FollowUpErrors.SourceRequired, "A record names its source.", "source", "source-required"));
        }
        else if (!string.Equals(c.Source, settings.RecordSource, StringComparison.Ordinal))
        {
            errors.Add(new TypedError(
                FollowUpErrors.SourceNotConfigured,
                "The company does not take its follow-ups from this source.",
                "source",
                "record-source",
                new SuggestedCommand("follow-up.set-settings", "Set the record source in the sales assistant settings.")));
        }

        if (c.ExternalRef is { } externalRef && !ExternalRefPattern().IsMatch(externalRef))
        {
            errors.Add(new TypedError(FollowUpErrors.ExternalRefInvalid, "The external reference is 1 to 200 of A-Z a-z 0-9 . _ : -.", "externalRef", "external-ref-label"));
        }

        var runStream = SalesAssistantStreams.Run(company);
        var run = reads.Get<FollowUpRunState>(runStream);
        if (run is not null && c.AsOf < run.AsOf)
        {
            errors.Add(new TypedError(
                FollowUpErrors.AsOfBeforeLast,
                $"The day is before the last recorded day {ErrorArgs.Date(run.AsOf)}.",
                "asOf",
                "as-of-not-before-last",
                args: ErrorArgs.Of(("last", ErrorArgs.Date(run.AsOf)))));
        }

        if (c.On is { } on && c.AsOf > on.AddDays(1))
        {
            errors.Add(new TypedError(FollowUpErrors.AsOfInFuture, "The day is more than one day ahead.", "asOf", "as-of-at-most-one-day-ahead"));
        }

        var keys = new HashSet<Guid>();
        var keyIds = new Guid[signals.Count];
        for (var i = 0; i < signals.Count; i++)
        {
            var at = FormattableString.Invariant($"signals[{i}]");
            var signal = signals[i];
            if (signal?.Target is null || signal.Facts is null)
            {
                errors.Add(new TypedError(FollowUpErrors.FactsInvalid, "A signal needs a target and facts.", at, "signal-complete"));
                continue;
            }

            var before = errors.Count;
            CheckSignal(signal, at, settings, reads, errors);
            if (errors.Count > before)
            {
                continue;
            }

            keyIds[i] = SalesAssistantStreams.KeyId(context.Tenant, company, signal.Target, signal.Kind, signal.SubjectId, signal.SubjectKey);
            if (!keys.Add(keyIds[i]))
            {
                errors.Add(new TypedError(FollowUpErrors.DuplicateSignal, "Two signals have the same target, kind and subject.", at, "one-signal-per-key"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Apply(c, signals, keyIds, settings, run, reads);
    }

    /// <summary>Opens, refreshes and resolves; the signals are valid.</summary>
    private static Decision Apply(RecordFollowUps c, IReadOnlyList<FollowUpSignal> signals, Guid[] keyIds, FollowUpSettings settings, FollowUpRunState? run, IReadContext reads)
    {
        var context = reads.Context;
        var company = context.Company;
        var asOf = c.AsOf;
        var decision = Decision.None;
        var records = new Bookkeeping(reads);
        var recorded = new HashSet<Guid>();
        var muted = 0;

        for (var i = 0; i < signals.Count; i++)
        {
            var signal = signals[i];
            var keyId = keyIds[i];
            var key = records.Key(keyId);
            if (Muted(key, signal, asOf, settings, reads))
            {
                muted++;
                continue;
            }

            recorded.Add(keyId);
            if (key?.OpenId is { } openId)
            {
                var state = reads.Get<FollowUpState>(SalesAssistantStreams.FollowUp(company, openId));
                if (state is not null && Differs(state, signal))
                {
                    decision = decision.AndEmit(SalesAssistantStreams.FollowUp(company, openId), new FollowUpRefreshed(openId, asOf, signal.OwnerId, signal.Score, signal.Facts));
                }

                continue;
            }

            var episode = (key?.Episodes ?? 0) + 1;
            var id = SalesAssistantStreams.FollowUpId(context.Tenant, company, keyId, episode);
            decision = decision.AndEmit(
                SalesAssistantStreams.FollowUp(company, id),
                new FollowUpOpened(id, keyId, signal.Target, signal.Kind, signal.SubjectId, signal.SubjectKey, signal.OwnerId, asOf, signal.Score, signal.Facts, c.Source));
            records.SetKey(keyId, new FollowUpKeyState(id, id, episode, null, null));
            records.AddOpen(keyId, id);
        }

        // A record covers the whole company: every open follow-up whose key it does not name is resolved.
        foreach (var bucket in SalesAssistantStreams.Buckets)
        {
            foreach (var entry in records.OpenIn(bucket).ToList())
            {
                if (recorded.Contains(entry.KeyId))
                {
                    continue;
                }

                decision = decision.AndEmit(SalesAssistantStreams.FollowUp(company, entry.FollowUpId), new FollowUpResolved(entry.FollowUpId, asOf));
                if (records.Key(entry.KeyId) is { } key && key.OpenId == entry.FollowUpId)
                {
                    records.SetKey(entry.KeyId, key with { OpenId = null });
                }

                records.RemoveOpen(entry.KeyId, entry.FollowUpId);
            }
        }

        decision = records.SaveChanged(decision);
        var nextRun = new FollowUpRunState(asOf, c.Source, c.ExternalRef);
        if (run != nextRun)
        {
            decision = decision.AndSave(SalesAssistantStreams.Run(company), nextRun);
        }

        if (muted > 0)
        {
            decision = decision.AndWarn(new TypedError(
                FollowUpErrors.MutedIgnored,
                FormattableString.Invariant($"{muted} signals were ignored: people's feedback mutes them."),
                rule: "feedback-mutes",
                args: ErrorArgs.Of(("count", muted.ToString(CultureInfo.InvariantCulture)))));
        }

        return decision;
    }

    /// <summary>
    /// True when people's feedback keeps the signal away (decision 13), for every source: done for its key while
    /// <c>asOf</c> &lt; the day + <c>doneCooldownDays</c>; not relevant for it while <c>asOf</c> &lt; the day +
    /// <c>dismissDays</c>; or three not-relevant closes of its kind for its target in the window.
    /// </summary>
    private static bool Muted(FollowUpKeyState? key, FollowUpSignal signal, DateOnly asOf, FollowUpSettings settings, IReadContext reads) =>
        IsMuted(key, reads.Get<FollowUpFeedbackState>(SalesAssistantStreams.Feedback(reads.Context.Company, signal.Target.Id, signal.Kind)), asOf, settings);

    /// <summary>The mute of decision 13 over the key and feedback records: what the record and the preview both apply.</summary>
    public static bool IsMuted(FollowUpKeyState? key, FollowUpFeedbackState? feedback, DateOnly asOf, FollowUpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (key?.LastDoneOn is { } done && asOf < done.AddDays(settings.DoneCooldownDays))
        {
            return true;
        }

        if (key?.LastDismissedOn is { } dismissed && asOf < dismissed.AddDays(settings.DismissDays))
        {
            return true;
        }

        return (feedback?.Dismissals ?? []).Count(d => d.DismissedOn > asOf.AddDays(-WindowDays) && d.DismissedOn <= asOf) >= MuteAfter;
    }

    /// <summary>True when the open follow-up differs from the signal in owner, score or facts (a refresh).</summary>
    public static bool Differs(FollowUpState state, FollowUpSignal signal) =>
        state.OwnerId != signal.OwnerId || state.Score != signal.Score || state.Facts != signal.Facts;

    /// <summary>The checks of one signal (SA49): target, subject, score, owner and facts against the books.</summary>
    private static void CheckSignal(FollowUpSignal signal, string at, FollowUpSettings settings, IReadContext reads, List<TypedError> errors)
    {
        var company = reads.Context.Company;
        if (!Enum.IsDefined(signal.Kind) || !Enum.IsDefined(signal.Target.Kind))
        {
            errors.Add(new TypedError(FollowUpErrors.FactsInvalid, "The signal's kind is not known.", at + ".kind", "kind-known"));
            return;
        }

        if (signal.Target.Kind == TargetKind.Customer)
        {
            if (reads.Get<CustomerState>(SalesStreams.Customer(company, signal.Target.Id)) is null)
            {
                errors.Add(new TypedError(SalesErrors.CustomerNotFound, $"Customer {signal.Target.Id:D} does not exist.", at + ".target.id", "customer-exists"));
            }
        }
        else
        {
            if (reads.Get<ContactState>(CrmStreams.Contact(company, signal.Target.Id)) is null)
            {
                errors.Add(new TypedError(CrmErrors.ContactNotFound, $"Contact {signal.Target.Id:D} does not exist.", at + ".target.id", "contact-exists"));
            }

            if (!SignalRules.IsOpportunityKind(signal.Kind))
            {
                errors.Add(new TypedError(FollowUpErrors.TargetInvalid, "This kind of signal is not about a contact.", at + ".target.kind", "contact-opportunity-kinds"));
            }
        }

        var beforeSubject = errors.Count;
        CheckSubject(signal, at, settings, reads, errors, out var quoteNo);
        var subjectRefused = errors.Count > beforeSubject;

        if (signal.Score is < 0 or > 1000)
        {
            errors.Add(new TypedError(FollowUpErrors.ScoreInvalid, "A score is 0 to 1000.", at + ".score", "score-0-1000"));
        }

        if (signal.OwnerId is { } owner && !AccountHandlers.IsMember(owner, reads))
        {
            errors.Add(AccountHandlers.OwnerNotMember(FollowUpErrors.OwnerNotMember, at + ".ownerId"));
        }

        if (!FactsFit(signal, quoteNo, subjectRefused))
        {
            errors.Add(new TypedError(FollowUpErrors.FactsInvalid, "The signal's facts do not fit its kind or the books.", at + ".facts", "facts-of-kind"));
        }
    }

    /// <summary>The subject's checks: present or absent as the kind needs, of the books, and a code without line breaks.</summary>
    private static void CheckSubject(FollowUpSignal signal, string at, FollowUpSettings settings, IReadContext reads, List<TypedError> errors, out string? quoteNo)
    {
        quoteNo = null;
        var company = reads.Context.Company;
        TypedError Invalid(string member, string message) => new(FollowUpErrors.SubjectInvalid, message, at + "." + member, "subject-of-kind");

        var form = SignalRules.Subject(signal.Kind);
        if (form != SubjectForm.Id && signal.SubjectId is not null)
        {
            errors.Add(Invalid("subjectId", "This kind of signal has no subject id."));
        }

        if (form != SubjectForm.Key && signal.SubjectKey is not null)
        {
            errors.Add(Invalid("subjectKey", "This kind of signal has no subject key."));
        }

        switch (form)
        {
            case SubjectForm.Id when signal.SubjectId is not { } subject:
                errors.Add(Invalid("subjectId", "This kind of signal needs a subject id."));
                break;
            case SubjectForm.Id when signal.Kind is FollowUpKind.QuoteFollowUp or FollowUpKind.QuoteExpiring:
                var quote = reads.Get<SalesQuoteState>(CrmStreams.Quote(company, signal.SubjectId!.Value));
                if (quote is null || signal.Target.Kind != TargetKind.Customer || quote.CustomerId != signal.Target.Id)
                {
                    errors.Add(Invalid("subjectId", "The quote does not exist or is not the customer's."));
                }
                else if (quote.Status != QuoteStatus.Sent || quote.No is null)
                {
                    // Both quote kinds are about a sent quote (spec "Kinds"); a draft has no number to check the facts against.
                    errors.Add(Invalid("subjectId", "The quote is not sent."));
                }
                else
                {
                    quoteNo = quote.No;
                }

                break;
            case SubjectForm.Id:
                var opportunity = reads.Get<OpportunityState>(CrmStreams.Opportunity(company, signal.SubjectId!.Value));
                if (opportunity is null)
                {
                    errors.Add(Invalid("subjectId", "The opportunity does not exist."));
                }
                else if (Targets.OfContact(opportunity.ContactId, id => reads.Get<ContactState>(CrmStreams.Contact(company, id))) != signal.Target)
                {
                    // The opportunity's contact maps to the signal's target, as the provider derives it (decision 10).
                    errors.Add(Invalid("subjectId", "The opportunity is not the target's."));
                }

                break;
            case SubjectForm.Key when string.IsNullOrEmpty(signal.SubjectKey) || !CodePattern().IsMatch(signal.SubjectKey):
                errors.Add(Invalid("subjectKey", "The subject key is a code without spaces or line breaks."));
                break;
            case SubjectForm.Key when signal.Kind == FollowUpKind.ProductGroupLost:
                if (reads.Get<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(company, signal.SubjectKey!)) is null)
                {
                    errors.Add(Invalid("subjectKey", "The product posting group does not exist."));
                }

                break;
            case SubjectForm.Key:
                if (!SeasonalKey(signal.SubjectKey!, settings, out _, out _))
                {
                    errors.Add(Invalid("subjectKey", "The subject key is not '{reminder code}:{year}' of a reminder in the settings."));
                }

                break;
        }
    }

    /// <summary>True when the key is <c>{code}:{year}</c> of a reminder in the settings.</summary>
    private static bool SeasonalKey(string subjectKey, FollowUpSettings settings, out string code, out int year)
    {
        var colon = subjectKey.LastIndexOf(':');
        code = colon > 0 ? subjectKey[..colon] : "";
        year = 0;
        var reminderCode = code;
        return colon > 0
            && int.TryParse(subjectKey[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out year)
            && year is >= 1 and <= 9999
            && (settings.Seasonal ?? []).Any(r => string.Equals(r.Code, reminderCode, StringComparison.Ordinal));
    }

    /// <summary>
    /// True when only the kind's facts members are filled (spec "Kinds"), its ids are the subject's, and its text facts are
    /// the books' values (decision 16): the quote's number, the group's code, the reminder's code and year.
    /// </summary>
    private static bool FactsFit(FollowUpSignal signal, string? quoteNo, bool subjectRefused)
    {
        var f = signal.Facts;
        var allowed = Allowed(signal.Kind);
        var filled = new (string Name, bool Set)[]
        {
            (nameof(f.QuoteId), f.QuoteId is not null), (nameof(f.QuoteNo), f.QuoteNo is not null), (nameof(f.QuoteDate), f.QuoteDate is not null),
            (nameof(f.ValidUntil), f.ValidUntil is not null), (nameof(f.LastContactOn), f.LastContactOn is not null), (nameof(f.OpportunityId), f.OpportunityId is not null),
            (nameof(f.ExpectedCloseDate), f.ExpectedCloseDate is not null), (nameof(f.CreatedOn), f.CreatedOn is not null), (nameof(f.LastOrderOn), f.LastOrderOn is not null),
            (nameof(f.UsualIntervalDays), f.UsualIntervalDays is not null), (nameof(f.Basis), f.Basis is not null), (nameof(f.QuarterStart), f.QuarterStart is not null),
            (nameof(f.NetNow), f.NetNow is not null), (nameof(f.NetYearBefore), f.NetYearBefore is not null), (nameof(f.DropPercent), f.DropPercent is not null),
            (nameof(f.ProductGroup), f.ProductGroup is not null), (nameof(f.LastInvoicedOn), f.LastInvoicedOn is not null), (nameof(f.ReminderCode), f.ReminderCode is not null),
            (nameof(f.DueOn), f.DueOn is not null),
        };
        if (filled.Any(m => m.Set && !allowed.Contains(m.Name)))
        {
            return false;
        }

        switch (signal.Kind)
        {
            case FollowUpKind.QuoteFollowUp or FollowUpKind.QuoteExpiring:
                // A refused subject is reported once, as subject-invalid; otherwise the number is the sent quote's.
                return f.QuoteId == signal.SubjectId && (subjectRefused || (quoteNo is not null && string.Equals(f.QuoteNo, quoteNo, StringComparison.Ordinal)));
            case FollowUpKind.OpportunityOverdue or FollowUpKind.OpportunityIdle:
                return f.OpportunityId == signal.SubjectId;
            case FollowUpKind.OrderRhythm:
                return f.Basis is null or RhythmBasis.Orders or RhythmBasis.Invoices && f.UsualIntervalDays is null or >= 0;
            case FollowUpKind.ProductGroupLost:
                return string.Equals(f.ProductGroup, signal.SubjectKey, StringComparison.Ordinal);
            case FollowUpKind.Seasonal:
                var colon = signal.SubjectKey?.LastIndexOf(':') ?? -1;
                return colon > 0
                    && string.Equals(f.ReminderCode, signal.SubjectKey![..colon], StringComparison.Ordinal)
                    && (f.DueOn is null || string.Equals(f.DueOn.Value.Year.ToString(CultureInfo.InvariantCulture), signal.SubjectKey[(colon + 1)..], StringComparison.Ordinal));
            default:
                return true;
        }
    }

    /// <summary>The facts members a kind fills (spec "Kinds").</summary>
    private static HashSet<string> Allowed(FollowUpKind kind) => kind switch
    {
        FollowUpKind.QuoteFollowUp => ["QuoteId", "QuoteNo", "QuoteDate", "ValidUntil", "LastContactOn"],
        FollowUpKind.QuoteExpiring => ["QuoteId", "QuoteNo", "ValidUntil"],
        FollowUpKind.OpportunityOverdue => ["OpportunityId", "ExpectedCloseDate"],
        FollowUpKind.OpportunityIdle => ["OpportunityId", "CreatedOn", "LastContactOn"],
        FollowUpKind.OrderRhythm => ["LastOrderOn", "UsualIntervalDays", "Basis"],
        FollowUpKind.TurnoverDrop => ["QuarterStart", "NetNow", "NetYearBefore", "DropPercent"],
        FollowUpKind.ProductGroupLost => ["ProductGroup", "LastInvoicedOn"],
        FollowUpKind.KeyCustomerNoMeeting => ["LastContactOn"],
        FollowUpKind.Seasonal => ["ReminderCode", "DueOn"],
        _ => [],
    };

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex ExternalRefPattern();

    /// <summary>A subject key: a product posting group code or <c>{code}:{year}</c>, no spaces or line breaks.</summary>
    [GeneratedRegex("^[A-Za-z0-9._:-]{1,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}

/// <summary>
/// The key and open-set records one command reads and changes: each read once, changed in memory and saved once at the
/// end, and only when it differs from what was read.
/// </summary>
/// <param name="reads">The command's reads.</param>
internal sealed class Bookkeeping(IReadContext reads)
{
    private readonly CompanyId _company = reads.Context.Company;
    private readonly Dictionary<Guid, (FollowUpKeyState? Read, FollowUpKeyState? Now)> _keys = [];
    private readonly Dictionary<char, (OpenFollowUpsState? Read, List<OpenEntry> Now)> _open = [];
    private readonly Dictionary<(Guid, FollowUpKind), (FollowUpFeedbackState? Read, List<DismissalEntry> Now)> _feedback = [];

    /// <summary>The key's record as this command has it.</summary>
    public FollowUpKeyState? Key(Guid keyId)
    {
        if (!_keys.TryGetValue(keyId, out var key))
        {
            var read = reads.Get<FollowUpKeyState>(SalesAssistantStreams.Key(_company, keyId));
            _keys[keyId] = key = (read, read);
        }

        return key.Now;
    }

    /// <summary>Changes the key's record.</summary>
    public void SetKey(Guid keyId, FollowUpKeyState state)
    {
        _ = Key(keyId);
        _keys[keyId] = (_keys[keyId].Read, state);
    }

    /// <summary>The open entries of a bucket as this command has them.</summary>
    public IReadOnlyList<OpenEntry> OpenIn(char bucket) => Bucket(bucket);

    /// <summary>Adds an open entry.</summary>
    public void AddOpen(Guid keyId, Guid followUpId)
    {
        var entries = Bucket(SalesAssistantStreams.Bucket(keyId));
        entries.RemoveAll(e => e.KeyId == keyId);
        entries.Add(new OpenEntry(keyId, followUpId));
    }

    /// <summary>Removes an open entry.</summary>
    public void RemoveOpen(Guid keyId, Guid followUpId) => Bucket(SalesAssistantStreams.Bucket(keyId)).RemoveAll(e => e.KeyId == keyId && e.FollowUpId == followUpId);

    /// <summary>The dismissals of a target and kind as this command has them.</summary>
    public List<DismissalEntry> Dismissals(Guid targetId, FollowUpKind kind)
    {
        if (!_feedback.TryGetValue((targetId, kind), out var feedback))
        {
            var read = reads.Get<FollowUpFeedbackState>(SalesAssistantStreams.Feedback(_company, targetId, kind));
            _feedback[(targetId, kind)] = feedback = (read, [.. read?.Dismissals ?? []]);
        }

        return feedback.Now;
    }

    /// <summary>Adds the saves of every record this command changed, in a fixed order.</summary>
    public Decision SaveChanged(Decision decision)
    {
        foreach (var (keyId, key) in _keys.OrderBy(k => k.Key.ToString("D"), StringComparer.Ordinal))
        {
            if (key.Now is not null && key.Now != key.Read)
            {
                decision = decision.AndSave(SalesAssistantStreams.Key(_company, keyId), key.Now);
            }
        }

        foreach (var (bucket, open) in _open.OrderBy(o => o.Key))
        {
            if (!(open.Read?.Open ?? []).SequenceEqual(open.Now))
            {
                decision = decision.AndSave(SalesAssistantStreams.OpenBucket(_company, bucket), new OpenFollowUpsState([.. open.Now]));
            }
        }

        foreach (var ((target, kind), feedback) in _feedback.OrderBy(f => f.Key.Item1.ToString("D"), StringComparer.Ordinal).ThenBy(f => f.Key.Item2))
        {
            if (!(feedback.Read?.Dismissals ?? []).SequenceEqual(feedback.Now))
            {
                decision = decision.AndSave(SalesAssistantStreams.Feedback(_company, target, kind), new FollowUpFeedbackState([.. feedback.Now]));
            }
        }

        return decision;
    }

    private List<OpenEntry> Bucket(char bucket)
    {
        if (!_open.TryGetValue(bucket, out var open))
        {
            var read = reads.Get<OpenFollowUpsState>(SalesAssistantStreams.OpenBucket(_company, bucket));
            _open[bucket] = open = (read, [.. read?.Open ?? []]);
        }

        return open.Now;
    }
}
