using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The received e-invoices of a company whose parsed invoice is dated (issue date) in one month (synchronous projection
/// <see cref="EInvoicingCloseBlockers.MonthCategory"/>, key <c>{company}:{yyyy-MM}</c>), in receive order. The close
/// warning read it until #773; it now reads <see cref="InboundOpenSet"/>, and nothing reads this row. It stays registered
/// until a follow-up removes it.
/// </summary>
/// <param name="InboundIds">The inbound e-invoices.</param>
public sealed record InboundMonthRow(IReadOnlyList<Guid> InboundIds);

/// <summary>
/// The e-invoicing module's close warning (spec docs/specs/slice-4/period-close.md §5, PC53–PC55), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: an inbound e-invoice with a parsed invoice dated in the period that is
/// neither converted to a purchase invoice nor discarded (<see cref="EInvoiceErrors.NotPosted"/>). A warning: a late
/// purchase invoice is booked in the current period. Pure; reads through the close's context.
/// </summary>
/// <remarks>
/// It reads the company's 16 rows of the open set (<see cref="InboundOpenSet"/>, #773), which hold every open inbound
/// e-invoice with its issue date and number, and nothing else: no inbound stream, so a converted or discarded e-invoice
/// of the period costs the close nothing. The rows are in the close's read set, so an inbound e-invoice that enters or
/// leaves the open set while the close is decided makes it rerun.
/// </remarks>
internal sealed class EInvoicingCloseBlockers : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    /// <summary>The category of <see cref="InboundMonthRow"/> (no longer read since #773).</summary>
    public const string MonthCategory = "e-invoicing.inbound-by-month";

    /// <summary>The row of a company's month.</summary>
    public static StreamId Month(CompanyId company, DateOnly month) => StreamId.For(MonthCategory, MonthKey(company, month));

    /// <summary>
    /// The events the month row folds: a received e-invoice and a recorded duplicate (#310's open question 33). A
    /// duplicate is neither converted nor discarded until a person decides, and an accepted one is posted like any other.
    /// </summary>
    internal static readonly Type[] Events = [typeof(EInvoiceReceived), typeof(EInvoiceDuplicateReceived)];

    /// <summary>The row key of a received or duplicate e-invoice with a parsed invoice, from the inbound stream's company; null otherwise.</summary>
    internal static string? Key(StreamId stream, Event @event) =>
        EInvoicingStreams.CompanyOf(stream.Key) is not { } company ? null
        : @event switch
        {
            EInvoiceReceived { Invoice: { } invoice } => MonthKey(company, invoice.IssueDate),
            EInvoiceDuplicateReceived { Invoice: { } invoice } => MonthKey(company, invoice.IssueDate),
            _ => null,
        };

    /// <summary>The fold: the inbound id appended once.</summary>
    internal static InboundMonthRow? Apply(InboundMonthRow? row, SyncFoldInput input) => input.Event switch
    {
        EInvoiceReceived received => Append(row, received.InboundId),
        EInvoiceDuplicateReceived duplicate => Append(row, duplicate.InboundId),
        _ => row,
    };

    private static InboundMonthRow Append(InboundMonthRow? row, Guid id) =>
        row is not null && row.InboundIds.Contains(id) ? row : new InboundMonthRow([.. row?.InboundIds ?? [], id]);

    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        // Every bucket is read, so the close's fixed set of rows does not depend on which buckets hold e-invoices.
        var open = new SortedDictionary<string, InboundOpenEntry>(StringComparer.Ordinal);
        for (var bucket = 0; bucket < InboundOpenSet.Buckets; bucket++)
        {
            foreach (var entry in reads.Get<InboundOpenRow>(InboundOpenSet.Row(request.Company, bucket))?.Entries ?? [])
            {
                if (entry.IssueDate >= request.Start && entry.IssueDate <= request.End)
                {
                    open[entry.InboundId.ToString("D")] = entry;
                }
            }
        }

        var blockers = new List<CloseBlocker>(previous);
        foreach (var (subject, entry) in open)
        {
            var date = ErrorArgs.Date(entry.IssueDate);
            blockers.Add(new CloseBlocker(CloseBlockerSeverity.Warning, subject, new TypedError(
                EInvoiceErrors.NotPosted,
                $"The received e-invoice {entry.Number} of {date} is not posted as a purchase invoice.",
                "start",
                "inbound-booked",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(PostPurchaseInvoice))!, "Post it as a purchase invoice, or discard it if it is not the company's."),
                ErrorArgs.Of(("date", date), ("inboundId", subject), ("number", entry.Number)))));
        }

        return blockers;
    }

    private static string MonthKey(CompanyId company, DateOnly month) =>
        string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:{month:yyyy-MM}");
}
