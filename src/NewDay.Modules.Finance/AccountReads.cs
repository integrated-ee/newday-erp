using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The chart of accounts (spec chart-of-accounts): the account list with ledger balances, the account record with its
/// history and journal lines, the <c>account</c> and <c>posting-account</c> lookups, and the names journal lines show
/// beside their account numbers (ADR 0013). Reads only; the ledger keeps account numbers.
/// </summary>
internal static class AccountReads
{
    /// <summary>The chart of accounts list (A1–A5, A10).</summary>
    internal const string AccountListView = """
        {
          "id": "account.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Kontoplaan", "en": "Chart of accounts" },
          "query": "account.list",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 10,
          "columns": [
            { "field": "no" },
            { "field": "name" },
            { "field": "category" },
            { "field": "blocked" },
            { "field": "directPosting" },
            { "field": "balance" }
          ],
          "filters": [
            { "field": "category" },
            { "field": "blocked" },
            { "field": "directPosting" }
          ]
        }
        """;

    /// <summary>The chart of accounts by number (ordinal); partition <c>{company}</c>, and by name (<c>{company}|sort:name</c>).</summary>
    internal const string AccountIndex = "finance.account-list";

    /// <summary>
    /// Version 3 (docs/specs/list-usability-2.md section 7, #327): the name sort in the company's collation. Version 2
    /// (docs/specs/list-usability-2.md): the name sort partition.
    /// </summary>
    private const int AccountIndexVersion = 3;

    /// <summary>The order of the chart of accounts without <c>sort</c>: by number (L21).</summary>
    private static readonly QuerySort ByNumber = new("no", Descending: false);

    /// <summary>The account lookup: by number, word starts of number and name.</summary>
    internal const string AccountLookupIndex = "finance.account-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int AccountLookupVersion = 2;

    /// <summary>The posting account lookup: unblocked accounts that allow direct posting.</summary>
    internal const string PostingAccountLookupIndex = "finance.posting-account-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int PostingAccountLookupVersion = 2;

    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .ListIndex<AccountState>(
                AccountIndex,
                AccountIndexVersion,
                FinanceStreams.AccountCategory,
                (stream, a, collation) => [new(ListKeys.Company(stream), a.No), new(ListKeys.Sort(ListKeys.Company(stream), "name"), ListKeys.Join(ListKeys.Text(a.Name, collation), a.No))])
            .ListIndex<AccountState>(AccountLookupIndex, AccountLookupVersion, FinanceStreams.AccountCategory, (stream, a) => ListKeys.Lookup(ListKeys.Company(stream), a.No, Option(a)))
            .ListIndex<AccountState>(
                PostingAccountLookupIndex,
                PostingAccountLookupVersion,
                FinanceStreams.AccountCategory,
                (stream, a) => IsPostingAccount(a) ? ListKeys.Lookup(ListKeys.Company(stream), a.No, Option(a)) : [])
            .AccountNames<AccountState>(
                FinanceStreams.AccountCategory,
                (company, no) => FinanceCodes.IsValid(no) ? FinanceStreams.Account(company, no).Key : null,
                account => account.Name)
            .RecordRead(RecordReadDefinition.For<AccountView>(FinanceReadNames.Account, FinanceStreams.AccountCategory, ReadAccountAsync) with
            {
                TitleField = "name",
                NumberField = "no",
                History = true,
                Related = [new RelatedList("journal-lines", FinanceReadNames.AccountJournalLines, "account", Labels("Journal lines", "Kanderead"), ["postingDate", "documentNo", "description", "debit", "credit"])],
                Actions =
                [
                    new RecordAction(
                        "account.update",
                        new Dictionary<string, string>
                        {
                            ["no"] = "$self",
                            ["name"] = "name",
                            ["category"] = "category",
                            ["directPosting"] = "directPosting",
                            ["blocked"] = "blocked",
                            ["expectedVersion"] = "$version",
                        },
                        Labels("Edit", "Muuda")),
                ],
            })
            .Query(QueryDefinition.For<AccountListRow>(FinanceReadNames.AccountList, FinanceReadNames.Account, ListAsync))
            .Query(QueryDefinition.For<AccountJournalLineRow>(FinanceReadNames.AccountJournalLines, JournalLineEntity, JournalLinesAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.Account, (scope, text, limit, ct) => LookupAsync(scope, AccountLookupIndex, text, limit, _ => true, ct)))
            .Lookup(new LookupDefinition(FinanceReadNames.PostingAccount, (scope, text, limit, ct) => LookupAsync(scope, PostingAccountLookupIndex, text, limit, IsPostingAccount, ct)))
            .View(AccountListView);

    /// <summary>The entity of an account's journal-line rows; a line is not a record of its own.</summary>
    private const string JournalLineEntity = "journal-line";

    /// <summary>A category as rows and records show it: the enum member in kebab case, as commands take it.</summary>
    internal static string CategoryCode(AccountCategory category) => category switch
    {
        AccountCategory.Asset => "asset",
        AccountCategory.Liability => "liability",
        AccountCategory.Equity => "equity",
        AccountCategory.Income => "income",
        AccountCategory.Expense => "expense",
        _ => category.ToString().ToLowerInvariant(),
    };

    private static async Task<RecordSnapshot?> ReadAccountAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!FinanceCodes.IsValid(id))
        {
            return null;
        }

        var stream = FinanceStreams.Account(scope.Company, id);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: AccountState account } row)
        {
            return null;
        }

        var balances = await scope.AccountBalancesAsync([account.No], scope.Today, cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(stream, row.Version, new AccountView(
            account.No,
            account.Name,
            CategoryCode(account.Category),
            account.DirectPosting,
            account.Blocked,
            account.Cash,
            balances.GetValueOrDefault(account.No)));
    }

    /// <summary>
    /// The chart by number (the company's partition) or by name (its sort partition), in either direction; a search, the
    /// category and the yes/no filters are checked on each row (docs/specs/list-usability-2.md LV21-LV23, a filtering scan).
    /// </summary>
    private static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var matches = ListPaging.Keep<AccountListRow>(request);
        var checks = ListKeys.SearchText(request.Search).Length > 0 || request.Filters.Count > 0;
        var scan = ListIndexReads.ListScan(ListKeys.Company(scope.Company), request.Sort ?? ByNumber, "no", null, checks, r => matches(Row((AccountState)r.State)));
        var page = (await scope.PageAsync(request, AccountIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => Row((AccountState)r.State));

        // One ledger read for the whole page (A3): the same figure the record and explain show.
        var onPage = page.Rows.Cast<AccountListRow>().ToArray();
        var balances = await scope.AccountBalancesAsync([.. onPage.Select(r => r.No)], scope.Today, cancellationToken).ConfigureAwait(false);
        return page with { Rows = [.. onPage.Select(r => r with { Balance = balances.GetValueOrDefault(r.No) })] };
    }

    private static AccountListRow Row(AccountState a) => new(a.No, a.No, a.Name, CategoryCode(a.Category), a.Blocked, a.DirectPosting, 0m);

    private static async Task<QueryPage> JournalLinesAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        if (request.Filters.GetValueOrDefault("account") is not { } account || !FinanceCodes.IsValid(account))
        {
            return new QueryPage([], null);
        }

        var after = Cursor(request.After);
        var lines = await scope.AccountLinesAsync(account, request.Limit + 1, after, cancellationToken).ConfigureAwait(false);
        var page = lines.Take(request.Limit).ToArray();
        var rows = page
            .Select(l => (object)new AccountJournalLineRow(
                Key(l.Sequence, l.Index),
                account,
                l.PostingDate,
                l.DocumentNo,
                l.Description,
                l.Amount > 0 ? l.Amount : 0m,
                l.Amount < 0 ? -l.Amount : 0m,
                l.Source?.Entity,
                l.Source?.Id))
            .ToArray();
        return new QueryPage(rows, lines.Count > request.Limit ? Key(page[^1].Sequence, page[^1].Index) : null);
    }

    private static string Key(long sequence, int index) => string.Create(CultureInfo.InvariantCulture, $"{sequence}:{index}");

    /// <summary>The cursor a page of journal lines ended at, or null for the first page.</summary>
    /// <exception cref="FormatException">The cursor is not one this query made (as <see cref="QueryPaging"/> refuses it).</exception>
    private static AccountLineCursor? Cursor(string? after)
    {
        if (after is null)
        {
            return null;
        }

        return after.Split(':') is [var sequence, var index]
            && long.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out var s)
            && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var i)
                ? new AccountLineCursor(s, i)
                : throw new FormatException("Not a cursor of this query.");
    }

    /// <summary>Accounts by number whose number starts with the text or a word of whose name does (A17, L24).</summary>
    private static Task<IReadOnlyList<LookupOption>> LookupAsync(ReadScope scope, string index, string text, int limit, Func<AccountState, bool> offered, CancellationToken cancellationToken) =>
        scope.LookupAsync(
            index,
            text,
            limit,
            r => r.State is AccountState a && offered(a) ? Option(a) : null,
            r => ((AccountState)r.State).No,
            cancellationToken);

    private static bool IsPostingAccount(AccountState a) => a.DirectPosting && !a.Blocked;

    private static LookupOption Option(AccountState a) => new(a.No, a.No, a.Name);

    private static Dictionary<string, string> Labels(string en, string et) => new() { ["en"] = en, ["et"] = et };
}

/// <summary>A row of <see cref="FinanceReadNames.AccountList"/>.</summary>
/// <param name="Id">The account number (the record id).</param>
/// <param name="No">The account number.</param>
/// <param name="Name">The name.</param>
/// <param name="Category">Where the account belongs in the financial statements.</param>
/// <param name="Blocked">Whether the account is blocked for posting.</param>
/// <param name="DirectPosting">Whether a document line or manual journal may post to it.</param>
/// <param name="Balance">The sum of its primary-ledger journal lines posted up to today, base currency, debit positive.</param>
[Label("en", "Chart of accounts")]
[Label("et", "Kontoplaan")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AccountListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), Searchable, Sortable(SortOrder.Ascending)] string No,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable] string Name,
    [Label("en", "Category"), Label("et", "Kategooria"),
     Option("asset", "en", "Asset"), Option("asset", "et", "Vara"),
     Option("liability", "en", "Liability"), Option("liability", "et", "Kohustis"),
     Option("equity", "en", "Equity"), Option("equity", "et", "Omakapital"),
     Option("income", "en", "Income"), Option("income", "et", "Tulu"),
     Option("expense", "en", "Expense"), Option("expense", "et", "Kulu"), Filter] string Category,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Filter] bool Blocked,
    [Label("en", "Direct posting"), Label("et", "Otsekonteerimine"), Filter] bool DirectPosting,
    [Label("en", "Balance"), Label("et", "Saldo"), Money] decimal Balance);

/// <summary>A G/L account as its record shows it (<c>GET /records/account/{no}</c>).</summary>
/// <param name="No">The account number.</param>
/// <param name="Name">The name.</param>
/// <param name="Category">Where the account belongs in the financial statements.</param>
/// <param name="DirectPosting">Whether a document line or manual journal may post to it.</param>
/// <param name="Blocked">Whether the account is blocked for posting.</param>
/// <param name="Cash">Whether it counts as money in bank and cash on the home page (spec home-key-figures).</param>
/// <param name="Balance">The sum of its primary-ledger journal lines posted up to today, base currency, debit positive.</param>
[Label("en", "G/L account")]
[Label("et", "Pearaamatukonto")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AccountView(
    [Label("en", "No."), Label("et", "Nr"), Importance(FieldImportance.Primary)] string No,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Category"), Label("et", "Kategooria"), Importance(FieldImportance.Primary),
     Option("asset", "en", "Asset"), Option("asset", "et", "Vara"),
     Option("liability", "en", "Liability"), Option("liability", "et", "Kohustis"),
     Option("equity", "en", "Equity"), Option("equity", "et", "Omakapital"),
     Option("income", "en", "Income"), Option("income", "et", "Tulu"),
     Option("expense", "en", "Expense"), Option("expense", "et", "Kulu")] string Category,
    [Label("en", "Direct posting"), Label("et", "Otsekonteerimine")] bool DirectPosting,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked,
    [Label("en", "Cash account"), Label("et", "Rahakonto")] bool Cash,
    [Label("en", "Balance"), Label("et", "Saldo"), Money, Importance(FieldImportance.Primary)] decimal Balance);

/// <summary>A row of <see cref="FinanceReadNames.AccountJournalLines"/>: one journal line on the account.</summary>
/// <param name="Id">The line's key: the entry's sequence and the line's index.</param>
/// <param name="Account">The account number (filter).</param>
/// <param name="PostingDate">The entry's posting date.</param>
/// <param name="DocumentNo">The entry's document number, or null.</param>
/// <param name="Description">The line's text, or the entry's.</param>
/// <param name="Debit">The debit amount, or 0.</param>
/// <param name="Credit">The credit amount, or 0.</param>
/// <param name="SourceEntity">
/// The record type of the document that posted the line's entry (docs/specs/general-journal-ui.md §4), e.g.
/// <c>sales-invoice</c> or <c>general-journal</c>; null when the posting command named no record type.
/// </param>
/// <param name="SourceId">That record's id, e.g. <c>SI-1</c>; null with <paramref name="SourceEntity"/>.</param>
[Label("en", "Journal lines")]
[Label("et", "Kanderead")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AccountJournalLineRow(
    [Hidden] string Id,
    [Hidden, Filter, Label("en", "Account"), Label("et", "Konto")] string Account,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr"), Link("sourceEntity", "sourceId")] string? DocumentNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description,
    [Label("en", "Debit"), Label("et", "Deebet"), Money] decimal Debit,
    [Label("en", "Credit"), Label("et", "Kreedit"), Money] decimal Credit,
    [Hidden, Label("en", "Source record type"), Label("et", "Allikkirje tüüp")] string? SourceEntity = null,
    [Hidden, Label("en", "Source record"), Label("et", "Allikkirje")] string? SourceId = null);
