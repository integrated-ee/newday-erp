namespace NewDay.Modules.Banking;

// stub for tests (#867)
// The row the tests of #867 read. Inert: nothing registers, folds or reads it yet. The implementation makes it the row of
// BankOpenEntries in place of BankOpenEntriesRow, under a category name of its own (a database that lists
// bank.open-entries as built would otherwise keep its rows of entries).

/// <summary>
/// A company's open bank entries (neither matched nor posted) as counts: how many each bank account has on each booking
/// date (#867). The period-close warning needs only the count and the first date per bank account in the period, so the
/// row grows with the booking dates that have open entries, not with the entries.
/// </summary>
/// <param name="Counts">One per bank account and booking date with open entries, by bank account (ordinal) and date; none for a date without.</param>
public sealed record BankOpenCountsRow(IReadOnlyList<BankOpenCount> Counts);

/// <summary>The open entries of one bank account booked on one date, as <see cref="BankOpenCountsRow"/> holds them.</summary>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="BookingDate">The booking date.</param>
/// <param name="Count">How many of its entries booked on the date are open now; never less than one.</param>
public sealed record BankOpenCount(string BankAccount, DateOnly BookingDate, int Count);
