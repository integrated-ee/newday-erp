using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The ledger module (spec docs/specs/slice-4/month-end.md): general journals, reversing and recurring journals,
/// period-end exchange-rate revaluation of open items, and the year-end close (docs/specs/year-end-close.md).
/// Country-neutral.
/// </summary>
public sealed class LedgerModule : IModule
{
    /// <summary>One follow-up instance for both pack events (spec auto-pack-updates AP8).</summary>
    private static readonly LedgerPackSetup LedgerPackSetup = new();

    /// <summary>The module's name.</summary>
    public const string ModuleName = "ledger";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "General ledger", "Pearaamat", "Journal entries and the general ledger.", "Lausendid ja pearaamat."));
        builder
            .Event<JournalPosted>()
            .Event<JournalReversed>()
            .Event<RevaluationPosted>()
            .Event<RevaluationReversed>()
            .Event<YearClosed>()
            .Event<YearReopened>()
            .Event<YearClosingReversed>()
            .Event<YearHardClosed>()
            .Projection<YearEndState>(LedgerStreams.YearEndCategory, YearEndHandlers.Apply)
            .InternalRecord<YearEndClosing>(YearEndHandlers.ClosingCategory)
            .Handle<PostJournal>(LedgerHandlers.PostJournal)
            .Handle<ReverseJournal>(LedgerHandlers.ReverseJournal)
            .Handle<CreateRecurringJournal>(LedgerHandlers.CreateRecurring)
            .Handle<UpdateRecurringJournal>(LedgerHandlers.UpdateRecurring)
            .Handle<PostRecurringJournal>(LedgerHandlers.PostRecurring)
            .Handle<PostRevaluation>(LedgerHandlers.PostRevaluation)
            .Handle<ReverseRevaluation>(LedgerHandlers.ReverseRevaluation)
            .Handle<SetLedgerSetup>(LedgerHandlers.SetSetup)
            .Handle<CloseFiscalYear>(YearEndHandlers.CloseYear)
            .Handle<ReopenFiscalYear>(YearEndHandlers.ReopenYear)
            .Handle<ReverseYearEndClosing>(YearEndHandlers.ReverseClosing)
            .Handle<HardCloseFiscalYear>(YearEndHandlers.HardCloseYear)
            .ClosingEntries<CloseFiscalYear>()
            .ClosingEntries<ReverseYearEndClosing>()
            .React<YearClosed>(new YearEndHandlers.CloseReactor())
            .React<YearReopened>(new YearEndHandlers.ReopenReactor())
            .Validate<ReopenPeriod>(new YearEndHandlers.PeriodReopenValidator())
            .Validate<OpenFiscalYear>(new YearEndHandlers.OpenYearValidator())
            .ScheduledInput<PostRecurringJournal>(nameof(PostRecurringJournal.PostingDate))
            .React<CountryPackApplied>(LedgerPackSetup)
            .React<CountryPackAdditionsApplied>(LedgerPackSetup)
            .Provide(PeriodSlots.CloseBlockers, new LedgerCloseBlockers())
            .Provide(LedgerSlots.Registered, new LedgerRegisteredProvider());
        LedgerIndexes.Register(builder);
        LedgerReads.Register(builder);
        YearEndReads.Register(builder);
    }
}
