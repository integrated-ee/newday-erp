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
    public static BankStatementSplit Split(BankStatementData statement, int decimals) =>
        throw new NotImplementedException("#787: BankStatementParts.Split is a stub of the tests.");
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
