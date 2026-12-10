namespace NewDay.Modules.Contracts;

/// <summary>
/// Billing periods of a contract (spec model, C3). Pure. Period <c>k</c> (from 0) runs from
/// <c>start.AddMonths(k × m)</c> to the day before <c>start.AddMonths((k + 1) × m)</c>, with m = 1, 3 or 12, always
/// counted from the original start.
/// </summary>
public static class ContractPeriods
{
    /// <summary>The months of one period of an interval: 1, 3 or 12.</summary>
    /// <param name="interval">The interval.</param>
    public static int Months(BillingInterval interval) => interval switch
    {
        BillingInterval.Monthly => 1,
        BillingInterval.Quarterly => 3,
        BillingInterval.Yearly => 12,
        _ => throw new ArgumentOutOfRangeException(nameof(interval), interval, "Unknown billing interval."),
    };

    /// <summary>Period <paramref name="index"/> (from 0) of a contract starting on <paramref name="start"/>.</summary>
    /// <param name="start">The contract's start date.</param>
    /// <param name="interval">The billing interval.</param>
    /// <param name="index">The period's index, from 0.</param>
    public static ContractPeriod Period(DateOnly start, BillingInterval interval, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var months = Months(interval);
        return new ContractPeriod(start.AddMonths(index * months), start.AddMonths((index + 1) * months).AddDays(-1));
    }

    /// <summary>The day a period is due: its start in advance, its end in arrears.</summary>
    /// <param name="period">The period.</param>
    /// <param name="timing">The billing timing.</param>
    public static DateOnly Due(ContractPeriod period, BillingTiming timing)
    {
        ArgumentNullException.ThrowIfNull(period);
        return timing == BillingTiming.InAdvance ? period.Start : period.End;
    }

    /// <summary>
    /// The periods of a contract in order, from the first, that end on or before <paramref name="endDate"/> (all when it
    /// is null). Lazy: the caller stops when it has what it needs.
    /// </summary>
    /// <param name="start">The contract's start date.</param>
    /// <param name="interval">The billing interval.</param>
    /// <param name="endDate">The contract's end date, or null for open-ended.</param>
    internal static IEnumerable<(int Index, ContractPeriod Period)> All(DateOnly start, BillingInterval interval, DateOnly? endDate)
    {
        // AddMonths stays within DateOnly's range for any real contract; stop before it would overflow.
        var max = (DateOnly.MaxValue.Year - start.Year - 1) * 12 / Months(interval);
        for (var k = 0; k < max; k++)
        {
            var period = Period(start, interval, k);
            if (endDate is { } end && period.End > end)
            {
                yield break;
            }

            yield return (k, period);
        }
    }

    /// <summary>The period of a contract starting on <paramref name="date"/> within its end date, or null.</summary>
    /// <param name="start">The contract's start date.</param>
    /// <param name="interval">The billing interval.</param>
    /// <param name="endDate">The contract's end date, or null.</param>
    /// <param name="date">The candidate period start.</param>
    internal static ContractPeriod? StartingOn(DateOnly start, BillingInterval interval, DateOnly? endDate, DateOnly date) =>
        date < start ? null : All(start, interval, endDate).Select(p => p.Period).TakeWhile(p => p.Start <= date).FirstOrDefault(p => p.Start == date);

    /// <summary>True when <paramref name="date"/> is the last day of a period of a contract starting on <paramref name="start"/>.</summary>
    /// <param name="start">The contract's start date.</param>
    /// <param name="interval">The billing interval.</param>
    /// <param name="date">The candidate end date.</param>
    internal static bool IsPeriodEnd(DateOnly start, BillingInterval interval, DateOnly date) =>
        date >= start && All(start, interval, null).Select(p => p.Period).TakeWhile(p => p.End <= date).Any(p => p.End == date);
}

/// <summary>Prices of a contract period (spec model, C19–C22). Pure.</summary>
public static class ContractPricing
{
    /// <summary>
    /// A line's unit price for the period starting on <paramref name="periodStart"/>: <paramref name="basePrice"/> with
    /// every indexation effective on or before it applied in date order, each step
    /// <c>round(price × (100 + percent) / 100, decimals)</c> half away from zero. Without such an indexation the base
    /// price unchanged.
    /// </summary>
    /// <param name="basePrice">The line's unit price.</param>
    /// <param name="indexations">The contract's indexations, in any order.</param>
    /// <param name="periodStart">The period's first day.</param>
    /// <param name="decimals">The currency's precision.</param>
    public static decimal UnitPrice(decimal basePrice, IEnumerable<ContractIndexation> indexations, DateOnly periodStart, int decimals)
    {
        ArgumentNullException.ThrowIfNull(indexations);
        var price = basePrice;
        foreach (var indexation in indexations.Where(i => i.EffectiveFrom <= periodStart).OrderBy(i => i.EffectiveFrom))
        {
            price = decimal.Round(price * (100m + indexation.Percent) / 100m, decimals, MidpointRounding.AwayFromZero);
        }

        return price;
    }
}
