namespace NewDay.Modules.Banking;

// stub for tests (#773): the public surface the tests of #773 read. The implementation registers the category as a
// state-aware synchronous projection (ADR 0045, IModuleBuilder.SyncProjectionByKeys) and has the period-close warning
// (BW70-BW73) read it instead of every entry booked in the period. The row key is free; the tests find the rows by
// category.

/// <summary>
/// The open set the period-close warning <c>bank-entry.not-cleared</c> reads (#773): the company's bank entries that are
/// open now (neither matched, posted, duplicate nor void), and only those. A state-aware synchronous projection
/// (ADR 0045): an entry enters its row when it is imported open, unmatched or its posting reversed, and leaves it when it
/// is matched, posted or voided; an event that changes neither writes no row.
/// </summary>
public static class BankOpenEntries
{
    /// <summary>The category of the open-set rows.</summary>
    public const string Category = "bank.open-entries";
}

/// <summary>A row of <see cref="BankOpenEntries.Category"/> (stub for tests, #773).</summary>
/// <param name="Entries">The open entries the row holds; an entry is in exactly one row.</param>
public sealed record BankOpenEntriesRow(IReadOnlyList<BankOpenEntry> Entries);

/// <summary>An open bank entry in the open set (stub for tests, #773).</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="BankAccount">Its bank account's code.</param>
/// <param name="BookingDate">Its booking date (the date the warning's period and first date go by).</param>
public sealed record BankOpenEntry(Guid EntryId, string BankAccount, DateOnly BookingDate);
