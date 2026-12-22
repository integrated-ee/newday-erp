using System.Globalization;
using System.Text.Json.Nodes;

namespace NewDay.Kernel;

/// <summary>
/// Personal data in a stored provenance (spec docs/specs/provenance-and-activity-log.md sections 6 and 7, #51): the reason
/// and every source label are free text that may name a person, so they are sealed for each subject the step names (the
/// subject streams its read set reads, PD13) and seals data of, with the key kind of that data (a step that seals only
/// master data seals its reason with the master key), one subject after another (ordered by kind, then id, ordinal), so
/// erasing any of them makes the text unreadable. No key is created and no key fetched for a reason alone. A step that
/// seals nothing of anyone keeps its texts as written (unattributed). Kinds, ids and hashes are never personal data.
/// </summary>
public static class ProvenanceSealing
{
    // stub for tests (#811): docs/specs/provenance-shared-key.md "Public surface". The old Seal and Open with
    // Func<PersonalText, string?> go when the implementation lands.

    /// <summary>
    /// The provenance with each text (reason, every label) sealed once for everybody in <paramref name="seals"/>: calls
    /// <paramref name="seal"/> once per text, not for an <c>[erased]</c> one, and not at all without seals.
    /// </summary>
    /// <param name="provenance">The provenance as given.</param>
    /// <param name="seals">The people and key kinds, in sealing order.</param>
    /// <param name="seal">Seals one text for its whole list.</param>
    public static Provenance Seal(Provenance provenance, IReadOnlyList<ProvenanceSeal> seals, Func<SharedPersonalText, string> seal) =>
        throw new NotImplementedException("stub for tests (#811)");

    /// <summary>
    /// The provenance as an ordinary read shows it: calls <paramref name="open"/> once per text that has a sealed form, at
    /// most; a text that still has one after it, or has no candidates, is <c>[erased]</c>.
    /// </summary>
    /// <param name="provenance">The provenance as stored.</param>
    /// <param name="candidates">The people it may be sealed for, in sealing order.</param>
    /// <param name="open">Opens one text with the candidates.</param>
    public static Provenance Open(Provenance provenance, IReadOnlyList<PersonalDataSubject> candidates, Func<SharedPersonalText, string> open) =>
        throw new NotImplementedException("stub for tests (#811)");

    /// <summary>The provenance with every reason or label that has a sealed form replaced by <c>[erased]</c> (decision 3).</summary>
    /// <param name="provenance">The provenance as given.</param>
    public static Provenance WithoutSealedForms(Provenance provenance) =>
        throw new NotImplementedException("stub for tests (#811)");

    /// <summary>The member path of the reason, bound as associated data.</summary>
    public const string ReasonPath = "provenance.reason";

    /// <summary>The subjects an audit record's step named, in sealing order: the candidates its sealed texts are opened with.</summary>
    /// <param name="reads">The audit record's reads.</param>
    public static IReadOnlyList<PersonalDataSubject> Subjects(IEnumerable<AuditRead> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return Order(reads
            .Where(r => r.Kind == AuditReadKind.Version && r.Stream.Category == PersonalDataStreams.SubjectCategory)
            .Select(r => PersonalDataLedgers.SubjectOf(r.Stream))
            .OfType<PersonalDataSubject>());
    }

    /// <summary>The member path of a source's label, bound as associated data.</summary>
    /// <param name="index">The source's index.</param>
    public static string LabelPath(int index) => string.Create(CultureInfo.InvariantCulture, $"provenance.sources[{index}].label");

    /// <summary>
    /// What a step's provenance is sealed for: each subject it names (its read set) whose data it seals (its command, events
    /// and records), with the document key when it seals document data of the subject, else the master key; an approval
    /// request's own list. In sealing order.
    /// </summary>
    /// <param name="step">The step.</param>
    public static IReadOnlyList<ProvenanceSeal> SealsOf(StepResult step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Command is RequestApproval request ? request.ProvenanceSealedFor ?? [] : SealsOf([step]);
    }

    /// <summary>What the provenance of several steps (a proposal waiting for approval) is sealed for, as <see cref="SealsOf(StepResult)"/>.</summary>
    /// <param name="steps">The steps.</param>
    public static IReadOnlyList<ProvenanceSeal> SealsOf(IEnumerable<StepResult> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var list = steps.ToArray();
        var named = PersonalDataLedgers.Named(list.SelectMany(s => s.Reads)).ToHashSet();
        var kinds = new Dictionary<PersonalDataSubject, PersonalDataKeyKind>();
        foreach (var text in list.SelectMany(s => PersonalDataInventory.Texts(s.Command)
                     .Concat(s.Events.SelectMany(e => PersonalDataInventory.Texts(e.Event)))
                     .Concat(s.Records.SelectMany(r => PersonalDataInventory.Texts(r.State)))))
        {
            if (named.Contains(text.Subject) && (!kinds.TryGetValue(text.Subject, out var kind) || kind == PersonalDataKeyKind.Master))
            {
                kinds[text.Subject] = text.Key;
            }
        }

        // A subject a journal line names as its party: the posting is document data with retention, so the reason is
        // sealed with the subject's document key, even when the step seals no text of it (the one key a reason alone may
        // create, review of #368).
        foreach (var party in list.SelectMany(s => s.JournalEntries).SelectMany(e => e.Lines).Select(l => PersonalDataLedgers.SubjectOf(l.Party)).OfType<PersonalDataSubject>())
        {
            if (named.Contains(party))
            {
                kinds[party] = PersonalDataKeyKind.Document;
            }
        }

        return [.. Order(kinds.Keys).Select(s => new ProvenanceSeal(s.ToString(), kinds[s]))];
    }

    /// <summary>
    /// The provenance with its reason and labels sealed for each subject in turn; unchanged when there is none or no text.
    /// <paramref name="seal"/> seals one text with one subject's key (the placeholder when it cannot).
    /// </summary>
    /// <param name="provenance">The provenance as given.</param>
    /// <param name="seals">The subjects and key kinds, in sealing order.</param>
    /// <param name="seal">Seals one text.</param>
    public static Provenance Seal(Provenance provenance, IReadOnlyList<ProvenanceSeal> seals, Func<PersonalText, string?> seal)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentNullException.ThrowIfNull(seals);
        ArgumentNullException.ThrowIfNull(seal);
        var texts = Texts(seals);
        return texts.Count == 0 ? provenance : Map(provenance, (path, text) => Chain(texts, path, text, seal));
    }

    /// <summary>
    /// The provenance as an ordinary read shows it: each sealed layer opened by the subject it was sealed for, tried in
    /// reverse sealing order among <paramref name="candidates"/> (a candidate it was not sealed for is skipped); the
    /// placeholder as soon as a layer cannot be opened (an erased or restricted subject). A text that is not sealed is kept.
    /// </summary>
    /// <param name="provenance">The provenance as stored.</param>
    /// <param name="candidates">The subjects it may be sealed for, in sealing order.</param>
    /// <param name="open">Opens one layer for one subject: the text, the placeholder, or null when it was not sealed for that subject.</param>
    public static Provenance Open(Provenance provenance, IReadOnlyList<PersonalDataSubject> candidates, Func<PersonalText, string?> open)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(open);
        return Map(provenance, (path, text) =>
        {
            // One layer per subject at most: each layer opens only with the subject it was sealed for. A layer none of the
            // candidates opens (its key shredded, or a subject no longer named) reads as the placeholder, never as
            // ciphertext.
            for (var layer = 0; layer <= candidates.Count && PersonalDataCipher.SealedWith(text) is { } kind; layer++)
            {
                string? opened = null;
                foreach (var candidate in candidates)
                {
                    if (open(new PersonalText(candidate, kind, path, text)) is { } result)
                    {
                        opened = result;
                        break;
                    }
                }

                if (opened is null || opened == ErasedPersonalData.Placeholder)
                {
                    return ErasedPersonalData.Placeholder;
                }

                text = opened;
            }

            return PersonalDataCipher.SealedWith(text) is null ? text : ErasedPersonalData.Placeholder;
        });
    }

    /// <summary>
    /// The provenance as an ordinary read shows it in a kernel that keeps texts in plaintext and hides them on read: the
    /// placeholder when any subject's text would be hidden (<paramref name="hide"/> answers the placeholder).
    /// </summary>
    /// <param name="provenance">The provenance as stored.</param>
    /// <param name="seals">What it is sealed for, as <see cref="SealsOf(StepResult)"/> gives it (the same set the PostgreSQL kernel seals with).</param>
    /// <param name="hide">The replacement of one text, or null to keep it.</param>
    public static Provenance Hide(Provenance provenance, IReadOnlyList<ProvenanceSeal> seals, Func<PersonalText, string?> hide)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentNullException.ThrowIfNull(seals);
        ArgumentNullException.ThrowIfNull(hide);
        var texts = Texts(seals);
        return texts.Count == 0 ? provenance : Map(provenance, (path, text) =>
            texts.Any(s => hide(new PersonalText(s.Subject, s.Key, path, text)) == ErasedPersonalData.Placeholder)
                ? ErasedPersonalData.Placeholder
                : text);
    }

    /// <summary>
    /// Walks the provenance of a stored <see cref="IProvenanceCarrier"/> (its JSON) for <see cref="PersonalDataInventory"/>:
    /// each text goes through <paramref name="replace"/> once per subject it is sealed for, in sealing order when it is
    /// plaintext (sealing, hiding, masking) and in reverse order when it is sealed (opening). True when anything changed.
    /// </summary>
    /// <param name="node">The carrier's JSON object.</param>
    /// <param name="replace">The replacement of one text (null: kept).</param>
    internal static bool WalkCarrier(JsonObject node, Func<PersonalText, string?> replace)
    {
        if (node["provenance"] is not JsonObject provenance || node["provenanceSealedFor"] is not JsonArray seals || seals.Count == 0)
        {
            return false;
        }

        var texts = new List<(PersonalDataSubject Subject, PersonalDataKeyKind Key)>();
        foreach (var seal in seals.OfType<JsonObject>())
        {
            if (PersonalDataLedgers.Parse(seal["subject"]?.GetValue<string>()) is { } subject)
            {
                texts.Add((subject, string.Equals(seal["key"]?.GetValue<string>(), "master", StringComparison.Ordinal) ? PersonalDataKeyKind.Master : PersonalDataKeyKind.Document));
            }
        }

        if (texts.Count == 0)
        {
            return false;
        }

        var changed = false;
        void Replace(JsonObject owner, string member, string path)
        {
            if (owner[member] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                var next = Chain(texts, path, text, replace);
                if (!string.Equals(next, text, StringComparison.Ordinal))
                {
                    owner[member] = next;
                    changed = true;
                }
            }
        }

        Replace(provenance, "reason", ReasonPath);
        if (provenance["sources"] is JsonArray sources)
        {
            for (var i = 0; i < sources.Count; i++)
            {
                if (sources[i] is JsonObject source)
                {
                    Replace(source, "label", LabelPath(i));
                }
            }
        }

        return changed;
    }

    private static List<(PersonalDataSubject Subject, PersonalDataKeyKind Key)> Texts(IReadOnlyList<ProvenanceSeal> seals) =>
        [.. seals.Select(s => (Subject: PersonalDataLedgers.Parse(s.Subject), s.Key)).Where(s => s.Subject is not null).Select(s => (s.Subject!.Value, s.Key))];

    /// <summary>One text through every subject: forward while it is plaintext (sealing), backward while it is sealed (opening).</summary>
    private static string Chain(List<(PersonalDataSubject Subject, PersonalDataKeyKind Key)> seals, string path, string text, Func<PersonalText, string?> replace)
    {
        var opening = PersonalDataCipher.SealedWith(text) is not null;
        for (var n = 0; n < seals.Count; n++)
        {
            if (text == ErasedPersonalData.Placeholder)
            {
                break;
            }

            var (subject, key) = seals[opening ? seals.Count - 1 - n : n];
            text = replace(new PersonalText(subject, opening ? PersonalDataCipher.SealedWith(text) ?? key : key, path, text)) ?? text;
        }

        return text;
    }

    private static IReadOnlyList<PersonalDataSubject> Order(IEnumerable<PersonalDataSubject> subjects) =>
        [.. subjects.Distinct().OrderBy(s => s.Kind, StringComparer.Ordinal).ThenBy(s => s.Id.ToString("D"), StringComparer.Ordinal)];

    /// <summary>
    /// The provenance with its reason and each label mapped (null texts stay null); the same instance when nothing changed.
    /// A mapped text goes through <see cref="ProvenanceText.WithoutNul"/>: a text sealed before provenance refused U+0000
    /// (#201) may open to one, and reading the history must not throw.
    /// </summary>
    private static Provenance Map(Provenance provenance, Func<string, string, string> map)
    {
        map = WithoutNul(map);
        var reason = provenance.Reason is { } r ? map(ReasonPath, r) : null;
        var changed = !string.Equals(reason, provenance.Reason, StringComparison.Ordinal);
        var sources = new SourceReference[provenance.Sources.Count];
        for (var i = 0; i < sources.Length; i++)
        {
            var source = provenance.Sources[i];
            var label = source.Label is { } l ? map(LabelPath(i), l) : null;
            changed |= !string.Equals(label, source.Label, StringComparison.Ordinal);
            sources[i] = source with { Label = label };
        }

        return changed ? new Provenance(reason, sources) { Vouched = provenance.Vouched } : provenance;
    }

    private static Func<string, string, string> WithoutNul(Func<string, string, string> map) =>
        (path, text) => ProvenanceText.WithoutNul(map(path, text));
}
