using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>A message of a document that is not done: still requested, or ended in a problem (row of <see cref="EmailReadNames.OpenModel"/>).</summary>
/// <param name="Id">The message id in "D" format.</param>
/// <param name="To">The recipient.</param>
/// <param name="Status">The status in kebab case: <c>requested</c>, <c>hard-bounce</c>, <c>complaint</c>, <c>suppressed</c> or <c>failed</c> (others are kept only in the message's own row).</param>
/// <param name="Position">The log position of the request: the order requested.</param>
/// <param name="RequestedAt">The commit time of the request.</param>
/// <param name="ChangedAt">The commit time of the event that set the status.</param>
public sealed record EmailOpenItem(string Id, [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] string To, string Status, long Position, DateTimeOffset RequestedAt, DateTimeOffset ChangedAt);

/// <summary>
/// A row of <see cref="EmailReadNames.OpenModel"/> (spec E54): keyed <c>{company N}|{escaped type}|{escaped number}</c>,
/// a document's open messages in the order requested (the row is removed once none is open); keyed
/// <c>msg|{company N}|{id}</c>, the last known state of one message (its single item), so later events find their document.
/// </summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Items">The open messages, or the message itself in a <c>msg|</c> row.</param>
/// <param name="LastDonePosition">
/// The request position of the latest-requested message of the document that was sent or delivered, or 0: a problem of
/// a message requested before it opens no item, whatever order the outcomes arrive in (spec E59).
/// </param>
public sealed record EmailOpenDocument(string DocumentType, string DocumentNo, IReadOnlyList<EmailOpenItem> Items, long LastDonePosition = 0);

/// <summary>
/// The open-problems index and the queue's email items (spec E32, E33, E47, E53, E54): the fold keeps, per document,
/// the messages not sent yet and those that bounced, were complained about, suppressed or failed; a message of the
/// document requested later that is sent or delivered closes the problems before it. The queue reads only this index.
/// </summary>
internal static class EmailOpenProblems
{
    private const string Requested = "requested";

    private static readonly HashSet<string> Problems = new(StringComparer.Ordinal) { "hard-bounce", "complaint", "suppressed", "failed" };

    /// <summary>The read model's fold.</summary>
    public static void Apply(RecordedEvent recorded, IReadModelRows<EmailOpenDocument> rows)
    {
        if (recorded.Stream.Category != EmailStreams.MessageCategory || DocumentStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return;
        }

        switch (recorded.Event)
        {
            case DocumentEmailRequested requested:
                var item = new EmailOpenItem(requested.MessageId.ToString("D"), requested.To, Requested, recorded.Position, recorded.CommittedAt, recorded.CommittedAt);
                rows.Put(MessageKey(company, item.Id), new EmailOpenDocument(requested.DocumentType, requested.DocumentNo, [item]));
                Upsert(rows, company, requested.DocumentType, requested.DocumentNo, item);
                break;
            case EmailSent sent:
                Change(rows, company, sent.MessageId, recorded, "sent");
                break;
            case EmailFailed failed:
                Change(rows, company, failed.MessageId, recorded, "failed");
                break;
            case EmailDeliveryStatusRecorded delivery:
                Change(rows, company, delivery.MessageId, recorded, EmailHandlers.Kebab<EmailStatus>(EmailHandlers.StatusOf(delivery.Status)));
                break;
        }
    }

    /// <summary>The queue's email items of the scope's company, newest first.</summary>
    /// <param name="scope">The caller's company and stores.</param>
    /// <param name="now">The clock's time: decides which requested messages are held or stuck.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var prefix = CompanyPrefix(scope.Company);
        var documents = new List<EmailOpenDocument>();
        var after = prefix;
        while (true)
        {
            var page = await scope.ReadModels.ListAsync<EmailOpenDocument>(EmailReadNames.OpenModel, after, QueryDefinition.MaxLimit, cancellationToken).ConfigureAwait(false);
            var mine = page.TakeWhile(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            documents.AddRange(mine.Select(r => r.Row));
            if (mine.Length < page.Count || page.Count < QueryDefinition.MaxLimit)
            {
                break;
            }

            after = page[^1].Key;
        }

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var held = documents.Any(d => d.Items.Any(i => i.Status == Requested))
            && (await scope.State.GetStateAsync(scope.Tenant, EmailStreams.Daily(scope.Company, today), cancellationToken).ConfigureAwait(false))?.State
                is EmailDailyCount { Sent: >= EmailLimits.SendsPerCompanyPerDay };
        var actor = new QueueActor("system", "Email");
        var items = new List<QueueItemResponse>();
        foreach (var document in documents)
        {
            foreach (var item in document.Items)
            {
                var id = "email:" + item.Id;
                var subject = $"Email of {document.DocumentNo} to {item.To}";
                if (item.Status == Requested)
                {
                    if (held)
                    {
                        items.Add(new QueueItemResponse(id, subject + " held: daily sending limit reached", null, actor, item.RequestedAt, "waiting"));
                    }
                    else if (now >= item.RequestedAt + EmailQueueSource.StuckAfter)
                    {
                        items.Add(new QueueItemResponse(
                            id, subject + " not sent yet: check the mail server settings", null, actor, item.RequestedAt + EmailQueueSource.StuckAfter, "waiting"));
                    }
                }
                else if (Title(item.Status) is { } what)
                {
                    items.Add(new QueueItemResponse(id, subject + " " + what, "email.send", actor, item.ChangedAt, "waiting"));
                }
            }
        }

        return [.. items.OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id, StringComparer.Ordinal)];
    }

    private static string? Title(string status) => status switch
    {
        "hard-bounce" => "bounced",
        "complaint" => "was marked as spam",
        "suppressed" => "was not sent: the address is blocked",
        "failed" => "could not be sent",
        _ => null,
    };

    /// <summary>A message's status changed: its own row follows; the document's open messages are updated.</summary>
    private static void Change(IReadModelRows<EmailOpenDocument> rows, CompanyId company, Guid messageId, RecordedEvent recorded, string status)
    {
        var key = MessageKey(company, messageId.ToString("D"));
        if (rows.Get(key) is not { Items: [var current] } message)
        {
            return;
        }

        // A delivery or soft bounce reported after a bounce, complaint or suppression does not hide it (spec E23).
        if (status is "delivered" or "soft-bounce" && current.Status is "hard-bounce" or "complaint" or "suppressed")
        {
            return;
        }

        var item = current with { Status = status, ChangedAt = recorded.CommittedAt };
        rows.Put(key, message with { Items = [item] });
        if (status == Requested || Problems.Contains(status))
        {
            Upsert(rows, company, message.DocumentType, message.DocumentNo, item);
            return;
        }

        // Sent or delivered: done, and it closes the problems of messages requested before it, also those whose problem
        // arrives later (E59); a soft bounce is no item.
        var documentKey = DocumentKey(company, message.DocumentType, message.DocumentNo);
        var document = rows.Get(documentKey) ?? new EmailOpenDocument(message.DocumentType, message.DocumentNo, []);
        var closes = status is "sent" or "delivered";
        Save(rows, documentKey, document with
        {
            Items = [.. document.Items.Where(i => i.Id != item.Id && !(closes && i.Position < item.Position && Problems.Contains(i.Status)))],
            LastDonePosition = closes ? Math.Max(document.LastDonePosition, item.Position) : document.LastDonePosition,
        });
    }

    private static void Upsert(IReadModelRows<EmailOpenDocument> rows, CompanyId company, string documentType, string documentNo, EmailOpenItem item)
    {
        var key = DocumentKey(company, documentType, documentNo);
        var document = rows.Get(key) ?? new EmailOpenDocument(documentType, documentNo, []);
        var others = document.Items.Where(i => i.Id != item.Id);

        // A problem of a message requested before one already sent or delivered opens no item (E59).
        var shown = Problems.Contains(item.Status) && item.Position < document.LastDonePosition ? others : others.Append(item);
        Save(rows, key, document with { Items = [.. shown.OrderBy(i => i.Position)] });
    }

    private static void Save(IReadModelRows<EmailOpenDocument> rows, string key, EmailOpenDocument document)
    {
        if (document.Items.Count == 0 && document.LastDonePosition == 0)
        {
            rows.Delete(key);
        }
        else
        {
            rows.Put(key, document);
        }
    }

    private static string CompanyPrefix(CompanyId company) => company.Value.ToString("N") + "|";

    private static string DocumentKey(CompanyId company, string documentType, string documentNo) =>
        CompanyPrefix(company) + Uri.EscapeDataString(documentType) + "|" + Uri.EscapeDataString(documentNo);

    private static string MessageKey(CompanyId company, string id) => "msg|" + company.Value.ToString("N") + "|" + id;
}
