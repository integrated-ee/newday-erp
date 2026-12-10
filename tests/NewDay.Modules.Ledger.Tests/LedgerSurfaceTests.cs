using System.Reflection;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end G43 (Estonian pack version 8), G44 (ledger setup), G50 (contracts and labels) and G51 (scopes).
/// </summary>
public sealed class LedgerSurfaceTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] LedgerContracts =
    [
        "journal.create-recurring",
        "journal.post",
        "journal.post-recurring",
        "journal.reverse",
        "journal.update-recurring",
        "ledger-setup.set",
        "revaluation.post",
        "revaluation.reverse",
        "year-end.close", // year-end close (#71, increment B)
        "year-end.hard-close",
        "year-end.reopen",
        "year-end.reverse-closing",
    ];

    private static (Type Type, string Contract)[] LedgerCommands() =>
        [.. ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Commands
            .Where(c => c.Key.Assembly == typeof(LedgerModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    // --- G43 the Estonian pack, version 8 -----------------------------------------------------------------------

    [Fact]
    public void G43_the_estonian_pack_is_version_8() =>
        Assert.InRange(EstonianSetup.Version, 8, int.MaxValue); // integration of 2 Dec: later packs (9 vat-settlement, 10 parties) build on 8

    [Fact]
    public void G43_the_pack_gives_unrealised_accounts_journal_and_revaluation_series_and_the_ledger_setup()
    {
        // [SCENARIO] G43
        var kernel = NewKernel();

        var gains = kernel.State<AccountState>(FinanceStreams.Account(Company, EstonianAccounts.UnrealizedExchangeGains));
        var losses = kernel.State<AccountState>(FinanceStreams.Account(Company, EstonianAccounts.UnrealizedExchangeLosses));
        Assert.Equal(("Realiseerimata kasum valuutakursi muutustest", AccountCategory.Income, true), (gains?.Name, gains?.Category, gains?.DirectPosting));
        Assert.Equal(("Realiseerimata kahjum valuutakursi muutustest", AccountCategory.Expense, true), (losses?.Name, losses?.Category, losses?.DirectPosting));
        Assert.Equal((UnrealizedGains, UnrealizedLosses), (EstonianAccounts.UnrealizedExchangeGains, EstonianAccounts.UnrealizedExchangeLosses));

        Assert.Equal(new NumberSeriesDefinition(LedgerNumberSeries.Journal, "GJ-", 0), kernel.Find(LedgerNumberSeries.Journal));
        Assert.Equal(new NumberSeriesDefinition(LedgerNumberSeries.Revaluation, "RV-", 0), kernel.Find(LedgerNumberSeries.Revaluation));
        Assert.Equal((LedgerNumberSeries.Journal, LedgerNumberSeries.Revaluation), (EstonianNumberSeries.GeneralJournal, EstonianNumberSeries.Revaluation));

        // Year-end close YE3 (#71, increment B): the pack also sets the year-end result account 2990 (Aruandeaasta kasum).
        Assert.Equal(new LedgerSetupState(UnrealizedGains, UnrealizedLosses, "2990"), kernel.State<LedgerSetupState>(LedgerStreams.Setup(Company)));
    }

    [Fact]
    public void G44_the_ledger_setup_is_a_record_its_command_changes()
    {
        var result = WithPack()
            .When(new SetLedgerSetup(Id(), UnrealizedLossesAccount: EstonianAccounts.RealizedExchangeLosses))
            .ThenNoEvents();

        // [SCENARIO] G44: null keeps the gains account; version 1 came with the pack.
        Assert.Equal(new LedgerSetupState(UnrealizedGains, EstonianAccounts.RealizedExchangeLosses, "2990"), result.Kernel.State<LedgerSetupState>(LedgerStreams.Setup(Company)));
        Assert.Equal(new long[] { 1, 2 }, result.Kernel.RecordVersions.Where(v => v.Record == LedgerStreams.Setup(Company)).Select(v => v.Version).Order().ToArray());
    }

    [Fact]
    public void G44_the_ledger_setup_refuses_an_unknown_account() =>
        WithPack()
            .When(new SetLedgerSetup(Id(), UnrealizedGainsAccount: "9999"))
            .ThenRefused(FinanceErrors.AccountNotFound, "unrealizedGainsAccount");

    // --- G50 contracts ----------------------------------------------------------------------------------------------

    [Fact]
    public void G50_the_shipped_distribution_has_the_ledger_module_with_exactly_the_commands_of_the_spec()
    {
        Assert.Contains(global::NewDay.Server.Distribution.Modules(), m => m is LedgerModule);
        Assert.Equal(LedgerContracts, LedgerCommands().Select(c => c.Contract).ToArray());
    }

    [Fact]
    public void G50_the_ledger_events_are_registered()
    {
        var events = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Events
            .Where(e => e.Key.Assembly == typeof(LedgerModule).Assembly)
            .Select(e => e.Value)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { "ledger.journal-posted", "ledger.journal-reversed", "ledger.revaluation-posted", "ledger.revaluation-reversed", "year-end.closed", "year-end.closing-reversed", "year-end.hard-closed", "year-end.reopened" },
            events);
    }

    [Fact]
    public void G50_every_ledger_command_and_field_has_one_label_per_language()
    {
        var problems = new List<string>();
        var seen = new HashSet<Type>();
        foreach (var (type, contract) in LedgerCommands())
        {
            problems.AddRange(Problems(contract, type.GetCustomAttributes<LabelAttribute>(inherit: false)));
            AddFieldProblems(type, contract, problems, seen);
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static void AddFieldProblems(Type recordType, string owner, List<string> problems, HashSet<Type> seen)
    {
        if (!seen.Add(recordType))
        {
            return;
        }

        foreach (var parameter in recordType.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters())
        {
            if (parameter.Name == nameof(Command.CommandId))
            {
                continue;
            }

            problems.AddRange(Problems($"{owner}.{parameter.Name}", parameter.GetCustomAttributes<LabelAttribute>()));
            var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                type = type.GetGenericArguments()[0];
            }

            if (type.IsClass && type.Assembly == typeof(LedgerModule).Assembly)
            {
                AddFieldProblems(type, type.Name, problems, seen);
            }
        }
    }

    private static IEnumerable<string> Problems(string what, IEnumerable<LabelAttribute> labels)
    {
        var list = labels.ToArray();
        foreach (var language in Languages)
        {
            var count = list.Count(l => l.Language == language && !string.IsNullOrWhiteSpace(l.Text));
            if (count != 1)
            {
                yield return $"{what}: {count} '{language}' labels, expected exactly one";
            }
        }
    }

    [Fact]
    public void G50_every_ledger_error_code_has_an_english_and_an_estonian_text()
    {
        var fields = typeof(LedgerErrors).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).ToArray();

        Assert.True(fields.Length >= 18);
        foreach (var field in fields)
        {
            var texts = field.GetCustomAttributes<TextAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal).ToArray();
            Assert.True(texts.SequenceEqual(Languages), $"{field.GetRawConstantValue()} has texts in {string.Join(", ", texts)}");
        }
    }

    // --- G51 scopes ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("journal.post")]
    [InlineData("journal.reverse")]
    [InlineData("journal.create-recurring")]
    [InlineData("journal.update-recurring")]
    [InlineData("journal.post-recurring")]
    [InlineData("revaluation.post")]
    [InlineData("revaluation.reverse")]
    public void G51_journals_and_revaluation_need_the_ledger_post_scope(string contract) =>
        Assert.Equal(NewDayScopes.LedgerPost, ScopeCatalog.Default.ScopeFor(contract));

    [Fact]
    public void G51_the_ledger_setup_is_setup_work() =>
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor("ledger-setup.set"));

    [Fact]
    public void G51_every_ledger_command_has_a_scope()
    {
        // An [InternalCommand] has none (internal-commands IC3): year-end.reverse-closing (#71, YE30) is the ledger's only one.
        var commands = LedgerCommands();
        Assert.Equal(["year-end.reverse-closing"], commands.Where(c => InternalCommandAttribute.IsOn(c.Type)).Select(c => c.Contract).ToArray());
        Assert.All(commands.Where(c => !InternalCommandAttribute.IsOn(c.Type)), c => Assert.NotNull(ScopeCatalog.Default.ScopeFor(c.Contract)));
        Assert.Null(ScopeCatalog.Default.ScopeFor("year-end.reverse-closing"));
    }

    [Fact]
    public void G51_the_ledger_scope_has_english_and_estonian_labels()
    {
        Assert.True(ScopeCatalog.Default.Labels.TryGetValue(NewDayScopes.LedgerPost, out var labels), "ledger.post has no labels");
        Assert.Equal(Languages, labels.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void G51_the_recurring_journal_input_is_registered_in_the_shipped_server()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

        Assert.Contains(catalog.ScheduledInputCommands, t => t == typeof(PostRecurringJournal));
        Assert.Contains("PostingDate", catalog.ScheduledInputMembers(typeof(PostRecurringJournal)), StringComparer.OrdinalIgnoreCase);
    }
}
