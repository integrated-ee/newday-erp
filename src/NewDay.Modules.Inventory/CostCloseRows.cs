using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The rows the period close finds pending cost adjustments by (#771, docs/adr/0064-cost-pending-close-rows.md), so it reads
/// nothing of the items and locations that are costed. Cost pending stays derived: postings write the last movement of each
/// item and location (<see cref="PostedCategory"/>), cost batches write how far they got (<see cref="ReachedCategory"/>), and
/// the close compares the two. Cost notices, which come without a movement, have a list of their own
/// (<see cref="NotifiedCategory"/>). Whether one found so blocks, from which date and why is still decided from its cost
/// stream, its next movement row and its cost inbox (<see cref="CostCloseBlockers"/>). Only the kernel writes the rows, from
/// the events and record saves they follow.
/// </summary>
/// <remarks>
/// <para>
/// <b>No row is written by postings and by costing.</b> A command locks every row it writes, and the costing worker never takes
/// a lock a posting takes (the design doc, "Costing"). A single list of what is pending would need both: a posting puts an
/// item and location in, a cost batch takes it out.
/// </para>
/// <para>
/// <b>The lists forget at the period close.</b> <c>period.closed</c> takes out what moved last before the period's first day;
/// the event has no last day, so the period's own movements stay until the next close. The lists hold what moved since then,
/// not the catalogue, however many items it has. This assumes that a period closes only when nothing dated on or before its
/// last day is pending. The blocker <c>cost.pending</c> is hard, but nothing enforces that it stays: a provider that runs
/// after this module's, such as a plugin's, can leave it out (#909). What was pending is then forgotten too, until the item
/// moves at the location again.
/// </para>
/// <para>
/// The keys are a function of the stream and the event alone (ADR 0017), not of the stream's states (ADR 0045): the kernel
/// reads the rows of an event ahead in one round trip only when no registration of its type is state-aware (#786), and these
/// are the events of every posting and every cost batch.
/// </para>
/// </remarks>
public static class CostCloseRows
{
    /// <summary>
    /// <c>inventory.cost-posted/{company}:{bucket}</c> (<see cref="CostPostedRow"/>): the last movement of each item and
    /// location. Written by postings and by <c>period.close</c>. A posting rewrites the whole row of each item and location it
    /// moves, so a company has <see cref="PostedBuckets"/> of them. The bucket is the <see cref="Bucket"/> of the
    /// <see cref="Pair"/>, three digits. An existing database has its rows under these keys: another number of them needs a refold.
    /// </summary>
    public const string PostedCategory = "inventory.cost-posted";

    /// <summary>
    /// <c>inventory.cost-reached/{company}:{bucket}</c> (<see cref="CostReachedRow"/>): the last movement costed of each item and
    /// location, and those with a forwarding page left. Written by cost batches and by <c>period.close</c>. The keys are as
    /// <see cref="PostedCategory"/>'s, with <see cref="ReachedBuckets"/> rows.
    /// </summary>
    public const string ReachedCategory = "inventory.cost-reached";

    /// <summary>
    /// <c>inventory.cost-notified/{company}</c> (<see cref="CostNotifiedRow"/>): the items and locations with an unapplied cost
    /// notice. Written when an inbox gets its first unapplied notice or its last one is applied, both by costing commands.
    /// </summary>
    public const string NotifiedCategory = "inventory.cost-notified";

    /// <summary>
    /// The number of <see cref="PostedCategory"/> rows per company. Two postings that move different items wait for each other
    /// when they write the same row, so there are many: two documents of 5 lines share a row in 9 % of cases, two of 10 lines
    /// in 32 %. Each row is one more name for a close to read and one more row for it to write (ADR 0064).
    /// </summary>
    public const int PostedBuckets = 256;

    /// <summary>The number of <see cref="ReachedCategory"/> rows per company: only cost batches wait for them.</summary>
    public const int ReachedBuckets = 8;

    /// <summary>The events <see cref="PostedCategory"/> follows.</summary>
    internal static IReadOnlyCollection<Type> PostedEvents { get; } = [typeof(StockMovementPosted), typeof(PeriodClosed)];

    /// <summary>The events <see cref="ReachedCategory"/> follows.</summary>
    internal static IReadOnlyCollection<Type> ReachedEvents { get; } = [typeof(CostApplied), typeof(PeriodClosed)];

    /// <summary>What a stock stream's inbox target starts with (<c>stock:</c>); the rest is its <see cref="Pair"/>.</summary>
    private static readonly string StockTargetPrefix = InventoryM2Streams.StockTarget("", "")[..^1];

    /// <summary>An item and location as the rows hold it: <c>{item}:{location}</c>, the blocker's subject (a code has no ':').</summary>
    /// <param name="itemNo">The item.</param>
    /// <param name="locationCode">The location.</param>
    public static string Pair(string itemNo, string locationCode) => itemNo + ":" + locationCode;

    /// <summary>
    /// The bucket of an item and location: the unsigned 64-bit FNV-1a hash of the pair (offset basis 14695981039346656037,
    /// prime 1099511628211, as the other close rows, period-close decision 19) modulo <paramref name="buckets"/>.
    /// </summary>
    /// <param name="pair">The <see cref="Pair"/>.</param>
    /// <param name="buckets"><see cref="PostedBuckets"/> or <see cref="ReachedBuckets"/>.</param>
    public static int Bucket(string pair, int buckets)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var hash = 14695981039346656037UL;
        foreach (var ch in pair)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return (int)(hash % (ulong)buckets);
    }

    /// <summary>A company's <see cref="PostedCategory"/> row of one bucket.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, from 0.</param>
    public static StreamId PostedRow(CompanyId company, int bucket) => StreamId.For(PostedCategory, Key(Text(company), bucket));

    /// <summary>A company's <see cref="ReachedCategory"/> row of one bucket.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, from 0.</param>
    public static StreamId ReachedRow(CompanyId company, int bucket) => StreamId.For(ReachedCategory, Key(Text(company), bucket));

    /// <summary>A company's <see cref="NotifiedCategory"/> row.</summary>
    /// <param name="company">The company.</param>
    public static StreamId NotifiedRow(CompanyId company) => StreamId.For(NotifiedCategory, Text(company));

    private static string Text(CompanyId company) => company.Value.ToString("D", CultureInfo.InvariantCulture);

    private static string Key(string company, int bucket) => company + ":" + bucket.ToString("D3", CultureInfo.InvariantCulture);

    private static string[] Keys(string company, int buckets) => [.. Enumerable.Range(0, buckets).Select(bucket => Key(company, bucket))];

    // ---- what the close and the worker's retry read --------------------------------------------------------------------------

    /// <summary>Every row of a company.</summary>
    /// <param name="company">The company.</param>
    internal static IEnumerable<StreamId> Rows(CompanyId company) =>
    [
        .. Enumerable.Range(0, PostedBuckets).Select(bucket => PostedRow(company, bucket)),
        .. Enumerable.Range(0, ReachedBuckets).Select(bucket => ReachedRow(company, bucket)),
        NotifiedRow(company),
    ];

    /// <summary>
    /// The items and locations with costing work left, on whatever date, by <see cref="Pair"/>: a movement past the last one
    /// costed, a forwarding page or a notice. What postings wrote is read by the answer it gives, so a posting makes a close
    /// decide again only when it makes an item and location pending, not when it moves one that is pending already.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="reads">The read context.</param>
    internal static IReadOnlyDictionary<string, CostWork> Listed(CompanyId company, IReadContext reads)
    {
        var notified = (reads.Get<CostNotifiedRow>(NotifiedRow(company))?.Pairs ?? []).ToHashSet(StringComparer.Ordinal);
        var paged = new HashSet<string>(StringComparer.Ordinal);
        var reached = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var bucket = 0; bucket < ReachedBuckets; bucket++)
        {
            var row = reads.Get<CostReachedRow>(ReachedRow(company, bucket));
            paged.UnionWith(row?.Paged ?? []);
            foreach (var costed in row?.Pairs ?? [])
            {
                reached[costed.Pair] = costed.Version;
            }
        }

        var listed = new HashSet<string>(notified.Concat(paged), StringComparer.Ordinal);
        for (var bucket = 0; bucket < PostedBuckets; bucket++)
        {
            // Use takes no collection; a code has no comma.
            var pending = reads.Use<CostPostedRow, string>(
                PostedRow(company, bucket),
                r => string.Join(',', (r?.Pairs ?? []).Where(last => last.Version > reached.GetValueOrDefault(last.Pair)).Select(last => last.Pair)));
            listed.UnionWith(pending.Split(',', StringSplitOptions.RemoveEmptyEntries));
        }

        return listed.ToDictionary(
            pair => pair,
            pair => new CostWork(reached.GetValueOrDefault(pair), paged.Contains(pair), notified.Contains(pair)),
            StringComparer.Ordinal);
    }

    // ---- inventory.cost-posted -----------------------------------------------------------------------------------------------

    /// <summary>The rows an event changes: its item and location's, or every row of the company when a period closes.</summary>
    internal static IReadOnlyList<string> PostedKeys(StreamId stream, Event @event) => @event switch
    {
        StockMovementPosted moved => [Key(InventoryStreams.CompanyOf(stream), Bucket(Pair(moved.ItemNo, moved.LocationCode), PostedBuckets))],
        PeriodClosed => Keys(InventoryStreams.CompanyOf(stream), PostedBuckets),
        _ => [],
    };

    internal static CostPostedRow? FoldPosted(string key, CostPostedRow? row, Event @event) => @event switch
    {
        StockMovementPosted moved => new CostPostedRow(Put(AsImmutable(row?.Pairs), new CostVersion(Pair(moved.ItemNo, moved.LocationCode), moved.Version, moved.PostingDate))),
        PeriodClosed closed when row is not null => new CostPostedRow(From(closed.Start, row.Pairs)),
        _ => row,
    };

    // ---- inventory.cost-reached ----------------------------------------------------------------------------------------------

    /// <summary>The rows an event changes: its item and location's, or every row of the company when a period closes.</summary>
    internal static IReadOnlyList<string> ReachedKeys(StreamId stream, Event @event) => @event switch
    {
        CostApplied applied => [Key(InventoryStreams.CompanyOf(stream), Bucket(Pair(applied.ItemNo, applied.LocationCode), ReachedBuckets))],
        PeriodClosed => Keys(InventoryStreams.CompanyOf(stream), ReachedBuckets),
        _ => [],
    };

    /// <summary>
    /// Folds a row. A notice run, a forwarding page and a cycle settlement cost no movement (their range is empty), so they
    /// leave the version where it was; every batch says which forwarding pages are left after it.
    /// </summary>
    internal static CostReachedRow? FoldReached(string key, CostReachedRow? row, Event @event)
    {
        switch (@event)
        {
            case CostApplied applied:
                var pair = Pair(applied.ItemNo, applied.LocationCode);
                var pairs = AsImmutable(row?.Pairs);
                return new CostReachedRow(
                    applied.ToVersion >= applied.FromVersion ? Put(pairs, new CostVersion(pair, applied.ToVersion, applied.MovementDate)) : pairs,
                    Put(AsImmutable(row?.Paged), pair, applied.Forwarding is { Count: > 0 }));

            case PeriodClosed closed when row is not null:
                return row with { Pairs = From(closed.Start, row.Pairs) };

            default:
                return row;
        }
    }

    // ---- inventory.cost-notified ---------------------------------------------------------------------------------------------

    /// <summary>True when the inbox has a notice that is not applied.</summary>
    private static bool Waits(CostInboxState? inbox) => inbox is not null && inbox.Applied < inbox.Counter;

    /// <summary>The row a save of a cost inbox changes: the company's, when an item and location gets its first unapplied notice or its last one is applied.</summary>
    internal static IReadOnlyList<string> NotifiedKeys(StreamId record, CostInboxState? before, CostInboxState after) =>
        after.Target.StartsWith(StockTargetPrefix, StringComparison.Ordinal) && Waits(before) != Waits(after)
            ? [InventoryStreams.CompanyOf(record)]
            : [];

    internal static CostNotifiedRow? FoldNotified(string key, CostNotifiedRow? row, StreamId record, CostInboxState? before, CostInboxState after) =>
        new(Put(AsImmutable(row?.Pairs), after.Target[StockTargetPrefix.Length..], Waits(after)));

    // ---- the rows' lists -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The entries as an immutable list: built once from a row read from storage, then handed from fold to fold within the
    /// plan, so a fold is a binary search and one insert, removal or replacement, not a copy of the row. It serializes as the
    /// list it holds.
    /// </summary>
    private static ImmutableList<T> AsImmutable<T>(IReadOnlyList<T>? entries) =>
        entries as ImmutableList<T> ?? (entries is null ? ImmutableList<T>.Empty : ImmutableList.CreateRange(entries));

    private static ImmutableList<CostVersion> Put(ImmutableList<CostVersion> entries, CostVersion entry)
    {
        var at = entries.BinarySearch(entry, ByPair.Instance);
        return at >= 0 ? entries.SetItem(at, entry) : entries.Insert(~at, entry);
    }

    private static ImmutableList<string> Put(ImmutableList<string> entries, string entry, bool listed)
    {
        var at = entries.BinarySearch(entry, StringComparer.Ordinal);
        return at >= 0
            ? listed ? entries : entries.RemoveAt(at)
            : listed ? entries.Insert(~at, entry) : entries;
    }

    /// <summary>The entries dated on or after a day.</summary>
    private static ImmutableList<CostVersion> From(DateOnly day, IReadOnlyList<CostVersion> entries) => [.. entries.Where(e => e.Date >= day)];

    private sealed class ByPair : IComparer<CostVersion>
    {
        public static readonly ByPair Instance = new();

        public int Compare(CostVersion? x, CostVersion? y) => string.CompareOrdinal(x?.Pair, y?.Pair);
    }
}

/// <summary>An item and location with costing work left, as far as the close rows tell it (<see cref="CostCloseRows.Listed"/>).</summary>
/// <param name="Costed">The last movement costed; 0 when the rows know none, as when it was dated before the last closed period.</param>
/// <param name="Paged">A forwarding page is left.</param>
/// <param name="Notified">A cost notice is not applied.</param>
internal sealed record CostWork(long Costed, bool Paged, bool Notified);

/// <summary>
/// A movement of an item and location, as the close rows hold it. It is stored as one text, <c>FILTER:SHOP 3 2026-11-05</c>: a
/// posting writes every entry of its row again, and as an object with three members each would take twice the space.
/// </summary>
/// <param name="Pair"><c>{item}:{location}</c>.</param>
/// <param name="Version">The movement's stock version: versions count the movements of an item and location.</param>
/// <param name="Date">The movement's posting date.</param>
[JsonConverter(typeof(CostVersionConverter))]
public sealed record CostVersion(string Pair, long Version, DateOnly Date);

/// <summary>Stores a <see cref="CostVersion"/> as <c>{pair} {version} {yyyy-MM-dd}</c>. An existing database has its rows in this form.</summary>
public sealed class CostVersionConverter : JsonConverter<CostVersion>
{
    private const string Day = "yyyy-MM-dd";

    /// <inheritdoc/>
    public override CostVersion Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // From the end, so it does not matter what an item number or a location code may hold.
        var text = reader.GetString() ?? "";
        var date = text.LastIndexOf(' ');
        var version = date > 0 ? text.LastIndexOf(' ', date - 1) : -1;
        return version > 0
            && long.TryParse(text.AsSpan(version + 1, date - version - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && DateOnly.TryParseExact(text.AsSpan(date + 1), Day, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? new CostVersion(text[..version], number, day)
            : throw new JsonException($"'{text}' is not an item and location, a version and a date.");
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, CostVersion value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStringValue(value.Pair + " " + value.Version.ToString(CultureInfo.InvariantCulture) + " " + value.Date.ToString(Day, CultureInfo.InvariantCulture));
    }
}

/// <summary>A row of <see cref="CostCloseRows.PostedCategory"/>.</summary>
/// <param name="Pairs">The last movement of each item and location of the bucket, in ordinal order of the pair, without those that moved last before the last closed period.</param>
public sealed record CostPostedRow(IReadOnlyList<CostVersion> Pairs);

/// <summary>A row of <see cref="CostCloseRows.ReachedCategory"/>.</summary>
/// <param name="Pairs">The last movement costed of each item and location of the bucket, in ordinal order of the pair, without those dated before the last closed period.</param>
/// <param name="Paged">The items and locations with a forwarding page left, in ordinal order.</param>
public sealed record CostReachedRow(IReadOnlyList<CostVersion> Pairs, IReadOnlyList<string> Paged);

/// <summary>The row of <see cref="CostCloseRows.NotifiedCategory"/>.</summary>
/// <param name="Pairs">The items and locations with an unapplied cost notice, as <c>{item}:{location}</c>, in ordinal order.</param>
public sealed record CostNotifiedRow(IReadOnlyList<string> Pairs);
