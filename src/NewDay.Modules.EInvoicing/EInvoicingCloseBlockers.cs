using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The received e-invoices of a company whose parsed invoice is dated (issue date) in one month (synchronous projection
/// <see cref="EInvoicingCloseBlockers.MonthCategory"/>, key <c>{company}:{yyyy-MM}</c>), in receive order.
/// </summary>
/// <param name="InboundIds">The inbound e-invoices.</param>
public sealed record InboundMonthRow(IReadOnlyList<Guid> InboundIds);

/// <summary>
/// The e-invoicing module's close warning (spec docs/specs/slice-4/period-close.md §5, PC53–PC55), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: an inbound e-invoice with a parsed invoice dated in the period that is
/// neither converted to a purchase invoice nor discarded (<see cref="EInvoiceErrors.NotPosted"/>). A warning: a late
/// purchase invoice is booked in the current period. Pure; reads through the close's context.
/// </summary>
internal sealed class EInvoicingCloseBlockers : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    /// <summary>The category of <see cref="InboundMonthRow"/>.</summary>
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
        var blockers = new List<CloseBlocker>(previous);
        for (var month = new DateOnly(request.Start.Year, request.Start.Month, 1); month <= request.End; month = month.AddMonths(1))
        {
            foreach (var id in reads.Get<InboundMonthRow>(Month(request.Company, month))?.InboundIds ?? [])
            {
                if (reads.Get<InboundEInvoiceState>(EInvoicingStreams.Inbound(request.Company, id)) is not { Received.Invoice: { } invoice } state
                    || state.Status is InboundEInvoiceStatus.Converted or InboundEInvoiceStatus.Discarded
                    || invoice.IssueDate < request.Start
                    || invoice.IssueDate > request.End)
                {
                    continue;
                }

                var subject = id.ToString("D");
                var date = ErrorArgs.Date(invoice.IssueDate);
                blockers.Add(new CloseBlocker(CloseBlockerSeverity.Warning, subject, new TypedError(
                    EInvoiceErrors.NotPosted,
                    $"The received e-invoice {invoice.Number} of {date} is not posted as a purchase invoice.",
                    "start",
                    "inbound-booked",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(PostPurchaseInvoice))!, "Post it as a purchase invoice, or discard it if it is not the company's."),
                    ErrorArgs.Of(("date", date), ("inboundId", subject), ("number", invoice.Number)))));
            }
        }

        return blockers;
    }

    private static string MonthKey(CompanyId company, DateOnly month) =>
        string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:{month:yyyy-MM}");
}
