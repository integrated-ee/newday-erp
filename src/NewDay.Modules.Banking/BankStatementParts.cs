using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>
/// The bank statement line cap and the split of a longer statement into parts (spec docs/specs/slice-3/bank.md, erratum
/// for #787, decision 28). Pure: a statement in, its parts or the whole statement's errors out.
/// </summary>
public static class BankStatementParts
{
    /// <summary>The most lines one <c>bank-statement.import</c> takes (C = 500): a module constant, not a company rule.</summary>
    public const int MaxLines = 500;

    /// <summary>
    /// Splits <paramref name="statement"/> into ordinary statements of at most <see cref="MaxLines"/> lines, ids
    /// <c>{statement id}~{j}</c>, balancing one after the other; one part, the statement itself, when it has at most
    /// <see cref="MaxLines"/> lines. First runs, on the whole statement, every check of <c>bank-statement.import</c> that
    /// reads no state; when one fails, the result has those errors (under the whole statement's line indices) and no part.
    /// </summary>
    /// <param name="statement">The statement as a format read it.</param>
    /// <param name="decimals">The decimals of the statement's currency.</param>
    /// <returns>The parts in order, or the errors.</returns>
    public static BankStatementSplit Split(BankStatementData statement, int decimals)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var lines = statement.Lines ?? [];
        var errors = new List<TypedError>();
        BankStatementHandlers.CheckContent(statement.StatementId, statement.FromDate, statement.ToDate, lines, decimals, statement.Currency, errors);
        if (errors.Count == 0 && BankStatementHandlers.Unbalanced(statement.OpeningBalance, lines, statement.ClosingBalance) is { } unbalanced)
        {
            errors.Add(unbalanced);
        }

        if (errors.Count > 0)
        {
            return new BankStatementSplit([], errors);
        }

        if (lines.Count <= MaxLines)
        {
            return new BankStatementSplit([statement], []);
        }

        var count = (lines.Count + MaxLines - 1) / MaxLines;
        var parts = new List<BankStatementData>(count);
        var opening = statement.OpeningBalance;
        for (var j = 1; j <= count; j++)
        {
            var own = lines.Skip(MaxLines * (j - 1)).Take(MaxLines).ToArray();
            var closing = opening + own.Sum(l => l.Amount);
            parts.Add(statement with
            {
                StatementId = PartId(statement.StatementId, j),
                FromDate = j == 1 ? statement.FromDate : own.Min(l => l.BookingDate),
                ToDate = j == count ? statement.ToDate : own.Max(l => l.BookingDate),
                OpeningBalance = opening,
                ClosingBalance = closing,
                Lines = own,
            });
            opening = closing;
        }

        return new BankStatementSplit(parts, []);
    }

    /// <summary>The id of part <paramref name="j"/> (from 1, no padding) of statement <paramref name="statementId"/>: <c>{statement id}~{j}</c>.</summary>
    /// <param name="statementId">The whole statement's id.</param>
    /// <param name="j">The part's number.</param>
    public static string PartId(string statementId, int j) => string.Create(CultureInfo.InvariantCulture, $"{statementId}~{j}");

    /// <summary>
    /// The part a statement id names, when it is one: the text before its last <c>~</c> (the base) and the positive integer
    /// with no leading zero after it (the number, <c>[1-9][0-9]*</c> to the end of the id). <c>S-1~10</c> is part 10
    /// of <c>S-1</c>; <c>A~0</c>, <c>A~01</c>, <c>A~</c> and <c>A~2b</c> are not parts. Used by the same-day tie-break
    /// of the account's statement balance. A number of more than 9 digits is not a part (it would overflow an
    /// <see cref="int"/>).
    /// </summary>
    /// <param name="statementId">A statement id.</param>
    /// <returns>The base and number, or null when the id is not a part's.</returns>
    public static (string Base, int Number)? PartOf(string? statementId)
    {
        var at = statementId?.LastIndexOf('~') ?? -1;
        if (at < 0)
        {
            return null;
        }

        var id = statementId!;
        var digits = id.AsSpan(at + 1);
        if (digits.Length == 0 || digits.Length > 9 || digits[0] is < '1' or > '9')
        {
            return null;
        }

        foreach (var c in digits)
        {
            if (c is < '0' or > '9')
            {
                return null;
            }
        }

        return (id[..at], int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// <c>bank-statement.too-many-lines</c> for statement <paramref name="statementId"/>: one import takes at most
    /// <see cref="MaxLines"/> lines; the suggestion states the splitting rule, so a caller who splits gets the parts the
    /// upload would make (the same ids and content hashes).
    /// </summary>
    internal static TypedError TooManyLines(string statementId) => new(
        BankErrors.StatementTooManyLines,
        "A bank statement imported in one command has at most 500 lines.",
        "lines",
        "document-max-lines",
        new SuggestedCommand(
            BankRules.Name<ImportBankStatement>(),
            $"Import it in parts of at most 500 lines: part j has lines 500(j − 1) + 1 to 500j and the id {statementId}~j; "
                + "part 1 opens at the statement's opening balance and each later part at the previous part's closing; "
                + "part 1 starts on the statement's from date, the last part ends on its to date, and every other boundary is the earliest or latest booking date of the part's lines. "
                + "Or upload the file with POST /bank/statements, which splits it so."),
        ErrorArgs.Of(("max", "500")));
}

/// <summary>What <see cref="BankStatementParts.Split"/> made of a statement: its parts, or why it made none.</summary>
/// <param name="Parts">The parts in order; empty when <paramref name="Errors"/> is not.</param>
/// <param name="Errors">The whole statement's errors; empty when it was split.</param>
public sealed record BankStatementSplit(IReadOnlyList<BankStatementData> Parts, IReadOnlyList<TypedError> Errors)
{
    /// <summary>True when the statement was split (no error).</summary>
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>
/// The internal test seam of the statement upload between parts (spec bank.md B117): not a public option, setting or
/// parameter. When one is registered in the host's services, <c>POST /bank/statements</c> calls it after each part's
/// import has run (committed or refused) and before it tries the next part or statement. Tests use it to change state
/// between parts or to abort the request.
/// </summary>
internal interface IStatementUploadPartHook
{
    /// <summary>Called after one part was imported or refused.</summary>
    /// <param name="part">The part's result, as the response lists it.</param>
    /// <param name="cancellationToken">The request's token.</param>
    ValueTask AfterPartAsync(StatementUploadResult part, CancellationToken cancellationToken);
}
