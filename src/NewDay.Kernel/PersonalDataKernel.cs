using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace NewDay.Kernel;

/// <summary>
/// What a subject's stream (<see cref="PersonalDataSubject.Stream"/>) says: whether and when the subject was erased,
/// how long its document data stays restricted, and whether its document key is shredded (spec personal-data decision 5).
/// </summary>
/// <param name="Kind">The subject kind.</param>
/// <param name="Id">The subject's id.</param>
/// <param name="ErasedOn">The day of the erasure; null while the subject is not erased.</param>
/// <param name="RestrictedUntil">The last day of retention of an erasure during retention; null otherwise.</param>
/// <param name="DocumentKeyShredded">True once the document key is shredded too.</param>
public sealed record PersonalDataSubjectState(string Kind, Guid Id, DateOnly? ErasedOn, DateOnly? RestrictedUntil, bool DocumentKeyShredded)
{
    /// <summary>True when the subject was erased (fully, or during retention).</summary>
    public bool Erased => ErasedOn is not null;

    /// <summary>The subject.</summary>
    public PersonalDataSubject Subject => new(Kind, Id);

    /// <summary>
    /// True when the document key is due for shredding on <paramref name="day"/>: the subject was erased, its document key
    /// is not shredded yet, and its retention ended before that day, or none applies (an erasure reapplied after a restore
    /// whose books here need no retention, spec personal-data PD54).
    /// </summary>
    /// <param name="day">The day.</param>
    public bool DocumentKeyDue(DateOnly day) => Erased && !DocumentKeyShredded && (RestrictedUntil is not { } until || day > until);

    /// <summary>Folds the subject stream's events.</summary>
    /// <param name="state">The state so far.</param>
    /// <param name="e">The event.</param>
    public static PersonalDataSubjectState? Apply(PersonalDataSubjectState? state, Event e) => e switch
    {
        PersonalDataErased erased => new PersonalDataSubjectState(erased.SubjectKind, erased.SubjectId, erased.On, erased.RestrictedUntil, erased.RestrictedUntil is null),
        PersonalDataDocumentKeyShredded shredded => (state ?? new(shredded.SubjectKind, shredded.SubjectId, shredded.On, null, false)) with { DocumentKeyShredded = true },
        PersonalDataErasureReapplied reapplied => reapplied.Key == PersonalDataKeyKind.Master
            ? (state ?? new(reapplied.SubjectKind, reapplied.SubjectId, null, null, false)) with
            {
                ErasedOn = state?.ErasedOn ?? DateOnly.FromDateTime(reapplied.ErasedAt.UtcDateTime),
                RestrictedUntil = state?.RestrictedUntil ?? reapplied.RestrictedUntil,
            }
            : (state ?? new(reapplied.SubjectKind, reapplied.SubjectId, null, null, false)) with { DocumentKeyShredded = true },
        PersonalDataExported exported => state ?? new(exported.SubjectKind, exported.SubjectId, null, null, false),
        _ => state,
    };
}

/// <summary>
/// What the books hold about a subject (spec personal-data decision 5), per company: the balance of the primary-ledger
/// lines whose party is the subject, and the latest posting date of a journal entry of a step that named the subject.
/// The kernel store derives it from the journal when a decision reads it (it is never stored), so the erasure's checks
/// for an open balance and for retention see the books as committed; its version counts those entries.
/// </summary>
/// <param name="Companies">One row per company with such entries, by company id.</param>
public sealed record PersonalDataLedger(IReadOnlyList<PersonalDataLedgerCompany> Companies);

/// <summary>A subject's books in one company.</summary>
/// <param name="Company">The company.</param>
/// <param name="Balance">The sum of the primary-ledger lines whose party is the subject.</param>
/// <param name="Decimals">The currency precision of those lines.</param>
/// <param name="LatestRecordDate">The latest posting date of an entry of a step that named the subject.</param>
public sealed record PersonalDataLedgerCompany(CompanyId Company, decimal Balance, int Decimals, DateOnly LatestRecordDate);

/// <summary>Streams and helpers of personal-data handling the kernel keeps.</summary>
public static class PersonalDataLedgers
{
    /// <summary>The category of a subject's derived books (<see cref="PersonalDataLedger"/>): never stored, derived on read.</summary>
    public const string Category = "person-data.ledger";

    /// <summary>The derived books of a subject.</summary>
    /// <param name="subject">The subject.</param>
    public static StreamId Stream(PersonalDataSubject subject) => StreamId.For(Category, subject.ToString());

    /// <summary>The subject a subject or ledger stream names.</summary>
    /// <param name="stream">A stream of <see cref="PersonalDataStreams.SubjectCategory"/> or <see cref="Category"/>.</param>
    public static PersonalDataSubject? SubjectOf(StreamId stream) => Parse(stream.Key);

    /// <summary>Parses the text form <c>{kind}:{id}</c>; null when malformed.</summary>
    /// <param name="text">The text.</param>
    public static PersonalDataSubject? Parse(string? text)
    {
        var colon = text?.LastIndexOf(':') ?? -1;
        return colon > 0 && PersonalDataAttribute.IsValidKind(text![..colon]) && Guid.TryParse(text[(colon + 1)..], out var id) && id != Guid.Empty
            ? new PersonalDataSubject(text[..colon], id)
            : null;
    }

    /// <summary>The subject a journal line's party names, when its kind is a subject kind and its id a Guid.</summary>
    /// <param name="party">The party.</param>
    public static PersonalDataSubject? SubjectOf(PartyRef? party) =>
        party is not null && PersonalDataAttribute.IsValidKind(party.Kind) && Guid.TryParse(party.Id, out var id) && id != Guid.Empty
            ? new PersonalDataSubject(party.Kind, id)
            : null;

    /// <summary>
    /// The subjects a committed step named (spec personal-data decision 6): the subject streams its read set reads. Every
    /// step that seals for or posts to a subject reads its stream.
    /// </summary>
    /// <param name="reads">The step's reads.</param>
    public static IReadOnlyList<PersonalDataSubject> Named(IEnumerable<RecordedRead> reads) =>
        [.. reads.Where(r => r is VersionRead && r.Stream.Category == PersonalDataStreams.SubjectCategory).Select(r => SubjectOf(r.Stream)).OfType<PersonalDataSubject>().Distinct()];

    /// <summary>
    /// A subject's books from the entries of the steps that named it: per company, the primary-ledger balance of lines
    /// whose party is the subject and the latest posting date. The snapshot's version is the number of entries.
    /// </summary>
    /// <param name="subject">The subject.</param>
    /// <param name="entries">Every committed entry of a step that named the subject, with its company.</param>
    public static StreamSnapshot Snapshot(PersonalDataSubject subject, IEnumerable<(CompanyId Company, JournalEntry Entry)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return Snapshot(entries.Select(e => new PersonalDataLedgerEntry(
            e.Company,
            e.Entry.PostingDate,
            e.Entry.Currency.Decimals,
            [.. e.Entry.Lines.Where(l => l.Ledger is null && SubjectOf(l.Party) == subject).Select(l => l.Amount.Amount)])));
    }

    /// <summary>A subject's books from its entries (company, posting date, precision, the amounts of its primary-ledger party lines).</summary>
    /// <param name="entries">The entries.</param>
    public static StreamSnapshot Snapshot(IEnumerable<PersonalDataLedgerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        if (list.Count == 0)
        {
            return StreamSnapshot.Empty;
        }

        var companies = list
            .GroupBy(e => e.Company)
            .Select(g => new PersonalDataLedgerCompany(g.Key, g.SelectMany(e => e.Amounts).Sum(), g.Max(e => e.Decimals), g.Max(e => e.Date)))
            .OrderBy(c => c.Company.Value)
            .ToArray();
        return new StreamSnapshot(new PersonalDataLedger(companies), list.Count);
    }
}

/// <summary>One journal entry of a step that named a subject, as the subject's books need it.</summary>
/// <param name="Company">The company.</param>
/// <param name="Date">The posting date.</param>
/// <param name="Decimals">The currency precision.</param>
/// <param name="Amounts">The amounts of its primary-ledger lines whose party is the subject.</param>
public sealed record PersonalDataLedgerEntry(CompanyId Company, DateOnly Date, int Decimals, List<decimal> Amounts);

/// <summary>
/// The kernel's personal-data rules that run in the pure decision path (spec personal-data decisions 3, 5 and 6): the
/// clock date of <c>[ClockDate]</c> members, the subject read and the refusals of a step that names an erased subject or
/// puts personal data into a ledger text, the list-index check, and the handlers of <c>person-data.*</c>.
/// </summary>
internal static partial class PersonalDataRules
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> ClockDates = new();

    /// <summary>The command with every <see cref="ClockDateAttribute"/> member set to <paramref name="today"/>.</summary>
    public static Command ApplyClockDates(Command command, DateOnly today)
    {
        var members = ClockDates.GetOrAdd(command.GetType(), static type =>
        {
            var parameters = type.GetConstructors().SelectMany(c => c.GetParameters()).Where(p => p.IsDefined(typeof(ClockDateAttribute), false)).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            return [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite && (p.PropertyType == typeof(DateOnly?) || p.PropertyType == typeof(DateOnly))
                    && (p.IsDefined(typeof(ClockDateAttribute), false) || parameters.Contains(p.Name)))];
        });
        if (members.Length == 0 || members.All(m => Equals(m.GetValue(command), today)))
        {
            return command;
        }

        var clone = (Command)command.GetType().GetMethod("<Clone>$")!.Invoke(command, null)!;
        foreach (var member in members)
        {
            member.SetValue(clone, today);
        }

        return clone;
    }

    /// <summary>
    /// Checks a decided step: every subject it seals for or posts to is read (recorded in <paramref name="reads"/>), and
    /// the step is refused when one is erased or when an entry's or line's text contains a personal text of the step.
    /// </summary>
    public static TypedError? CheckStep(StepResult step, RecordingReadContext reads)
    {
        var texts = PersonalDataInventory.Texts(step.Command)
            .Concat(step.Events.SelectMany(e => PersonalDataInventory.Texts(e.Event)))
            .Concat(step.Records.SelectMany(r => PersonalDataInventory.Texts(r.State)))
            .ToList();
        var subjects = texts.Select(t => t.Subject)
            .Concat(step.JournalEntries.SelectMany(e => e.Lines).Select(l => PersonalDataLedgers.SubjectOf(l.Party)).OfType<PersonalDataSubject>())
            .Distinct()
            .ToList();
        foreach (var subject in subjects)
        {
            if (reads.Get<PersonalDataSubjectState>(subject.Stream) is { Erased: true })
            {
                return new TypedError(
                    PersonalDataErrorCodes.SubjectErased,
                    $"The personal data of {subject} was erased; nothing new can be recorded about them.",
                    rule: "subject-not-erased");
            }
        }

        var values = texts.Select(t => t.Value.Trim()).Where(v => v.Length > PersonalDataSortKey.PrefixLength && v != ErasedPersonalData.Placeholder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (values.Count == 0)
        {
            return null;
        }

        // Texts without a letter (a postal code, a registration code) are not compared with ledger texts either (decision 15,
        // #752): a journal text is made of document numbers, dates and amounts, and one equal to such a text is a coincidence.
        var worded = values.Where(v => v.Any(char.IsLetter)).ToList();
        foreach (var entry in step.JournalEntries)
        {
            var ledgerTexts = entry.Lines.Select(l => l.Description).Append(entry.Description).OfType<string>();
            if (ledgerTexts.Any(text => worded.Any(v => PersonalDataText.ContainsWords(text, v))))
            {
                return new TypedError(
                    PersonalDataErrorCodes.InLedgerText,
                    "A journal entry's or line's text would contain personal data; name the party with the line's party reference instead.",
                    rule: "no-personal-data-in-ledger-texts");
            }
        }

        // A warning is stored in plaintext with the commit and outlives an erasure, so it names parties and people by kind,
        // id and number only; this is the runtime backstop (spec command-warnings orchestrator decision 1). Texts without a
        // letter (a postal code, a phone number) are not compared: amounts, numbers and dates in args would match by chance.
        if (worded.Count > 0 && step.Warnings.Any(w => (worded.Any(v => PersonalDataText.ContainsWords(w.Message, v)) || (w.Args?.Values.Any(a => worded.Any(v => PersonalDataText.ContainsWords(a, v))) ?? false))))
        {
            return new TypedError(
                PersonalDataErrorCodes.InWarning,
                "A warning would contain personal data; a warning names parties and people by kind, id and number only.",
                rule: "no-personal-data-in-warnings");
        }

        return null;
    }

    /// <summary>
    /// The refusal of a list-index placement that holds more than <see cref="PersonalDataSortKey.PrefixLength"/>
    /// characters of a personal text of the state, case-insensitively; null when none does. A piece is checked when it
    /// has a letter; a text without letters (a phone number) is checked whole, outside the closed runs the key helpers
    /// write (<see cref="ListKeys.FixedMark"/>, decision 13).
    /// </summary>
    public static TypedError? CheckListIndex(StreamId stream, object? state, IReadOnlyList<ListIndexPlacement> placements) =>
        CheckListIndex(stream, state, placements, NoNames, NoCodes);

    /// <summary>
    /// Like <see cref="CheckListIndex(StreamId, object?, IReadOnlyList{ListIndexPlacement})"/>, with the filter and sort names
    /// and, per filter, the fixed codes the installed queries declare: a declared filter name or sort column in a partition is
    /// a fixed label, and a declared filter's value that is one of its own codes a fixed code, neither personal data
    /// (<see cref="MaskPartition"/>). Each distinct partition is masked once; the four-character windows of the masked
    /// partitions and the sort keys are collected once and each piece of a person's texts is looked up (linear cost).
    /// </summary>
    public static TypedError? CheckListIndex(
        StreamId stream, object? state, IReadOnlyList<ListIndexPlacement> placements, IReadOnlySet<string> labels, IReadOnlyDictionary<string, IReadOnlySet<string>> codes)
    {
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(codes);
        if (state is null || placements.Count == 0 || !PersonalDataInventory.Holds(state.GetType()))
        {
            return null;
        }

        var texts = PersonalDataInventory.Texts(state)
            .Select(t => t.Value.Trim())
            .Where(v => v.Length > PersonalDataSortKey.PrefixLength && v != ErasedPersonalData.Placeholder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (texts.Count == 0)
        {
            return null;
        }

        // A piece is a window of PrefixLength + 1 characters with a letter, of the text with the marks deleted; a text without
        // letters (a phone number) is checked whole. A text that itself holds the mark is also looked for as it is (decision
        // 13, review M5): written into a key by hand, it could pass as a closed run.
        const int Window = PersonalDataSortKey.PrefixLength + 1;
        var pieces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wholes = new List<string>();
        var marked = new List<string>();
        foreach (var text in texts)
        {
            if (text.Contains(ListKeys.FixedMark, StringComparison.Ordinal))
            {
                marked.Add(text);
            }

            if (!text.Any(char.IsLetter))
            {
                wholes.Add(text);
                continue;
            }

            var unmarked = Unmarked(text);
            for (var i = 0; i + Window <= unmarked.Length; i++)
            {
                var piece = unmarked.Substring(i, Window);
                if (piece.Any(char.IsLetter))
                {
                    pieces.Add(piece);
                }
            }
        }

        // Ids in keys (Guids, whose hex can spell a piece by chance) are not personal data, nor the closed runs the key helpers
        // write (document numbers, dates, moments; decision 13). What each placement leaves to search: its sort key and its
        // partition with the declared labels and codes masked (docs/specs/list-usability-2.md section 4: a person named
        // "Posting" is not in "|sort:postingDate", nor one named "Open" in "|status:open"), in three forms (Searched).
        var masked = new Dictionary<string, Searched>(StringComparer.Ordinal);
        var searched = new List<(ListIndexPlacement Placement, Searched Text)>(placements.Count * 2);
        foreach (var placement in placements)
        {
            if (!masked.TryGetValue(placement.Partition, out var partition))
            {
                var raw = GuidText().Replace(placement.Partition, " ");
                masked[placement.Partition] = partition = new Searched(
                    raw,
                    MaskPartition(ClosedRun().Replace(raw, " "), labels, codes),
                    MaskPartition(Unmarked(raw), labels, codes));
            }

            var key = GuidText().Replace(placement.SortKey, " ");
            searched.Add((placement, key.Contains(ListKeys.FixedMark, StringComparison.Ordinal)
                ? new Searched(key, ClosedRun().Replace(key, " "), GuidText().Replace(Unmarked(key), " "))
                : new Searched(key, key, key)));
            searched.Add((placement, partition));
        }

        foreach (var (placement, text) in searched)
        {
            if (Holds(text.Unmarked, pieces, Window)
                || wholes.Any(w => text.Masked.Contains(w, StringComparison.OrdinalIgnoreCase))
                || (text.Masked.Contains(ListKeys.FixedMark, StringComparison.Ordinal) && wholes.Any(w => text.Raw.Contains(w, StringComparison.OrdinalIgnoreCase)))
                || marked.Any(m => text.Raw.Contains(m, StringComparison.OrdinalIgnoreCase)))
            {
                return new TypedError(
                    PersonalDataErrorCodes.InListIndex,
                    $"List index '{placement.Index}' would list {stream} under personal data; sort by PersonalDataSortKey.Prefix (three characters) instead.",
                    rule: "no-personal-data-in-list-indexes");
            }
        }

        return null;
    }

    /// <summary>
    /// The refusal of a <c>search.{entity}</c> placement that holds more than <see cref="PersonalDataSortKey.PrefixLength"/>
    /// runes of a personal text of the state, or null (docs/specs/global-search.md decision 3): as
    /// <see cref="CheckListIndex(StreamId, object?, IReadOnlyList{ListIndexPlacement})"/>, but the texts and keys are compared
    /// folded (<see cref="ListKeys.SearchFold"/>) and counted in runes, as the search index is written. The caller leaves out
    /// the keys of terms declared not personal: they come from members that are not sealed. The entries the kernel builds of a
    /// personal term hold three runes, so this refuses only when that layout is broken.
    /// </summary>
    public static TypedError? CheckSearchIndex(StreamId stream, object? state, IReadOnlyList<ListIndexPlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(placements);
        const int Window = PersonalDataSortKey.PrefixLength + 1;
        var written = placements
            .SelectMany(p => new[] { p.SortKey, SearchLabel().Replace(GuidText().Replace(p.Partition, " "), "|") }.Select(t => (Placement: p, Text: ListKeys.SearchFold(t))))
            .Where(w => w.Text.EnumerateRunes().Count() >= Window)
            .ToList();
        if (written.Count == 0 || state is null)
        {
            return null; // The kernel's own entries end here: nothing is long enough to hold a person's text.
        }

        var texts = PersonalDataInventory.Texts(state)
            .Where(t => t.Value != ErasedPersonalData.Placeholder)
            .Select(t => ListKeys.SearchText(t.Value))
            .Where(t => t.EnumerateRunes().Count() >= Window)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var pieces = texts.SelectMany(t => t.Any(char.IsLetter) ? Windows(t).Where(w => w.Any(char.IsLetter)) : [t]).Distinct(StringComparer.Ordinal).ToList();
        return written.FirstOrDefault(w => pieces.Any(p => w.Text.Contains(p, StringComparison.Ordinal))).Placement is { } bad
            ? new TypedError(
                PersonalDataErrorCodes.InListIndex,
                $"Search index '{bad.Index}' would list {stream} under personal data; a personal term is listed by its first three characters only.",
                rule: "no-personal-data-in-list-indexes")
            : null;

        static IEnumerable<string> Windows(string text)
        {
            var runes = text.EnumerateRunes().ToArray();
            for (var i = 0; i + Window <= runes.Length; i++)
            {
                yield return string.Concat(runes.Skip(i).Take(Window));
            }
        }
    }

    /// <summary>
    /// The refusal of a card that returns a personal term although its source does not declare them
    /// (<see cref="SearchDefinition.PersonalTerms"/>): the search would never read that term's group, so the record would be
    /// missing from the answer without a sign.
    /// </summary>
    public static TypedError UndeclaredSearchTerm(StreamId stream, string index) => new(
        PersonalDataErrorCodes.InListIndex,
        $"Search index '{index}' cannot list {stream}: the card has a personal term, but its search source does not declare personal terms.",
        rule: "no-personal-data-in-list-indexes");

    /// <summary>The labels of the search indexes' partitions, which are not a person's text (GS45).</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\|(?:codes|starts|words)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SearchLabel();

    /// <summary>
    /// A key or partition as the check searches it (decision 13): <paramref name="Raw"/> with only GUIDs blanked (for a
    /// sealed text holding the mark), <paramref name="Masked"/> with the closed runs masked too (for texts without a letter),
    /// and <paramref name="Unmarked"/> with the marks deleted and GUIDs blanked again (for the pieces with a letter, so a
    /// mark cannot split a window, review m3). A partition's declared labels and codes are masked in the last two. When
    /// <paramref name="Masked"/> still holds a mark (an open run, or a closing mark whose opening one was not a helper's
    /// closed run), texts without a letter are also looked for in <paramref name="Raw"/> (implementation review minor 1).
    /// </summary>
    private sealed record Searched(string Raw, string Masked, string Unmarked);

    /// <summary>The text without <see cref="ListKeys.FixedMark"/>.</summary>
    private static string Unmarked(string text) => text.Replace(ListKeys.FixedMark.ToString(), "", StringComparison.Ordinal);

    /// <summary>True when one of the text's windows of <paramref name="window"/> characters is a piece (a set lookup per window).</summary>
    private static bool Holds(string text, HashSet<string> pieces, int window)
    {
        if (pieces.Count == 0)
        {
            return false;
        }

        for (var i = 0; i + window <= text.Length; i++)
        {
            if (pieces.Contains(text.Substring(i, window)))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly IReadOnlySet<string> NoNames = new HashSet<string>(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> NoCodes = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

    /// <summary>
    /// A list index partition with what cannot be personal data masked, so the rest can be searched for a person's texts
    /// (reviews of #364): every GUID (a company or record id), the word partition (<c>|words</c>), a sort partition's column
    /// (<c>|sort:{identifier}</c>) and each filter's name (<c>|{identifier}:</c>) when the identifier is one the installed
    /// queries declare (<paramref name="labels"/>, exact), and a declared filter's value that is one of that filter's own
    /// fixed codes (<c>|status:open</c>, <c>|kind:sales-invoice</c>; <paramref name="codes"/>, ignoring case). An identifier
    /// is <c>[a-z][A-Za-z-]*</c>. Nothing is split off unchecked: an undeclared name (<c>|maasikas:x</c>,
    /// <c>|sort:maasikas</c>), a code of another filter (<c>|owner:person</c>) and any other text, with or without <c>|</c>,
    /// stay.
    /// </summary>
    /// <param name="partition">The partition.</param>
    /// <param name="labels">The filter names and sort columns the installed queries declare, as partitions spell them.</param>
    /// <param name="codes">Per declared filter, its fixed codes (option values and fixed codes).</param>
    internal static string MaskPartition(string partition, IReadOnlySet<string> labels, IReadOnlyDictionary<string, IReadOnlySet<string>> codes)
    {
        var masked = GuidText().Replace(partition, " ");
        masked = WordsLabel().Replace(masked, "|");
        masked = SortLabel().Replace(masked, m => labels.Contains(m.Groups["name"].Value) ? "|" : m.Value);
        return FilterLabel().Replace(
            masked,
            m => !labels.Contains(m.Groups["name"].Value) ? m.Value
                : codes.TryGetValue(m.Groups["name"].Value, out var own) && own.Contains(m.Groups["value"].Value) ? "|"
                : "|" + m.Groups["value"].Value);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\|sort:(?<name>[a-z][A-Za-z-]*)(?=\||$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SortLabel();

    [System.Text.RegularExpressions.GeneratedRegex(@"\|words(?=\||$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex WordsLabel();

    [System.Text.RegularExpressions.GeneratedRegex(@"\|(?<name>[a-z][A-Za-z-]*):(?<value>[^|]*)", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex FilterLabel();

    /// <summary>A closed run the key helpers write: the mark, only ASCII digits and hyphens, the mark (decision 13).</summary>
    [System.Text.RegularExpressions.GeneratedRegex("\u0003[0-9-]*\u0003", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ClosedRun();

    [System.Text.RegularExpressions.GeneratedRegex("[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex GuidText();

    /// <summary>A command id derived from a tenant and a text, for the kernel's internal commands (stable across retries).</summary>
    public static Guid DerivedId(TenantId tenant, string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"newday/person-data/{tenant}/{text}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    // --- handlers -------------------------------------------------------------------------------------------------

    public static Decision Erase(ErasePersonalData c, IReadContext reads, IReadOnlySet<string> kinds)
    {
        if (Common(c.Subjects, reads, kinds, requireLog: true, out var subjects) is { } refused)
        {
            return Decision.Refuse(refused);
        }

        var on = c.On ?? throw new InvalidOperationException("person-data.erase runs with the kernel's clock date.");
        var decision = (Decision?)null;
        for (var i = 0; i < subjects.Count; i++)
        {
            var subject = subjects[i];
            var facts = reads.Provide(PersonalDataSlots.Subjects, subject)!;
            if (!facts.NaturalPerson)
            {
                return Decision.Refuse(new TypedError(
                    PersonalDataErrorCodes.LegalPerson,
                    $"{subject} is a company, not a natural person; its data is not personal data and is not erased.",
                    $"subjects[{i}].id",
                    "natural-person"));
            }

            var ledger = reads.Get<PersonalDataLedger>(PersonalDataLedgers.Stream(subject));
            if (ledger?.Companies.FirstOrDefault(b => b.Balance != 0m) is { } open)
            {
                var balance = decimal.Round(open.Balance, open.Decimals, MidpointRounding.AwayFromZero).ToString("F" + open.Decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                return Decision.Refuse(new TypedError(
                    PersonalDataErrorCodes.OpenBalance,
                    $"{subject} still has an open balance of {balance}; settle it before erasing the data.",
                    $"subjects[{i}].id",
                    "balance-settled",
                    args: new Dictionary<string, string>(StringComparer.Ordinal) { ["balance"] = balance }));
            }

            var erased = new PersonalDataErased(subject.Kind, subject.Id, on, RestrictedUntil(ledger, on, reads));
            decision = decision is null ? Decision.Emit(subject.Stream, erased) : decision.AndEmit(subject.Stream, erased);
        }

        return decision!;
    }

    /// <summary>
    /// The last day of retention of a subject's books when <paramref name="on"/> falls within it (spec personal-data
    /// decision 5): the latest last day the retention slot gives for the subject's entries; null when retention is over.
    /// </summary>
    private static DateOnly? RestrictedUntil(PersonalDataLedger? ledger, DateOnly on, IReadContext reads)
    {
        DateOnly? keepUntil = null;
        foreach (var company in ledger?.Companies ?? [])
        {
            var last = reads.Provide(PersonalDataSlots.Retention, new RetentionRequest(company.Company, company.LatestRecordDate));
            keepUntil = keepUntil is null || last > keepUntil ? last : keepUntil;
        }

        return keepUntil is { } until && on <= until ? until : null;
    }

    public static Decision Export(ExportPersonalData c, IReadContext reads, IReadOnlySet<string> kinds)
    {
        // Spec personal-data PD60: the export with restricted data is the audited path to what an erasure during retention
        // keeps, so only a fully erased subject is refused.
        if (Common(c.Subjects, reads, kinds, requireLog: false, out var subjects, refuseRestricted: false) is { } refused)
        {
            return Decision.Refuse(refused);
        }

        var on = c.On ?? throw new InvalidOperationException("person-data.export runs with the kernel's clock date.");
        var decision = (Decision?)null;
        foreach (var subject in subjects)
        {
            var exported = new PersonalDataExported(subject.Kind, subject.Id, on, c.IncludeRestricted);
            decision = decision is null ? Decision.Emit(subject.Stream, exported) : decision.AndEmit(subject.Stream, exported);
        }

        return decision!;
    }

    public static Decision ShredDocumentKey(ShredPersonalDataDocumentKey c, IReadContext reads)
    {
        if (!PersonalDataAttribute.IsValidKind(c.SubjectKind) || c.SubjectId == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(PersonalDataErrorCodes.UnknownSubject, "No such subject.", "subjectKind", "subject-known"));
        }

        var subject = new PersonalDataSubject(c.SubjectKind, c.SubjectId);
        var on = c.On ?? throw new InvalidOperationException("person-data.shred-document-key runs with the kernel's clock date.");
        var state = reads.Get<PersonalDataSubjectState>(subject.Stream);
        if (state?.DocumentKeyDue(on) != true)
        {
            return Decision.Refuse(new TypedError(
                PersonalDataErrorCodes.NotDue,
                $"The document key of {subject} is not due for shredding.",
                "subjectId",
                "retention-ended"));
        }

        return Decision.Emit(subject.Stream, new PersonalDataDocumentKeyShredded(subject.Kind, subject.Id, on));
    }

    public static Decision Reapply(ReapplyPersonalDataErasure c, IReadContext reads)
    {
        if (!PersonalDataAttribute.IsValidKind(c.SubjectKind) || c.SubjectId == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(PersonalDataErrorCodes.UnknownSubject, "No such subject.", "subjectKind", "subject-known"));
        }

        var subject = new PersonalDataSubject(c.SubjectKind, c.SubjectId);
        var state = reads.Get<PersonalDataSubjectState>(subject.Stream);

        // The database already holds this erasure (a backup taken after it committed, a start that finished it before):
        // nothing to record; the start still shreds the key in the key store in use (spec personal-data PD65).
        if (c.Key == PersonalDataKeyKind.Master ? state is { Erased: true } : state is { DocumentKeyShredded: true })
        {
            return Decision.None;
        }

        // Spec personal-data PD54: a master key shredded during retention leaves the document data restricted until the
        // retention ends. The log does not say so; it is derived again from this database's books as of the erasure.
        var restrictedUntil = c.Key == PersonalDataKeyKind.Master
            ? RestrictedUntil(reads.Get<PersonalDataLedger>(PersonalDataLedgers.Stream(subject)), DateOnly.FromDateTime(c.ErasedAt.UtcDateTime), reads)
            : null;
        return Decision.Emit(subject.Stream, new PersonalDataErasureReapplied(subject.Kind, subject.Id, c.Key, c.ErasureCommandId, c.ErasedAt, restrictedUntil));
    }

    /// <summary>
    /// The checks erase and export share: person, log, subjects, known kind and id, not erased (with
    /// <paramref name="refuseRestricted"/> false: not fully erased, so a subject erased during retention passes).
    /// </summary>
    private static TypedError? Common(IReadOnlyList<PersonalDataSubjectRef>? refs, IReadContext reads, IReadOnlySet<string> kinds, bool requireLog, out List<PersonalDataSubject> subjects, bool refuseRestricted = true)
    {
        subjects = [];
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return new TypedError(PersonalDataErrorCodes.PersonRequired, "Only a signed-in person can erase or export personal data.", rule: "person-required");
        }

        if (requireLog && reads is RecordingReadContext { HasErasureLog: false })
        {
            return new TypedError(PersonalDataErrorCodes.ErasureLogMissing, "This server has no erasure log, so it cannot erase personal data.", rule: "erasure-log-configured");
        }

        if (refs is null || refs.Count == 0)
        {
            return new TypedError(PersonalDataErrorCodes.NoSubjects, "Name at least one person whose data to handle.", "subjects", "subjects-given");
        }

        for (var i = 0; i < refs.Count; i++)
        {
            var r = refs[i];
            if (r is null || !PersonalDataAttribute.IsValidKind(r.Kind) || !kinds.Contains(r.Kind))
            {
                return new TypedError(PersonalDataErrorCodes.UnknownSubject, $"'{r?.Kind}' is not a kind of person the installed modules hold data about.", $"subjects[{i}].kind", "subject-known");
            }

            if (r.Id == Guid.Empty || reads.Provide(PersonalDataSlots.Subjects, new PersonalDataSubject(r.Kind, r.Id)) is null)
            {
                return new TypedError(PersonalDataErrorCodes.UnknownSubject, $"No personal data is held about {r.Kind}:{r.Id:D}.", $"subjects[{i}].id", "subject-known");
            }

            var subject = new PersonalDataSubject(r.Kind, r.Id);
            if (reads.Get<PersonalDataSubjectState>(subject.Stream) is { Erased: true } erased && (refuseRestricted || erased.DocumentKeyShredded))
            {
                return new TypedError(PersonalDataErrorCodes.AlreadyErased, $"The personal data of {subject} has already been erased.", $"subjects[{i}].id", "subject-not-erased");
            }

            if (!subjects.Contains(subject))
            {
                subjects.Add(subject);
            }
        }

        return null;
    }
}

/// <summary>The ids of the kernel's internal personal-data commands: derived, so a retry or a second start is a duplicate.</summary>
public static class PersonalDataCommandIds
{
    /// <summary>The id of <c>person-data.shred-document-key</c> for a subject (once per subject).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subject">The subject.</param>
    public static Guid ShredDocumentKey(TenantId tenant, PersonalDataSubject subject) => PersonalDataRules.DerivedId(tenant, $"shred-document-key/{subject}");

    /// <summary>The id of <c>person-data.reapply-erasure</c> for an erasure log entry (once per subject and key).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="key">The key.</param>
    public static Guid ReapplyErasure(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind key) =>
        PersonalDataRules.DerivedId(tenant, $"reapply-erasure/{subject}/{PersonalDataErasureChain.KeyText(key)}");
}
