using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>
/// The payments module's read surface (spec Y81–Y83): the open item record and list, the bank account and open
/// item lookups, the payment views, and the customer record's open items and "Record payment". Reads only.
/// </summary>
internal static class PaymentReads
{
    /// <summary>
    /// The open items read model (#251): every item under its status, per company (<c>{company}|status:{status}</c>) and
    /// per party (<c>…|party:{id}</c>), by due date then number in number order. A settlement, an unapply or a reversal
    /// moves the item in its own commit (docs/specs/paged-read-models.md L30-L40).
    /// </summary>
    internal const string OpenItemIndex = "payments.open-item-list";

    /// <summary>
    /// Version 2 (docs/specs/list-usability-2.md): per status also a partition per kind and one sort partition per other
    /// sortable column (number, party name, posting date). Version 3 (docs/specs/filter-pickers.md section 3): per status
    /// also a partition per party kind (receivables, payables). Version 4 (docs/specs/list-usability-2.md section 7, #327):
    /// the party name sort in the company's collation.
    /// </summary>
    private const int OpenItemIndexVersion = 4;

    /// <summary>The order of the open item list without <c>sort</c>: by due date, then number (L31).</summary>
    private static readonly QuerySort ByDueDate = new("dueDate", Descending: false);

    /// <summary>The settlement picker: open items only, in number order, word starts of number and detail.</summary>
    internal const string OpenItemLookupIndex = "payments.open-item-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int OpenItemLookupVersion = 2;

    /// <summary>
    /// The settlement picker narrowed to one party (docs/specs/ui-polish.md U31-U34): open items only, under their party
    /// (<c>{company}|party:{id}</c>), in number order, word starts of number and detail.
    /// </summary>
    internal const string OpenItemPartyLookupIndex = "payments.open-item-party-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int OpenItemPartyLookupVersion = 2;

    /// <summary>The open-item lookup's filters: the party's id, or the document whose party it is (U30, U32).</summary>
    internal static IReadOnlyList<string> OpenItemFilters { get; } = ["partyId", "partyOf"];

    /// <summary>The bank account picker over finance's accounts: unblocked asset accounts that allow direct posting.</summary>
    internal const string BankAccountLookupIndex = "payments.bank-account-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int BankAccountLookupVersion = 2;

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .ListIndex<OpenItemState>(OpenItemIndex, OpenItemIndexVersion, PaymentStreams.OpenItemCategory, OpenItemEntries)
            .ListIndex<OpenItemState>(
                OpenItemLookupIndex,
                OpenItemLookupVersion,
                PaymentStreams.OpenItemCategory,
                (stream, item) => Settlements.IsOpen(item) ? ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.Number(item.Item.DocumentNo), OpenItemOption(item)) : [])
            .ListIndex<OpenItemState>(
                OpenItemPartyLookupIndex,
                OpenItemPartyLookupVersion,
                PaymentStreams.OpenItemCategory,
                (stream, item) => Settlements.IsOpen(item)
                    ? ListKeys.PersonalLookup(ListKeys.Filter(ListKeys.Company(stream), "party", item.Item.Party.Id), ListKeys.Number(item.Item.DocumentNo), OpenItemOption(item))
                    : [])
            .ListIndex<AccountState>(
                BankAccountLookupIndex,
                BankAccountLookupVersion,
                FinanceStreams.AccountCategory,
                (stream, a) => IsBankAccount(a) ? ListKeys.Lookup(ListKeys.Company(stream), a.No, BankAccountOption(a)) : [])
            .RecordRead(RecordReadDefinition.For<OpenItemView>(PaymentReadNames.OpenItem, PaymentStreams.OpenItemCategory, ReadItemAsync) with
            {
                TitleField = "number",
                NumberField = "number",
                StatusField = "status",
                History = true,
                Journal = true,
                Actions =
                [
                    // Spec fx-payments-write-off WO13: closes a small remainder; offered while something is open.
                    new RecordAction(
                        PaymentRules.Name<WriteOffOpenItem>(),
                        new Dictionary<string, string> { ["documentNo"] = "$self", ["postingDate"] = "$today" },
                        Labels("Write off remainder", "Kanna jääk maha"),
                        WhenField: "status",
                        WhenEquals: OpenItemStatus.Open),
                ],
            })
            .Query(QueryDefinition.For<OpenItemListRow>(PaymentReadNames.OpenItemList, PaymentReadNames.OpenItem, ItemListAsync))
            .Lookup(new LookupDefinition(PaymentReadNames.BankAccount, BankAccountsAsync))
            .Lookup(new LookupDefinition(PaymentReadNames.Party, PartiesAsync))
            .Lookup(new LookupDefinition(PaymentReadNames.OpenItem, OpenItemsAsync) { Filters = OpenItemFilters, FilteredSearch = PartyOpenItemsAsync })
            .ExtendRecord(
                SalesReadNames.Customer,
                [new RelatedList("open-items", PaymentReadNames.OpenItemList, "partyId", Labels("Open items", "Avatud kanded"), OpenItemColumns)],
                [new RecordAction(PaymentRules.Name<RecordReceivedPayment>(), new Dictionary<string, string> { ["customerId"] = "$self", ["postingDate"] = "$today" }, Labels("Record payment", "Registreeri laekumine"))]);
        foreach (var view in PaymentViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    /// <summary>The columns of a party's open items on its record.</summary>
    internal static IReadOnlyList<string> OpenItemColumns { get; } = ["number", "kind", "postingDate", "dueDate", "amount", "remaining", "paymentReference", "status"];

    /// <summary>A label per language.</summary>
    internal static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    /// <summary>The status of an item as lists and records show it.</summary>
    internal static string Status(OpenItemState item) =>
        item.ReversedOn is not null ? OpenItemStatus.Reversed : item.Remaining == 0m ? OpenItemStatus.Closed : OpenItemStatus.Open;

    private static async Task<RecordSnapshot?> ReadItemAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var documentNo = Uri.UnescapeDataString(id);
        if (string.IsNullOrWhiteSpace(documentNo))
        {
            return null;
        }

        var stream = PaymentStreams.OpenItem(scope.Company, documentNo);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: OpenItemState item } row)
        {
            return null;
        }

        var i = item.Item;
        return new RecordSnapshot(stream, row.Version, new OpenItemView(
            i.DocumentNo,
            i.Kind,
            Role(i.Role),
            new RecordRef(i.Party.Id, i.PartyName),
            i.Account,
            i.PostingDate,
            i.DueDate,
            i.Currency,
            i.Amount,
            item.Remaining,
            i.AmountAccounting,
            item.RemainingAccounting,
            i.PaymentReference,
            Status(item),
            [.. item.Settlements.Select(s => new OpenItemSettlementView(
                s.SettlementId.ToString("D"),
                s.PostingDate,
                string.Join(", ", s.CounterDocuments),
                s.Amount,
                s.AmountAccounting,
                s.UnappliedOn))]));
    }

    /// <summary>
    /// The items of the company with a status: open when none is given (amends Y81: the record's related list passes only
    /// the party), closed or reversed from their own partitions (L35); narrowed by party, kind, currency, a posting or due
    /// date range and a search, and ordered by due date (the default), number, party or posting date
    /// (docs/specs/list-usability-2.md section 2.1). In due-date order the party's or the kind's partition is read with
    /// the due-date range as a key range; in another order that column's partition; every other condition is checked on
    /// each row (a filtering scan, LU14).
    /// </summary>
    private static async Task<QueryPage> ItemListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var status = ListKeys.Filter(ListKeys.Company(scope.Company), "status", request.Filters.GetValueOrDefault("status") ?? OpenItemStatus.Open);
        var party = request.Filters.GetValueOrDefault("partyId");
        var kind = request.Filters.GetValueOrDefault("kind");
        var partyKind = request.Filters.GetValueOrDefault("partyKind");
        var currency = request.Filters.GetValueOrDefault("currency");
        var posting = request.Ranges.GetValueOrDefault("postingDate");
        var due = request.Ranges.GetValueOrDefault("dueDate");
        Func<StateRow, bool> keep = r => ItemRow((OpenItemState)r.State) is var i
            && (party is null || ListKeys.Id(i.PartyId) == ListKeys.Id(party))
            && (kind is null || i.Kind == kind)
            && (partyKind is null || i.PartyKind == partyKind)
            && (currency is null || i.Currency == currency)
            && InRange(posting, i.PostingDate)
            && InRange(due, i.DueDate)
            && ListKeys.SearchMatches(request.Search, i.Number, i.PartyName, i.PaymentReference);
        var checks = ListKeys.SearchText(request.Search).Length > 0 || currency is not null || posting is not null;
        var scan = ListIndexReads.ListScan(status, request.Sort ?? ByDueDate, "dueDate", due, checks, keep, ("party", party), ("kind", kind), ("partyKind", partyKind));
        return (await scope.PageAsync(request, OpenItemIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => ItemRow((OpenItemState)r.State));
    }

    private static OpenItemListRow ItemRow(OpenItemState i) => new(
        i.Item.DocumentNo,
        i.Item.DocumentNo,
        i.Item.Kind,
        i.Item.Party.Kind,
        i.Item.Party.Id,
        i.Item.PartyName,
        i.Item.PostingDate,
        i.Item.DueDate,
        i.Item.Currency,
        i.Item.Amount,
        i.Remaining,
        i.Item.PaymentReference,
        Status(i));

    private static bool InRange(QueryRange? range, DateOnly date) =>
        range is null || ((range.From is not { } from || date >= from) && (range.To is not { } to || date <= to));

    /// <summary>
    /// An item's entries, all under its status: for the company, its party, its kind and its party's kind (receivables or
    /// payables, docs/specs/filter-pickers.md section 3) by due date then number (L31); and
    /// by number, by party name (its first characters only: the name may be a person's, spec personal-data decision 3) and
    /// by posting date, each then number.
    /// </summary>
    private static IReadOnlyList<ListIndexEntry> OpenItemEntries(StreamId stream, OpenItemState item, TextCollation collation)
    {
        var status = ListKeys.Filter(ListKeys.Company(stream), "status", Status(item));
        var no = ListKeys.Number(item.Item.DocumentNo);
        var key = ListKeys.Join(ListKeys.Date(item.Item.DueDate), no);
        return
        [
            new(status, key),
            new(ListKeys.Filter(status, "party", item.Item.Party.Id), key),
            new(ListKeys.Filter(status, "kind", item.Item.Kind), key),
            new(ListKeys.Filter(status, "partyKind", item.Item.Party.Kind), key),
            new(ListKeys.Sort(status, "number"), no),
            new(ListKeys.Sort(status, "partyName"), ListKeys.Join(ListKeys.PersonalText(item.Item.PartyName, collation), no)),
            new(ListKeys.Sort(status, "postingDate"), ListKeys.Join(ListKeys.Date(item.Item.PostingDate), no)),
        ];
    }

    /// <summary>Bank and cash accounts: unblocked asset accounts that allow direct posting, by number.</summary>
    private static Task<IReadOnlyList<LookupOption>> BankAccountsAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.LookupAsync(
            BankAccountLookupIndex,
            text,
            limit,
            r => r.State is AccountState a && IsBankAccount(a) ? BankAccountOption(a) : null,
            r => ((AccountState)r.State).No,
            cancellationToken);

    /// <summary>
    /// The company's customers and vendors together (docs/specs/filter-pickers.md section 2): exactly the options of the
    /// customer and the vendor lookups for the text, in label order (upper-cased invariant, ordinal), then by id, at most
    /// <paramref name="limit"/>. It keeps no index of its own, so no new index holds a person's name: it reads the two
    /// lookups, O(limit) each.
    /// </summary>
    private static async Task<IReadOnlyList<LookupOption>> PartiesAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        var customers = await SalesLookups.CustomersAsync(scope, text, limit, cancellationToken).ConfigureAwait(false);
        var vendors = await PurchaseLookups.VendorsAsync(scope, text, limit, cancellationToken).ConfigureAwait(false);
        return [.. customers.Concat(vendors)
            .OrderBy(o => o.Label.ToUpperInvariant(), StringComparer.Ordinal)
            .ThenBy(o => o.Id, StringComparer.Ordinal)
            .Take(limit)];
    }

    private static bool IsBankAccount(AccountState a) => a.Category == AccountCategory.Asset && a.DirectPosting && !a.Blocked;

    private static LookupOption BankAccountOption(AccountState a) => new(a.No, a.No, a.Name);

    /// <summary>
    /// The items with something open, in number order: what a payment or credit memo can be applied to (L36). The detail
    /// names the party, a person's data when the party is one (spec personal-data PD52): the index keeps three-character
    /// word prefixes, and a longer search is matched on the opened options.
    /// </summary>
    private static Task<IReadOnlyList<LookupOption>> OpenItemsAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.PersonalLookupAsync(
            OpenItemLookupIndex,
            text,
            limit,
            r => r.State is OpenItemState i && Settlements.IsOpen(i) ? OpenItemOption(i) : null,
            r => ListKeys.Number(((OpenItemState)r.State).Item.DocumentNo),
            cancellationToken);

    /// <summary>
    /// The open items of one party (U31): <c>partyId</c> names it, <c>partyOf</c> names a document (open or not) whose
    /// party it is, and that document itself is left out (U32, open question 6). An unknown party or document gives no
    /// options, never an error: a picker does not fail while someone types. Reads only the party's partition (U33).
    /// </summary>
    private static async Task<IReadOnlyList<LookupOption>> PartyOpenItemsAsync(ReadScope scope, LookupRequest request, CancellationToken cancellationToken)
    {
        var party = request.Filters.GetValueOrDefault("partyId");
        string? exclude = null;
        if (request.Filters.TryGetValue("partyOf", out var documentNo))
        {
            if (string.IsNullOrWhiteSpace(documentNo)
                || (await scope.State.GetStateAsync(scope.Tenant, PaymentStreams.OpenItem(scope.Company, documentNo.Trim()), cancellationToken).ConfigureAwait(false))?.State is not OpenItemState of
                || (party is not null && ListKeys.Id(party) != ListKeys.Id(of.Item.Party.Id)))
            {
                return [];
            }

            party = of.Item.Party.Id;
            exclude = of.Item.DocumentNo;
        }

        if (string.IsNullOrWhiteSpace(party) || request.Limit < 1)
        {
            return [];
        }

        var rows = await scope.PersonalLookupRowsAsync(
            OpenItemPartyLookupIndex,
            ListKeys.Filter(ListKeys.Company(scope.Company), "party", party),
            request.Text,
            exclude is null ? request.Limit : request.Limit + 1,
            r => r.State is OpenItemState i && Settlements.IsOpen(i) ? OpenItemOption(i) : null,
            r => ListKeys.Number(((OpenItemState)r.State).Item.DocumentNo),
            cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => r.Option).Where(o => o.Id != exclude).Take(request.Limit)];
    }

    private static LookupOption OpenItemOption(OpenItemState i) => new(
        i.Item.DocumentNo,
        i.Item.DocumentNo,
        string.Create(CultureInfo.InvariantCulture, $"{i.Item.PartyName} {Math.Abs(i.Remaining)} {i.Item.Currency}"));

    private static string Role(OpenItemRole role) => role switch
    {
        OpenItemRole.Invoice => "invoice",
        OpenItemRole.CreditMemo => "credit-memo",
        _ => "payment",
    };
}
