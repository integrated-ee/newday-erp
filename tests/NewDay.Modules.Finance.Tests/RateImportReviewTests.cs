using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Second review of PR #226: a backfilled import fills only missing dates (decision 27); reading the stored rates is
/// not the source, so its failure leaves the occurrence due (an exception, not a Refused run); and a failing source is
/// recorded with a fixed message, never the exception's text.
/// </summary>
public sealed class RateImportReviewTests
{
    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImportExchangeRates Import(bool fillMissingOnly) =>
        new(Id(), "XRATE", Nov5, "EUR", [new ImportedRate("USD", 1.1590m), new ImportedRate("GBP", 0.8750m)], RateQuotation.UnitsPerBase, fillMissingOnly);

    private static ScheduledInputRequest Request(IStateStore? state, string source = "XRATE") =>
        new(TestContexts.Default, "rates", 0, new DateTimeOffset(2026, 11, 6, 16, 0, 0, TimeSpan.Zero), new DateOnly(2026, 11, 6), new ImportExchangeRates(Guid.NewGuid(), source, default, null!, null!), state);

    [Fact]
    public void Decision_27_fill_missing_only_skips_a_currency_that_has_a_rate_on_the_date() =>
        WithCompany()
            .GivenExecuted(new CreateCurrency(Id(), "USD", "US dollar", 2), new CreateCurrency(Id(), "GBP", "Pound sterling", 2), new SetExchangeRate(Id(), "USD", Nov5, 0.92m))
            .When(Import(fillMissingOnly: true))
            .ThenEvents(new ExchangeRateSet("GBP", 2, Nov5, 1.1428571429m, "XRATE"))
            .ThenState(FinanceStreams.Currency(Company, "USD"), new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov5, 0.92m)], 2));

    [Fact]
    public void Decision_27_without_the_flag_an_import_replaces_the_manual_rate_as_before() =>
        WithCompany()
            .GivenExecuted(new CreateCurrency(Id(), "USD", "US dollar", 2), new CreateCurrency(Id(), "GBP", "Pound sterling", 2), new SetExchangeRate(Id(), "USD", Nov5, 0.92m))
            .When(Import(fillMissingOnly: false))
            .ThenEvents(new ExchangeRateSet("USD", 3, Nov5, 0.8628127696m, "XRATE"), new ExchangeRateSet("GBP", 2, Nov5, 1.1428571429m, "XRATE"));

    [Fact]
    public async Task Reading_the_stored_rates_failing_throws_so_the_occurrence_stays_due()
    {
        var input = new ExchangeRateImportInput([new FixedExchangeRateSource("XRATE", "EUR", [new ImportedRate("USD", 1.16m)])]);

        await Assert.ThrowsAsync<TimeoutException>(() => input.PrepareAsync(Request(new FailingStore()), Ct));
    }

    [Fact]
    public async Task A_failing_source_is_refused_with_a_fixed_message_without_the_exceptions_text()
    {
        var input = new ExchangeRateImportInput([new LeakySource()]);

        var result = await input.PrepareAsync(Request(null, "LEAKY"), Ct);

        var error = Assert.Single(result.Errors);
        Assert.Equal(FinanceErrors.CurrencySourceUnavailable, error.Code);
        Assert.DoesNotContain("secret-detail", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(HttpRequestException), error.Message, StringComparison.Ordinal);
    }

    private sealed class FailingStore : IStateStore
    {
        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("The database did not answer.");

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("The database did not answer.");
    }

    private sealed class LeakySource : IExchangeRateSource
    {
        public string Code => "LEAKY";

        public Task<RatePublication?> FetchAsync(DateOnly onOrBefore, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("secret-detail from the feed");
    }
}
