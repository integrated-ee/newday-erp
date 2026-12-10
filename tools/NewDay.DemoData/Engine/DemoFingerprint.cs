using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>
/// The ledger and state fingerprints of docs/specs/demo-data.md 2.6, over what the company's commands wrote. Both are in
/// an order that does not depend on how parallel lanes interleaved: the ledger's lines sorted on their own fields (see
/// <see cref="Ledger"/>); the state by stream (or record) and version. Log positions and journal sequence
/// numbers, which follow the interleaving, are left out. The state covers the company's own streams and records (their key
/// starts with the company id); tenant records such as an identity membership are not the company's.
/// </summary>
internal static class DemoFingerprint
{
    public static (string Ledger, string State) Of(DemoSnapshot snapshot, CompanyId company)
    {
        var ledger = Ledger(snapshot.Journal.SelectMany(p => p.Entry.Lines
            .Where(l => l.Ledger is null)
            .Select(l => new LedgerLine(p.Entry.PostingDate, p.Entry.DocumentNo, l.Account, l.Amount.Amount, l.Party?.ToString()))));

        using var state = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var e in snapshot.Log.Where(e => DemoSnapshot.OfCompany(e.Stream, company)).OrderBy(e => e.Stream.ToString(), StringComparer.Ordinal).ThenBy(e => e.Version))
        {
            Append(state, $"event {e.Stream}/{e.Version} {e.CommandId:D} {e.ContractName} {e.CommittedAt:O}");
            Append(state, KernelJson.Canonical(e.Event));
        }

        foreach (var r in snapshot.RecordVersions.Where(r => DemoSnapshot.OfCompany(r.Record, company)).OrderBy(r => r.Record.ToString(), StringComparer.Ordinal).ThenBy(r => r.Version))
        {
            Append(state, $"record {r.Record}/{r.Version} {r.CommandId:D} {r.CommittedAt:O}");
            Append(state, KernelJson.Canonical(r.State));
        }

        return (ledger, Convert.ToHexStringLower(state.GetCurrentHash()));
    }

    /// <summary>
    /// The ledger fingerprint over the primary ledger's lines of the company: posting date, document number, account,
    /// amount and party, sorted on all of them, so it can be computed from the kernel's journal (memory, local) and from the
    /// G/L detail route (api) alike, and does not depend on commit order.
    /// </summary>
    public static string Ledger(IEnumerable<LedgerLine> lines)
    {
        // Costing entries (2.6, decision 25): the lines of entries numbered from the CA series are summed per posting date,
        // account and party, zero sums left out, and each sum is one line with the document number CA, so the engine's
        // costing pass and a server's worker give the same fingerprint however they batched. Without CA entries (every
        // projects-company run) the lines are those of before.
        var all = lines.ToArray();
        var costing = all
            .Where(IsCosting)
            .GroupBy(l => (l.PostingDate, l.Account, l.Party))
            .Select(g => new LedgerLine(g.Key.PostingDate, "CA", g.Key.Account, g.Sum(l => l.Amount), g.Key.Party))
            .Where(l => l.Amount != 0m);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var line in all.Where(l => !IsCosting(l)).Concat(costing)
            .Select(l => string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{l.PostingDate:yyyy-MM-dd}|{l.DocumentNo}|{l.Account}|{l.Amount:0.00########}|{l.Party}"))
            .Order(StringComparer.Ordinal))
        {
            Append(hash, line);
        }

        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }

    /// <summary>
    /// Whether a line belongs to an entry numbered from the costing series: <c>CA-1</c>, <c>CA-2</c>, … (the series' code
    /// and a dash, so a document such as <c>CARD-7</c> is not taken for one).
    /// </summary>
    /// <remarks>
    /// An assumption, not a rule of the kernel: the number format of the series is the localization pack's, and the EE pack,
    /// the only one the demo runs, numbers it <c>CA-</c> and a number. The line cannot be told by its command or audit
    /// instead, because over <c>api</c> the ledger fingerprint is computed from the G/L detail route, whose lines carry the
    /// document number but no command. Under a pack that numbered the series otherwise, costing lines would be hashed one by
    /// one, and the fingerprint would then depend on how the costing pass batched its entries.
    /// </remarks>
    private static bool IsCosting(LedgerLine line) =>
        line.DocumentNo?.StartsWith(NewDay.Modules.Inventory.InventoryNumberSeries.CostAdjustment + "-", StringComparison.Ordinal) == true;

    private static void Append(IncrementalHash hash, string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\n"));
}

/// <summary>One primary-ledger line as the ledger fingerprint sees it.</summary>
internal sealed record LedgerLine(DateOnly PostingDate, string? DocumentNo, string Account, decimal Amount, string? Party);
