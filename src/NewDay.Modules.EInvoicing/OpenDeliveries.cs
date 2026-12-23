using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// A row of the read model <see cref="EInvoicingReadNames.OpenDeliveries"/> (spec e-invoice-channel-seams, decision 51): an attempt
/// of an e-invoice the delivery status refresh may ask about, and when it last changed.
/// </summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt.</param>
/// <param name="Status"><see cref="OutboundEInvoiceStatus.Sent"/> for a sending without a report; else the report's status.</param>
/// <param name="At">When the attempt was sent, or the report recorded: the event's commit time.</param>
public sealed record EInvoiceOpenDelivery(string DocumentType, string DocumentNo, int Attempt, OutboundEInvoiceStatus Status, DateTimeOffset At);

/// <summary>
/// The index of open deliveries (spec e-invoice-channel-seams, decisions 50 and 51, #1028), folded from the outbound streams and the
/// times their events were committed:
/// <list type="bullet">
/// <item><c>s|{stream key}</c>: the latest attempt was sent then and has no report. <c>e-invoice.sent</c> writes it; a report of the
/// same attempt, a new request, a failure and <c>e-invoice.delivery-unconfirmed</c> remove it.</item>
/// <item><c>c|{company}|{time}|{stream key}|{version}</c>: a report of the attempt was recorded then (UTC, so the keys sort by time;
/// the stream version keeps two reports of one instant apart). These rows stay: the refresh reads only those of the last status
/// window, so nothing has to close them.</item>
/// </list>
/// A stream key holds no <c>|</c> (the document number is escaped), so the parts never run into each other.
/// </summary>
internal static class OpenDeliveries
{
    /// <summary>The definition's version (<see cref="IModuleBuilder.ReadModel{TRow}"/>).</summary>
    public const int Version = 1;

    private const string SentPrefix = "s|";

    private const string ChangePrefix = "c|";

    /// <summary>Folds an outbound event into the rows; every other event is left alone.</summary>
    /// <param name="recorded">The committed event.</param>
    /// <param name="rows">The rows.</param>
    internal static void Apply(RecordedEvent recorded, IReadModelRows<EInvoiceOpenDelivery> rows)
    {
        if (recorded.Stream.Category != EInvoicingStreams.OutboundCategory || EInvoicingStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return;
        }

        var sentKey = SentPrefix + recorded.Stream.Key;
        switch (recorded.Event)
        {
            case EInvoiceSent sent:
                rows.Put(sentKey, new EInvoiceOpenDelivery(sent.DocumentType, sent.DocumentNo, sent.Attempt, OutboundEInvoiceStatus.Sent, recorded.CommittedAt));
                break;
            case EInvoiceDeliveryStatusRecorded report:
                // A report of an earlier attempt leaves the latest one's sending open.
                if (rows.Get(sentKey) is { } open && open.Attempt == report.Attempt)
                {
                    rows.Delete(sentKey);
                }

                var status = report.Status == EInvoiceDeliveryState.Delivered ? OutboundEInvoiceStatus.Delivered : OutboundEInvoiceStatus.ReceiverRejected;
                rows.Put(
                    ChangeKey(company, recorded.CommittedAt) + "|" + recorded.Stream.Key + "|" + recorded.Version.ToString(CultureInfo.InvariantCulture),
                    new EInvoiceOpenDelivery(report.DocumentType, report.DocumentNo, report.Attempt, status, recorded.CommittedAt));
                break;
            case EInvoiceSendRequested or EInvoiceSendFailed or EInvoiceDeliveryUnconfirmed:
                // A new attempt, a failure of the requested one, or the end of the asking: the sending is no longer open.
                rows.Delete(sentKey);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// The open deliveries of a company, as decision 51 reads them: its <c>s|</c> rows and its <c>c|</c> rows from
    /// <paramref name="from"/> on, and of each e-invoice the row of its latest attempt with that attempt's latest time.
    /// </summary>
    /// <param name="store">The read models.</param>
    /// <param name="company">The company.</param>
    /// <param name="from">The oldest report that counts: now minus the status window.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal static async Task<IReadOnlyList<EInvoiceOpenDelivery>> ListAsync(IReadModelStore store, CompanyId company, DateTimeOffset from, CancellationToken cancellationToken)
    {
        var rows = new List<EInvoiceOpenDelivery>();
        await ReadAsync(store, SentPrefix + company.Value.ToString("D") + ":", null, rows, cancellationToken).ConfigureAwait(false);
        var changes = ChangePrefix + company.Value.ToString("D") + "|";
        await ReadAsync(store, changes, ChangeKey(company, from), rows, cancellationToken).ConfigureAwait(false);
        return [.. rows
            .GroupBy(r => (r.DocumentType, r.DocumentNo))
            .Select(g => g.OrderByDescending(r => r.Attempt).ThenByDescending(r => r.At).First())];
    }

    /// <summary>The rows whose keys start with <paramref name="prefix"/>, after <paramref name="after"/> (null for all), page by page.</summary>
    private static async Task ReadAsync(IReadModelStore store, string prefix, string? after, List<EInvoiceOpenDelivery> rows, CancellationToken cancellationToken)
    {
        var from = after ?? prefix;
        while (true)
        {
            var page = await store.ListAsync<EInvoiceOpenDelivery>(EInvoicingReadNames.OpenDeliveries, from, QueryDefinition.MaxLimit, cancellationToken).ConfigureAwait(false);
            var mine = page.TakeWhile(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            rows.AddRange(mine.Select(r => r.Row));
            if (mine.Length < page.Count || page.Count < QueryDefinition.MaxLimit)
            {
                return;
            }

            from = page[^1].Key;
        }
    }

    /// <summary>The start of the <c>c|</c> keys of a company at a time: the time in UTC to the tick, so the keys sort by it.</summary>
    private static string ChangeKey(CompanyId company, DateTimeOffset at) =>
        ChangePrefix + company.Value.ToString("D") + "|" + at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
}
