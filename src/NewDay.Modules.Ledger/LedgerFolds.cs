using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The document numbers of one synchronous projection row (the journals of one template and date or of all templates in a month, the revaluations
/// of one date, the foreign-currency items of one currency and month), in commit order.
/// </summary>
/// <param name="Nos">The numbers.</param>
internal sealed record LedgerNumbers(IReadOnlyList<string> Nos);

/// <summary>The currencies a company created (row <see cref="LedgerIndexes.Currencies"/>), in creation order.</summary>
/// <param name="Codes">The currency codes.</param>
internal sealed record LedgerCurrencies(IReadOnlyList<string> Codes);

/// <summary>The accounts one posting group or tax category names as control accounts.</summary>
/// <param name="Code">The posting group or tax category code.</param>
/// <param name="Accounts">The receivables, payables or VAT accounts it names.</param>
internal sealed record AccountUse(string Code, IReadOnlyList<string> Accounts);

/// <summary>
/// Every account the posting groups or tax categories of a company named in one kind of event, per code and
/// append-only (a row per company and event type: a synchronous projection folds one event type).
/// </summary>
/// <param name="Uses">One entry per code.</param>
internal sealed record AccountUses(IReadOnlyList<AccountUse> Uses);

/// <summary>The dimensions a journal's lines posted with, global slots included, so its reversal keeps them (spec G18).</summary>
/// <param name="Lines">The dimensions of each line, in line order.</param>
internal sealed record JournalDimensions(IReadOnlyList<Dimensions> Lines);

/// <summary>The unrealised gains and losses accounts a revaluation posted to, so its reversal uses the same ones.</summary>
/// <param name="GainsAccount">The unrealised gains account, or null when it posted no gain.</param>
/// <param name="LossesAccount">The unrealised losses account, or null when it posted no loss.</param>
internal sealed record RevaluationAccounts(string? GainsAccount, string? LossesAccount);

/// <summary>
/// The ledger module's projections: the journal and revaluation states, and the synchronous rows its handlers decide
/// on, because a handler reads streams by key and cannot list a category (control accounts, a template's postings of a
/// date, a date's revaluations, the foreign-currency items of a month). Every key starts with the company id.
/// </summary>
internal static class LedgerIndexes
{
    /// <summary>Journals posted from a template on a date: <c>{company}:{code}:{yyyy-MM-dd}</c>.</summary>
    public const string RecurringPostedCategory = "ledger.recurring-posted";

    /// <summary>Journals posted from any template per posting month: <c>{company}:{yyyy-MM}</c> (period close, spec PC50).</summary>
    public const string RecurringMonthCategory = "ledger.recurring-month";

    /// <summary>Revaluations posted for a date: <c>{company}:{yyyy-MM-dd}</c>.</summary>
    public const string RevaluationDateCategory = "ledger.revaluation-date";

    /// <summary>Invoices and credit memos opened per currency and posting month: <c>{company}:{currency}:{yyyy-MM}</c>.</summary>
    public const string CurrencyItemsCategory = "ledger.currency-items";

    /// <summary>The currencies a company created: <c>{company}</c>.</summary>
    public const string CurrenciesCategory = "ledger.currencies";

    /// <summary>The accounts a revaluation posted its gains and losses to (a record per revaluation): <c>{company}:{no}</c>.</summary>
    public const string RevaluationAccountsCategory = "ledger.revaluation-accounts";

    /// <summary>The dimensions a journal's lines posted with (a record per journal with dimensions): <c>{company}:{no}</c>.</summary>
    public const string JournalDimensionsCategory = "ledger.journal-dimensions";

    private const string Uses = "ledger.account-uses.";

    /// <summary>Receivables accounts as customer posting groups were created with them.</summary>
    public const string CustomerGroupsCreated = Uses + "customer-group-created";

    /// <summary>Receivables accounts as customer posting groups were last changed.</summary>
    public const string CustomerGroupsUpdated = Uses + "customer-group-updated";

    /// <summary>Payables accounts as vendor posting groups were created with them.</summary>
    public const string VendorGroupsCreated = Uses + "vendor-group-created";

    /// <summary>Payables accounts as vendor posting groups were last changed.</summary>
    public const string VendorGroupsUpdated = Uses + "vendor-group-updated";

    /// <summary>VAT accounts as tax categories were created with them.</summary>
    public const string TaxCategoriesCreated = Uses + "tax-category-created";

    /// <summary>VAT accounts as tax categories were last changed.</summary>
    public const string TaxCategoriesUpdated = Uses + "tax-category-updated";

    /// <summary>The (created, updated) row categories of each kind of control account owner.</summary>
    public static readonly (string Created, string Updated)[] UseCategories =
    [
        (CustomerGroupsCreated, CustomerGroupsUpdated),
        (VendorGroupsCreated, VendorGroupsUpdated),
        (TaxCategoriesCreated, TaxCategoriesUpdated),
    ];

    public static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .Projection<JournalState>(LedgerStreams.JournalCategory, Journal)
            .Projection<RevaluationState>(LedgerStreams.RevaluationCategory, Revaluation)
            .Record<RecurringJournalState>(LedgerStreams.RecurringJournalCategory)
            .Record<LedgerSetupState>(LedgerStreams.SetupCategory)
            .Record<RevaluationAccounts>(RevaluationAccountsCategory)
            .Record<JournalDimensions>(JournalDimensionsCategory)
            .SyncProjection<JournalPosted, LedgerNumbers>(
                RecurringPostedCategory,
                (stream, e) => e.RecurringCode is { } code && CompanyOf(stream) is { } company ? RecurringPostedKey(company, code, e.PostingDate) : null,
                (row, e) => Append(row, e.No))
            .SyncProjection<JournalPosted, LedgerNumbers>(
                RecurringMonthCategory,
                (stream, e) => e.RecurringCode is not null && CompanyOf(stream) is { } company ? MonthKey(company, e.PostingDate) : null,
                (row, e) => Append(row, e.No))
            .SyncProjection<RevaluationPosted, LedgerNumbers>(
                RevaluationDateCategory,
                (stream, e) => CompanyOf(stream) is { } company ? RevaluationDateKey(company, e.PostingDate) : null,
                (row, e) => Append(row, e.No))
            .SyncProjection<OpenItemOpened, LedgerNumbers>(
                CurrencyItemsCategory,
                (stream, e) => e.Role != OpenItemRole.Payment && CompanyOf(stream) is { } company ? CurrencyItemsKey(company, e.Currency, e.PostingDate) : null,
                (row, e) => Append(row, e.DocumentNo))
            .SyncProjection<CurrencyCreated, LedgerCurrencies>(
                CurrenciesCategory,
                (stream, _) => CompanyOf(stream),
                (row, e) => row is not null && row.Codes.Contains(e.Code, StringComparer.Ordinal) ? row : new LedgerCurrencies([.. row?.Codes ?? [], e.Code]))
            .SyncProjection<CustomerPostingGroupCreated, AccountUses>(CustomerGroupsCreated, (s, _) => CompanyOf(s), (row, e) => Use(row, e.Code, e.ReceivablesAccount))
            .SyncProjection<CustomerPostingGroupUpdated, AccountUses>(CustomerGroupsUpdated, (s, _) => CompanyOf(s), (row, e) => Use(row, e.Code, e.ReceivablesAccount))
            .SyncProjection<VendorPostingGroupCreated, AccountUses>(VendorGroupsCreated, (s, _) => CompanyOf(s), (row, e) => Use(row, e.Code, e.PayablesAccount))
            .SyncProjection<VendorPostingGroupUpdated, AccountUses>(VendorGroupsUpdated, (s, _) => CompanyOf(s), (row, e) => Use(row, e.Code, e.PayablesAccount))
            .SyncProjection<TaxCategoryCreated, AccountUses>(
                TaxCategoriesCreated, (s, _) => CompanyOf(s), (row, e) => Use(row, e.Code, e.PayableAccount, e.DeductibleAccount, e.ReverseChargePayableAccount))
            .SyncProjection<TaxCategoryUpdated, AccountUses>(
                TaxCategoriesUpdated, (s, _) => CompanyOf(s), (row, e) => Use(row, e.Code, e.PayableAccount, e.DeductibleAccount, e.ReverseChargePayableAccount));

    /// <summary>A general journal: posted, then possibly reversed.</summary>
    public static JournalState? Journal(JournalState? state, Event e) => e switch
    {
        JournalPosted posted => new JournalState(posted, null),
        JournalReversed reversed when state is not null => state with { ReversedOn = reversed.PostingDate },
        _ => state,
    };

    /// <summary>A revaluation: posted, then possibly reversed.</summary>
    public static RevaluationState? Revaluation(RevaluationState? state, Event e) => e switch
    {
        RevaluationPosted posted => new RevaluationState(posted, false),
        RevaluationReversed when state is not null => state with { Reversed = true },
        _ => state,
    };

    public static StreamId RecurringPosted(CompanyId company, string code, DateOnly date) =>
        StreamId.For(RecurringPostedCategory, RecurringPostedKey(company.Value.ToString("D"), code, date));

    public static StreamId RecurringMonth(CompanyId company, DateOnly month) =>
        StreamId.For(RecurringMonthCategory, MonthKey(company.Value.ToString("D"), month));

    public static StreamId RevaluationDate(CompanyId company, DateOnly date) =>
        StreamId.For(RevaluationDateCategory, RevaluationDateKey(company.Value.ToString("D"), date));

    public static StreamId CurrencyItems(CompanyId company, string currency, DateOnly month) =>
        StreamId.For(CurrencyItemsCategory, CurrencyItemsKey(company.Value.ToString("D"), currency, month));

    public static StreamId Currencies(CompanyId company) => StreamId.For(CurrenciesCategory, company.Value.ToString("D"));

    public static StreamId RevaluationAccountsOf(CompanyId company, string no) =>
        StreamId.For(RevaluationAccountsCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(no));

    public static StreamId JournalDimensionsOf(CompanyId company, string no) =>
        StreamId.For(JournalDimensionsCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(no));

    public static StreamId UsesOf(string category, CompanyId company) => StreamId.For(category, company.Value.ToString("D"));

    /// <summary>The company part of a <c>{company}:{…}</c> stream key, or null.</summary>
    private static string? CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    private static string RecurringPostedKey(string company, string code, DateOnly date) =>
        company + ":" + Uri.EscapeDataString(code) + ":" + Day(date);

    private static string RevaluationDateKey(string company, DateOnly date) => company + ":" + Day(date);

    private static string CurrencyItemsKey(string company, string currency, DateOnly date) =>
        company + ":" + Uri.EscapeDataString(currency) + ":" + date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static string MonthKey(string company, DateOnly date) => company + ":" + date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static LedgerNumbers Append(LedgerNumbers? row, string no) => new([.. row?.Nos ?? [], no]);

    private static AccountUses Use(AccountUses? row, string code, params string?[] accounts)
    {
        var uses = row?.Uses ?? [];
        var known = uses.FirstOrDefault(u => u.Code == code)?.Accounts ?? [];
        var use = new AccountUse(code, [.. known.Concat(accounts.OfType<string>()).Distinct(StringComparer.Ordinal)]);
        return new AccountUses(uses.Any(u => u.Code == code) ? [.. uses.Select(u => u.Code == code ? use : u)] : [.. uses, use]);
    }
}
