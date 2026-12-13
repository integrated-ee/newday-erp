using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// Search, filters, date ranges, sort and keyset paging for a list read whole in memory within its cap
/// (docs/specs/list-usability-2.md "Read cost", open question 5): setup lists, calendars, projects, resources, time and
/// expenses, contracts, schedules, people and inbound e-invoices. What the row type declares (<see cref="SearchableAttribute"/>,
/// <see cref="FilterAttribute"/>, <see cref="RangeFilterAttribute"/>, <see cref="SortableAttribute"/>) is applied to the rows
/// exactly as the list-index lists apply it, and the cursor is bound to the query and company it was made for (LV9, LU27).
/// A cursor holds only the last row's key (its id or code), never a value it was sorted by (review m2 of #364).
/// Pure; no clock, no culture.
/// </summary>
public static class ListPaging
{
    // A cursor of an in-memory list page: "m2." + 16 hex digits of the query's hash + "." + base64url of the last row's key.
    private const string Prefix = "m2.";

    /// <summary>
    /// The page of <paramref name="rows"/> the request asks for: the rows whose searchable members match the search (word
    /// starts, as <see cref="ListKeys.SearchMatches"/>), whose filter members equal each filter (exactly; ids as GUIDs in any
    /// notation, yes/no as <c>true</c> / <c>false</c>), whose range members lie within each range, ordered by the request's
    /// sort (or the row type's default order, or the key) and then by the row's key in the same direction, so a descending
    /// sort is the exact reverse of the ascending one; at most <see cref="QueryRequest.Limit"/> rows after the cursor's row.
    /// </summary>
    /// <typeparam name="TRow">The row type of the query.</typeparam>
    /// <param name="scope">The read scope: its tenant and company bind the cursor.</param>
    /// <param name="rows">Every row of the list, in any order.</param>
    /// <param name="request">The request.</param>
    /// <param name="key">The list's key, unique per row (a code or number in its order, else the id); null for the row's <c>Id</c>.</param>
    /// <param name="sortKeys">
    /// The order of a sortable column where it is not the default for its type (text in the scope's collation, dates and moments
    /// chronologically): e.g. a code compared ordinally or a document number in number order (<see cref="ListKeys.Number"/>).
    /// </param>
    /// <exception cref="FormatException">The request's cursor is not one this list made for this query, or its row is gone.</exception>
    /// <exception cref="ArgumentException">The request sorts by, filters by or ranges a member the row type does not declare so.</exception>
    public static QueryPage Page<TRow>(
        ReadScope scope, IEnumerable<TRow> rows, QueryRequest request, Func<TRow, string>? key = null, IReadOnlyDictionary<string, Func<TRow, string?>>? sortKeys = null)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Limit, 1, nameof(request));
        var members = ReadMembers.Of(typeof(TRow));
        key ??= IdOf<TRow>();
        var sort = request.Sort ?? DefaultSort(members);
        Func<TRow, string?>? column = null;
        if (sort is not null)
        {
            column = sortKeys?.GetValueOrDefault(sort.Field) ?? ColumnKey<TRow>(Member(members, sort.Field, typeof(SortableAttribute)), scope.Collation ?? TextCollation.Invariant);
        }

        var keep = Keep<TRow>(members, request);
        var hash = Hash(scope, typeof(TRow).FullName ?? typeof(TRow).Name, sort, request);
        var descending = sort?.Descending ?? false;
        var after = request.After is null ? null : Decode(request.After, hash);

        var ordered = rows
            .Where(keep)
            .Select(r => (Row: r, Id: key(r), Order: column is null ? key(r) : ListKeys.Join(column(r) ?? "", key(r))));
        var sorted = (descending ? ordered.OrderByDescending(r => r.Order, ListIndexOrder.Comparer) : ordered.OrderBy(r => r.Order, ListIndexOrder.Comparer)).ToList();

        // Resume after the cursor's row, found by its key in the sorted rows; a row no longer listed ends the paging (LU27).
        var start = 0;
        if (after is not null)
        {
            var at = sorted.FindIndex(r => string.Equals(r.Id, after, StringComparison.Ordinal));
            start = at >= 0 ? at + 1 : throw new FormatException("The cursor's row is no longer in this list; start again from the first page.");
        }

        var page = sorted.Skip(start).Take(request.Limit).ToList();
        return new QueryPage([.. page.Select(r => (object)r.Row)], sorted.Count > start + request.Limit ? Encode(page[^1].Id, hash) : null);
    }

    /// <summary>
    /// True when the row satisfies every condition of the request as <see cref="Page{TRow}"/> applies them: the search, each
    /// equality filter and each date range of the row type's members.
    /// </summary>
    /// <typeparam name="TRow">The row type of the query.</typeparam>
    /// <param name="request">The request.</param>
    /// <exception cref="ArgumentException">The request filters by or ranges a member the row type does not declare so.</exception>
    public static Func<TRow, bool> Keep<TRow>(QueryRequest request)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(request);
        return Keep<TRow>(ReadMembers.Of(typeof(TRow)), request);
    }

    /// <summary>A filter value as the row holds it: yes/no as <c>true</c> / <c>false</c>, a reference by its id, a GUID in its <c>D</c> form, other text as it is.</summary>
    /// <param name="value">The member's value.</param>
    public static string? FilterText(object? value) => value switch
    {
        null => null,
        bool b => b ? "true" : "false",
        string s => s,
        RecordRef r => r.Id,
        Guid g => g.ToString("D"),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary>True when a row's filter value equals the requested one: exactly (ordinal), or as the same GUID in any notation.</summary>
    /// <param name="value">The row's value (<see cref="FilterText"/>).</param>
    /// <param name="wanted">The filter's value.</param>
    public static bool FilterEquals(string? value, string wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        return value is not null
            && (string.Equals(value, wanted, StringComparison.Ordinal)
                || (Guid.TryParse(value, CultureInfo.InvariantCulture, out var a) && Guid.TryParse(wanted, CultureInfo.InvariantCulture, out var b) && a == b));
    }

    private static Func<TRow, bool> Keep<TRow>(IReadOnlyList<ReadMember> members, QueryRequest request)
    {
        var conditions = new List<Func<TRow, bool>>();
        if (ListKeys.SearchText(request.Search).Length > 0)
        {
            // A redacted reader's search never reads an untrusted member (spec agent-redaction decision 7).
            var searchable = members.Where(m => m.Has<SearchableAttribute>() && (request.SeesUntrustedText || !m.Has<UntrustedTextAttribute>())).ToArray();
            var q = request.Search;
            conditions.Add(r => ListKeys.SearchMatches(q, [.. searchable.Select(m => m.Property.GetValue(r) as string)]));
        }

        foreach (var (name, value) in request.Filters)
        {
            var member = Member(members, name, typeof(FilterAttribute));
            conditions.Add(r => FilterEquals(FilterText(member.Property.GetValue(r)), value));
        }

        foreach (var (name, range) in request.Ranges)
        {
            var member = Member(members, name, typeof(RangeFilterAttribute));
            conditions.Add(r => member.Property.GetValue(r) is DateOnly date && (range.From is not { } from || date >= from) && (range.To is not { } to || date <= to));
        }

        foreach (var (name, range) in request.AmountRanges)
        {
            var member = Member(members, name, typeof(RangeFilterAttribute));
            conditions.Add(r => InAmountRange(range, member.Property.GetValue(r) as decimal?));
        }

        return r => conditions.TrueForAll(c => c(r));
    }

    /// <summary>True when an amount lies within an amount range (both ends inclusive); a missing amount never does.</summary>
    /// <param name="range">The range, or null for none.</param>
    /// <param name="amount">The amount.</param>
    public static bool InAmountRange(QueryAmountRange? range, decimal? amount) =>
        range is null || (amount is { } value && (range.From is not { } from || value >= from) && (range.To is not { } to || value <= to));

    private static QuerySort? DefaultSort(IReadOnlyList<ReadMember> members) =>
        members.FirstOrDefault(m => m.Get<SortableAttribute>() is { Default: not SortOrder.None }) is { } m
            ? new QuerySort(m.Name, m.Get<SortableAttribute>()!.Default == SortOrder.Descending)
            : null;

    private static ReadMember Member(IReadOnlyList<ReadMember> members, string name, Type attribute) =>
        members.FirstOrDefault(m => m.Name == name && m.Attributes.Any(a => a.GetType() == attribute))
        ?? throw new ArgumentException($"'{name}' is not a member the row type marks [{attribute.Name.Replace("Attribute", "", StringComparison.Ordinal)}].", nameof(name));

    private static Func<TRow, string> IdOf<TRow>()
    {
        var id = typeof(TRow).GetProperty("Id") ?? throw new ArgumentException($"Row type {typeof(TRow).Name} has no Id.", nameof(TRow));
        return r => id.GetValue(r)?.ToString() ?? "";
    }

    /// <summary>
    /// A column's order by its type: text in the company's collation (<see cref="ReadScope.Collation"/>, else upper-cased as
    /// <see cref="ListKeys.Text(string?)"/>; docs/specs/list-usability-2.md section 7), dates and moments chronologically;
    /// null first.
    /// </summary>
    private static Func<TRow, string?> ColumnKey<TRow>(ReadMember member, TextCollation collation)
    {
        var type = Nullable.GetUnderlyingType(member.Property.PropertyType) ?? member.Property.PropertyType;
        Func<object, string> key = type switch
        {
            _ when type == typeof(string) => v => ListKeys.Text((string)v, collation),
            _ when type == typeof(DateOnly) => v => ListKeys.Date((DateOnly)v),
            _ when type == typeof(DateTimeOffset) => v => ListKeys.Moment((DateTimeOffset)v),
            _ when type == typeof(bool) => v => (bool)v ? "1" : "0",
            _ when type == typeof(RecordRef) => v => ListKeys.Text(((RecordRef)v).Label, collation),
            _ => throw new ArgumentException($"Member '{member.Name}' of type {type.Name} has no list order; give its sort key.", nameof(member)),
        };
        return r => member.Property.GetValue(r) is { } value ? key(value) : null;
    }

    /// <summary>
    /// A cursor for a list that pages itself (e.g. over a read model): <paramref name="key"/> (the last row's place, which
    /// must hold no personal data) bound to the scope's tenant and company, the list, the sort and the request's search,
    /// filters and ranges, as <see cref="Page{TRow}"/>'s cursors are (LU27).
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="list">The list's name.</param>
    /// <param name="sort">The order the page was read in.</param>
    /// <param name="request">The request.</param>
    /// <param name="key">Where the next page starts.</param>
    public static string Cursor(ReadScope scope, string list, QuerySort? sort, QueryRequest request, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Encode(key, Hash(scope, list, sort, request));
    }

    /// <summary>The key of a cursor <see cref="Cursor"/> made for this very query.</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="list">The list's name.</param>
    /// <param name="sort">The order of the request.</param>
    /// <param name="request">The request.</param>
    /// <param name="cursor">The cursor.</param>
    /// <exception cref="FormatException">The cursor was made for another list, query, company or tenant, or is not one.</exception>
    public static string CursorKey(ReadScope scope, string list, QuerySort? sort, QueryRequest request, string cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        return Decode(cursor, Hash(scope, list, sort, request));
    }

    private static ulong Hash(ReadScope scope, string list, QuerySort? sort, QueryRequest request)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        // A cursor is valid only in the order it was made in: a company collation other than the invariant one is part of
        // the hash (list-usability-2 section 7), so a cursor of another order is refused, never skipping or repeating rows.
        var collation = scope.Collation ?? TextCollation.Invariant;
        return collation.Name == TextCollation.Invariant.Name
            ? ListCursors.Hash([scope.Tenant.ToString(), scope.Company.Value.ToString("D"), list, sort?.ToParameter() ?? ""], request)
            : ListCursors.Hash([scope.Tenant.ToString(), scope.Company.Value.ToString("D"), list, sort?.ToParameter() ?? "", FormattableString.Invariant($"{collation.Name}@{collation.Version}")], request);
    }

    private static string Encode(string key, ulong hash) =>
        Prefix + hash.ToString("x16", CultureInfo.InvariantCulture) + "." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(key)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Decode(string cursor, ulong hash)
    {
        if (!cursor.StartsWith(Prefix, StringComparison.Ordinal)
            || cursor.Length < Prefix.Length + 17
            || cursor[Prefix.Length + 16] != '.'
            || !string.Equals(cursor.Substring(Prefix.Length, 16), hash.ToString("x16", CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            throw new FormatException("Not a cursor of this list with this search, sort and filters.");
        }

        var text = cursor[(Prefix.Length + 17)..].Replace('-', '+').Replace('_', '/');
        text += (text.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new FormatException("Not a cursor of this list.") };
        try
        {
            return new System.Text.UTF8Encoding(false, true).GetString(Convert.FromBase64String(text));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            throw new FormatException("Not a cursor of this list.", e);
        }
    }
}

/// <summary>What a list cursor is bound to (docs/specs/slice-4/list-usability.md LU27): a hash of the list and the request's conditions.</summary>
internal static class ListCursors
{
    /// <summary>
    /// FNV-1a (64 bit) of <paramref name="parts"/> and the request's search, filters (their values as given) and ranges. It
    /// keeps a cursor to the query it was made for; it is no secret and no access control (the read scope is).
    /// </summary>
    internal static ulong Hash(IEnumerable<string> parts, QueryRequest request)
    {
        var all = new List<string>(parts) { ListKeys.SearchText(request.Search) };
        all.AddRange(request.Filters.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => "f:" + f.Key + "=" + f.Value));
        all.AddRange(request.Ranges.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r =>
            "r:" + r.Key + "=" + r.Value.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".." + r.Value.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        all.AddRange(request.AmountRanges.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r =>
            "a:" + r.Key + "=" + Normal(r.Value.From) + ".." + Normal(r.Value.To)));
        // An amount as its value: -12.40 and -12.4 bind one cursor.
        static string? Normal(decimal? amount) => amount is { } value ? (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) : null;

        var hash = 14695981039346656037UL;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(string.Join('\n', all)))
        {
            hash = (hash ^ b) * 1099511628211UL;
        }

        return hash;
    }
}
