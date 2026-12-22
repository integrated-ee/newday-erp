namespace NewDay.Modules.EInvoicing;

// stub for tests (#773): the public surface the tests of #773 read. The implementation registers the category as a
// state-aware synchronous projection (ADR 0045, IModuleBuilder.SyncProjectionByKeys) and has the period-close warning
// e-invoice.not-posted (PC53-PC55) read it instead of every inbound e-invoice issued in the period. The row key is free;
// the tests find the rows by category.

/// <summary>
/// The open set the period-close warning <c>e-invoice.not-posted</c> reads (#773): the company's inbound e-invoices with
/// a parsed invoice that are neither converted to a purchase invoice nor discarded, and only those. A state-aware
/// synchronous projection (ADR 0045): an inbound e-invoice enters its row when it is received or recorded as a duplicate
/// with a parsed invoice, or reopened; it leaves it when it is converted or discarded; an event that changes neither
/// (a vendor assigned, a proposal) writes no row.
/// </summary>
public static class InboundOpenSet
{
    /// <summary>The category of the open-set rows.</summary>
    public const string Category = "e-invoicing.inbound-open";
}

/// <summary>A row of <see cref="InboundOpenSet.Category"/> (stub for tests, #773).</summary>
/// <param name="Entries">The open inbound e-invoices the row holds; each is in exactly one row.</param>
public sealed record InboundOpenRow(IReadOnlyList<InboundOpenEntry> Entries);

/// <summary>An open inbound e-invoice in the open set (stub for tests, #773).</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="IssueDate">The parsed invoice's issue date (the date the warning's period goes by).</param>
public sealed record InboundOpenEntry(Guid InboundId, DateOnly IssueDate);
