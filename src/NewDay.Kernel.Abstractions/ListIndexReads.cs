using System.Globalization;
using System.Text;

namespace NewDay.Kernel;

/// <summary>
/// How modules spell list index keys (docs/specs/paged-read-models.md): partitions per company and filter, sort keys
/// whose code point order is the list's order, and the keys a lookup searches by word start. Pure; no clock, no culture.
/// </summary>
public static class ListKeys
{
    /// <summary>Joins the parts of a compound sort key; it sorts below every other character, so parts compare in turn.</summary>
    public const char Separator = '\u0001';

    /// <summary>The longest text part of a key; longer names are cut (rows that differ only after it fall back on the stream key).</summary>
    public const int MaxText = 100;

    /// <summary>
    /// The reserved mark (U+0003) around a run of digits these helpers write that is not personal data, a <i>closed run</i>
    /// <c>␃digits␃</c> (docs/specs/slice-4/personal-data.md decision 13, #752): a document number's digits, a date, a moment.
    /// Only these helpers write it (every text they are given loses its C0 control characters), so the personal-data check
    /// masks a closed run of digits and hyphens without searching it. It sorts below every printable character and above
    /// <see cref="Separator"/> and the character <see cref="RangeEnd"/> appends, so keys a helper writes keep their order.
    /// </summary>
    public const char FixedMark = '\u0003';

    /// <summary>
    /// The version of the key format these helpers write: part of what an index is built from, so every index is built
    /// again once after it changes (2: closed runs, #752; 1: before).
    /// </summary>
    public const int FormatVersion = 2;

    /// <summary>The company part of a company-scoped stream key (<c>{company}:{rest}</c>): the partition of the company's whole list.</summary>
    /// <param name="stream">The stream.</param>
    public static string Company(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : stream.Key;
    }

    /// <summary>The partition of the company's whole list.</summary>
    /// <param name="company">The company.</param>
    public static string Company(CompanyId company) => company.Value.ToString("D");

    /// <summary>The partition of one filter value within a company's list, e.g. <c>{company}|customer:{id}</c>.</summary>
    /// <param name="company">The company partition (<see cref="Company(StreamId)"/>).</param>
    /// <param name="filter">The filter's name.</param>
    /// <param name="value">The value as the list's rows hold it; ids compare case-insensitively.</param>
    public static string Filter(string company, string filter, string value) => company + "|" + filter + ":" + Id(value);

    /// <summary>
    /// An id or code as partitions hold it: a GUID in its one form (<c>D</c>, lower case), so a filter
    /// <c>?customerId=</c> finds it in any case and any GUID notation (braces, no hyphens); other text lower-cased.
    /// </summary>
    /// <param name="value">The id.</param>
    public static string Id(string value)
    {
        var clean = Clean(value);
        return Guid.TryParse(clean, CultureInfo.InvariantCulture, out var id) ? id.ToString("D") : clean.ToLowerInvariant();
    }

    /// <summary>A name in its list order: case ignored (upper-cased, invariant), cut at <see cref="MaxText"/>.</summary>
    /// <param name="text">The text; null or empty sorts first.</param>
    public static string Text(string? text)
    {
        var clean = Cut(Clean(text ?? "").ToUpperInvariant());
        return clean.Length == 0 ? " " : clean;
    }

    /// <summary>
    /// A name in the list order of <paramref name="collation"/> (docs/specs/list-usability-2.md section 7): its sort key, or
    /// a space for a text without one (an entry needs a non-empty key; an empty text sorts first either way). With
    /// <see cref="TextCollation.Invariant"/> exactly <see cref="Text(string?)"/>.
    /// </summary>
    /// <param name="text">The text; null or empty sorts first.</param>
    /// <param name="collation">The company's collation (<see cref="TextCollations.Company"/>).</param>
    public static string Text(string? text, TextCollation collation)
    {
        ArgumentNullException.ThrowIfNull(collation);

        // The text loses its control characters before the collation keys it (personal-data decision 13, review M3).
        var key = collation.SortKey(text is null ? null : CleanControls(text));
        return string.IsNullOrEmpty(key) ? " " : key;
    }

    /// <summary>
    /// The text cut at <see cref="MaxText"/> UTF-16 units on a character boundary: a character above U+FFFF (two units)
    /// that would be split at the end is left out whole, so a key never holds half a character (which PostgreSQL's UTF-8
    /// cannot store).
    /// </summary>
    /// <param name="text">The text.</param>
    public static string Cut(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= MaxText)
        {
            return text;
        }

        return char.IsHighSurrogate(text[MaxText - 1]) ? text[..(MaxText - 1)] : text[..MaxText];
    }

    /// <summary>A date in list order, a closed run (<see cref="FixedMark"/>): <c>␃2026-11-05␃</c>. For keys only, never a row or option.</summary>
    /// <param name="date">The date.</param>
    public static string Date(DateOnly date) => Closed(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>
    /// A date in reverse list order (latest first) for a key read ascending: the days to the last date, zero-padded, so
    /// a later part of the key (e.g. a name) still sorts A to Z within one date. Seven digits in a closed run
    /// (<see cref="FixedMark"/>).
    /// </summary>
    /// <param name="date">The date.</param>
    public static string DateDescending(DateOnly date) => Closed((DateOnly.MaxValue.DayNumber - date.DayNumber).ToString("D7", CultureInfo.InvariantCulture));

    /// <summary>A moment in list order (UTC ticks, zero-padded to 19 digits, in a closed run: <see cref="FixedMark"/>).</summary>
    /// <param name="moment">The moment.</param>
    public static string Moment(DateTimeOffset moment) => Closed(moment.UtcTicks.ToString("D19", CultureInfo.InvariantCulture));

    /// <summary>
    /// A document number in number order: its text before the trailing digits, then the digits as a number, so SI-9
    /// sorts before SI-10 and every series keeps together (docs/specs/paged-read-models.md L21, L31). Every run of digits
    /// is closed (<see cref="FixedMark"/>, personal-data decision 13): <c>SI-150</c> is <c>SI-␁␃0000000000000000150␃</c>,
    /// <c>2026/150</c> is <c>␃2026␃/␁␃0000000000000000150␃</c>.
    /// </summary>
    /// <param name="number">The number.</param>
    public static string Number(string? number)
    {
        var text = Clean(number ?? "");
        var digits = text.Length;
        while (digits > 0 && char.IsAsciiDigit(text[digits - 1]))
        {
            digits--;
        }

        var tail = text[digits..].TrimStart('0');
        return CloseRuns(text[..digits], static _ => true, lastOpen: false) + Separator + Closed(tail.PadLeft(19, '0'));
    }

    /// <summary>
    /// The parts of a compound sort key, joined by <see cref="Separator"/>. Each part keeps the separator and the closed
    /// runs the helpers write; any other control character, and a <see cref="FixedMark"/> that is not part of a closed run
    /// (<c>␃</c>, digits and hyphens, <c>␃</c>), becomes a space (personal-data decision 13, round 2 MA3). Never throws on
    /// a part's characters: a lot number scanned with a group separator (U+001D) is keyed with a space.
    /// </summary>
    /// <param name="parts">The parts, most significant first.</param>
    public static string Join(params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return string.Join(Separator, parts.Select(CleanPart));
    }

    /// <summary>
    /// The end of the key range of every compound key whose first part is <paramref name="part"/>: the part followed by
    /// the character after <see cref="Separator"/>, so <c>[part, RangeEnd(part))</c> holds exactly the keys
    /// <c>{part}{Separator}…</c> (and the bare part). A date range of a date-first key is
    /// <c>[Date(from), RangeEnd(Date(to)))</c> (docs/specs/slice-4/list-usability.md LU33).
    /// </summary>
    /// <param name="part">The first part of the keys.</param>
    public static string RangeEnd(string part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return part + (char)(Separator + 1);
    }

    /// <summary>
    /// The partition of a list ordered by one of its sortable columns (docs/specs/slice-4/list-usability.md open question
    /// 1), e.g. <c>{company}|sort:customerName</c>: the column's key, then the tie-breaker (a document number or a name).
    /// </summary>
    /// <param name="company">The company partition.</param>
    /// <param name="field">The column's camelCase name.</param>
    public static string Sort(string company, string field) => company + "|sort:" + field;

    /// <summary>
    /// The entries of a document list (docs/specs/slice-4/list-usability.md open questions 1 and 3): the company's list and
    /// one partition per filter value at the date-first key <c>{date}{Separator}{number}</c> (so a date range is a key
    /// range and a filter a partition), and one <see cref="Sort"/> partition per other sortable column at
    /// <c>{column key}{Separator}{number}</c>; the column <c>number</c> is keyed by the number alone. Lists read
    /// them with <see cref="ListIndexReads.DocumentScan"/>.
    /// </summary>
    /// <param name="company">The company partition.</param>
    /// <param name="date">The date the list is ordered by by default (a posting date).</param>
    /// <param name="number">The document number.</param>
    /// <param name="filters">Filter name and value, e.g. <c>("customer", id)</c>, <c>("status", "posted")</c>; null values are left out.</param>
    /// <param name="sorts">Sortable column and its key (<see cref="Text(string?)"/>, <see cref="Date"/>, …); <c>number</c> takes no key.</param>
    public static IReadOnlyList<ListIndexEntry> DocumentEntries(
        string company, DateOnly date, string number, IEnumerable<(string Filter, string? Value)> filters, IEnumerable<(string Field, string? Key)> sorts)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(sorts);
        var no = Number(number);
        var key = Join(Date(date), no);
        var entries = new List<ListIndexEntry> { new(company, key) };
        entries.AddRange(filters.Where(f => f.Value is not null).Select(f => new ListIndexEntry(Filter(company, f.Filter, f.Value!), key)));
        entries.AddRange(sorts.Select(s => new ListIndexEntry(Sort(company, s.Field), s.Key is null ? no : Join(s.Key, no))));
        return entries;
    }

    /// <summary>
    /// A text as search compares it (docs/specs/list-usability-2.md section 7, #327): the marks Unicode canonical
    /// decomposition separates removed, then upper-cased invariant (<c>Põhja</c> → <c>POHJA</c>); letters without a
    /// decomposition are kept. The same in every company and language.
    /// </summary>
    /// <param name="text">The text; null gives the empty text.</param>
    public static string SearchFold(string? text)
    {
        var clean = Clean(text ?? "");
        if (clean.Length == 0)
        {
            return "";
        }

        // Marks off, upper-cased, and marks off again: an upper-case letter can decompose where its lower-case form did
        // not, so folding a folded text changes nothing.
        return StripMarks(StripMarks(clean).ToUpperInvariant());

        static string StripMarks(string value)
        {
            var decomposed = value.Normalize(NormalizationForm.FormD);
            var kept = new StringBuilder(decomposed.Length);
            foreach (var rune in decomposed.EnumerateRunes())
            {
                if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.NonSpacingMark)
                {
                    kept.Append(rune.ToString());
                }
            }

            return kept.ToString();
        }
    }

    /// <summary>
    /// True when one of <paramref name="fields"/> matches the search text as a list search matches
    /// (docs/specs/slice-4/list-usability.md LU10): the field starts with it, or the text from one of its word starts
    /// does (<see cref="Matches"/>), case- and accent-insensitive; an empty text matches every row.
    /// </summary>
    /// <param name="text">The search text.</param>
    /// <param name="fields">The row's searchable fields; nulls never match.</param>
    public static bool SearchMatches(string? text, params string?[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var q = SearchText(text);
        return q.Length == 0 || fields.Any(f => f is not null && FoldedMatches(SearchFold(f), q, prefix: true, words: true));
    }

    /// <summary>
    /// The entries of a lookup index for one option: <c>{company}</c> lists it at <paramref name="displayKey"/> (the
    /// lookup's order with no search text); <c>{company}|words</c> lists it under its id and under the text from each
    /// word start of its label and detail, upper-cased, so a search is a prefix read (L24).
    /// </summary>
    /// <param name="company">The company partition.</param>
    /// <param name="displayKey">The option's place in the lookup's display order.</param>
    /// <param name="option">The option.</param>
    public static IReadOnlyList<ListIndexEntry> Lookup(string company, string displayKey, LookupOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var words = WordsPartition(company);
        return [new ListIndexEntry(company, displayKey), .. SearchKeys(option).Select(k => new ListIndexEntry(words, k))];
    }

    /// <summary>
    /// The entries of a lookup index for an option of a state that holds personal data (spec personal-data decision 3):
    /// like <see cref="Lookup"/>, but every word key keeps only its first <see cref="PersonalDataSortKey.PrefixLength"/>
    /// characters (the id key whole), so no entry holds a person's data; a search reads the prefix and matches the opened
    /// options in memory.
    /// </summary>
    /// <param name="company">The company partition.</param>
    /// <param name="displayKey">The option's place in the lookup's display order (e.g. <see cref="PersonalText(string?)"/>).</param>
    /// <param name="option">The option.</param>
    public static IReadOnlyList<ListIndexEntry> PersonalLookup(string company, string displayKey, LookupOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var words = WordsPartition(company);
        var id = IdKey(option.Id, out _);
        var keys = SearchKeys(option)
            .Select(k => k == id ? k : PersonalCut(k))
            .Where(k => !HasLoneSurrogate(k))
            .Distinct(StringComparer.Ordinal);
        return [new ListIndexEntry(company, displayKey), .. keys.Select(k => new ListIndexEntry(words, k))];
    }

    /// <summary>
    /// A word key cut to <see cref="PersonalDataSortKey.PrefixLength"/> characters other than <see cref="FixedMark"/>; the
    /// run the cut reaches the end of stays open (<c>␃10115␃ TALLINN</c> → <c>␃101</c>, <c>␃123␃ MAIN</c> → <c>␃123</c>), so
    /// the mask leaves it to the prefix allowance (personal-data decision 13, round 2 minor 3).
    /// </summary>
    internal static string PersonalCut(string key)
    {
        var taken = 0;
        var end = 0;
        while (end < key.Length && taken < PersonalDataSortKey.PrefixLength)
        {
            if (key[end] != FixedMark)
            {
                taken++;
            }

            end++;
        }

        return key[..end];
    }

    /// <summary>
    /// A person's name (or other personal text) in its list order: only its first <see cref="PersonalDataSortKey.PrefixLength"/>
    /// characters, upper-cased (spec personal-data decision 3); a list sorted by it sorts by that prefix, then by key.
    /// </summary>
    /// <param name="text">The text; null or empty sorts first.</param>
    public static string PersonalText(string? text) => Text(PersonalDataSortKey.Prefix(text));

    /// <summary>
    /// A person's name in the list order of <paramref name="collation"/>: the collation's key of its first
    /// <see cref="PersonalDataSortKey.PrefixLength"/> characters (personal-data decision 3, docs/specs/list-usability-2.md
    /// section 7). The text is composed (NFC) before it is cut, so a name typed with combining marks (<c>O</c> + U+0303)
    /// keeps the same three letters, and the same key, as the composed name (<c>Õ</c>). With
    /// <see cref="TextCollation.Invariant"/>, exactly <see cref="PersonalText(string?)"/> for a composed text.
    /// </summary>
    /// <param name="text">The text; null or empty sorts first.</param>
    /// <param name="collation">The company's collation.</param>
    public static string PersonalText(string? text, TextCollation collation) => Text(PersonalDataSortKey.Prefix(Composed(text)), collation);

    /// <summary>The text composed (NFC); a text holding half a character (which cannot be normalized) as it is.</summary>
    private static string? Composed(string? text) =>
        string.IsNullOrEmpty(text) || HasLoneSurrogate(text) || text.IsNormalized(NormalizationForm.FormC) ? text : text.Normalize(NormalizationForm.FormC);

    /// <summary>The partition of a lookup index that holds the word starts.</summary>
    /// <param name="company">The company partition.</param>
    public static string WordsPartition(string company) => company + "|words";

    /// <summary>
    /// The folded id and the text from each word start of the label and detail, each once: folded as search compares
    /// (<see cref="SearchFold"/>), so a search without the marks is a prefix read (docs/specs/list-usability-2.md LV93).
    /// Every run of digits in the id is closed (<see cref="FixedMark"/>, personal-data decision 13): <c>SI-␃10115␃</c>; an
    /// id in GUID form is left as it is (the personal-data check blanks it as a GUID). A word key closes its runs only when
    /// the id's key holds every run in it (<c>10115 TALLINN</c> of SI-10115); a word with any other run (<c>SO-5 2026-11-05</c>
    /// of SH-5) stays as typed and is searched in full.
    /// </summary>
    /// <param name="option">The option.</param>
    public static IReadOnlyList<string> SearchKeys(LookupOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var keys = new List<string>();
        Add(IdKey(option.Id, out var idRuns));
        foreach (var text in new[] { option.Label, option.Detail })
        {
            // Word starts are found on the text without marks; the marks are added after.
            var clean = SearchFold(text);
            for (var i = 0; i < clean.Length; i++)
            {
                if (IsWordStart(clean, i))
                {
                    // A word closes its runs only when the id holds every one of them; a word with any other run stays as
                    // typed, so a search across both runs still finds it and the check searches it in full (M2).
                    var word = clean[i..];
                    Add(idRuns.Count > 0 && AllRunsIn(word, idRuns) ? CloseRuns(word, static _ => true, lastOpen: false) : word);
                }
            }
        }

        return keys;

        void Add(string key)
        {
            key = Cut(key);
            if (key.Length > 0 && !keys.Contains(key, StringComparer.Ordinal))
            {
                keys.Add(key);
            }
        }
    }

    /// <summary>
    /// The folded id as a lookup key: every run of digits closed, except for an id in GUID form (<c>D</c>, 36 characters),
    /// which is kept as it is; <paramref name="runs"/> holds the runs it closed.
    /// </summary>
    private static string IdKey(string? id, out HashSet<string> runs)
    {
        var folded = SearchFold(id);
        runs = new HashSet<string>(StringComparer.Ordinal);
        if (folded.Length == 36 && Guid.TryParseExact(folded, "D", out _))
        {
            return Cut(folded);
        }

        var closed = runs;
        return Cut(CloseRuns(
            folded,
            run =>
            {
                closed.Add(run);
                return true;
            },
            lastOpen: false));
    }

    /// <summary>
    /// The search text as list searches compare it: trimmed and folded (<see cref="SearchFold"/>: marks off, upper-cased);
    /// empty for no search. It holds no <see cref="FixedMark"/>; a prefix read of lookup keys uses <see cref="LookupPrefix"/>.
    /// </summary>
    /// <param name="text">The search text.</param>
    public static string SearchText(string? text) => SearchFold(text).Trim();

    /// <summary>
    /// The search text as a prefix of the lookup keys it finds (personal-data decision 13, round 2 MA2): trimmed and folded
    /// as <see cref="SearchText"/>, then every run of digits closed (<see cref="FixedMark"/>) but the one that ends the text,
    /// which stays open: <c>SI-101</c> → <c>SI-␃101</c>, a prefix of <c>SI-␃10115␃</c>; empty for no search.
    /// </summary>
    /// <param name="text">The search text.</param>
    public static string LookupPrefix(string? text) => CloseRuns(SearchText(text), static _ => true, lastOpen: true);

    /// <summary>
    /// True when the option matches the search text: its id starts with it, or the text from a word start of its label
    /// or detail does (words split at spaces and punctuation), case- and accent-insensitive (both folded,
    /// <see cref="SearchFold"/>); empty text matches every option.
    /// </summary>
    /// <param name="option">The option.</param>
    /// <param name="text">The search text.</param>
    public static bool Matches(LookupOption option, string? text)
    {
        ArgumentNullException.ThrowIfNull(option);
        var q = SearchText(text);
        if (q.Length == 0)
        {
            return true;
        }

        // The query is folded once (above) and each field once.
        return FoldedMatches(SearchFold(option.Id), q, prefix: true, words: false)
            || FoldedMatches(SearchFold(option.Label), q, prefix: false, words: true)
            || FoldedMatches(SearchFold(option.Detail), q, prefix: false, words: true);
    }

    /// <summary>
    /// True when the folded field starts with the folded query (<paramref name="prefix"/>), or the text from one of its
    /// word starts does (<paramref name="words"/>).
    /// </summary>
    private static bool FoldedMatches(string folded, string q, bool prefix, bool words)
    {
        if (prefix && folded.StartsWith(q, StringComparison.Ordinal))
        {
            return true;
        }

        if (words)
        {
            for (var i = 0; i + q.Length <= folded.Length; i++)
            {
                if (IsWordStart(folded, i) && folded.AsSpan(i).StartsWith(q, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>True when a word starts at <paramref name="i"/>: a letter or digit that follows neither.</summary>
    internal static bool IsWordStart(string text, int i) => char.IsLetterOrDigit(text[i]) && (i == 0 || !char.IsLetterOrDigit(text[i - 1]));

    /// <summary>True when the text holds half a character: a surrogate that is not part of a pair (it has no UTF-8).</summary>
    /// <param name="text">The text.</param>
    public static bool HasLoneSurrogate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the text has a run of ASCII digits and every one is in <paramref name="runs"/>.</summary>
    private static bool AllRunsIn(string text, HashSet<string> runs)
    {
        var any = false;
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsAsciiDigit(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            if (!runs.Contains(text[start..i]))
            {
                return false;
            }

            any = true;
        }

        return any;
    }

    /// <summary>A run of digits between two <see cref="FixedMark"/>s.</summary>
    private static string Closed(string digits) => FixedMark + digits + FixedMark;

    /// <summary>
    /// The text with each run of ASCII digits that <paramref name="close"/> accepts closed (<see cref="FixedMark"/>), the
    /// others as they are; with <paramref name="lastOpen"/> a closed run that ends the text keeps no closing mark.
    /// </summary>
    private static string CloseRuns(string text, Func<string, bool> close, bool lastOpen)
    {
        if (!text.Any(char.IsAsciiDigit))
        {
            return text;
        }

        var marked = new StringBuilder(text.Length + 4);
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsAsciiDigit(text[i]))
            {
                marked.Append(text[i++]);
                continue;
            }

            var start = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            var run = text[start..i];
            if (!close(run))
            {
                marked.Append(run);
                continue;
            }

            marked.Append(FixedMark).Append(run);
            if (!lastOpen || i < text.Length)
            {
                marked.Append(FixedMark);
            }
        }

        return marked.ToString();
    }

    /// <summary>
    /// A part of a compound key (<see cref="Join"/>): its separators and closed runs kept, any other control character and
    /// any <see cref="FixedMark"/> outside a closed run replaced with a space.
    /// </summary>
    private static string CleanPart(string? part)
    {
        if (part is null || IsCleanPart(part))
        {
            return part ?? "";
        }

        var clean = new StringBuilder(part.Length);
        for (var i = 0; i < part.Length; i++)
        {
            var c = part[i];
            if (c == FixedMark)
            {
                var end = i + 1;
                while (end < part.Length && (char.IsAsciiDigit(part[end]) || part[end] == '-'))
                {
                    end++;
                }

                if (end < part.Length && part[end] == FixedMark)
                {
                    clean.Append(part, i, end - i + 1);
                    i = end;
                    continue;
                }
            }

            clean.Append(c < ' ' && c != Separator ? ' ' : c);
        }

        return clean.ToString();
    }

    /// <summary>
    /// True when the part holds no control character but separators and closed runs, so <see cref="CleanPart"/> keeps it as
    /// it is (the helpers' own output, without a copy).
    /// </summary>
    private static bool IsCleanPart(string part)
    {
        for (var i = 0; i < part.Length; i++)
        {
            var c = part[i];
            if (c >= ' ' || c == Separator)
            {
                continue;
            }

            if (c != FixedMark)
            {
                return false;
            }

            var end = i + 1;
            while (end < part.Length && (char.IsAsciiDigit(part[end]) || part[end] == '-'))
            {
                end++;
            }

            if (end == part.Length || part[end] != FixedMark)
            {
                return false;
            }

            i = end;
        }

        return true;
    }

    /// <summary>The text with every C0 control character (U+0000 to U+001F) replaced with a space.</summary>
    private static string CleanControls(string text)
    {
        if (!text.Any(c => c < ' '))
        {
            return text;
        }

        return string.Create(text.Length, text, static (chars, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                chars[i] = source[i] < ' ' ? ' ' : source[i];
            }
        });
    }

    /// <summary>
    /// Text without the characters keys reserve (every C0 control character: NUL, which no key may hold, the separator and
    /// <see cref="FixedMark"/>, which only the helpers write; personal-data decision 13) and without half characters (a
    /// lone surrogate has no UTF-8; it becomes U+FFFD, as an encoder would replace it).
    /// </summary>
    private static string Clean(string text)
    {
        if (!text.Any(c => c < ' ') && !HasLoneSurrogate(text))
        {
            return text;
        }

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] < ' ')
            {
                chars[i] = ' ';
            }
            else if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(chars[i]))
            {
                chars[i] = (char)0xFFFD;
            }
        }

        return new string(chars);
    }
}

/// <summary>A page of a list read from a list index: the states in list order and the cursor of the next page.</summary>
/// <param name="Rows">The listed states.</param>
/// <param name="Next">The cursor of the next page (<see cref="QueryPage.Next"/>), or null on the last page.</param>
public sealed record ListIndexPage(IReadOnlyList<StateRow> Rows, string? Next)
{
    /// <summary>
    /// The index sort key of each row, in the order of <see cref="Rows"/>: an index with several entries per stream (one
    /// per line, e.g. the stock ledger) tells its rows apart by them. Empty when the page was not read from an index scan.
    /// </summary>
    public IReadOnlyList<string> SortKeys { get; init; } = [];

    /// <summary>The query page of these rows.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="row">Makes a row of a state.</param>
    public QueryPage ToQueryPage<TRow>(Func<StateRow, TRow> row)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(row);
        return new QueryPage([.. Rows.Select(r => (object)row(r))], Next);
    }
}

/// <summary>Lists and lookups that read list indexes (docs/specs/paged-read-models.md L20-L28): each page costs its own rows.</summary>
public static class ListIndexReads
{
    /// <summary>
    /// The fewest rows one read of a filtering scan asks the index for (docs/specs/slice-4/list-usability.md LU14): a
    /// search or a filter the partition does not cover reads in batches of at least this many rows.
    /// </summary>
    public const int ScanBatch = 200;

    /// <summary>
    /// The most index rows one page of a filtering scan reads (LU14). Past it the page ends early, with the rows found so
    /// far (possibly none) and a cursor to continue from, never an error.
    /// </summary>
    public const int ScanBudget = 5000;

    /// <summary>
    /// The scan of a document list laid out by <see cref="ListKeys.DocumentEntries"/> for one request
    /// (docs/specs/slice-4/list-usability.md open questions 1 and 3): ordered by the date column, the narrowest filter's
    /// partition (or the company's) with the date range as a key range; ordered by another column, that column's
    /// <see cref="ListKeys.Sort"/> partition. <paramref name="keep"/> (which checks every condition) becomes the scan's
    /// <see cref="ListIndexScan.Keep"/> only when the partition and the key range do not cover the request: a search, a
    /// second filter, or a filter or range in another order. Only then is the scan a filtering scan (LU14).
    /// </summary>
    /// <param name="company">The company partition.</param>
    /// <param name="sort">The order: the request's, or the query's default.</param>
    /// <param name="dateField">The date column the date-first key orders by, e.g. <c>postingDate</c>.</param>
    /// <param name="range">The date range of <paramref name="dateField"/>, or null.</param>
    /// <param name="search">The request's search text; blank for none.</param>
    /// <param name="keep">Accepts the rows that satisfy every condition of the request.</param>
    /// <param name="filters">The request's filters as partition filter names and values, narrowest first; null values are not set.</param>
    public static ListIndexScan DocumentScan(
        string company, QuerySort sort, string dateField, QueryRange? range, string? search, Func<StateRow, bool> keep, params (string Filter, string? Value)[] filters)
    {
        ArgumentNullException.ThrowIfNull(sort);
        ArgumentNullException.ThrowIfNull(keep);
        ArgumentNullException.ThrowIfNull(filters);
        var set = filters.Where(f => f.Value is not null).ToArray();
        var searching = ListKeys.SearchText(search).Length > 0;
        if (sort.Field != dateField)
        {
            return new ListIndexScan(ListKeys.Sort(company, sort.Field), sort.Descending)
            {
                Keep = searching || set.Length > 0 || range is not null ? keep : null,
            };
        }

        var partition = set.Length > 0 ? ListKeys.Filter(company, set[0].Filter, set[0].Value!) : company;
        return new ListIndexScan(partition, sort.Descending)
        {
            Low = range?.From is { } from ? ListKeys.Date(from) : null,
            High = range?.To is { } to ? ListKeys.RangeEnd(ListKeys.Date(to)) : null,
            Keep = searching || set.Length > 1 ? keep : null,
        };
    }

    /// <summary>
    /// The scan of a list index laid out like a document list but with any default order (docs/specs/list-usability-2.md
    /// "Read cost"): <paramref name="partition"/> (the company's, or a status partition under it) and one
    /// <see cref="ListKeys.Filter"/> partition per filter value under it, all at the default order's key; and one
    /// <see cref="ListKeys.Sort"/> partition under it per other sortable column. In the default order the narrowest filter's
    /// partition is read, with <paramref name="keyRange"/> (a date range of a date-first default key) as a key range; in another
    /// order that column's sort partition. <paramref name="keep"/> (which checks every condition) becomes the scan's
    /// <see cref="ListIndexScan.Keep"/> only when the partition and the key range do not cover the request, which
    /// <paramref name="checks"/> says for the conditions that are neither partitions nor the key range (a search, another
    /// filter, another range).
    /// </summary>
    /// <param name="partition">The partition of the whole list (the company's, or a status partition).</param>
    /// <param name="sort">The order: the request's, or the query's default.</param>
    /// <param name="defaultField">The column the partition's own key orders by.</param>
    /// <param name="keyRange">A date range of <paramref name="defaultField"/> when its key starts with the date, else null.</param>
    /// <param name="checks">True when the request has a condition that only <paramref name="keep"/> checks.</param>
    /// <param name="keep">Accepts the rows that satisfy every condition of the request.</param>
    /// <param name="filters">The request's partition filters (names as the partitions spell them, and values), narrowest first; null values are not set.</param>
    public static ListIndexScan ListScan(
        string partition, QuerySort sort, string defaultField, QueryRange? keyRange, bool checks, Func<StateRow, bool> keep, params (string Filter, string? Value)[] filters)
    {
        ArgumentNullException.ThrowIfNull(sort);
        ArgumentNullException.ThrowIfNull(keep);
        ArgumentNullException.ThrowIfNull(filters);
        var set = filters.Where(f => f.Value is not null).ToArray();
        if (sort.Field != defaultField)
        {
            return new ListIndexScan(ListKeys.Sort(partition, sort.Field), sort.Descending)
            {
                Keep = checks || set.Length > 0 || keyRange is not null ? keep : null,
            };
        }

        return new ListIndexScan(set.Length > 0 ? ListKeys.Filter(partition, set[0].Filter, set[0].Value!) : partition, sort.Descending)
        {
            Low = keyRange?.From is { } from ? ListKeys.Date(from) : null,
            High = keyRange?.To is { } to ? ListKeys.RangeEnd(ListKeys.Date(to)) : null,
            Keep = checks || set.Length > 1 ? keep : null,
        };
    }

    /// <summary>
    /// One page of a query from a scan of a list index (docs/specs/slice-4/list-usability.md section 2): the scan's
    /// partition in its direction, within its key range (started with a cursor, so a range alone reads its own page), the
    /// rows its <see cref="ListIndexScan.Keep"/> accepts, after the request's cursor. A filtering scan (one with a keep)
    /// reads in batches of at least <see cref="ScanBatch"/> rows and at most <see cref="ScanBudget"/> index rows per page;
    /// past the budget the page ends early with the rows found so far and a cursor at the scan's position (LU14). The
    /// cursor is bound to the query: it carries a hash of the index, partition, direction, key range, search, filters and
    /// ranges, and any other query refuses it (LU27).
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="request">The query request: its cursor, limit, search, filters and ranges.</param>
    /// <param name="index">The list index.</param>
    /// <param name="scan">The partition, direction, key range and the rows to keep.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="FormatException">The request's cursor is not one this query made.</exception>
    /// <exception cref="ArgumentException">The scan's partition is not the scope's company or one of its partitions (LU39).</exception>
    public static async Task<ListIndexPage> PageAsync(this ReadScope scope, QueryRequest request, string index, ListIndexScan scan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Limit, 1, nameof(request));
        var company = ListKeys.Company(scope.Company);
        if (scan.Partition != company && !scan.Partition.StartsWith(company + "|", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Partition '{scan.Partition}' is not one of the scope's company.", nameof(scan));
        }

        var query = QueryHash(index, scan, request);
        if (scan.Low is { } low && scan.High is { } high && ListIndexOrder.Compare(low, high) >= 0)
        {
            return new ListIndexPage([], null); // From after To: nothing, not an error (open question 5).
        }

        // The range starts at a cursor just before its first key (no stream key is empty) unless the request has one.
        var after = request.After is not null ? DecodeBound(request.After, query)
            : scan.Descending ? scan.High is { } top ? new ListIndexCursor(top, "") : null
            : scan.Low is { } bottom ? new ListIndexCursor(bottom, "") : null;
        var filtering = scan.Keep is not null || scan.KeepAsync is not null;
        var batch = filtering ? Math.Max(ScanBatch, request.Limit + 1) : request.Limit + 1;
        var kept = new List<ListIndexRow>();
        var ended = false;
        var read = 0;
        while (!ended && kept.Count <= request.Limit && !(filtering && read >= ScanBudget))
        {
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(index, scan.Partition, batch) { After = after, Descending = scan.Descending }, cancellationToken).ConfigureAwait(false);
            read += page.Count;
            ended = page.Count < batch;
            foreach (var row in page)
            {
                if (!scan.Contains(row.SortKey))
                {
                    ended = true;
                    break;
                }

                after = row.Cursor;
                if ((scan.Keep is null || scan.Keep(row.Row))
                    && (scan.KeepAsync is null || await scan.KeepAsync(row.Row, cancellationToken).ConfigureAwait(false)))
                {
                    kept.Add(row);
                    if (kept.Count > request.Limit)
                    {
                        break;
                    }
                }
            }
        }

        var rows = kept.Take(request.Limit).ToArray();
        var next = kept.Count > request.Limit ? rows[^1].Cursor
            : !ended && after is not null ? after // The budget ran out: continue from where the scan stopped (LU14).
            : null;
        return new ListIndexPage([.. rows.Select(r => r.Row)], next is null ? null : EncodeBound(next, query)) { SortKeys = [.. rows.Select(r => r.SortKey)] };
    }

    // A cursor of a scan page: "s2." + 16 hex digits of the query's hash + "." + the list index cursor (LU27). "s1." was
    // the key format before closed runs (personal-data decision 13, review m2): such a cursor is refused as invalid paging.
    private const string BoundPrefix = "s2.";

    private static string EncodeBound(ListIndexCursor cursor, ulong query) =>
        BoundPrefix + query.ToString("x16", System.Globalization.CultureInfo.InvariantCulture) + "." + cursor.Encode();

    private static ListIndexCursor DecodeBound(string text, ulong query)
    {
        if (!text.StartsWith(BoundPrefix, StringComparison.Ordinal)
            || text.Length < BoundPrefix.Length + 17
            || text[BoundPrefix.Length + 16] != '.'
            || !string.Equals(text.Substring(BoundPrefix.Length, 16), query.ToString("x16", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            throw new FormatException("Not a cursor of this list with this search, sort and filters.");
        }

        return ListIndexCursor.Decode(text[(BoundPrefix.Length + 17)..]);
    }

    /// <summary>FNV-1a (64 bit) of what a cursor is bound to: the index, the scan and the request's conditions (LU27).</summary>
    private static ulong QueryHash(string index, ListIndexScan scan, QueryRequest request) =>
        ListCursors.Hash([index, scan.Partition, scan.Descending ? "desc" : "asc", scan.Low ?? "", scan.High ?? ""], request);

    /// <summary>
    /// One page of a query from a list index partition, after the request's cursor. With <paramref name="keep"/> (a
    /// second filter the partition does not cover) the partition is read on until the page is full or ends.
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="request">The query request: its cursor and limit.</param>
    /// <param name="index">The list index.</param>
    /// <param name="partition">The partition of the request's filter (or the company's).</param>
    /// <param name="descending">True for the greatest sort key first (newest first).</param>
    /// <param name="keep">Keeps only the states it accepts; null keeps all.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="FormatException">The request's cursor is not one a list index page made.</exception>
    public static async Task<ListIndexPage> PageAsync(
        this ReadScope scope, QueryRequest request, string index, string partition, bool descending = false, Func<StateRow, bool>? keep = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Limit, 1, nameof(request));
        var after = request.After is null ? null : ListIndexCursor.Decode(request.After);

        // One row past the limit tells whether a next page exists.
        var kept = new List<ListIndexRow>();
        while (true)
        {
            var want = request.Limit + 1 - kept.Count;
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(index, partition, want) { After = after, Descending = descending }, cancellationToken).ConfigureAwait(false);
            kept.AddRange(keep is null ? page : page.Where(r => keep(r.Row)));
            if (page.Count < want || kept.Count > request.Limit)
            {
                break;
            }

            after = page[^1].Cursor;
        }

        var rows = kept.Take(request.Limit).ToArray();
        return new ListIndexPage([.. rows.Select(r => r.Row)], kept.Count > request.Limit ? rows[^1].Cursor.Encode() : null);
    }

    /// <summary>
    /// A lookup over a lookup index (<see cref="ListKeys.Lookup"/>) of the scope's company: with no text, the first
    /// options in display order; with text, the options matching it (<see cref="ListKeys.Matches"/>) found by a prefix
    /// read of the word keys, each once, at most <paramref name="limit"/>, in display order (L24).
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="index">The lookup index.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="option">The option of a state; null to leave it out.</param>
    /// <param name="displayKey">The state's display key, as its entry holds it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<LookupOption>> LookupAsync(
        this ReadScope scope, string index, string text, int limit, Func<StateRow, LookupOption?> option, Func<StateRow, string> displayKey, CancellationToken cancellationToken = default) =>
        [.. (await scope.LookupRowsAsync(index, text, limit, option, displayKey, cancellationToken).ConfigureAwait(false)).Select(r => r.Option)];

    /// <summary>Like <see cref="LookupAsync"/>, with the state of each option (for a lookup that shows more than its index holds).</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="index">The lookup index.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="option">The option of a state as its index entries were made from; null to leave it out.</param>
    /// <param name="displayKey">The state's display key, as its entry holds it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<IReadOnlyList<(StateRow Row, LookupOption Option)>> LookupRowsAsync(
        this ReadScope scope, string index, string text, int limit, Func<StateRow, LookupOption?> option, Func<StateRow, string> displayKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.LookupRowsAsync(index, ListKeys.Company(scope.Company), text, limit, option, displayKey, cancellationToken);
    }

    /// <summary>
    /// Like <see cref="LookupRowsAsync(ReadScope, string, string, int, Func{StateRow, LookupOption?}, Func{StateRow, string}, CancellationToken)"/>
    /// over one partition of the scope's company that a lookup index lists its options under (<see cref="ListKeys.Lookup"/>
    /// with a <see cref="ListKeys.Filter"/> partition): a picker narrowed by a filter (docs/specs/ui-polish.md U31, U33)
    /// reads only that partition.
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="index">The lookup index.</param>
    /// <param name="partition">The partition the options are listed under; it must belong to the scope's company.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="option">The option of a state as its index entries were made from; null to leave it out.</param>
    /// <param name="displayKey">The state's display key, as its entry holds it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<IReadOnlyList<(StateRow Row, LookupOption Option)>> LookupRowsAsync(
        this ReadScope scope, string index, string partition, string text, int limit, Func<StateRow, LookupOption?> option, Func<StateRow, string> displayKey, CancellationToken cancellationToken = default) =>
        LookupCoreAsync(scope, index, partition, text, limit, option, displayKey, personal: false, cancellationToken);

    /// <summary>
    /// <see cref="LookupAsync"/> over a lookup index of states that hold personal data (<see cref="ListKeys.PersonalLookup"/>,
    /// spec personal-data decision 3): the word keys keep three characters, so a longer search text reads its prefix and
    /// the opened options are matched in memory.
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="index">The lookup index.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="option">The option of a state; null to leave it out.</param>
    /// <param name="displayKey">The state's display key, as its entry holds it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<LookupOption>> PersonalLookupAsync(
        this ReadScope scope, string index, string text, int limit, Func<StateRow, LookupOption?> option, Func<StateRow, string> displayKey, CancellationToken cancellationToken = default) =>
        [.. (await scope.PersonalLookupRowsAsync(index, text, limit, option, displayKey, cancellationToken).ConfigureAwait(false)).Select(r => r.Option)];

    /// <summary>Like <see cref="PersonalLookupAsync"/>, with the state of each option.</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="index">The lookup index.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="option">The option of a state; null to leave it out.</param>
    /// <param name="displayKey">The state's display key, as its entry holds it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<IReadOnlyList<(StateRow Row, LookupOption Option)>> PersonalLookupRowsAsync(
        this ReadScope scope, string index, string text, int limit, Func<StateRow, LookupOption?> option, Func<StateRow, string> displayKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return LookupCoreAsync(scope, index, ListKeys.Company(scope.Company), text, limit, option, displayKey, personal: true, cancellationToken);
    }

    /// <summary>Like <see cref="PersonalLookupRowsAsync(ReadScope, string, string, int, Func{StateRow, LookupOption?}, Func{StateRow, string}, CancellationToken)"/>, in one partition of the scope's company (e.g. a party's).</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="index">The lookup index.</param>
    /// <param name="partition">The partition: the company's, or one under it.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="option">The option of a state; null to leave it out.</param>
    /// <param name="displayKey">The state's display key, as its entry holds it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<IReadOnlyList<(StateRow Row, LookupOption Option)>> PersonalLookupRowsAsync(
        this ReadScope scope, string index, string partition, string text, int limit, Func<StateRow, LookupOption?> option, Func<StateRow, string> displayKey, CancellationToken cancellationToken = default) =>
        LookupCoreAsync(scope, index, partition, text, limit, option, displayKey, personal: true, cancellationToken);

    private static async Task<IReadOnlyList<(StateRow Row, LookupOption Option)>> LookupCoreAsync(
        ReadScope scope, string index, string partition, string text, int limit, Func<StateRow, LookupOption?> option, Func<StateRow, string> displayKey, bool personal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(partition);
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(displayKey);
        if (limit < 1)
        {
            return [];
        }

        var company = ListKeys.Company(scope.Company);
        if (partition != company && !partition.StartsWith(company + "|", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Partition '{partition}' is not one of the scope's company.", nameof(partition));
        }

        var q = ListKeys.SearchText(text);
        if (q.Length == 0)
        {
            var first = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(index, partition, limit), cancellationToken).ConfigureAwait(false);
            return [.. first.Select(r => (r.Row, Option: option(r.Row))).Where(r => r.Option is not null).Select(r => (r.Row, r.Option!))];
        }

        // A state is under several word keys; read on (at most a few pages) until enough distinct options match. A digit run
        // of a word key is closed when the option's id holds it (ListKeys.SearchKeys, personal-data decision 13), so the
        // keys are read under the search text with its runs closed (ListKeys.LookupPrefix: SI-101 finds SI-␃10115␃) and,
        // when that differs, as typed (1234 finds a registration code in a detail).
        var found = new Dictionary<StreamId, (StateRow Row, LookupOption Option, string Key)>();
        var marked = ListKeys.LookupPrefix(text);
        foreach (var prefix in new[] { ListKeys.Cut(marked), ListKeys.Cut(q) }.Distinct(StringComparer.Ordinal))
        {
            await ReadAsync(prefix, 4, limit).ConfigureAwait(false);
        }

        if (personal && found.Count == 0 && q.Length > PersonalDataSortKey.PrefixLength)
        {
            // Nothing under the whole text: a lookup over personal data keeps only word prefixes (ListKeys.PersonalLookup), so
            // read the prefix of the search text (three characters besides the marks, as the keys are cut) and match the
            // opened options in memory.
            foreach (var prefix in new[] { ListKeys.PersonalCut(marked), q[..PersonalDataSortKey.PrefixLength] }.Distinct(StringComparer.Ordinal))
            {
                await ReadAsync(prefix, 20, Math.Max(limit, 50)).ConfigureAwait(false);
            }
        }

        return [.. found
            .OrderBy(f => f.Value.Key, ListIndexOrder.Comparer)
            .ThenBy(f => f.Key.Key, ListIndexOrder.Comparer)
            .Select(f => (f.Value.Row, f.Value.Option))];

        async Task ReadAsync(string prefix, int maxPages, int pageSize)
        {
            ListIndexCursor? after = null;
            for (var pages = 0; pages < maxPages && found.Count < limit; pages++)
            {
                var page = await scope.State.ListIndexAsync(
                    scope.Tenant,
                    new ListIndexRead(index, ListKeys.WordsPartition(partition), pageSize) { After = after, Prefix = prefix },
                    cancellationToken).ConfigureAwait(false);
                foreach (var row in page)
                {
                    if (found.Count < limit && !found.ContainsKey(row.Row.Stream) && option(row.Row) is { } o && ListKeys.Matches(o, text))
                    {
                        found[row.Row.Stream] = (row.Row, o, displayKey(row.Row));
                    }
                }

                if (page.Count < pageSize)
                {
                    break;
                }

                after = page[^1].Cursor;
            }
        }
    }
}

/// <summary>
/// How a list read scans a list index (<see cref="ListIndexReads.PageAsync(ReadScope, QueryRequest, string, ListIndexScan, CancellationToken)"/>):
/// one partition in one direction, optionally only the sort keys in <c>[Low, High)</c> (code point order), keeping the rows
/// <see cref="Keep"/> accepts (docs/specs/slice-4/list-usability.md section 2).
/// </summary>
/// <param name="Partition">The partition.</param>
/// <param name="Descending">True for the greatest sort key first.</param>
public sealed record ListIndexScan(string Partition, bool Descending)
{
    /// <summary>The least sort key, inclusive; null for no bound.</summary>
    public string? Low { get; init; }

    /// <summary>The bound above every sort key, exclusive; null for no bound.</summary>
    public string? High { get; init; }

    /// <summary>Keeps only the states it accepts (a search, a filter the partition does not cover); null keeps all.</summary>
    public Func<StateRow, bool>? Keep { get; init; }

    /// <summary>
    /// Like <see cref="Keep"/>, for a condition that reads another state (e.g. a search on the name of a referenced record,
    /// docs/specs/list-usability-2.md LV32); checked after <see cref="Keep"/>. Either makes the scan a filtering scan.
    /// </summary>
    public Func<StateRow, CancellationToken, ValueTask<bool>>? KeepAsync { get; init; }

    /// <summary>True when the sort key is within <see cref="Low"/> and <see cref="High"/>.</summary>
    /// <param name="sortKey">The sort key.</param>
    public bool Contains(string sortKey) =>
        (Low is null || ListIndexOrder.Compare(sortKey, Low) >= 0) && (High is null || ListIndexOrder.Compare(sortKey, High) < 0);
}
