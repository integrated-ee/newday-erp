using System.Collections.Immutable;
using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The open set the period-close warning <c>e-invoice.not-posted</c> reads (#773, spec period-close PC53–PC55): the
/// company's inbound e-invoices with a parsed invoice that are neither converted to a purchase invoice nor discarded,
/// and only those, with what the warning needs of each (issue date, number). A received file that needs attention, a
/// credit note and a recorded duplicate are open too, as the warning has always counted them; an unreadable file never
/// is (it has no date). A synchronous projection in 16 bucket rows per company,
/// <c>e-invoicing.inbound-open/{company}:{bucket}</c>: the bucket is the unsigned 64-bit FNV-1a hash of the inbound id's
/// "D" text (offset basis 14695981039346656037, prime 1099511628211, as the kernel's lock keys and the projects' close
/// rows, period-close decision 19) modulo 16, as two digits <c>00</c> to <c>15</c>; changing it is a refold. Each
/// inbound e-invoice is in its own bucket's row and in no other.
/// </summary>
/// <remarks>
/// <para>
/// Pure folds, no reads and no clock. The keys are state-aware (ADR 0045): the key function sees the inbound stream's
/// state before and after the event and gives the bucket's key only when the inbound e-invoice enters or leaves the open
/// set or what the row holds of it changes (received or recorded as a duplicate with a parsed invoice, discarded,
/// reopened, converted), and none otherwise (discarding an unreadable file), so such an event writes no row and takes no
/// lock on one. Accepting a duplicate, assigning a vendor and proposing lines are not folded at all (<see cref="Events"/>).
/// </para>
/// <para>
/// Buckets, not one row (decision 19): a discard or a reopen locks only its inbound e-invoice today, and a receive its
/// file's hash row, its number's row and its issue month's row, so one row per company would make commands wait for each
/// other that do not wait now. Each of these commands touches one inbound e-invoice, so the open set adds one name to its
/// plan; the close reads the 16 rows.
/// </para>
/// </remarks>
public static class InboundOpenSet
{
    /// <summary>The category of the open-set rows.</summary>
    public const string Category = "e-invoicing.inbound-open";

    /// <summary>The number of bucket rows per company.</summary>
    public const int Buckets = 16;

    /// <summary>
    /// The events that can change whether an inbound e-invoice is open, or what the row holds of it: a receive, a recorded
    /// duplicate, a discard, a reopen and a conversion. Not folded: assigning a vendor and proposing lines change neither,
    /// and neither does accepting a duplicate (it is accepted only from status duplicate, which is open exactly when its
    /// received status is, and the received invoice stays the same).
    /// </summary>
    internal static readonly Type[] Events =
    [
        typeof(EInvoiceReceived), typeof(EInvoiceDuplicateReceived), typeof(InboundEInvoiceDiscarded),
        typeof(InboundEInvoiceReopened), typeof(InboundEInvoiceConverted),
    ];

    /// <summary>A company's row of one bucket.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, 0 to 15.</param>
    public static StreamId Row(CompanyId company, int bucket) => StreamId.For(Category, Key(company, bucket));

    /// <summary>The bucket of an inbound e-invoice: the FNV-1a hash of its id's "D" text, modulo 16.</summary>
    /// <param name="inboundId">The inbound e-invoice.</param>
    public static int Bucket(Guid inboundId)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in inboundId.ToString("D"))
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return (int)(hash % Buckets);
    }

    /// <summary>The row an event changes: the inbound e-invoice's bucket, or none when the event leaves it as the open set holds it.</summary>
    internal static IReadOnlyList<string> Keys(SyncFoldInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Stream.Category != EInvoicingStreams.InboundCategory
            || EInvoicingStreams.CompanyOf(input.Stream.Key) is not { } company
            || (input.After ?? input.Before) is not InboundEInvoiceState inbound)
        {
            return [];
        }

        return Open(input.Before) == Open(input.After) ? [] : [Key(company, Bucket(inbound.InboundId))];
    }

    /// <summary>The fold of a row: the inbound e-invoice taken out as it was before the event and put in as it is after, when open.</summary>
    internal static InboundOpenRow? Fold(string key, InboundOpenRow? row, SyncFoldInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var after = Open(input.After);
        if (Open(input.Before) == after || (input.After ?? input.Before) is not InboundEInvoiceState inbound)
        {
            return row;
        }

        return new InboundOpenRow(Put(row?.Entries, inbound.InboundId, after));
    }

    /// <summary>
    /// The entries with e-invoice <paramref name="id"/> taken out and <paramref name="entry"/> put in its place (when not
    /// null), in ordinal order of the id's "D" text. The row holds an immutable list: built once from a row read from
    /// storage, then handed from fold to fold within the plan, so a fold is a binary search and one insert, removal or
    /// replacement, O(log n), not a copy of the row. It serializes as the list it holds (the member is an
    /// <see cref="IReadOnlyList{T}"/>).
    /// </summary>
    private static ImmutableList<InboundOpenEntry> Put(IReadOnlyList<InboundOpenEntry>? entries, Guid id, InboundOpenEntry? entry)
    {
        var list = entries as ImmutableList<InboundOpenEntry> ?? (entries is null ? ImmutableList<InboundOpenEntry>.Empty : ImmutableList.CreateRange(entries));
        var at = list.BinarySearch(entry ?? new InboundOpenEntry(id, default, string.Empty), ByInboundId.Instance);
        if (at >= 0)
        {
            return entry is null ? list.RemoveAt(at) : list.SetItem(at, entry);
        }

        return entry is null ? list : list.Insert(~at, entry);
    }

    /// <summary>The inbound e-invoice as the open set holds it; null when it is not open.</summary>
    private static InboundOpenEntry? Open(object? state) =>
        state is InboundEInvoiceState { Received.Invoice: { } invoice } inbound
        && inbound.Status is not (InboundEInvoiceStatus.Converted or InboundEInvoiceStatus.Discarded)
            ? new InboundOpenEntry(inbound.InboundId, invoice.IssueDate, invoice.Number)
            : null;

    /// <summary>The row's order: the ordinal order of the inbound id's "D" text, compared without allocating.</summary>
    private sealed class ByInboundId : IComparer<InboundOpenEntry>
    {
        public static readonly ByInboundId Instance = new();

        public int Compare(InboundOpenEntry? x, InboundOpenEntry? y)
        {
            if (x is null || y is null)
            {
                return x is null ? (y is null ? 0 : -1) : 1;
            }

            Span<char> left = stackalloc char[36];
            Span<char> right = stackalloc char[36];
            x.InboundId.TryFormat(left, out _, "D");
            y.InboundId.TryFormat(right, out _, "D");
            return left.SequenceCompareTo(right);
        }
    }

    private static string Key(CompanyId company, int bucket) =>
        company.Value.ToString("D") + ":" + bucket.ToString("D2", CultureInfo.InvariantCulture);
}

/// <summary>A row of <see cref="InboundOpenSet.Category"/>: the open inbound e-invoices of one bucket.</summary>
/// <param name="Entries">The open inbound e-invoices the row holds, in ordinal order of the id's "D" text; each is in exactly one row.</param>
public sealed record InboundOpenRow(IReadOnlyList<InboundOpenEntry> Entries);

/// <summary>An open inbound e-invoice in the open set.</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="IssueDate">The parsed invoice's issue date (the date the warning's period goes by).</param>
/// <param name="Number">The parsed invoice's number (BT-1), as the warning names it.</param>
public sealed record InboundOpenEntry(Guid InboundId, DateOnly IssueDate, string Number);
