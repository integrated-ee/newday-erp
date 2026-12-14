using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// The inbox's read surface (spec IN14-IN16): the list <see cref="InboxReadNames.ItemsQuery"/> (newest first, filters
/// <c>status</c> and <c>kind</c>) over a list index, the record read of <see cref="InboxReadNames.ItemEntity"/> and the
/// grid view. Reads only; every row and record comes from the item's state, which holds no text of the file.
/// </summary>
internal static class InboxReads
{
    /// <summary>
    /// A company's items by received time (read descending: newest first); per company, status and kind; and by file name
    /// (<c>{company}|sort:fileName</c>), each then the item id.
    /// </summary>
    internal const string ItemIndex = "inbox.item-list";

    /// <summary>
    /// Version 3 (docs/specs/list-usability-2.md section 7, #327): the file name sort in the company's collation. Version 2
    /// (docs/specs/list-usability-2.md): the file name sort partition.
    /// </summary>
    private const int ItemIndexVersion = 3;

    private const string New = "new";

    /// <summary>The grid view of the inbox.</summary>
    internal const string ItemsView = """
        {
          "id": "inbox.items",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Sisendkaust", "en": "Inbox" },
          "query": "inbox.items",
          "section": { "id": "banking", "title": { "en": "Banking and inbox", "et": "Pank ja sisendkaust" }, "order": 60 },
          "navOrder": 10,
          "columns": [
            { "field": "receivedAt" },
            { "field": "fileName" },
            { "field": "kind" },
            { "field": "channel" },
            { "field": "sender" },
            { "field": "status" }
          ],
          "filters": [
            { "field": "status" }
          ]
        }
        """;

    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .ListIndex<InboxItemState>(ItemIndex, ItemIndexVersion, InboxStreams.ItemCategory, Entries)
            .Query(QueryDefinition.For<InboxItemRow>(InboxReadNames.ItemsQuery, InboxReadNames.ItemEntity, ItemsAsync))
            .RecordRead(RecordReadDefinition.For<InboxItemView>(InboxReadNames.ItemEntity, InboxStreams.ItemCategory, ReadItemAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "fileName",
                StatusField = "status",
                Actions =
                [
                    new RecordAction("inbox.complete", new Dictionary<string, string> { ["itemId"] = "$self" }, WhenField: "status", WhenEquals: New),
                    new RecordAction("inbox.dismiss", new Dictionary<string, string> { ["itemId"] = "$self" }, WhenField: "status", WhenEquals: New),
                    new RecordAction("inbox.reopen", new Dictionary<string, string> { ["itemId"] = "$self" }, WhenField: "status", WhenEquals: Status(InboxItemStatus.Done)),
                    new RecordAction("inbox.reopen", new Dictionary<string, string> { ["itemId"] = "$self" }, WhenField: "status", WhenEquals: Status(InboxItemStatus.Dismissed)),
                ],
            })
            .View(ItemsView);

    /// <summary><c>new</c>, <c>done</c> or <c>dismissed</c>.</summary>
    internal static string Status(InboxItemStatus status) => status.ToString().ToLowerInvariant();

    /// <summary><c>mailbox</c>, <c>file-drop</c> or <c>upload</c>.</summary>
    internal static string Channel(InboundChannel channel) => channel switch
    {
        InboundChannel.Mailbox => "mailbox",
        InboundChannel.FileDrop => "file-drop",
        _ => "upload",
    };

    private static string? Result(MailAuthResult? result) => result?.ToString().ToLowerInvariant();

    private static IReadOnlyList<ListIndexEntry> Entries(StreamId stream, InboxItemState item, TextCollation collation)
    {
        var company = ListKeys.Company(stream);
        var key = Key(item);
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "status", Status(item.Status)), key),
            new(ListKeys.Filter(company, "kind", item.Kind), key),
            new(ListKeys.Sort(company, "fileName"), ListKeys.Join(ListKeys.Text(item.FileName, collation), item.ItemId.ToString("D"))),
        ];
    }

    /// <summary>When it arrived, then the item id, so two items of one moment keep a stable order.</summary>
    private static string Key(InboxItemState item) => ListKeys.Join(ListKeys.Moment(item.Provenance.ReceivedAt), item.ItemId.ToString("D"));

    /// <summary>
    /// The company's items newest first (or by file name, or oldest first): in received order the status's or the kind's
    /// partition, the other filter and a search (file name, sender) checked on each row (docs/specs/list-usability-2.md LV37).
    /// </summary>
    private static async Task<QueryPage> ItemsAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var matches = ListPaging.Keep<InboxItemRow>(request);
        var checks = ListKeys.SearchText(request.Search).Length > 0;
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? new QuerySort("receivedAt", true),
            "receivedAt",
            null,
            checks,
            r => matches(Row((InboxItemState)r.State)),
            ("status", request.Filters.GetValueOrDefault("status")),
            ("kind", request.Filters.GetValueOrDefault("kind")));
        return (await scope.PageAsync(request, ItemIndex, scan, cancellationToken).ConfigureAwait(false)).ToQueryPage(r => Row((InboxItemState)r.State));
    }

    private static InboxItemRow Row(InboxItemState item) => new(
        item.ItemId.ToString("D"),
        item.FileName,
        Status(item.Status),
        item.Kind,
        item.Format,
        Channel(item.Provenance.Channel),
        item.Provenance.Sender,
        item.Provenance.ReceivedBy,
        item.Provenance.ReceivedAt,
        item.MediaType,
        item.Length,
        item.ContentSha256,
        Result(item.Provenance.Authentication?.Dmarc));

    private static async Task<RecordSnapshot?> ReadItemAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var itemId))
        {
            return null;
        }

        var stream = InboxStreams.Item(scope.Company, itemId);
        if (await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is not { State: InboxItemState item } row)
        {
            return null;
        }

        var p = item.Provenance;
        return new RecordSnapshot(stream, row.Version, new InboxItemView(
            item.FileName,
            Status(item.Status),
            item.Kind,
            item.Format,
            item.MediaType,
            item.Length,
            item.ContentSha256,
            Channel(p.Channel),
            p.ReceivedAt,
            p.ReceivedBy,
            p.Sender,
            p.Recipient,
            p.MessageId,
            Result(p.Authentication?.Spf),
            Result(p.Authentication?.Dkim),
            Result(p.Authentication?.Dmarc),
            item.Record,
            item.Reason,
            item.HandOnRefusal is { } refusal ? string.Join(", ", refusal.Errors.Select(e => e.Code)) : null));
    }
}
