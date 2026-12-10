using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

/// <summary>
/// The content hash of a bank statement (spec docs/specs/slice-3/bank.md open question 20, B14): <c>sha256:</c> and 64
/// lowercase hex digits over the statement's typed content - its dates, currency, opening and closing balance and lines,
/// with amounts compared by value (434.0 and 434.00 hash alike) - and not its statement id, IBAN, bank account code or
/// command id. <c>bank-statement.import</c> computes it itself (a caller cannot supply it), so the same statement under
/// another id is recognised and nobody can make a statement look new or already imported; the upload reports the same
/// value per statement. Pure and deterministic.
/// <para>
/// The hashed text is this module's own small canonical form (not JSON, so it never depends on a serializer's settings):
/// a version tag, then every field as <c>{length}:{value}</c> (<c>-</c> for none), dates as <c>yyyy-MM-dd</c>, amounts with
/// trailing zeros removed, text trimmed, IBANs compacted, lines in their order (line order counts).
/// </para>
/// </summary>
public static class BankStatementHash
{
    /// <summary>The content hash of an import command's statement.</summary>
    /// <param name="statement">The import command.</param>
    public static string Of(ImportBankStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        return Hash(statement.FromDate, statement.ToDate, statement.Currency, statement.OpeningBalance, statement.ClosingBalance, statement.Lines);
    }

    /// <summary>The content hash of a statement as a format read it; equal to <see cref="Of(ImportBankStatement)"/> of the command issued for it.</summary>
    /// <param name="statement">The statement.</param>
    public static string Of(BankStatementData statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        return Hash(statement.FromDate, statement.ToDate, statement.Currency, statement.OpeningBalance, statement.ClosingBalance, statement.Lines);
    }

    private static string Hash(DateOnly from, DateOnly to, string? currency, decimal opening, decimal closing, IReadOnlyList<BankStatementLine>? lines)
    {
        var text = new StringBuilder("bank-statement/1");
        Field(text, Date(from));
        Field(text, Date(to));
        Field(text, Text(currency));
        Field(text, Amount(opening));
        Field(text, Amount(closing));
        Field(text, (lines?.Count ?? 0).ToString(CultureInfo.InvariantCulture));
        foreach (var line in lines ?? [])
        {
            Field(text, line is null ? null : "line");
            if (line is null)
            {
                continue;
            }

            Field(text, Date(line.BookingDate));
            Field(text, Amount(line.Amount));
            Field(text, line.ValueDate is { } value ? Date(value) : null);
            Field(text, Text(line.BankReference));
            Field(text, Text(line.EndToEndId));
            Field(text, Text(line.CounterpartyName));
            Field(text, Text(line.CounterpartyIban) is { } iban ? BankIdentifiers.Compact(iban) : null);
            Field(text, Text(line.Reference));
            Field(text, Text(line.RemittanceText));
        }

        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Appends a field as <c>\n{length}:{value}</c>, or <c>\n-</c> for none, so no two field lists write alike.</summary>
    private static void Field(StringBuilder text, string? value)
    {
        if (value is null)
        {
            text.Append("\n-");
        }
        else
        {
            text.Append('\n').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
    }

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>An amount by value: 434.0, 434.00 and 434 write alike.</summary>
    private static string Amount(decimal amount)
    {
        var text = amount.ToString(CultureInfo.InvariantCulture);
        text = text.Contains('.', StringComparison.Ordinal) ? text.TrimEnd('0').TrimEnd('.') : text;
        return text is "-0" or "" ? "0" : text;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
