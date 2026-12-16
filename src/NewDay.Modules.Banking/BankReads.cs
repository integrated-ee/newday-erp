using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Banking;

/// <summary>
/// The bank's read surface (spec docs/specs/bank-web.md §3, §4): the lists of bank accounts, statements, entries,
/// proposals and payment files over list indexes, their records with the actions that accept, reject, post, unmatch and
/// reverse, the payment file download, and the views in the navigation section <c>banking</c>. Reads only. Counterparty
/// names and IBANs (unattributed personal data) are never part of an index key: lists filter by bank account,
/// statement, status and dates, sort by dates and amounts, and search them by a filtering scan of the states (BW55).
/// </summary>
internal static class BankReads
{
    /// <summary>
    /// The entries of a company: by booking date, then statement and line, per company, status, bank account and
    /// statement; by amount (<c>{company}|sort:amount</c>); and the open ones per statement and per bank account (what
    /// the statement and bank account lists count as uncleared).
    /// </summary>
    internal const string EntryIndex = "bank.entry-list";

    /// <summary>2: the open entries' partitions use declared labels only (<c>status:open|statement</c>, <c>status:open|bankAccount</c>).</summary>
    private const int EntryIndexVersion = 2;

    /// <summary>The open entries with a proposal that was not rejected, by booking date, per company, bank account and rule.</summary>
    internal const string ProposalIndex = "bank.proposal-list";

    /// <summary>The statements of a company by end date, then record id, per company, bank account, status and bank account and status.</summary>
    internal const string StatementIndex = "bank.statement-list";

    /// <summary>The payment files of a company by execution date, then id, per company, bank account and status.</summary>
    internal const string PaymentFileIndex = "bank.payment-file-list";

    /// <summary>The most company bank accounts the bank account list reads in memory.</summary>
    private const int MaxAccounts = 1000;

    /// <summary>
    /// The status code of the entries still open (unmatched or proposed) in the partitions the statement and bank account
    /// lists count as uncleared, <c>{company}|status:open|statement:{id}</c> and <c>{company}|status:open|bankAccount:{code}</c>:
    /// declared labels only, the code declared on the row's status (list-usability-2 section 4; integration of #364 and #370).
    /// </summary>
    internal const string OpenCode = "open";

    private static string OpenStatement(string company, string statement) => ListKeys.Filter(ListKeys.Filter(company, "status", OpenCode), "statement", statement);

    private static string OpenAccount(string company, string bankAccount) => ListKeys.Filter(ListKeys.Filter(company, "status", OpenCode), "bankAccount", bankAccount);

    private static readonly QuerySort ByBookingDate = new("bookingDate", Descending: true);

    private static readonly QuerySort ByToDate = new("toDate", Descending: true);

    private static readonly QuerySort ByExecutionDate = new("executionDate", Descending: true);

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .ListIndex<BankEntryState>(EntryIndex, EntryIndexVersion, BankStreams.EntryCategory, EntryEntries)
            .ListIndex<BankEntryState>(ProposalIndex, BankStreams.EntryCategory, ProposalEntries)
            .ListIndex<BankStatementState>(StatementIndex, BankStreams.StatementCategory, StatementEntries)
            .ListIndex<PaymentFileState>(PaymentFileIndex, BankStreams.PaymentFileCategory, PaymentFileEntries)
            .Query(QueryDefinition.For<BankAccountListRow>(BankReadNames.AccountList, BankReadNames.Account, AccountListAsync))
            .Query(QueryDefinition.For<BankStatementListRow>(BankReadNames.StatementList, BankReadNames.Statement, StatementListAsync))
            .Query(QueryDefinition.For<BankEntryListRow>(BankReadNames.EntryList, BankReadNames.Entry, EntryListAsync))
            .Query(QueryDefinition.For<BankProposalListRow>(BankReadNames.ProposalList, BankReadNames.Entry, ProposalListAsync))
            .Query(QueryDefinition.For<PaymentFileListRow>(BankReadNames.PaymentFileList, BankReadNames.PaymentFile, PaymentFileListAsync))
            .RecordRead(RecordReadDefinition.For<BankAccountView>(BankReadNames.Account, BankStreams.AccountCategory, ReadAccountAsync) with
            {
                // The key escapes the code as sent; an id is never unescaped first (#745).
                Locate = RecordReadDefinition.LocateRows(
                    (scope, id) => string.IsNullOrWhiteSpace(id) ? [] : [BankStreams.Account(scope.Company, id)],
                    (_, state) => state is BankAccountState),
                TitleField = "name",
                Related =
                [
                    new RelatedList("statements", BankReadNames.StatementList, "bankAccount", Labels("Statements", "Väljavõtted")),
                    new RelatedList("entries", BankReadNames.EntryList, "bankAccount", Labels("Entries", "Kanded")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<BankStatementView>(BankReadNames.Statement, BankStreams.StatementCategory, ReadStatementAsync) with
            {
                // The id is {bank account}:{statement id}; the key escapes each part (#745).
                Locate = RecordReadDefinition.LocateRows(
                    (scope, id) => StatementStream(scope, id) is { } stream ? [stream] : [],
                    (_, state) => state is BankStatementState),
                TitleField = "title",
                StatusField = "status",
                Related = [new RelatedList("entries", BankReadNames.EntryList, "statement", Labels("Entries", "Kanded"))],
                Actions =
                [
                    new RecordAction(
                        BankRules.Name<VoidBankStatement>(),
                        new Dictionary<string, string>(StringComparer.Ordinal) { ["bankAccount"] = "bankAccount", ["statementId"] = "statementId" },
                        WhenField: "status",
                        WhenEquals: StatementImported),
                ],
            })
            .RecordRead(RecordReadDefinition.For<BankEntryView>(BankReadNames.Entry, BankStreams.EntryCategory, ReadEntryAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "title",
                NumberField = "postingNo",
                StatusField = "status",
                Journal = true,
                Actions = EntryActions(),
            })
            .RecordRead(RecordReadDefinition.For<PaymentFileView>(BankReadNames.PaymentFile, BankStreams.PaymentFileCategory, ReadPaymentFileAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "messageId",
                StatusField = "status",
                Actions =
                [
                    FileAction<MarkPaymentFileSent>(),
                    FileAction<CancelPaymentFile>(),
                    FileAction<RegeneratePaymentFile>(),
                ],
                Downloads = [new RecordDownload("pain001", "/bank/payment-files/{id}", Labels("Download pain.001", "Laadi alla pain.001"), "status", Status(PaymentFileStatus.Cancelled))],
            });
        foreach (var view in BankViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    internal const string StatementImported = "imported";

    private const string StatementVoid = "void";

    /// <summary>A label per language.</summary>
    internal static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    // ---- statuses -------------------------------------------------------------------------------------------------

    /// <summary>An entry's status as lists and records show it (spec bank-web model).</summary>
    internal static string Status(BankEntryState entry) => entry.Status switch
    {
        BankEntryStatus.Matched => BankEntryListStatus.Matched,
        BankEntryStatus.Posted => BankEntryListStatus.Posted,
        BankEntryStatus.Duplicate => BankEntryListStatus.Duplicate,
        BankEntryStatus.Void => BankEntryListStatus.Void,
        _ => HasProposal(entry) ? BankEntryListStatus.Proposed : BankEntryListStatus.Unmatched,
    };

    /// <summary>True for an open entry whose proposal stands (not rejected).</summary>
    internal static bool HasProposal(BankEntryState entry) =>
        entry.Status == BankEntryStatus.Open && BankEntries.ProposalOf(entry) is not null && !entry.ProposalRejected;

    /// <summary>
    /// Who proposed (docs/specs/bank-entry-rules.md, *Reads and web*): <c>Built-in rule</c>; the bound provider's English
    /// title, or its raw name when it is no longer installed; or <c>External: {source}</c>. One English string; the web
    /// translates the fixed texts.
    /// </summary>
    /// <param name="proposal">The proposal, or null.</param>
    /// <param name="titles">The English titles of the installed providers by name.</param>
    internal static string? ProposedBy(BankEntryProposal? proposal, IReadOnlyDictionary<string, string>? titles) => proposal switch
    {
        null => null,
        { Source: { } source } => ExternalPrefix + source,
        { Provider: { } provider } => titles?.GetValueOrDefault(provider) ?? provider,
        _ => BuiltInRule,
    };

    /// <summary>The text of a proposal by the built-in rule.</summary>
    internal const string BuiltInRule = "Built-in rule";

    /// <summary>The prefix of a proposal by an outside matcher.</summary>
    internal const string ExternalPrefix = "External: ";

    private static readonly IReadOnlyDictionary<string, string> NoTitles = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The English titles of the providers installed on <c>bank.entry-proposal</c>, from the catalog through the scope's
    /// committed reads (or the kernel behind its stores, for an in-process read); none (raw names) where it has none. Read
    /// only when a proposal names a provider.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, string>> ProviderTitlesAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        if ((scope.Committed ?? scope.ReadModels as ICommittedReads ?? scope.State as ICommittedReads) is not { } committed)
        {
            return NoTitles;
        }

        var context = new CommandContext(scope.Tenant, scope.Company, scope.Reader ?? new Actor("read", ActorKind.System));
        var described = await committed.ReadCommittedAsync(context, reads => reads.DescribeSlot(BankSlots.EntryProposal.Name), cancellationToken).ConfigureAwait(false);
        return described?.RuleProviderTitles is { } titles
            ? titles.ToDictionary(t => t.Key, t => t.Value.GetValueOrDefault("en") ?? t.Key, StringComparer.Ordinal)
            : NoTitles;
    }


    private static string Status(BankStatementState statement) => statement.Voided ? StatementVoid : StatementImported;

    private static string Status(PaymentFileStatus status) => status.ToString().ToLowerInvariant();

    private static string Kind(BankProposalKind kind) => kind switch
    {
        BankProposalKind.RecordReceived => "record-received",
        BankProposalKind.RecordMade => "record-made",
        _ => "link-payment",
    };

    // ---- index keys -----------------------------------------------------------------------------------------------

    /// <summary>An entry's place after its date: its statement (as the record id, lower-cased) and its line, zero-padded.</summary>
    private static string EntryPlace(BankEntryImported e) =>
        ListKeys.Join(ListKeys.Id(BankReadNames.StatementRecordId(e.BankAccount, e.StatementId)), e.Line.ToString("D9", CultureInfo.InvariantCulture));

    private static string EntryKey(BankEntryImported e) => ListKeys.Join(ListKeys.Date(e.BookingDate), EntryPlace(e));

    /// <summary>A signed amount in list order: offset so negatives sort first, at four decimals, zero-padded.</summary>
    private static string AmountKey(decimal amount)
    {
        var scaled = decimal.Round(amount * 10_000m, 0, MidpointRounding.AwayFromZero) + 100_000_000_000_000_000m;
        return scaled.ToString("000000000000000000", CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<ListIndexEntry> EntryEntries(StreamId stream, BankEntryState state)
    {
        var company = ListKeys.Company(stream);
        var e = state.Entry;
        var key = EntryKey(e);
        var statement = BankReadNames.StatementRecordId(e.BankAccount, e.StatementId);
        var entries = new List<ListIndexEntry>
        {
            new(company, key),
            new(ListKeys.Filter(company, "status", Status(state)), key),
            new(ListKeys.Filter(company, "bankAccount", e.BankAccount), key),
            new(ListKeys.Filter(company, "statement", statement), key),
            new(ListKeys.Sort(company, "amount"), ListKeys.Join(AmountKey(e.Amount), EntryPlace(e))),
        };
        if (state.Status == BankEntryStatus.Open)
        {
            entries.Add(new(OpenStatement(company, statement), key));
            entries.Add(new(OpenAccount(company, e.BankAccount), key));
        }

        return entries;
    }

    private static IReadOnlyList<ListIndexEntry> ProposalEntries(StreamId stream, BankEntryState state)
    {
        if (!HasProposal(state))
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var key = EntryKey(state.Entry);
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "bankAccount", state.Entry.BankAccount), key),
            new(ListKeys.Filter(company, "rule", BankEntries.ProposalOf(state)!.Rule), key),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> StatementEntries(StreamId stream, BankStatementState state)
    {
        var company = ListKeys.Company(stream);
        var s = state.Statement;
        var key = ListKeys.Join(ListKeys.Date(s.ToDate), ListKeys.Id(BankReadNames.StatementRecordId(s.BankAccount, s.StatementId)));
        var account = ListKeys.Filter(company, "bankAccount", s.BankAccount);
        return
        [
            new(company, key),
            new(account, key),
            new(ListKeys.Filter(company, "status", Status(state)), key),
            new(ListKeys.Filter(account, "status", Status(state)), key),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> PaymentFileEntries(StreamId stream, PaymentFileState state)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Date(state.File.ExecutionDate), state.File.FileId.ToString("D"));
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "bankAccount", state.File.BankAccount), key),
            new(ListKeys.Filter(company, "status", Status(state.Status)), key),
        ];
    }

    // ---- lists ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The entries newest first (or by amount): in booking-date order the statement's, the status's or the bank account's
    /// partition with the date range as a key range; by amount the amount partition. A second filter, an amount range and
    /// a search are checked on each row (a filtering scan, LU14): counterparty names are never keys.
    /// </summary>
    private static async Task<QueryPage> EntryListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var matches = ListPaging.Keep<BankEntryListRow>(request);
        var checks = ListKeys.SearchText(request.Search).Length > 0 || request.AmountRanges.Count > 0;
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? ByBookingDate,
            "bookingDate",
            request.Ranges.GetValueOrDefault("bookingDate"),
            checks,
            r => matches(EntryRow((BankEntryState)r.State)),
            ("statement", request.Filters.GetValueOrDefault("statement")),
            ("status", request.Filters.GetValueOrDefault("status")),
            ("bankAccount", request.Filters.GetValueOrDefault("bankAccount")));
        return (await scope.PageAsync(request, EntryIndex, scan, cancellationToken).ConfigureAwait(false)).ToQueryPage(r => EntryRow((BankEntryState)r.State));
    }

    private static BankEntryListRow EntryRow(BankEntryState state)
    {
        var e = state.Entry;
        return new BankEntryListRow(
            e.EntryId.ToString("D"),
            e.BookingDate,
            e.BankAccount,
            BankReadNames.StatementRecordId(e.BankAccount, e.StatementId),
            e.Line,
            e.Amount,
            e.Currency,
            e.CounterpartyName,
            e.Reference,
            e.RemittanceText,
            e.BankReference,
            Status(state),
            state.PaymentNo ?? state.PostingNo);
    }

    /// <summary>The open entries with a proposal, newest first; the bank account's or the rule's partition, a search on each row.</summary>
    private static async Task<QueryPage> ProposalListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var matches = ListPaging.Keep<BankProposalListRow>(request);
        var checks = ListKeys.SearchText(request.Search).Length > 0;
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? ByBookingDate,
            "bookingDate",
            request.Ranges.GetValueOrDefault("bookingDate"),
            checks,
            r => matches(ProposalRow((BankEntryState)r.State, null, null)),
            ("rule", request.Filters.GetValueOrDefault("rule")),
            ("bankAccount", request.Filters.GetValueOrDefault("bankAccount")));
        var page = await scope.PageAsync(request, ProposalIndex, scan, cancellationToken).ConfigureAwait(false);
        var rows = new List<object>();
        var titles = page.Rows.Any(r => BankEntries.ProposalOf((BankEntryState)r.State)?.Provider is not null)
            ? await ProviderTitlesAsync(scope, cancellationToken).ConfigureAwait(false)
            : NoTitles;
        foreach (var row in page.Rows)
        {
            var state = (BankEntryState)row.State;
            rows.Add(ProposalRow(state, await PartyNameAsync(scope, BankEntries.ProposalOf(state)?.Party, cancellationToken).ConfigureAwait(false), titles));
        }

        return new QueryPage(rows, page.Next);
    }

    private static BankProposalListRow ProposalRow(BankEntryState state, string? partyName, IReadOnlyDictionary<string, string>? titles)
    {
        var e = state.Entry;
        var proposal = BankEntries.ProposalOf(state)!;
        return new BankProposalListRow(
            e.EntryId.ToString("D"),
            e.BookingDate,
            e.BankAccount,
            e.Amount,
            e.Currency,
            e.CounterpartyName,
            proposal.Rule,
            Kind(proposal.Kind),
            partyName,
            proposal.PaymentNo,
            proposal.Applications.Count == 0 ? null : string.Join(", ", proposal.Applications.Select(a => a.Amount is { } amount ? a.DocumentNo + " " + BankRules.Text(amount) : a.DocumentNo)),
            ProposedBy(proposal, titles));
    }

    /// <summary>The statements by end date, newest first; the bank account's or the status's partition (both: their own).</summary>
    private static async Task<QueryPage> StatementListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var matches = ListPaging.Keep<BankStatementListRow>(request);
        var account = request.Filters.GetValueOrDefault("bankAccount");
        var status = request.Filters.GetValueOrDefault("status");
        var company = ListKeys.Company(scope.Company);
        var partition = account is not null && status is not null ? ListKeys.Filter(ListKeys.Filter(company, "bankAccount", account), "status", status) : company;
        var scan = ListIndexReads.ListScan(
            partition,
            request.Sort ?? ByToDate,
            "toDate",
            request.Ranges.GetValueOrDefault("toDate"),
            ListKeys.SearchText(request.Search).Length > 0,
            r => matches(StatementRow((BankStatementState)r.State, 0)),
            partition == company ? [("bankAccount", account), ("status", status)] : Array.Empty<(string, string?)>());
        var page = await scope.PageAsync(request, StatementIndex, scan, cancellationToken).ConfigureAwait(false);
        var rows = new List<object>();
        foreach (var row in page.Rows)
        {
            var state = (BankStatementState)row.State;
            var uncleared = await CountAsync(scope, OpenStatement(company, BankReadNames.StatementRecordId(state.Statement.BankAccount, state.Statement.StatementId)), cancellationToken).ConfigureAwait(false);
            rows.Add(StatementRow(state, uncleared));
        }

        return new QueryPage(rows, page.Next);
    }

    private static BankStatementListRow StatementRow(BankStatementState state, int uncleared)
    {
        var s = state.Statement;
        return new BankStatementListRow(
            BankReadNames.StatementRecordId(s.BankAccount, s.StatementId),
            s.BankAccount,
            s.StatementId,
            s.FromDate,
            s.ToDate,
            s.Currency,
            s.OpeningBalance,
            s.ClosingBalance,
            s.LineCount,
            state.Voided ? 0 : uncleared,
            Status(state));
    }

    /// <summary>The payment files by execution date, newest first; the bank account's or the status's partition.</summary>
    private static async Task<QueryPage> PaymentFileListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var matches = ListPaging.Keep<PaymentFileListRow>(request);
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? ByExecutionDate,
            "executionDate",
            request.Ranges.GetValueOrDefault("executionDate"),
            ListKeys.SearchText(request.Search).Length > 0,
            r => matches(PaymentFileRow((PaymentFileState)r.State)),
            ("status", request.Filters.GetValueOrDefault("status")),
            ("bankAccount", request.Filters.GetValueOrDefault("bankAccount")));
        return (await scope.PageAsync(request, PaymentFileIndex, scan, cancellationToken).ConfigureAwait(false)).ToQueryPage(r => PaymentFileRow((PaymentFileState)r.State));
    }

    private static PaymentFileListRow PaymentFileRow(PaymentFileState f) => new(
        f.File.FileId.ToString("D"),
        f.MessageId,
        f.File.BankAccount,
        f.File.ExecutionDate,
        f.File.Currency,
        f.File.NumberOfTransactions,
        f.File.ControlSum,
        Status(f.Status),
        f.Version);

    /// <summary>The company's bank accounts with their balances, read whole (a company has few) and paged in memory.</summary>
    private static async Task<QueryPage> AccountListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = new List<BankAccountListRow>();
        foreach (var row in await scope.AllStatesWithinCapAsync(BankStreams.AccountCategory, scope.CompanyPrefix, MaxAccounts, cancellationToken).ConfigureAwait(false))
        {
            if (row.State is BankAccountState account)
            {
                var b = await BalancesAsync(scope, account, cancellationToken).ConfigureAwait(false);
                rows.Add(new BankAccountListRow(
                    account.Code, account.Code, account.Name, account.Iban, account.Currency, account.GlAccount, b.StatementDate, b.StatementBalance, b.LedgerBalance, b.Difference, b.Uncleared, account.Blocked));
            }
        }

        return ListPaging.Page(scope, rows, request, r => r.Code, new Dictionary<string, Func<BankAccountListRow, string?>>(StringComparer.Ordinal)
        {
            ["code"] = r => r.Code,
        });
    }

    /// <summary>What the bank account list and record show of an account's reconciliation (spec bank-web BW46).</summary>
    private sealed record AccountBalances(DateOnly? StatementDate, decimal? StatementBalance, decimal LedgerBalance, decimal? Difference, int Uncleared);

    /// <summary>
    /// The account's latest statement that is not void (by end date, then import order), its closing balance, the G/L
    /// account's balance on that date (on every date without a statement), the difference for an account in the base
    /// currency, and its uncleared entries.
    /// </summary>
    private static async Task<AccountBalances> BalancesAsync(ReadScope scope, BankAccountState account, CancellationToken cancellationToken)
    {
        var company = ListKeys.Company(scope.Company);
        var latest = await scope.State.ListIndexAsync(
            scope.Tenant,
            new ListIndexRead(StatementIndex, ListKeys.Filter(ListKeys.Filter(company, "bankAccount", account.Code), "status", StatementImported), 20) { Descending = true },
            cancellationToken).ConfigureAwait(false);
        BankStatementImported? statement = null;
        if (latest.Count > 0)
        {
            var newest = (BankStatementState)latest[0].Row.State;
            var sameDay = latest.Select(r => ((BankStatementState)r.Row.State).Statement).Where(s => s.ToDate == newest.Statement.ToDate).ToArray();
            statement = sameDay.Length == 1 ? sameDay[0] : await LastImportedAsync(scope, account.Code, sameDay, cancellationToken).ConfigureAwait(false);
        }

        var ledger = (await scope.AccountBalancesAsync([account.GlAccount], statement?.ToDate, cancellationToken).ConfigureAwait(false)).GetValueOrDefault(account.GlAccount);
        var baseCurrency = (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Company(scope.Company), cancellationToken).ConfigureAwait(false))?.State is CompanyState c
            ? c.BaseCurrency
            : account.Currency;
        var uncleared = await CountAsync(scope, OpenAccount(company, account.Code), cancellationToken).ConfigureAwait(false);
        return new AccountBalances(
            statement?.ToDate,
            statement?.ClosingBalance,
            ledger,
            statement is not null && account.Currency == baseCurrency ? statement.ClosingBalance - ledger : null,
            uncleared);
    }

    /// <summary>
    /// Of statements with one end date, the one imported last (the account's statement order row); when that one is a part
    /// of a split file (<see cref="BankStatementParts.PartOf"/>), the part of the same base with the highest number among
    /// them instead (bank.md decision 28, #787: voiding part 3 and uploading the file again does not make part 3 the latest).
    /// </summary>
    internal static async Task<BankStatementImported> LastImportedAsync(ReadScope scope, string bankAccount, IReadOnlyList<BankStatementImported> statements, CancellationToken cancellationToken)
    {
        var order = (await scope.State.GetStateAsync(scope.Tenant, BankStreams.AccountStatements(scope.Company, bankAccount), cancellationToken).ConfigureAwait(false))?.State as BankAccountStatementsIndex;
        var place = (order?.StatementIds ?? []).Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, StringComparer.Ordinal);
        var last = statements.MaxBy(s => place.GetValueOrDefault(s.StatementId, -1))!;
        if (BankStatementParts.PartOf(last.StatementId) is not { } part)
        {
            return last;
        }

        return statements
            .Select(s => (Statement: s, Part: BankStatementParts.PartOf(s.StatementId)))
            .Where(s => s.Part is { } p && string.Equals(p.Base, part.Base, StringComparison.Ordinal))
            .MaxBy(s => s.Part!.Value.Number)
            .Statement;
    }

    /// <summary>The rows of one partition of the entry index: what the lists count as uncleared.</summary>
    private static async Task<int> CountAsync(ReadScope scope, string partition, CancellationToken cancellationToken)
    {
        const int batch = 500;
        var count = 0;
        ListIndexCursor? after = null;
        while (true)
        {
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(EntryIndex, partition, batch) { After = after }, cancellationToken).ConfigureAwait(false);
            count += page.Count;
            if (page.Count < batch)
            {
                return count;
            }

            after = page[^1].Cursor;
        }
    }

    // ---- records --------------------------------------------------------------------------------------------------

    private static async Task<RecordSnapshot?> ReadAccountAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id)
            || (await scope.State.GetStateAsync(scope.Tenant, BankStreams.Account(scope.Company, id), cancellationToken).ConfigureAwait(false)) is not { State: BankAccountState account } row)
        {
            return null;
        }

        var b = await BalancesAsync(scope, account, cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(row.Stream, row.Version, new BankAccountView(
            account.Code, account.Name, account.Iban, account.Bic, account.Currency, account.GlAccount, account.Blocked, b.StatementDate, b.StatementBalance, b.LedgerBalance, b.Difference, b.Uncleared));
    }

    /// <summary>The stream a statement record id (<c>{bank account}:{statement id}</c>, split at the first ':') names; null when it is not one.</summary>
    private static StreamId? StatementStream(ReadScope scope, string? id)
    {
        var colon = id?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        return colon <= 0 || colon == id!.Length - 1 ? null : BankStreams.Statement(scope.Company, id[..colon], id[(colon + 1)..]);
    }

    private static async Task<RecordSnapshot?> ReadStatementAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (StatementStream(scope, id) is not { } stream)
        {
            return null;
        }

        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: BankStatementState state } row)
        {
            return null;
        }

        var s = state.Statement;
        var uncleared = state.Voided ? 0 : await CountAsync(scope, OpenStatement(ListKeys.Company(scope.Company), BankReadNames.StatementRecordId(s.BankAccount, s.StatementId)), cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(row.Stream, row.Version, new BankStatementView(
            s.BankAccount + " " + s.StatementId,
            s.BankAccount,
            s.StatementId,
            s.Iban,
            s.Currency,
            s.FromDate,
            s.ToDate,
            s.OpeningBalance,
            s.ClosingBalance,
            s.CreditTotal,
            s.DebitTotal,
            s.LineCount,
            uncleared,
            Status(state),
            s.ContentHash));
    }

    private static async Task<RecordSnapshot?> ReadEntryAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var entryId)
            || (await scope.State.GetStateAsync(scope.Tenant, BankStreams.Entry(scope.Company, entryId), cancellationToken).ConfigureAwait(false)) is not { State: BankEntryState state } row)
        {
            return null;
        }

        var e = state.Entry;
        var glAccount = (await scope.State.GetStateAsync(scope.Tenant, BankStreams.Account(scope.Company, e.BankAccount), cancellationToken).ConfigureAwait(false))?.State is BankAccountState account
            ? account.GlAccount
            : "";
        var proposal = HasProposal(state) ? BankEntries.ProposalOf(state) : null;
        var titles = proposal?.Provider is not null ? await ProviderTitlesAsync(scope, cancellationToken).ConfigureAwait(false) : NoTitles;
        var outside = proposal is not null && state.Replacement is not null;
        RecordRef? party = null;
        if (proposal?.Party is { } proposed)
        {
            party = new RecordRef(proposed.Id, await PartyNameAsync(scope, proposed, cancellationToken).ConfigureAwait(false) ?? proposed.Id);
        }

        return new RecordSnapshot(row.Stream, row.Version, new BankEntryView(
            string.Create(CultureInfo.InvariantCulture, $"{e.BankAccount} {e.StatementId} / {e.Line}"),
            e.BankAccount,
            e.StatementId,
            e.Line,
            e.BookingDate,
            e.ValueDate,
            e.Amount,
            e.Currency,
            Math.Abs(e.Amount),
            glAccount,
            e.BankReference,
            e.EndToEndId,
            e.CounterpartyName,
            e.CounterpartyIban,
            e.Reference,
            e.RemittanceText,
            Status(state),
            e.DuplicateOf?.ToString("D"),
            proposal is null ? null : Kind(proposal.Kind),
            proposal?.Rule,
            party,
            proposal?.PaymentNo,
            [.. (proposal?.Applications ?? []).Select(a => new BankProposalApplicationView(a.DocumentNo, a.Amount))],
            state.PaymentNo is { } paymentNo ? new RecordRef(paymentNo, paymentNo) : null,
            state.PostingNo,
            RefundKind(state),
            ProposedBy(proposal, titles),
            outside ? proposal!.ExternalRef : null,
            outside ? state.ReplacementBy?.Id : null));
    }

    /// <summary>
    /// The refund an entry can record (spec docs/specs/refunds.md RF52): an open entry, proposed or not, records a refund
    /// from a vendor when the money came in and a refund to a customer when it went out; a cleared, duplicate or void one none.
    /// </summary>
    private static string? RefundKind(BankEntryState state) => state.Status != BankEntryStatus.Open
        ? null
        : state.Entry.Amount > 0m ? OpenItemKinds.VendorRefund : OpenItemKinds.CustomerRefund;

    private static async Task<RecordSnapshot?> ReadPaymentFileAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var fileId)
            || (await scope.State.GetStateAsync(scope.Tenant, BankStreams.PaymentFile(scope.Company, fileId), cancellationToken).ConfigureAwait(false)) is not { State: PaymentFileState file } row)
        {
            return null;
        }

        var f = file.File;
        return new RecordSnapshot(row.Stream, row.Version, new PaymentFileView(
            file.MessageId,
            f.BankAccount,
            f.DebtorName,
            f.DebtorIban,
            f.ExecutionDate,
            f.Currency,
            f.NumberOfTransactions,
            f.ControlSum,
            Status(file.Status),
            file.Version,
            [.. f.Transactions.Select(t => new PaymentFileLineView(t.PaymentNo, new RecordRef(t.VendorId.ToString("D"), t.VendorName), t.Iban, t.Bic, t.Amount, t.Reference, t.RemittanceText))]));
    }

    /// <summary>The name of a proposed customer or vendor, or null when it is neither or unknown.</summary>
    private static async Task<string?> PartyNameAsync(ReadScope scope, PartyRef? party, CancellationToken cancellationToken)
    {
        if (party is null || !Guid.TryParse(party.Id, out var id))
        {
            return null;
        }

        if (party.Kind == SalesStreams.CustomerPartyKind)
        {
            return (await scope.State.GetStateAsync(scope.Tenant, SalesStreams.Customer(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State is CustomerState customer ? customer.Name : null;
        }

        return party.Kind == PurchaseStreams.VendorPartyKind
            && (await scope.State.GetStateAsync(scope.Tenant, PurchaseStreams.Vendor(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State is VendorState vendor
            ? vendor.Name
            : null;
    }

    // ---- actions --------------------------------------------------------------------------------------------------

    private static RecordAction FileAction<TCommand>()
        where TCommand : Command =>
        new(BankRules.Name<TCommand>(), new Dictionary<string, string>(StringComparer.Ordinal) { ["fileId"] = "$self" }, WhenField: "status", WhenEquals: Status(PaymentFileStatus.Created));

    /// <summary>
    /// The entry's actions by its status and proposal (spec bank-web BW32–BW34): accepting a proposal runs the command it
    /// pre-fills (a payment received or made with the proposal's party and applications, or the link); a proposal can be
    /// rejected; an open entry can be posted to an account or record a refund (from a vendor when the money came in, to a
    /// customer when it went out, spec docs/specs/refunds.md RF52); a matched one unmatched; a posted one reversed.
    /// </summary>
    private static IReadOnlyList<RecordAction> EntryActions()
    {
        var accept = Labels("Accept proposal", "Kinnita ettepanek");
        Dictionary<string, string> Payment(string partyField) => new(StringComparer.Ordinal)
        {
            [partyField] = "proposalParty",
            ["postingDate"] = "bookingDate",
            ["bankAccount"] = "glAccount",
            ["amount"] = "paymentAmount",
            ["currency"] = "currency",
            ["reference"] = "reference",
            ["applications"] = "proposalApplications",
            ["bankEntryId"] = "$self",
        };
        // A refund's party is the person's choice (refunds RF52): everything else comes from the entry.
        Dictionary<string, string> Refund() => new(StringComparer.Ordinal)
        {
            ["postingDate"] = "bookingDate",
            ["bankAccount"] = "glAccount",
            ["amount"] = "paymentAmount",
            ["currency"] = "currency",
            ["reference"] = "reference",
            ["bankEntryId"] = "$self",
        };
        Dictionary<string, string> Self() => new(StringComparer.Ordinal) { ["entryId"] = "$self" };
        var post = Labels("Post to account", "Kirjenda kontole");
        Dictionary<string, string> Post() => new(StringComparer.Ordinal) { ["entryId"] = "$self", ["currency"] = "currency" };
        return
        [
            new RecordAction(BankRules.Name<RecordReceivedPayment>(), Payment("customerId"), accept, "proposalKind", "record-received"),
            new RecordAction(BankRules.Name<RecordMadePayment>(), Payment("vendorId"), accept, "proposalKind", "record-made"),
            new RecordAction(BankRules.Name<RecordVendorRefund>(), Refund(), Labels("Record refund from vendor", "Registreeri hankija tagasimakse"), "refundKind", OpenItemKinds.VendorRefund),
            new RecordAction(BankRules.Name<RecordCustomerRefund>(), Refund(), Labels("Record refund to customer", "Registreeri tagasimakse kliendile"), "refundKind", OpenItemKinds.CustomerRefund),
            new RecordAction(
                BankRules.Name<MatchBankEntryToPayment>(),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["entryId"] = "$self", ["paymentNo"] = "proposalPaymentNo" },
                accept,
                "proposalKind",
                "link-payment"),
            new RecordAction(BankRules.Name<RejectBankEntryProposal>(), Self(), Labels("Reject proposal", "Lükka ettepanek tagasi"), "status", BankEntryListStatus.Proposed),
            new RecordAction(BankRules.Name<PostBankEntryToAccount>(), Post(), post, "status", BankEntryListStatus.Unmatched),
            new RecordAction(BankRules.Name<PostBankEntryToAccount>(), Post(), post, "status", BankEntryListStatus.Proposed),
            new RecordAction(BankRules.Name<UnmatchBankEntry>(), Self(), WhenField: "status", WhenEquals: BankEntryListStatus.Matched),
            new RecordAction(
                BankRules.Name<ReverseBankEntryPosting>(),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["entryId"] = "$self", ["postingDate"] = "bookingDate" },
                WhenField: "status",
                WhenEquals: BankEntryListStatus.Posted),
        ];
    }
}
