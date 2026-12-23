using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The explanation of a number as <c>POST /explain</c> returns it: the kernel's
/// <see cref="Explanation"/> with streams as <c>category/key</c> text and lines flattened, like the
/// command results (<see cref="JournalLineOutcome"/>). The request body is the kernel's
/// <see cref="Kernel.ExplainRequest"/> (target with a <c>kind</c> of balance, entry, line or document).
/// </summary>
/// <param name="Target">What was explained.</param>
/// <param name="Amount">The number: the sum of the explained lines over every matching entry, in the accounting currency, debit positive.</param>
/// <param name="Currency">The accounting currency, or null when no line matched.</param>
/// <param name="EntryCount">How many entries match, over every page.</param>
/// <param name="Truncated">True when more entries follow; ask again with <c>after</c> = the last sequence listed.</param>
/// <param name="Entries">The entries of this page, in journal order.</param>
/// <param name="StockBalances">
/// For a balance of one account without a party, dates or stock filter, when the account has stock-referenced lines: the
/// balance split by item and location, and the part no stock reference carries (docs/specs/inventory.md INV94); its
/// <c>unreferenced</c> plus the sum of <c>byStock</c> is <paramref name="Amount"/>. Null otherwise.
/// </param>
public sealed record ExplanationResponse(
    ExplainTarget Target,
    decimal Amount,
    string? Currency,
    int EntryCount,
    bool Truncated,
    IReadOnlyList<ExplainedEntryOutcome> Entries,
    StockBalancesOutcome? StockBalances = null);

/// <summary>An account's balance split by stock reference, as <c>POST /explain</c> returns it with a balance.</summary>
/// <param name="Account">The account.</param>
/// <param name="ByStock">The balance per item and location, item then location in ordinal order.</param>
/// <param name="Unreferenced">The balance of the account's lines without a stock reference.</param>
public sealed record StockBalancesOutcome(string Account, IReadOnlyList<StockBalanceOutcome> ByStock, decimal Unreferenced);

/// <summary>The balance of one stock reference on an account.</summary>
/// <param name="Stock">The item and location.</param>
/// <param name="Amount">The sum of the account's lines with it, debit positive.</param>
public sealed record StockBalanceOutcome(StockRef Stock, decimal Amount);

/// <summary>A journal entry in an explanation.</summary>
/// <param name="Sequence">The entry's sequence (its stable reference).</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="DocumentNo">Its document number, or null.</param>
/// <param name="Description">Its text, or null.</param>
/// <param name="Amount">The sum of <paramref name="Lines"/>.</param>
/// <param name="Lines">The lines that make up the explained number.</param>
/// <param name="Command">The command that posted it.</param>
/// <param name="Closing">True when the entry is a closing entry (docs/specs/year-end-close.md).</param>
/// <param name="Kind">The entry's kind as the posting module named it, e.g. <c>payments.payment</c> (ADR 0044), or null.</param>
public sealed record ExplainedEntryOutcome(
    long Sequence,
    DateOnly PostingDate,
    string? DocumentNo,
    string? Description,
    decimal Amount,
    IReadOnlyList<ExplainedLineOutcome> Lines,
    CommandTraceOutcome Command,
    bool Closing = false,
    string? Kind = null);

/// <summary>A journal line in an explanation, with the facts modules stated about it.</summary>
/// <param name="Index">The line's index in its entry, from 0.</param>
/// <param name="Account">The G/L account.</param>
/// <param name="Amount">Amount in the accounting currency, debit positive.</param>
/// <param name="Currency">The accounting currency.</param>
/// <param name="Description">The line text as shown, or null: the stored text, followed by the party's name read now (the <c>party.name</c> fact) when the line has a party (ADR 0024).</param>
/// <param name="Party">The business partner of the line, or null.</param>
/// <param name="TaxDate">The tax date when it differs from the posting date, or null.</param>
/// <param name="SourceAmount">The amount in the transaction currency when it differs, or null.</param>
/// <param name="SourceCurrency">The transaction currency of <paramref name="SourceAmount"/>, or null.</param>
/// <param name="Dimensions">The line's dimensions.</param>
/// <param name="Facts">Facts from the modules' line explainers, e.g. the VAT category, rate and base.</param>
/// <param name="AccountName">The account's name as the account stood when the entry was posted, or null when it has no record; a later rename does not change it.</param>
/// <param name="Stock">The line's stock reference (item and location), or null when it has none.</param>
/// <param name="Closing">True when the line's entry is a closing entry (docs/specs/year-end-close.md).</param>
public sealed record ExplainedLineOutcome(
    int Index,
    string Account,
    decimal Amount,
    string Currency,
    string? Description,
    PartyRef? Party,
    DateOnly? TaxDate,
    decimal? SourceAmount,
    string? SourceCurrency,
    Dimensions Dimensions,
    IReadOnlyList<ExplainFactOutcome> Facts,
    string? AccountName = null,
    StockRef? Stock = null,
    bool Closing = false);

/// <summary>A fact a module states about a line.</summary>
/// <param name="Code">Stable code, e.g. <c>tax.rate</c>.</param>
/// <param name="Label">Display label (English).</param>
/// <param name="Value">The value as invariant text.</param>
/// <param name="Source">The record the value comes from, <c>category/key</c>, or null.</param>
public sealed record ExplainFactOutcome(string Code, string Label, string Value, string? Source);

/// <summary>The command behind an entry, from its audit record.</summary>
/// <param name="CommandId">The command's id.</param>
/// <param name="Command">Its contract name.</param>
/// <param name="PlanId">The plan it committed in.</param>
/// <param name="Actor">Who issued it (person, agent, plugin or system).</param>
/// <param name="OnBehalfOf">For whom, or null.</param>
/// <param name="CommittedAt">When it committed (UTC).</param>
/// <param name="Reason">The reason given with it; null when none, or when free text was not returned.</param>
/// <param name="Sources">The inputs it came from (evidence); labels are null unless free text was returned.</param>
/// <param name="PolicyDecisions">The policy decisions recorded with it.</param>
/// <param name="Reads">What its decision read.</param>
/// <param name="Events">The events it appended; their streams lead to the source document.</param>
/// <param name="Warnings">The warnings it was accepted with, from its audit record (spec command-warnings decision 8).</param>
public sealed record CommandTraceOutcome(
    Guid CommandId,
    string Command,
    Guid PlanId,
    Actor Actor,
    Actor? OnBehalfOf,
    DateTimeOffset CommittedAt,
    string? Reason,
    IReadOnlyList<SourceReference> Sources,
    IReadOnlyList<PolicyDecisionRecord> PolicyDecisions,
    IReadOnlyList<AuditReadOutcome> Reads,
    IReadOnlyList<EventRefOutcome> Events,
    IReadOnlyList<TypedError> Warnings);

/// <summary>Something a command's decision read.</summary>
/// <param name="Kind">Version, value or number.</param>
/// <param name="Stream">The stream read, <c>category/key</c>.</param>
/// <param name="Version">The version read, or null: for a version read the version the decision observed, earlier steps of its plan included.</param>
/// <param name="Value">The value used, as canonical JSON, or null.</param>
/// <param name="PlanStep">For a version read of a record an earlier step of the same plan changed, that step (from 0; screens add 1); null otherwise.</param>
public sealed record AuditReadOutcome(AuditReadKind Kind, string Stream, long? Version, string? Value, int? PlanStep);

/// <summary>An event a command appended.</summary>
/// <param name="Stream">Its stream, <c>category/key</c>.</param>
/// <param name="Version">Its version in the stream.</param>
/// <param name="Type">Its contract name.</param>
public sealed record EventRefOutcome(string Stream, long Version, string Type);

/// <summary>The history of a record as <c>GET /history/{category}/{key}</c> returns it.</summary>
/// <param name="Record">The record's stream, <c>category/key</c>.</param>
/// <param name="Version">The current version (0 when the stream has no events).</param>
/// <param name="Changes">Every change, oldest first.</param>
public sealed record HistoryResponse(string Record, long Version, IReadOnlyList<RecordChangeOutcome> Changes);

/// <summary>One change of a record.</summary>
/// <param name="FromVersion">The version before (0 for the creation).</param>
/// <param name="ToVersion">The version after.</param>
/// <param name="CommandId">The command that made it, or null for data given without a command.</param>
/// <param name="Command">Its contract name, or null.</param>
/// <param name="Actor">Who issued it, or null.</param>
/// <param name="OnBehalfOf">For whom, or null.</param>
/// <param name="Reason">The reason; null when none, or when free text was not returned.</param>
/// <param name="At">When it committed (UTC).</param>
/// <param name="Events">The contract names of the events appended, in order.</param>
/// <param name="Before">The state before (null for the creation).</param>
/// <param name="After">The state after.</param>
/// <param name="Fields">The fields that changed: camelCase paths with canonical before and after text.</param>
/// <param name="Warnings">The warnings its command was accepted with; empty for data given without a command (spec command-warnings decision 8).</param>
public sealed record RecordChangeOutcome(
    long FromVersion,
    long ToVersion,
    Guid? CommandId,
    string? Command,
    Actor? Actor,
    Actor? OnBehalfOf,
    string? Reason,
    DateTimeOffset At,
    IReadOnlyList<string> Events,
    JsonElement? Before,
    JsonElement? After,
    IReadOnlyList<FieldChange> Fields,
    IReadOnlyList<TypedError> Warnings)
{
    /// <summary>
    /// The state paths, and the <see cref="Fields"/> names, hidden from this reader (spec agent-redaction decisions 6 and
    /// 10); null (absent) when none.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Redacted { get; init; }
}

/// <summary>Maps the kernel's explanation and history to their wire records.</summary>
internal static partial class ExplainWire
{
    /// <summary>
    /// Maps an explanation. Without <paramref name="freeText"/> reasons and source labels are dropped
    /// here as well, so a replacement explain service that ignores the flag still cannot hand an agent
    /// text from outside (design rule 7).
    /// </summary>
    internal static ExplanationResponse From(Explanation explanation, bool freeText, StockBalances? stockBalances = null) =>
        new(
            explanation.Target,
            explanation.Amount,
            explanation.Currency,
            explanation.EntryCount,
            explanation.Truncated,
            explanation.Entries.Select(e => From(e, freeText)).ToArray(),
            stockBalances is null
                ? null
                : new StockBalancesOutcome(
                    stockBalances.Account,
                    stockBalances.ByStock.Select(b => new StockBalanceOutcome(b.Stock, b.Amount)).ToArray(),
                    stockBalances.Unreferenced));

    /// <summary>
    /// The by-stock summary to send with an explanation: only for a balance of one whole account (no party, dates or
    /// stock, cost object or command filter), so that it adds up to the explained amount, and only when the account has stock-referenced lines.
    /// </summary>
    internal static async Task<StockBalances?> StockBalancesAsync(
        NewDay.Kernel.IExplainService service, CommandContext context, Explanation explanation, CancellationToken cancellationToken)
    {
        if (explanation.Target is not BalanceTarget { Account: { } account, Party: null, From: null, To: null, Stock: null, CostObject: null, CommandId: null, WithoutCostObject: false })
        {
            return null;
        }

        var balances = await service.StockBalancesAsync(context, account, cancellationToken).ConfigureAwait(false);
        return balances.ByStock.Count == 0 ? null : balances;
    }

    /// <summary>Maps a history; without <paramref name="freeText"/> reasons are dropped (see above).</summary>
    internal static HistoryResponse From(RecordHistory history, bool freeText) => From(history, freeText, redact: false);

    /// <summary>
    /// Maps a history; with <paramref name="redact"/> (a reader that does not see untrusted text) each change's states are
    /// redacted by their state type, stored commands by their own command type (<paramref name="commandType"/>; nulled
    /// whole when it is null or does not know the command), and every field change at, under or above an untrusted path,
    /// of the state or of a command stored in it, keeps its name with no values (spec agent-redaction decision 6). A field above one is a list or record written
    /// whole (e.g. <c>statements</c>), so its value would carry the untrusted text.
    /// </summary>
    internal static HistoryResponse From(RecordHistory history, bool freeText, bool redact, Func<string, Type?>? commandType = null) =>
        new(history.Record.ToString(), history.Version, history.Changes.Select(c => redact ? Redacted(c, freeText, commandType ?? (_ => null)) : From(c, freeText)).ToArray());

    private static RecordChangeOutcome Redacted(RecordChange change, bool freeText, Func<string, Type?> commandType)
    {
        var plain = From(change, freeText);
        var type = change.After?.GetType() ?? change.Before?.GetType();
        if (type is null || !ReadRedaction.Redacts(type))
        {
            return plain;
        }

        // What this change hides: the untrusted paths of its type, and those of the stored commands that its two states hold.
        var (before, beforePaths) = RedactedState(change.Before, commandType);
        var (after, afterPaths) = RedactedState(change.After, commandType);
        string[] covered = [.. ReadRedaction.Paths(type).Concat(beforePaths).Concat(afterPaths).Distinct(StringComparer.Ordinal)];
        if (covered.Length == 0)
        {
            return plain;
        }

        bool Hidden(string field)
        {
            var path = Unindexed(field);
            return covered.Any(p =>
                string.Equals(path, p, StringComparison.Ordinal)
                || path.StartsWith(p + ".", StringComparison.Ordinal)
                || path.StartsWith(p + "[]", StringComparison.Ordinal)
                || p.StartsWith(path + ".", StringComparison.Ordinal)
                || p.StartsWith(path + "[]", StringComparison.Ordinal));
        }

        var fields = change.Fields.Select(f => Hidden(f.Field) ? f with { Before = null, After = null } : f).ToArray();
        var named = change.Fields.Select(f => f.Field).Where(Hidden);
        return plain with
        {
            Before = before,
            After = after,
            Fields = fields,
            Redacted = [.. covered.Concat(named).Distinct(StringComparer.Ordinal)],
        };
    }

    private static (JsonElement? State, IReadOnlyList<string> Paths) RedactedState(object? state, Func<string, Type?> commandType)
    {
        if (state is null || JsonSerializer.SerializeToNode(state, state.GetType(), ContractJson.Options) is not { } node)
        {
            return (null, []);
        }

        var paths = ReadRedaction.Apply(node, state.GetType(), commandType);
        return (JsonSerializer.SerializeToElement(node, ContractJson.Options), paths);
    }

    /// <summary>A field path without its list indexes (<c>lines[2].name</c> as <c>lines[].name</c>).</summary>
    private static string Unindexed(string field) => ListIndex().Replace(field, "[]");

    [System.Text.RegularExpressions.GeneratedRegex(@"\[\d+\]")]
    private static partial System.Text.RegularExpressions.Regex ListIndex();

    private static ExplainedEntryOutcome From(ExplainedEntry entry, bool freeText) =>
        new(
            entry.Sequence,
            entry.PostingDate,
            entry.DocumentNo,
            entry.Description,
            entry.Amount,
            entry.Lines.Select(From).ToArray(),
            From(entry.Command, freeText),
            entry.Closing,
            entry.Kind);

    private static ExplainedLineOutcome From(ExplainedLine line) =>
        new(
            line.Index,
            line.Line.Account,
            line.Line.Amount.Amount,
            line.Line.Amount.Currency.Code,
            JournalLineText.Display(line.Line, line.Facts),
            line.Line.Party,
            line.Line.TaxDate,
            line.Line.SourceAmount?.Amount,
            line.Line.SourceAmount?.Currency.Code,
            line.Line.Dimensions,
            line.Facts.Select(f => new ExplainFactOutcome(f.Code, f.Label, f.Value, f.Source?.ToString())).ToArray(),
            line.AccountName,
            line.Line.Stock,
            line.Closing);

    private static CommandTraceOutcome From(CommandTrace trace, bool freeText) =>
        new(
            trace.CommandId,
            trace.CommandName,
            trace.PlanId,
            trace.Actor,
            trace.OnBehalfOf,
            trace.CommittedAt,
            freeText ? trace.Reason : null,
            // An e-mail source recorded before ids were hashed is shown by its hash to every reader (agent-redaction decision 8).
            trace.Sources.Select(s => s with { Id = SourceIds.Shown(s.Kind, s.Id), Label = freeText ? s.Label : null }).ToArray(),
            trace.PolicyDecisions,
            trace.Reads.Select(r => new AuditReadOutcome(r.Kind, r.Stream.ToString(), r.Version, r.Value, r.PlanStep)).ToArray(),
            trace.Events.Select(e => new EventRefOutcome(e.Stream.ToString(), e.Version, e.ContractName)).ToArray(),
            trace.Warnings);

    private static RecordChangeOutcome From(RecordChange change, bool freeText) =>
        new(
            change.FromVersion,
            change.ToVersion,
            change.CommandId == Guid.Empty ? null : change.CommandId,
            change.CommandName,
            change.Actor,
            change.OnBehalfOf,
            freeText ? change.Reason : null,
            change.At,
            change.Events,
            State(change.Before),
            State(change.After),
            change.Fields,
            change.Warnings);

    private static JsonElement? State(object? state) =>
        state is null ? null : JsonSerializer.SerializeToElement(state, state.GetType(), ContractJson.Options);
}
