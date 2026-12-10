namespace NewDay.Kernel;

/// <summary>
/// For test modules only: <c>Decision.WithNumber</c> and <c>Decision.WithNumbers</c> with a series named by its code,
/// asking no rule. Product code draws only with a <see cref="ChosenSeries"/> from <see cref="Numbering.SeriesFor"/>
/// (docs/specs/reservation-due-date-numbering-rules.md RDN95); a test's toy module names its own series directly. No
/// product project references this kit.
/// </summary>
public static class TestDecisions
{
    extension(Decision)
    {
        /// <summary>A decision that needs the next number of the series named <paramref name="series"/>.</summary>
        /// <param name="series">The series code.</param>
        /// <param name="then">A pure function from the drawn number to the final decision.</param>
        public static Decision WithNumber(string series, Func<DrawnNumber, Decision> then) => Decision.WithNumber(series, then);

        /// <summary>A decision that needs one number from each of the series named <paramref name="series"/>.</summary>
        /// <param name="series">The series codes.</param>
        /// <param name="then">A pure function from the drawn numbers (same order) to the final decision.</param>
        public static Decision WithNumbers(IReadOnlyList<string> series, Func<IReadOnlyList<DrawnNumber>, Decision> then) => Decision.WithNumbers(series, then);
    }
}
