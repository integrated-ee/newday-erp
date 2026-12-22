using System.Text;

namespace NewDay.Kernel;

/// <summary>
/// The layout of the kernel's <c>search.{entity}</c> list indexes and how a search text matches a card
/// (docs/specs/global-search.md, <i>The index</i> and <i>Matching</i>). The kernel writes the entries and
/// <see cref="GlobalSearch"/> reads them, so both take the layout from here; a change of it raises
/// <see cref="GlobalSearch.LayoutVersion"/>.
/// </summary>
internal static class SearchIndex
{
    /// <summary>The name prefix of the search indexes, reserved for the kernel (ADR 0015).</summary>
    internal const string NamePrefix = "search.";

    /// <summary>The partition of the whole text of every code term that is not personal.</summary>
    internal const string Codes = "codes";

    /// <summary>The partition of every term from its start.</summary>
    internal const string Starts = "starts";

    /// <summary>The partition of every term from each later word start.</summary>
    internal const string Words = "words";

    /// <summary>The partitions in the order of the tiers they can prove.</summary>
    internal static IReadOnlyList<string> Partitions { get; } = [Codes, Starts, Words];

    /// <summary>The index of a record type.</summary>
    internal static string Name(string entity) => NamePrefix + entity;

    /// <summary>The definition version of a source's index: a change of the layout or of the card rebuilds it.</summary>
    internal static int Version(SearchDefinition source) => (GlobalSearch.LayoutVersion * 1000) + source.Version;

    /// <summary>A partition of a company, e.g. <c>{company}|codes</c>.</summary>
    internal static string Partition(string company, string partition) => company + "|" + partition;

    /// <summary>An entry of a card.</summary>
    /// <param name="Entry">The entry.</param>
    /// <param name="Open">True when a term declared not personal gives the key: already plaintext in the stored state, so the personal-data check skips it.</param>
    internal readonly record struct Placed(ListIndexEntry Entry, bool Open);

    /// <summary>
    /// The entries of a card in its company's partitions, each once: whole texts of the open terms, the first three runes of
    /// the personal ones.
    /// </summary>
    internal static IReadOnlyList<Placed> Entries(StreamId stream, SearchCard? card)
    {
        if (card is null)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var placed = new Dictionary<ListIndexEntry, bool>();
        foreach (var term in card.Terms)
        {
            var text = ListKeys.SearchFold(term.Text);
            if (term is { Kind: SearchTermKind.Code, Personal: false })
            {
                Add(Codes, text, term.Personal);
            }

            Add(Starts, text, term.Personal);
            foreach (var start in LaterWordStarts(text))
            {
                Add(Words, text[start..], term.Personal);
            }
        }

        return [.. placed.Select(p => new Placed(p.Key, p.Value))];

        void Add(string partition, string key, bool personal)
        {
            if (key.Length == 0)
            {
                return; // Only marks: nothing is left to find it by, and an entry needs a key.
            }

            var entry = new ListIndexEntry(Partition(company, partition), personal ? Group(key) : ListKeys.Cut(key));
            placed[entry] = placed.GetValueOrDefault(entry) || !personal;
        }
    }

    /// <summary>How a card matches a folded search text (<see cref="ListKeys.SearchText"/>), or null when no term does.</summary>
    internal static SearchMatch? Match(SearchCard card, string q)
    {
        SearchMatch? best = null;
        foreach (var term in card.Terms)
        {
            var text = ListKeys.SearchFold(term.Text);
            SearchMatch? match =
                term.Kind == SearchTermKind.Code && text == q ? SearchMatch.Exact
                : text.StartsWith(q, StringComparison.Ordinal) ? SearchMatch.Prefix
                : LaterWordStarts(text).Any(i => text.AsSpan(i).StartsWith(q, StringComparison.Ordinal)) ? SearchMatch.Word
                : null;
            if (match is { } m && (best is null || m < best))
            {
                best = m;
            }
        }

        return best;
    }

    /// <summary>
    /// The first three runes (Unicode scalar values) of a folded text, all of it when shorter: how a personal term is listed,
    /// and so the group every match of a search text is in.
    /// </summary>
    internal static string Group(string text)
    {
        var end = 0;
        var runes = 0;
        while (end < text.Length && runes < PersonalDataSortKey.PrefixLength)
        {
            end += Rune.GetRuneAt(text, end).Utf16SequenceLength;
            runes++;
        }

        return text[..end];
    }

    /// <summary>True when a group has all its three runes, so a personal term in it is listed by exactly the group.</summary>
    internal static bool IsWholeGroup(string group) => group.EnumerateRunes().Count() == PersonalDataSortKey.PrefixLength;

    /// <summary>
    /// The different groups of a folded search text's later words, in the order of the text: a match has an entry in each of
    /// them in <see cref="Words"/>.
    /// </summary>
    internal static IEnumerable<string> LaterWordGroups(string q) => LaterWordStarts(q).Select(i => Group(q[i..])).Distinct(StringComparer.Ordinal);

    /// <summary>Every word start of a text but one at its very beginning.</summary>
    private static IEnumerable<int> LaterWordStarts(string text)
    {
        for (var i = 1; i < text.Length; i++)
        {
            if (ListKeys.IsWordStart(text, i))
            {
                yield return i;
            }
        }
    }
}
