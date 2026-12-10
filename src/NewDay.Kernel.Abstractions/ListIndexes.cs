namespace NewDay.Kernel;

/// <summary>
/// One entry a list index holds for a state (docs/specs/paged-read-models.md, L1-L12): the state is listed in
/// <see cref="Partition"/> (e.g. <c>{company}</c> for a company's whole list, <c>{company}|customer:{id}</c> for one
/// customer's documents) at <see cref="SortKey"/>. Rows of a partition are ordered by sort key (ordinal), then by
/// stream key, so equal sort keys never hide a row. Both texts must be non-empty and free of NUL characters; an
/// entry that is not is refused <see cref="KernelErrorCodes.InvalidIndexKey"/>.
/// </summary>
/// <param name="Partition">The partition the state is listed in.</param>
/// <param name="SortKey">Where in the partition, compared ordinally.</param>
public sealed record ListIndexEntry(string Partition, string SortKey);

/// <summary>
/// Where the next page of a list index starts: the sort key and stream key of the last row of the previous page
/// (<see cref="ListIndexRow.Cursor"/>). <see cref="Encode"/> makes the opaque text a query hands out as
/// <see cref="QueryPage.Next"/>; <see cref="Decode"/> reads it back.
/// </summary>
/// <param name="SortKey">The last row's sort key.</param>
/// <param name="StreamKey">The last row's stream key.</param>
public sealed record ListIndexCursor(string SortKey, string StreamKey)
{
    // "i1." then base64url (no padding) of the UTF-8 of "{sort key length}:{sort key}{stream key}": the length keeps
    // the two keys apart whatever they contain, and the prefix tells a list index cursor from QueryPaging's "k1.".
    private const string Prefix = "i1.";

    private static readonly System.Text.UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The cursor as opaque, URL-safe text (letters, digits, '-', '_' and '.').</summary>
    public string Encode()
    {
        var payload = Strict.GetBytes(SortKey.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + SortKey + StreamKey);
        return Prefix + Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Reads a cursor made by <see cref="Encode"/>.</summary>
    /// <param name="text">The text.</param>
    /// <exception cref="FormatException">The text is not a cursor <see cref="Encode"/> made.</exception>
    public static ListIndexCursor Decode(string text)
    {
        if (text is null || !text.StartsWith(Prefix, StringComparison.Ordinal) || text.Length == Prefix.Length)
        {
            throw new FormatException("Not a cursor of this list.");
        }

        var base64 = text[Prefix.Length..].Replace('-', '+').Replace('_', '/');
        base64 += (base64.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new FormatException("Not a cursor of this list.") };
        string payload;
        try
        {
            payload = Strict.GetString(Convert.FromBase64String(base64));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            throw new FormatException("Not a cursor of this list.", e);
        }

        var colon = payload.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0
            || !int.TryParse(payload.AsSpan(0, colon), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length)
            || length > payload.Length - colon - 1
            || payload.AsSpan(0, colon).ToString() != length.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            throw new FormatException("Not a cursor of this list.");
        }

        // No key holds a NUL character (the catalog refuses such entries, and PostgreSQL text cannot hold one), so a
        // cursor with one was forged; refusing it here keeps it from reaching the database as a 500.
        if (payload.Contains('\0', StringComparison.Ordinal))
        {
            throw new FormatException("Not a cursor of this list.");
        }

        var cursor = new ListIndexCursor(payload.Substring(colon + 1, length), payload[(colon + 1 + length)..]);

        // Only the text Encode makes: anything else (padding variants, other alphabets) is not a cursor.
        return cursor.Encode() == text ? cursor : throw new FormatException("Not a cursor of this list.");
    }
}

/// <summary>A read of one page of a list index partition.</summary>
/// <param name="Index">The index name, as registered with <c>IModuleBuilder.ListIndex</c>.</param>
/// <param name="Partition">The partition.</param>
/// <param name="Limit">The most rows; at least 1.</param>
public sealed record ListIndexRead(string Index, string Partition, int Limit)
{
    /// <summary>Only rows after this one in the read's direction; null for the first page.</summary>
    public ListIndexCursor? After { get; init; }

    /// <summary>True for the greatest sort key first (documents newest first); stream keys then run descending too.</summary>
    public bool Descending { get; init; }

    /// <summary>Only rows whose sort key starts with this text (ordinal); null or empty for every row.</summary>
    public string? Prefix { get; init; }
}

/// <summary>A row of a list index page: the entry's sort key and the listed state as committed.</summary>
/// <param name="SortKey">The entry's sort key.</param>
/// <param name="Row">The listed stream or record with its committed version and state.</param>
public sealed record ListIndexRow(string SortKey, StateRow Row)
{
    /// <summary>The cursor of a page that ends at this row.</summary>
    public ListIndexCursor Cursor => new(SortKey, Row.Stream.Key);
}

/// <summary>
/// The order of list index keys: Unicode code point order, which is the byte order of their UTF-8 and so PostgreSQL's
/// <c>COLLATE "C"</c>. It equals ordinal (UTF-16) order except that characters above U+FFFF sort after U+E000–U+FFFF,
/// as they do in PostgreSQL; both kernels page in this order, so they give identical pages (docs/specs/paged-read-models.md L9).
/// </summary>
public static class ListIndexOrder
{
    /// <summary>The order as a comparer.</summary>
    public static IComparer<string> Comparer { get; } = Comparer<string>.Create(Compare);

    /// <summary>Compares two keys by code point; null first.</summary>
    /// <param name="a">The first key.</param>
    /// <param name="b">The second key.</param>
    public static int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }

        if (a is null || b is null)
        {
            return a is null ? -1 : 1;
        }

        var common = a.AsSpan().CommonPrefixLength(b);
        return common == Math.Min(a.Length, b.Length) ? a.Length.CompareTo(b.Length) : Rank(a[common]).CompareTo(Rank(b[common]));

        // Surrogates (the halves of characters above U+FFFF) rank above U+E000–U+FFFF; everything else keeps its value.
        static int Rank(char c) => c >= '' ? c - 0x800 : c >= '\uD800' ? c + 0x2000 : c;
    }
}
