using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>Names of the ledger module's read surface (docs/specs/general-journal-ui.md).</summary>
public static class LedgerReadNames
{
    /// <summary>The posted general journals of the company, newest first; rows <see cref="GeneralJournalListRow"/> (§1).</summary>
    public const string JournalList = "journal.list";

    /// <summary>The general journal record (<c>/records/general-journal/{number}</c>, <see cref="GeneralJournalView"/>, §2).</summary>
    public const string Journal = "general-journal";

    /// <summary>
    /// The company's recurring journal templates in code order; rows <see cref="RecurringJournalListRow"/>
    /// (docs/specs/recurring-journal-ui.md §1).
    /// </summary>
    public const string RecurringJournalList = "journal.recurring-list";

    /// <summary>
    /// The recurring journal template record (<c>/records/recurring-journal/{code}</c>, <see cref="RecurringJournalView"/>)
    /// and its lookup (docs/specs/recurring-journal-ui.md §2, §3).
    /// </summary>
    public const string RecurringJournal = "recurring-journal";
}

/// <summary>
/// The general journal in the web (docs/specs/general-journal-ui.md): the list of posted journals from a list index
/// (paged-read-models, ADR 0015), the journal record with its lines and Reverse, and the designed entry form and list
/// views. Reads only; the commands are <see cref="PostJournal"/> and <see cref="ReverseJournal"/>.
/// </summary>
internal static class LedgerReads
{
    /// <summary>
    /// General journals by posting date then number (<see cref="ListKeys.DocumentEntries"/>): per company, per status, and
    /// by number (sort partition).
    /// </summary>
    internal const string JournalIndex = "ledger.journal-list";

    /// <summary>
    /// Version 2 (docs/specs/recurring-journal-ui.md §5): a partition per recurring journal template
    /// (<c>{company}|recurringCode:{code}</c>), so a template's posted journals read O(page).
    /// </summary>
    private const int JournalIndexVersion = 2;

    /// <summary>
    /// Recurring journal templates (docs/specs/recurring-journal-ui.md §1, §3): the company's partition by code (the list
    /// and the lookup's display order) and the lookup's word partition (code and description word starts).
    /// </summary>
    internal const string RecurringJournalIndex = "ledger.recurring-journal-list";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int RecurringJournalIndexVersion = 2;

    /// <summary>The order of the template list without <c>sort</c>: by code.</summary>
    private static readonly QuerySort ByCode = new("code", Descending: false);

    /// <summary>The order of the list without <c>sort</c>: newest first.</summary>
    private static readonly QuerySort NewestFirst = new("postingDate", Descending: true);

    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .ListIndex<JournalState>(JournalIndex, JournalIndexVersion, LedgerStreams.JournalCategory, (stream, s) => ListKeys.DocumentEntries(
                ListKeys.Company(stream),
                s.Journal.PostingDate,
                s.Journal.No,
                [("status", StatusOf(s)), ("recurringCode", s.Journal.RecurringCode)],
                [("number", null)]))
            .ListIndex<RecurringJournalState>(
                RecurringJournalIndex,
                RecurringJournalIndexVersion,
                LedgerStreams.RecurringJournalCategory,
                (stream, t) => ListKeys.Lookup(ListKeys.Company(stream), t.Code, TemplateOption(t)))
            .RecordRead(RecordReadDefinition.For<GeneralJournalView>(LedgerReadNames.Journal, LedgerStreams.JournalCategory, ReadJournalAsync) with
            {
                TitleField = "number",
                NumberField = "number",
                StatusField = "status",
                History = true,
                Journal = true,
                // The source documents of a manual entry (spec file-upload "Not in this change": the follow-up once #363 and
                // #371 are both in).
                Attachments = true,
                Actions =
                [
                    new RecordAction(
                        "journal.reverse",
                        new Dictionary<string, string> { ["journalNo"] = "$self", ["postingDate"] = "$today" },
                        new Dictionary<string, string> { ["en"] = "Reverse", ["et"] = "Storneeri" },
                        WhenField: "status",
                        WhenEquals: JournalStatus.Posted),
                ],
            })
            .Query(QueryDefinition.For<GeneralJournalListRow>(LedgerReadNames.JournalList, LedgerReadNames.Journal, ListAsync))
            .RecordRead(RecordReadDefinition.For<RecurringJournalView>(LedgerReadNames.RecurringJournal, LedgerStreams.RecurringJournalCategory, ReadTemplateAsync) with
            {
                TitleField = "code",
                History = true,
                Related =
                [
                    new RelatedList(
                        "postings",
                        LedgerReadNames.JournalList,
                        "recurringCode",
                        Labels("Posted journals", "Kirjendatud kanded"),
                        ["number", "postingDate", "status", "total", "reversedOn"]),
                ],
                Actions =
                [
                    new RecordAction(
                        "journal.post-recurring",
                        new Dictionary<string, string> { ["code"] = "$self", ["postingDate"] = "$today" },
                        Labels("Post now", "Kirjenda kohe")),
                    new RecordAction(
                        "journal.update-recurring",
                        new Dictionary<string, string>
                        {
                            ["code"] = "$self",
                            ["description"] = "description",
                            ["lines"] = "lines",
                            ["reverseNextDay"] = "reverseNextDay",
                            ["expectedVersion"] = "$version",
                        },
                        Labels("Edit", "Muuda")),
                ],
            })
            .Query(QueryDefinition.For<RecurringJournalListRow>(LedgerReadNames.RecurringJournalList, LedgerReadNames.RecurringJournal, TemplateListAsync))
            .Lookup(new LookupDefinition(LedgerReadNames.RecurringJournal, TemplateLookupAsync))
            .View(LedgerViews.GeneralJournal)
            .View(LedgerViews.JournalList)
            .View(LedgerViews.RecurringJournal)
            .View(LedgerViews.UpdateRecurringJournal)
            .View(LedgerViews.PostRecurringJournal)
            .View(LedgerViews.RecurringJournalList);

    private static Dictionary<string, string> Labels(string en, string et) => new() { ["en"] = en, ["et"] = et };

    /// <summary>A journal's status as the list and the record show it.</summary>
    internal static class JournalStatus
    {
        /// <summary>Posted and not reversed by <c>journal.reverse</c> (an automatic reversal does not count).</summary>
        public const string Posted = "posted";

        /// <summary>Reversed by <c>journal.reverse</c>.</summary>
        public const string Reversed = "reversed";
    }

    private static string StatusOf(JournalState s) => s.ReversedOn is null ? JournalStatus.Posted : JournalStatus.Reversed;

    private static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // As the document lists (list-usability §2): by posting date the status partition (or the company's) with the date
        // range as a key range; by number its sort partition. Every condition is checked on each row, so any combination is
        // correct whatever partition serves it.
        var status = request.Filters.GetValueOrDefault("status");
        var template = request.Filters.GetValueOrDefault("recurringCode");
        var range = request.Ranges.GetValueOrDefault("postingDate");
        Func<StateRow, bool> keep = r => Row((JournalState)r.State) is var j
            && (status is null || j.Status == status)
            // As the partition holds it (ListKeys.Id): the code matches whatever its case (RJ26, review of #366).
            && (template is null || (j.RecurringCode is { } code && ListKeys.Id(code) == ListKeys.Id(template)))
            && InRange(range, j.PostingDate)
            && ListKeys.SearchMatches(request.Search, j.Number, j.Description);

        // A template's journals are its own partition (spec recurring-journal-ui RJ27), the narrowest there is.
        var scan = ListIndexReads.DocumentScan(
            ListKeys.Company(scope.Company), request.Sort ?? NewestFirst, "postingDate", range, request.Search, keep, ("recurringCode", template), ("status", status));
        return (await scope.PageAsync(request, JournalIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => Row((JournalState)r.State));
    }

    private static GeneralJournalListRow Row(JournalState s)
    {
        var j = s.Journal;
        return new GeneralJournalListRow(j.No, j.No, j.PostingDate, j.Description, Total(j), StatusOf(s), j.ReverseOn, s.ReversedOn, j.RecurringCode);
    }

    /// <summary>The sum of the debit lines as posted.</summary>
    private static decimal Total(JournalPosted j) => j.Lines.Where(l => l.Amount > 0).Sum(l => l.Amount);

    private static bool InRange(QueryRange? range, DateOnly date) =>
        range is null || ((range.From is not { } from || date >= from) && (range.To is not { } to || date <= to));

    private static async Task<RecordSnapshot?> ReadJournalAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        // The key holds the number escaped as a URI data string, and a route segment may arrive escaped (ASP.NET leaves
        // %2F encoded), so the id is unescaped once before it is escaped again, as the sales documents do.
        var stream = LedgerStreams.Journal(scope.Company, Uri.UnescapeDataString(id));
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: JournalState state } row)
        {
            return null;
        }

        var j = state.Journal;
        var names = await NamesAtPostingAsync(scope, j.No, cancellationToken).ConfigureAwait(false);
        var lines = j.Lines.Select((l, i) => new GeneralJournalLineView(
            i + 1,
            l.Account,
            names.GetValueOrDefault(i),
            string.IsNullOrWhiteSpace(l.Description) ? j.Description : l.Description,
            l.Amount > 0 ? l.Amount : 0m,
            l.Amount < 0 ? -l.Amount : 0m,
            l.Dimensions is { Count: > 0 } dimensions ? string.Join(", ", dimensions.Select(d => d.Dimension + "=" + d.Value)) : null));
        return new RecordSnapshot(stream, row.Version, new GeneralJournalView(
            j.No,
            StatusOf(state),
            j.PostingDate,
            j.Description,
            j.ReverseOn,
            state.ReversedOn,
            j.RecurringCode,
            Total(j),
            [.. lines]));
    }

    /// <summary>
    /// The templates by code (the company's partition of <see cref="RecurringJournalIndex"/>), in either direction; a
    /// search (word starts of the code and the template's description, not the lines' texts, RJ3) is checked on each row.
    /// </summary>
    private static async Task<QueryPage> TemplateListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var checks = ListKeys.SearchText(request.Search).Length > 0;
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? ByCode,
            "code",
            null,
            checks,
            r => ListKeys.Matches(TemplateOption((RecurringJournalState)r.State), request.Search));
        return (await scope.PageAsync(request, RecurringJournalIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => TemplateRow((RecurringJournalState)r.State));
    }

    private static RecurringJournalListRow TemplateRow(RecurringJournalState t) =>
        new(t.Code, t.Code, t.Description, TemplateTotal(t), t.ReverseNextDay);

    /// <summary>The sum of the template's debit lines (positive amounts).</summary>
    private static decimal TemplateTotal(RecurringJournalState t) => t.Lines.Where(l => l.Amount > 0).Sum(l => l.Amount);

    /// <summary>A template as the lookup offers it: id and label the code, detail the description (RJ30).</summary>
    private static LookupOption TemplateOption(RecurringJournalState t) => new(t.Code, t.Code, t.Description);

    /// <summary>Templates in code order whose code starts with the text or has a word that does, or whose description does (RJ30).</summary>
    private static Task<IReadOnlyList<LookupOption>> TemplateLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.LookupAsync(
            RecurringJournalIndex,
            text,
            limit,
            r => r.State is RecurringJournalState t ? TemplateOption(t) : null,
            r => ((RecurringJournalState)r.State).Code,
            cancellationToken);

    private static async Task<RecordSnapshot?> ReadTemplateAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var code = string.IsNullOrEmpty(id) ? id : Uri.UnescapeDataString(id);
        if (!LedgerRules.IsCode(code))
        {
            return null;
        }

        var stream = LedgerStreams.RecurringJournal(scope.Company, code);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: RecurringJournalState template } row)
        {
            return null;
        }

        // The accounts' names today: a template is not posted, so it has no names "as posted" (spec open question 5).
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var account in template.Lines.Select(l => l.Account).Distinct(StringComparer.Ordinal))
        {
            names[account] = FinanceCodes.IsValid(account)
                && (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Account(scope.Company, account), cancellationToken).ConfigureAwait(false))?.State is AccountState state
                    ? state.Name
                    : null;
        }

        var lines = template.Lines.Select((l, i) => new RecurringJournalLineView(
            i + 1,
            l.Account,
            names.GetValueOrDefault(l.Account),
            l.Description,
            l.Amount > 0 ? l.Amount : 0m,
            l.Amount < 0 ? -l.Amount : 0m,
            l.Amount,
            l.Dimensions is { Count: > 0 } dimensions ? [.. dimensions] : null,
            l.Dimensions is { Count: > 0 } shown ? string.Join(", ", shown.Select(d => d.Dimension + "=" + d.Value)) : null));
        return new RecordSnapshot(stream, row.Version, new RecurringJournalView(
            template.Code,
            template.Description,
            template.ReverseNextDay,
            TemplateTotal(template),
            [.. lines]));
    }

    /// <summary>
    /// The account names of the journal's lines as they stood when it was posted (ADR 0013), by line index: the names
    /// explain shows on the journal's first entry (its posting), so the record and its entries section never disagree.
    /// </summary>
    private static async Task<IReadOnlyDictionary<int, string?>> NamesAtPostingAsync(ReadScope scope, string no, CancellationToken cancellationToken)
    {
        var context = new CommandContext(scope.Tenant, scope.Company, new Actor("read", ActorKind.System));
        var explanation = await scope.Explain.ExplainAsync(context, new ExplainRequest(new DocumentTarget(no), MaxEntries: 1), cancellationToken).ConfigureAwait(false);
        return explanation is { Entries: [var posting, ..] }
            ? posting.Lines.ToDictionary(l => l.Index, l => l.AccountName)
            : new Dictionary<int, string?>();
    }
}

/// <summary>A row of <see cref="LedgerReadNames.JournalList"/>: one posted general journal.</summary>
/// <param name="Id">The journal number (the record id).</param>
/// <param name="Number">The journal number, e.g. <c>GJ-1</c>.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Description">The journal's description.</param>
/// <param name="Total">The sum of the debit lines as posted, base currency.</param>
/// <param name="Status"><c>posted</c>, or <c>reversed</c> once <c>journal.reverse</c> committed.</param>
/// <param name="ReverseOn">The date of the automatic reversal, or null.</param>
/// <param name="ReversedOn">The date of <c>journal.reverse</c>, or null.</param>
/// <param name="RecurringCode">The recurring journal template it was posted from, or null.</param>
[Label("en", "General journals")]
[Label("et", "Pearaamatu kanded")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record GeneralJournalListRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number"), Searchable, Sortable] string Number,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Total"), Label("et", "Kokku"), Money, ExplainDocument("number")] decimal Total,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"),
     Option("reversed", "en", "Reversed"), Option("reversed", "et", "Storneeritud")] string Status,
    [Label("en", "Reverses itself on"), Label("et", "Tühistub kuupäeval")] DateOnly? ReverseOn,
    [Label("en", "Reversed on"), Label("et", "Storneeritud kuupäeval")] DateOnly? ReversedOn,
    [Label("en", "Recurring journal"), Label("et", "Korduv kanne"), Filter, Reference(LedgerReadNames.RecurringJournal)] string? RecurringCode);

/// <summary>A general journal as its record shows it (<c>GET /records/general-journal/{number}</c>).</summary>
/// <param name="Number">The journal number.</param>
/// <param name="Status"><c>posted</c> or <c>reversed</c>.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Description">The description.</param>
/// <param name="ReverseOn">The date of the automatic reversal, or null.</param>
/// <param name="ReversedOn">The date of <c>journal.reverse</c>, or null.</param>
/// <param name="RecurringCode">The recurring journal template it was posted from, or null.</param>
/// <param name="Total">The sum of the debit lines, base currency.</param>
/// <param name="Lines">The lines in the order given.</param>
[Label("en", "General journal")]
[Label("et", "Pearaamatu kanne")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record GeneralJournalView(
    [Label("en", "Number"), Label("et", "Number"), Importance(FieldImportance.Primary)] string Number,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"),
     Option("reversed", "en", "Reversed"), Option("reversed", "et", "Storneeritud")] string Status,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Importance(FieldImportance.Primary)] DateOnly PostingDate,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Reverses itself on"), Label("et", "Tühistub kuupäeval")] DateOnly? ReverseOn,
    [Label("en", "Reversed on"), Label("et", "Storneeritud kuupäeval")] DateOnly? ReversedOn,
    [Label("en", "Recurring journal"), Label("et", "Korduv kanne"), Reference(LedgerReadNames.RecurringJournal)] string? RecurringCode,
    [Label("en", "Total"), Label("et", "Kokku"), Money, ExplainDocument("number"), Importance(FieldImportance.Primary)] decimal Total,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<GeneralJournalLineView> Lines);

/// <summary>A line of a general journal record.</summary>
/// <param name="LineNo">The line number, from 1.</param>
/// <param name="Account">The account number.</param>
/// <param name="AccountName">The account's name as it stood when the journal was posted (ADR 0013), or null.</param>
/// <param name="Description">The line's text, or the journal's description when the line had none.</param>
/// <param name="Debit">The amount when positive, else 0.</param>
/// <param name="Credit">Minus the amount when negative, else 0.</param>
/// <param name="Dimensions">The line's dimension values as <c>CODE=VALUE</c> joined by <c>", "</c> in the order given, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record GeneralJournalLineView(
    [Hidden, Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Account"), Label("et", "Konto"), Reference(FinanceReadNames.Account)] string Account,
    [Label("en", "Account name"), Label("et", "Konto nimi")] string? AccountName,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Debit"), Label("et", "Deebet"), Money] decimal Debit,
    [Label("en", "Credit"), Label("et", "Kreedit"), Money] decimal Credit,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] string? Dimensions);

/// <summary>A row of <see cref="LedgerReadNames.RecurringJournalList"/>: one recurring journal template.</summary>
/// <param name="Id">The code (the record id).</param>
/// <param name="Code">The template's code.</param>
/// <param name="Description">The text of every journal posted from it.</param>
/// <param name="Total">The sum of the template's debit lines, base currency.</param>
/// <param name="ReverseNextDay">True when each posting also reverses itself on the next day.</param>
[Label("en", "Recurring journals")]
[Label("et", "Korduvad kanded")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RecurringJournalListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Total"), Label("et", "Kokku"), Money] decimal Total,
    [Label("en", "Reverse next day"), Label("et", "Tühista järgmisel päeval")] bool ReverseNextDay);

/// <summary>A recurring journal template as its record shows it (<c>GET /records/recurring-journal/{code}</c>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Description">The text of every journal posted from it.</param>
/// <param name="ReverseNextDay">True when each posting also reverses itself on the next day.</param>
/// <param name="Total">The sum of the debit lines, base currency.</param>
/// <param name="Lines">The lines in the order of the template.</param>
[Label("en", "Recurring journal")]
[Label("et", "Korduv kanne")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RecurringJournalView(
    [Label("en", "Code"), Label("et", "Kood"), Importance(FieldImportance.Primary)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Reverse next day"), Label("et", "Tühista järgmisel päeval")] bool ReverseNextDay,
    [Label("en", "Total"), Label("et", "Kokku"), Money, Importance(FieldImportance.Primary)] decimal Total,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<RecurringJournalLineView> Lines);

/// <summary>
/// A line of a recurring journal template record: what the record shows (account name, debit, credit, dimensions as
/// text) and, under <c>journal.update-recurring</c>'s own member names, what its line takes (<c>account</c>,
/// <c>amount</c>, <c>description</c>, <c>dimensions</c>), so Edit copies the line by name (services J76, #352).
/// </summary>
/// <param name="LineNo">The line number, from 1.</param>
/// <param name="Account">The account number.</param>
/// <param name="AccountName">The account's name today (a template is not posted), or null.</param>
/// <param name="Description">The line's own text, or null when it has none (never the template's description).</param>
/// <param name="Debit">The amount when positive, else 0.</param>
/// <param name="Credit">Minus the amount when negative, else 0.</param>
/// <param name="Amount">The signed amount as the template keeps it (debit positive): the command's member, hidden.</param>
/// <param name="Dimensions">The line's dimension values as the command takes them, in the order given, or null: hidden.</param>
/// <param name="DimensionValues">The same as <c>CODE=VALUE</c> joined by <c>", "</c>, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RecurringJournalLineView(
    [Hidden, Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Account"), Label("et", "Konto"), Reference(FinanceReadNames.Account)] string Account,
    [Label("en", "Account name"), Label("et", "Konto nimi")] string? AccountName,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description,
    [Label("en", "Debit"), Label("et", "Deebet"), Money] decimal Debit,
    [Label("en", "Credit"), Label("et", "Kreedit"), Money] decimal Credit,
    [Hidden, Label("en", "Amount"), Label("et", "Summa")] decimal Amount,
    [Hidden, Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] string? DimensionValues);
