using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec §7 (X71–X74) over random sequences of currency.import-rates and currency.set-exchange-rate on a
/// small key space (two created currencies, one never created, three dates, two sources): simulate equals
/// execute and replay rebuilds the same state (<see cref="KernelProperties.Check"/>); rates enter only through
/// those two commands; a currency's rate table is exactly the last rate set per date; re-importing a
/// publication already imported, or retrying a command id, adds nothing.
/// </summary>
public sealed class ExchangeRatePropertyTests
{
    private static readonly string[] Created = ["USD", "GBP"];
    private static readonly string[] Codes = ["USD", "GBP", "JPY"];
    private static readonly DateOnly[] Dates = [new(2026, 11, 5), new(2026, 11, 6), new(2026, 11, 9)];
    private static readonly string[] Sources = ["XRATE", "OTHER"];
    private static readonly decimal[] Published = [1.1590m, 1.1600m, 0.8750m, 176.12m];

    private static readonly Gen<ImportExchangeRates> Imports =
        Gen.Select(
            Gen.Guid,
            Gen.OneOf(Sources),
            Gen.OneOf(Dates),
            Gen.OneOf(Codes).Array[1, 3].Select(c => c.Distinct(StringComparer.Ordinal).ToArray()),
            Gen.OneOf(Published),
            Gen.OneOf(RateQuotation.UnitsPerBase, RateQuotation.BasePerUnit),
            (id, source, date, codes, rate, quotation) =>
                new ImportExchangeRates(id, source, date, "EUR", [.. codes.Select((c, i) => new ImportedRate(c, rate + i))], quotation));

    private static readonly Gen<Command> RateCommands = Gen.OneOf<Command>(
        Imports.Select(i => (Command)i),
        Gen.Select(Gen.Guid, Gen.OneOf(Created), Gen.OneOf(Dates), Gen.OneOf(0.86m, 0.92m), (id, code, date, rate) =>
            (Command)new SetExchangeRate(id, code, date, rate)));

    private static InMemoryKernel NewKernel()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries());
        foreach (var command in new Command[] { NewCompany(), new CreateCurrency(Id(), "USD", "US dollar", 2), new CreateCurrency(Id(), "GBP", "Pound sterling", 2) })
        {
            if (!kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Succeeded)
            {
                throw new InvalidOperationException("The givens of the rate property test could not be set up.");
            }
        }

        return kernel;
    }

    [Fact]
    public void X71_to_X73_any_sequence_of_rate_commands_is_simulatable_replayable_and_sets_rates_only_through_them() =>
        KernelProperties.Check(NewKernel, RateCommands, iterations: 100, invariant: kernel =>
        {
            // X71: every rate event comes from one of the two rate commands.
            var rateCommands = kernel.Audit
                .Where(a => a.CommandName is "currency.import-rates" or "currency.set-exchange-rate")
                .Select(a => a.CommandId)
                .ToHashSet();
            foreach (var recorded in kernel.Log.Where(e => e.Event is ExchangeRateSet))
            {
                Assert.Contains(recorded.CommandId, rateCommands);
            }

            foreach (var code in Created)
            {
                var stream = FinanceStreams.Currency(Company, code);
                var state = kernel.State<CurrencyState>(stream);
                Assert.NotNull(state);
                var events = kernel.Log.Where(e => e.Stream == stream).Select(e => e.Event).OfType<ExchangeRateSet>().ToArray();

                // The rate table is exactly the last rate (and source) set for each date, ordered by date.
                var expected = events
                    .GroupBy(e => e.ValidFrom)
                    .Select(g => g.Last())
                    .OrderBy(e => e.ValidFrom)
                    .Select(e => new ExchangeRate(e.ValidFrom, e.Rate, e.Source))
                    .ToArray();
                Assert.Equal(expected, state.Rates.ToArray());

                // One version per rate event after the creation; versions count up without gaps.
                Assert.Equal(1 + events.Length, state.Version);
                Assert.Equal(Enumerable.Range(2, events.Length).Select(v => (long)v).ToArray(), events.Select(e => e.Version).ToArray());

                // Stored rates are positive and at most 10 decimals.
                Assert.All(state.Rates, r => Assert.True(r.Rate > 0m && decimal.Round(r.Rate, 10) == r.Rate, $"{code} {r.ValidFrom}: {r.Rate}"));
            }

            // A currency the company never created gets no stream from an import.
            Assert.Null(kernel.State<CurrencyState>(FinanceStreams.Currency(Company, "JPY")));
        });

    [Fact]
    public void X74_reimporting_a_publication_already_imported_emits_nothing_whatever_came_before() =>
        Gen.Select(RateCommands.Array[0, 8], Imports).Sample(
            sample =>
            {
                var (before, import) = sample;
                var kernel = NewKernel();
                foreach (var command in before)
                {
                    kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                }

                // Every generated import is valid (EUR base, positive rates, distinct codes, a well-formed source).
                var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(import));
                Assert.True(first.Succeeded, string.Join("; ", first.Errors.Select(e => e.Code + " " + e.Field)));

                var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(import with { CommandId = Guid.NewGuid() }));

                Assert.True(again.Succeeded, string.Join("; ", again.Errors.Select(e => e.Code + " " + e.Field)));
                Assert.Empty(again.Steps.SelectMany(s => s.Events));
            },
            iter: 100);

    [Fact]
    public void X74_retrying_an_import_with_the_same_command_id_is_a_duplicate()
    {
        var kernel = NewKernel();
        var import = new ImportExchangeRates(Id(), "XRATE", Dates[0], "EUR", [new ImportedRate("USD", 1.1590m)], RateQuotation.UnitsPerBase);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(import)).Succeeded);
        var logBefore = kernel.Log.Count;

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(import));

        Assert.True(retry.Duplicate);
        Assert.Equal(logBefore, kernel.Log.Count);
        Assert.Equal(2L, kernel.State<CurrencyState>(FinanceStreams.Currency(Company, "USD"))!.Version);
    }
}
