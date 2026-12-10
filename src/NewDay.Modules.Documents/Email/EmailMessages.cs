using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>
/// The read model of messages (<see cref="EmailReadNames.MessagesModel"/>) and the query
/// <see cref="EmailReadNames.MessagesQuery"/> (spec E31, E56).
/// <para>
/// Rows are keyed <c>{company N}|{escaped document type}|{escaped document number}|{requested at, ticks}|{id}</c>, so
/// a document's messages are one prefix in the order requested and a company's are one prefix; an index row
/// <c>id|{company N}|{id}</c> keeps each message's row, so a later event finds its key. The requester is not in the
/// events (the command's audit record has it): reads fill <see cref="EmailMessageRow.RequestedBy"/> from the audit.
/// </para>
/// </summary>
internal static class EmailMessages
{
    /// <summary>The read model's fold.</summary>
    public static void Apply(RecordedEvent recorded, IReadModelRows<EmailMessageRow> rows)
    {
        if (recorded.Stream.Category != EmailStreams.MessageCategory || DocumentStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return;
        }

        switch (recorded.Event)
        {
            case DocumentEmailRequested requested:
                Put(rows, company, new EmailMessageRow(
                    requested.MessageId.ToString("D"),
                    requested.DocumentType,
                    requested.DocumentNo,
                    requested.To,
                    requested.Subject,
                    EmailHandlers.Kebab<EmailStatus>(EmailStatus.Requested),
                    null,
                    "",
                    recorded.CommittedAt,
                    recorded.CommittedAt));
                break;
            case EmailSent sent:
                Update(rows, company, sent.MessageId, recorded, row => row with { Status = EmailHandlers.Kebab<EmailStatus>(EmailStatus.Sent) });
                break;
            case EmailFailed failed:
                Update(rows, company, failed.MessageId, recorded, row => row with { Status = EmailHandlers.Kebab<EmailStatus>(EmailStatus.Failed), Detail = failed.Message });
                break;
            case EmailDeliveryStatusRecorded delivery:
                Update(rows, company, delivery.MessageId, recorded, row =>
                    Keeps(row.Status, delivery.Status)
                        ? row
                        : row with { Status = EmailHandlers.Kebab<EmailStatus>(EmailHandlers.StatusOf(delivery.Status)), Detail = delivery.Detail });
                break;
        }
    }

    /// <summary>The query: a document's messages (filters <c>documentType</c>, <c>documentNo</c>) or the company's, in the order requested.</summary>
    public static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var documentType = Filter(request, "documentType");
        var documentNo = Filter(request, "documentNo");
        if (documentNo is not null && documentType is null)
        {
            // A number alone would scan every message of the company (spec E56).
            throw new QueryRefusedException(new TypedError(
                EmailErrors.ListDocumentTypeRequired, "Give documentType together with documentNo.", "documentType", "type-with-number"));
        }

        var prefix = CompanyPrefix(scope.Company)
            + (documentType is null ? "" : Escape(documentType) + "|" + (documentNo is null ? "" : Escape(documentNo) + "|"));
        if (request.After is { } cursor && !cursor.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new FormatException("The cursor is not one of this list.");
        }

        var found = new List<ReadModelRow<EmailMessageRow>>();
        var after = request.After ?? prefix;
        while (found.Count <= request.Limit)
        {
            var page = await scope.ReadModels.ListAsync<EmailMessageRow>(EmailReadNames.MessagesModel, after, QueryDefinition.MaxLimit, cancellationToken).ConfigureAwait(false);
            var mine = page.TakeWhile(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            found.AddRange(mine);
            if (mine.Length < page.Count || page.Count < QueryDefinition.MaxLimit)
            {
                break;
            }

            after = page[^1].Key;
        }

        var shown = found.Take(request.Limit).ToArray();
        var rows = await WithRequesterAsync(scope, [.. shown.Select(r => r.Row)], cancellationToken).ConfigureAwait(false);
        return new QueryPage([.. rows], found.Count > request.Limit ? shown[^1].Key : null);
    }

    /// <summary>The rows with <see cref="EmailMessageRow.RequestedBy"/> from the audit records of their <c>email.send</c> commands (the message id is the command id).</summary>
    private static async Task<IReadOnlyList<EmailMessageRow>> WithRequesterAsync(ReadScope scope, IReadOnlyList<EmailMessageRow> rows, CancellationToken cancellationToken)
    {
        var history = scope.State as IKernelHistory ?? scope.ReadModels as IKernelHistory;
        if (rows.Count == 0 || history is null)
        {
            return rows;
        }

        var ids = rows.Select(r => Guid.Parse(r.Id)).ToArray();
        var audits = await history.FindAuditAsync(scope.Tenant, ids, cancellationToken).ConfigureAwait(false);
        var actors = audits
            .Where(a => a.Company == scope.Company)
            .GroupBy(a => a.CommandId)
            .ToDictionary(g => g.Key.ToString("D"), g => g.First().Actor.Id, StringComparer.Ordinal);
        return [.. rows.Select(r => actors.TryGetValue(r.Id, out var actor) ? r with { RequestedBy = actor } : r)];
    }

    private static bool Keeps(string current, EmailDeliveryStatus reported) =>
        reported is EmailDeliveryStatus.Delivered or EmailDeliveryStatus.SoftBounce
        && current is "hard-bounce" or "complaint" or "suppressed";

    private static void Put(IReadModelRows<EmailMessageRow> rows, CompanyId company, EmailMessageRow row)
    {
        rows.Put(Key(company, row), row);
        rows.Put(IndexKey(company, row.Id), row);
    }

    private static void Update(IReadModelRows<EmailMessageRow> rows, CompanyId company, Guid messageId, RecordedEvent recorded, Func<EmailMessageRow, EmailMessageRow> change)
    {
        if (rows.Get(IndexKey(company, messageId.ToString("D"))) is { } row)
        {
            Put(rows, company, change(row) with { UpdatedAt = recorded.CommittedAt });
        }
    }

    private static string? Filter(QueryRequest request, string name) =>
        request.Filters.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value) ? value : null;

    private static string CompanyPrefix(CompanyId company) => company.Value.ToString("N") + "|";

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private static string Key(CompanyId company, EmailMessageRow row) =>
        CompanyPrefix(company) + Escape(row.DocumentType) + "|" + Escape(row.DocumentNo) + "|"
        + row.RequestedAt.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + "|" + row.Id;

    private static string IndexKey(CompanyId company, string id) => "id|" + company.Value.ToString("N") + "|" + id;
}
