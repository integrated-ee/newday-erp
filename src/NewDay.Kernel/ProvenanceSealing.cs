using System.Globalization;
using System.Text.Json.Nodes;

namespace NewDay.Kernel;

/// <summary>
/// Personal data in a stored provenance (spec docs/specs/provenance-and-activity-log.md sections 6 and 7, #51; spec
/// docs/specs/provenance-shared-key.md, #811): the reason and every source label are free text that may name a person, so
/// they are sealed for each subject the step names (the subject streams its read set reads, PD13) and seals data of, with
/// the key kind of that data (a step that seals only master data seals its reason with the master key), in sealing order
/// (by kind, then id, ordinal). Each text is handed to sealing and opening once, with its whole list: one person seals it
/// in the <c>pd1:</c> form, two or more in the <c>pd2:</c> form (a key of its own, shared by them), so erasing any of them
/// makes the text unreadable. No key is created and no key fetched for a reason alone. A step that seals nothing of anyone
/// keeps its texts as written (unattributed). A text that already has a sealed form is never sealed or stored: it is
/// stored as <c>[erased]</c> (<see cref="WithoutSealedForms"/>). Kinds, ids and hashes are never personal data.
/// </summary>
public static class ProvenanceSealing
{
    /// <summary>
    /// The provenance with each text (reason, every label) sealed once for everybody in <paramref name="seals"/>: calls
    /// <paramref name="seal"/> once per text, not for an <c>[erased]</c> one, and not at all without seals.
    /// </summary>
    /// <param name="provenance">The provenance as given.</param>
    /// <param name="seals">The people and key kinds, in sealing order.</param>
    /// <param name="seal">Seals one text for its whole list.</param>
    public static Provenance Seal(Provenance provenance, IReadOnlyList<ProvenanceSeal> seals, Func<SharedPersonalText, string> seal)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentNullException.ThrowIfNull(seals);
        ArgumentNullException.ThrowIfNull(seal);
        var people = Holders(seals);
        return people.Count == 0 ? provenance : Map(provenance, (path, text) =>
            text == ErasedPersonalData.Placeholder ? text : seal(new SharedPersonalText(path, text, people)));
    }

    /// <summary>
    /// The provenance as an ordinary read shows it: calls <paramref name="open"/> once per text that has a sealed form, at
    /// most; a text that still has one after it, or has no candidates, is <c>[erased]</c>. Plain texts are kept.
    /// </summary>
    /// <param name="provenance">The provenance as stored.</param>
    /// <param name="candidates">The people it may be sealed for, in sealing order.</param>
    /// <param name="open">Opens one text with the candidates.</param>
    public static Provenance Open(Provenance provenance, IReadOnlyList<PersonalDataSubject> candidates, Func<SharedPersonalText, string> open)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(open);
        IReadOnlyList<PersonalTextHolder> people = [.. candidates.Select(c => new PersonalTextHolder(c, null))];
        return Map(provenance, (path, text) =>
        {
            if (!HasSealedForm(text))
            {
                return text;
            }

            // Decision 3: what comes out is never opened again, and ciphertext is never shown (PV104).
            return people.Count == 0 || open(new SharedPersonalText(path, text, people)) is not { } opened || HasSealedForm(opened)
                ? ErasedPersonalData.Placeholder
                : opened;
        });
    }

    /// <summary>
    /// The provenance with every reason or label that has a sealed form (<c>pd1:</c> or <c>pd2:</c>) replaced by
    /// <c>[erased]</c> (decision 3): called where a provenance becomes a stored one, so the kernel never seals or stores a
    /// copied ciphertext, and so never opens one for whoever gave it. The same instance when there is none.
    /// </summary>
    /// <param name="provenance">The provenance as given.</param>
    public static Provenance WithoutSealedForms(Provenance provenance)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        return Map(provenance, (_, text) => HasSealedForm(text) ? ErasedPersonalData.Placeholder : text);
    }

    /// <summary>True when the whole value has either sealed form: <c>pd1:</c> (<see cref="PersonalDataCipher"/>) or <c>pd2:</c> (<see cref="PersonalDataSharedCipher"/>).</summary>
    /// <param name="value">Any text.</param>
    internal static bool HasSealedForm(string? value) =>
        PersonalDataCipher.SealedWith(value) is not null || PersonalDataSharedCipher.SealedWith(value) is not null;

    /// <summary>The member path of the reason, bound as associated data.</summary>
    public const string ReasonPath = "provenance.reason";

    /// <summary>
    /// The reason and every source label an export may list, with their member paths (spec personal-data PD101): not the
    /// missing and the <c>[erased]</c> ones.
    /// </summary>
    /// <param name="provenance">An audit record's provenance, as stored.</param>
    public static IEnumerable<(string Path, string Text)> Texts(Provenance provenance)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        return provenance.Sources
            .Select((source, i) => (Path: LabelPath(i), Text: source.Label))
            .Prepend((Path: ReasonPath, Text: provenance.Reason))
            .Where(t => t.Text is not null && t.Text != ErasedPersonalData.Placeholder)
            .Select(t => (t.Path, t.Text!));
    }

    /// <summary>
    /// The one command whose own members carry its provenance (<see cref="IProvenanceCarrier"/>): an export lists the text
    /// from the command, so not from its audit record again (spec personal-data PD104).
    /// </summary>
    public static string CarrierCommand { get; } = ContractNameAttribute.Of(typeof(RequestApproval))!;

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
        var people = Holders(seals);
        return people.Count == 0 ? provenance : Map(provenance, (path, text) =>
            people.Any(s => hide(new PersonalText(s.Subject, s.Key ?? PersonalDataKeyKind.Master, path, text)) == ErasedPersonalData.Placeholder)
                ? ErasedPersonalData.Placeholder
                : text);
    }

    /// <summary>
    /// Walks the provenance of a stored <see cref="IProvenanceCarrier"/> (its JSON) for <see cref="PersonalDataInventory"/>
    /// (decision 9): with <paramref name="shared"/>, each text goes to it once with the carrier's whole list (sealing,
    /// opening, the fingerprints); without it, <paramref name="replace"/> is asked for each person of the list with the
    /// text as stored (hiding, masking, listing): <c>[erased]</c> from anyone wins, else the first answer. An
    /// <c>[erased]</c> text is never handed over. A carrier whose list names nobody (missing, empty, or no subject that
    /// parses) kept its texts as written; of those only a text that has a sealed form goes to <paramref name="shared"/>,
    /// with no people, so opening reads it as <c>[erased]</c> rather than showing ciphertext (PV104: a copied ciphertext an
    /// old server stored before decision 3 refused one), and sealing keeps it (a text is sealed for its people only).
    /// True when anything changed.
    /// </summary>
    /// <param name="node">The carrier's JSON object.</param>
    /// <param name="replace">The replacement of one text for one person (null: kept).</param>
    /// <param name="shared">The replacement of one text for its whole list (null: kept), or null to ask each person.</param>
    /// <exception cref="InvalidOperationException">An answer of <paramref name="replace"/> has a sealed form: these forms cannot seal.</exception>
    internal static bool WalkCarrier(JsonObject node, Func<PersonalText, string?> replace, Func<SharedPersonalText, string?>? shared)
    {
        if (node["provenance"] is not JsonObject provenance)
        {
            return false;
        }

        var people = new List<PersonalTextHolder>();
        if (node["provenanceSealedFor"] is JsonArray seals)
        {
            foreach (var seal in seals.OfType<JsonObject>())
            {
                if (PersonalDataLedgers.Parse(seal["subject"]?.GetValue<string>()) is { } subject)
                {
                    people.Add(new PersonalTextHolder(subject, string.Equals(seal["key"]?.GetValue<string>(), "master", StringComparison.Ordinal) ? PersonalDataKeyKind.Master : PersonalDataKeyKind.Document));
                }
            }
        }

        // Nobody to ask: hiding, masking and listing leave the texts as written.
        if (people.Count == 0 && shared is null)
        {
            return false;
        }

        var changed = false;
        void Replace(JsonObject owner, string member, string path)
        {
            if (owner[member] is JsonValue value && value.TryGetValue<string>(out var text) && text != ErasedPersonalData.Placeholder
                && (people.Count > 0 || HasSealedForm(text)))
            {
                var next = shared is not null ? shared(new SharedPersonalText(path, text, people)) : EachPerson(people, path, text, replace);
                if (next is not null && !string.Equals(next, text, StringComparison.Ordinal))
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

    /// <summary>The people of a list of seals, in its order (a subject that does not parse is left out).</summary>
    private static List<PersonalTextHolder> Holders(IReadOnlyList<ProvenanceSeal> seals) =>
        [.. seals.Select(s => (Subject: PersonalDataLedgers.Parse(s.Subject), s.Key)).Where(s => s.Subject is not null).Select(s => new PersonalTextHolder(s.Subject!.Value, s.Key))];

    /// <summary>
    /// One text through a replacement asked for each person with the text as stored: <c>[erased]</c> from anyone wins, else
    /// the first answer; null when nobody answers.
    /// </summary>
    private static string? EachPerson(IReadOnlyList<PersonalTextHolder> people, string path, string text, Func<PersonalText, string?> replace)
    {
        string? first = null;
        var erased = false;
        foreach (var person in people)
        {
            if (replace(new PersonalText(person.Subject, person.Key ?? PersonalDataKeyKind.Master, path, text)) is not { } answer)
            {
                continue;
            }

            if (HasSealedForm(answer))
            {
                throw new InvalidOperationException(
                    $"A provenance text at '{path}' was answered with a sealed form for {person.Subject}: a text of several people is sealed once for all of them (the walk with a shared replacement), never person by person.");
            }

            erased |= answer == ErasedPersonalData.Placeholder;
            first ??= answer;
        }

        return erased ? ErasedPersonalData.Placeholder : first;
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
