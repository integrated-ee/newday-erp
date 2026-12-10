namespace NewDay.Kernel;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

// docs/specs/year-end-close.md decision 18 (#71, increment A): a handler's read of ledger balances.

/// <summary>One row of <see cref="IReadContext.LedgerBalances"/>: the net of one account and one combination of global slot values.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Global1">Global dimension 1 as the lines hold it, or null.</param>
/// <param name="Global2">Global dimension 2, or null.</param>
/// <param name="Global3">Global dimension 3, or null.</param>
/// <param name="Global4">Global dimension 4, or null.</param>
/// <param name="Net">The sum of the lines, debit positive; never zero in a read's result.</param>
public sealed record LedgerBalanceRow(string Account, string? Global1, string? Global2, string? Global3, string? Global4, decimal Net);

/// <summary>
/// The rows of a <see cref="IReadContext.LedgerBalances"/> read, in its order (account ordinal, then slots 1–4 with null
/// first, then ordinal), compared by value: two results are equal when they have the same rows in the same order.
/// </summary>
public sealed class LedgerBalanceRows : IEquatable<LedgerBalanceRows>
{
    /// <summary>Wraps rows already in the read's order.</summary>
    /// <param name="rows">The rows.</param>
    public LedgerBalanceRows(IEnumerable<LedgerBalanceRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Rows = [.. rows];
    }

    /// <summary>The rows, in order.</summary>
    public IReadOnlyList<LedgerBalanceRow> Rows { get; }

    /// <summary>How many rows.</summary>
    public int Count => Rows.Count;

    /// <summary>
    /// The canonical text the audit digests: one line per row, <c>{account}\t{g1}\t{g2}\t{g3}\t{g4}\t{net}\n</c>, a null
    /// slot as empty text and the net in invariant culture without trailing zeros (<c>0.############################</c>,
    /// e.g. <c>-1500</c>, <c>2940</c>, <c>0.5</c>). Empty for no rows.
    /// </summary>
    public string CanonicalText()
    {
        var text = new StringBuilder();
        foreach (var row in Rows)
        {
            text.Append(row.Account).Append('\t')
                .Append(row.Global1).Append('\t')
                .Append(row.Global2).Append('\t')
                .Append(row.Global3).Append('\t')
                .Append(row.Global4).Append('\t')
                .Append(row.Net.ToString("0.############################", CultureInfo.InvariantCulture)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The SHA-256 of the UTF-8 bytes of <see cref="CanonicalText"/>, as 64 lowercase hex digits.</summary>
    public string Sha256() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalText())));

    /// <inheritdoc />
    public bool Equals(LedgerBalanceRows? other) => other is not null && Rows.SequenceEqual(other.Rows);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is LedgerBalanceRows other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var row in Rows)
        {
            hash.Add(row);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// A <see cref="IReadContext.LedgerBalances"/> read in a command's read set (docs/specs/year-end-close.md decision 18). Its
/// stream is the company's period calendar (<see cref="Periods.Calendar"/>). Phase 2 queries the same balances again
/// while the calendar is held exclusively and decides the plan again when the rows differ.
/// </summary>
public sealed class LedgerBalanceRead : RecordedRead
{
    /// <summary>Records a ledger balance read.</summary>
    /// <param name="company">The company whose primary ledger was read.</param>
    /// <param name="from">The first posting date.</param>
    /// <param name="to">The last posting date.</param>
    /// <param name="mode">Which entries counted by their closing mark.</param>
    /// <param name="rows">The rows the handler saw.</param>
    public LedgerBalanceRead(CompanyId company, DateOnly from, DateOnly to, ClosingEntries mode, LedgerBalanceRows rows)
        : base(Periods.Calendar(company))
    {
        if (from > to)
        {
            throw new ArgumentException(FormattableString.Invariant($"A ledger balance read runs from {from:yyyy-MM-dd} to {to:yyyy-MM-dd}; from must not be after to."), nameof(from));
        }

        Company = company;
        From = from;
        To = to;
        Mode = mode;
        Rows = rows ?? throw new ArgumentNullException(nameof(rows));
        CommittedRows = rows;
    }

    /// <summary>The company whose primary ledger was read.</summary>
    public CompanyId Company { get; }

    /// <summary>
    /// The rows of committed state alone, without the entries of earlier steps of the plan (the overlay): what phase 2
    /// compares a fresh query with. <see cref="Rows"/> when the plan posted nothing before the read.
    /// </summary>
    public LedgerBalanceRows CommittedRows { get; init; }

    /// <summary>The first posting date.</summary>
    public DateOnly From { get; }

    /// <summary>The last posting date.</summary>
    public DateOnly To { get; }

    /// <summary>Which entries counted.</summary>
    public ClosingEntries Mode { get; }

    /// <summary>The rows the handler saw.</summary>
    public LedgerBalanceRows Rows { get; }

    /// <summary>How many rows.</summary>
    public int RowCount => Rows.Count;

    /// <summary>The digest of the rows (<see cref="LedgerBalanceRows.Sha256"/>).</summary>
    public string Sha256 => Rows.Sha256();
}
