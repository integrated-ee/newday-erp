using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>Error codes raised by the contract surfaces (REST and MCP) before a command reaches the kernel.</summary>
public static class ContractErrorCodes
{
    /// <summary>No installed module has a command with that contract or tool name.</summary>
    [Text("en", "There is no such command.")]
    [Text("et", "Sellist käsku pole.")]
    public const string UnknownCommand = "contract.unknown-command";

    /// <summary>The input is not valid JSON or does not match the command's schema.</summary>
    [Text("en", "The input does not fit this command.")]
    [Text("et", "Sisend ei sobi selle käsu jaoks.")]
    public const string InvalidPayload = "contract.invalid-payload";

    /// <summary>The server has no kernel configured yet.</summary>
    [Text("en", "The server is not ready yet. Try again shortly.")]
    [Text("et", "Server pole veel valmis. Proovi varsti uuesti.")]
    public const string KernelUnavailable = "contract.kernel-unavailable";

    /// <summary>The caller is not signed in.</summary>
    [Text("en", "Sign in to continue.")]
    [Text("et", "Jätkamiseks logi sisse.")]
    public const string Unauthenticated = "auth.unauthenticated";

    /// <summary>No access policy is installed outside development: every command is refused (fail closed).</summary>
    [Text("en", "The server refuses every command because no access rules are set up.")]
    [Text("et", "Server keeldub kõigist käskudest, sest juurdepääsureeglid on seadistamata.")]
    public const string NoAccessPolicy = "auth.no-access-policy";

    /// <summary>The request body is not JSON (<c>Content-Type: application/json</c> is required).</summary>
    [Text("en", "The request must be sent as JSON.")]
    [Text("et", "Päring tuleb saata JSON-vormingus.")]
    public const string UnsupportedMediaType = "contract.unsupported-media-type";

    /// <summary>No explain service is installed.</summary>
    [Text("en", "Explanations are not available on this server.")]
    [Text("et", "Selles serveris selgitusi pole.")]
    public const string ExplainUnavailable = "explain.not-available";

    /// <summary>The entry, line or document to explain does not exist in the caller's company.</summary>
    [Text("en", "Nothing to explain: there is no such entry.")]
    [Text("et", "Selgitust ei leitud: sellist kirjet pole.")]
    public const string ExplainNotFound = "explain.not-found";

    /// <summary>The record does not exist in the caller's company, or no record type has that entity name.</summary>
    [Text("en", "The record does not exist.")]
    [Text("et", "Sellist kirjet pole.")]
    public const string RecordNotFound = "record.not-found";

    /// <summary>No query has that name (or it is not served by <c>/queries</c>).</summary>
    [Text("en", "There is no such list.")]
    [Text("et", "Sellist loendit pole.")]
    public const string QueryNotFound = "query.not-found";

    /// <summary>A query parameter is not a filter of the query (field = the parameter).</summary>
    [Text("en", "The list cannot be filtered by this field.")]
    [Text("et", "Loendit ei saa selle välja järgi filtreerida.")]
    public const string QueryUnknownFilter = "query.unknown-filter";

    /// <summary>A lookup filter is given more than once, e.g. <c>?partyId=A&amp;partyId=B</c> (field = the parameter): never silently one of them.</summary>
    [Text("en", "The same filter is given more than once.")]
    [Text("et", "Sama filter on antud mitu korda.")]
    public const string QueryRepeatedFilter = "query.repeated-filter";

    /// <summary><c>limit</c> is not a whole number from 1 to the maximum, or <c>after</c> is not a cursor of this query.</summary>
    [Text("en", "The page size or position in the list is not valid.")]
    [Text("et", "Loendi lehe suurus või asukoht ei sobi.")]
    public const string QueryInvalidPaging = "query.invalid-paging";

    /// <summary><c>sort</c> is not a sortable column of the query, with an optional leading <c>-</c> (docs/specs/slice-4/list-usability.md LU4).</summary>
    [Text("en", "The list cannot be sorted by this column.")]
    [Text("et", "Loendit ei saa selle veeru järgi sortida.")]
    public const string QueryInvalidSort = "query.invalid-sort";

    /// <summary>
    /// A file that came from outside the company (an inbox item's bytes, an uploaded, mailed or imported attachment) asked
    /// for by a reader that does not see untrusted text (spec docs/specs/agent-redaction.md decision 9); HTTP 403.
    /// </summary>
    [Text("en", "This file came from outside ({source}) and is shown to people only. Work from the record's fields.")]
    [Text("et", "See fail tuli väljastpoolt ({source}) ja seda näidatakse ainult inimestele. Kasuta kirje välju.")]
    public const string ReadUntrustedContent = "read.untrusted-content";

    /// <summary>A filter value the query cannot take: a status that is not one of its values, or a date that is not yyyy-MM-dd (field = the parameter; LU5, LU6).</summary>
    [Text("en", "This filter value is not valid for the list.")]
    [Text("et", "See filtri väärtus ei sobi loendile.")]
    public const string QueryInvalidFilter = "query.invalid-filter";

    /// <summary>No lookup has that entity name.</summary>
    [Text("en", "There is nothing to choose from for this field.")]
    [Text("et", "Selle välja jaoks pole valikuid.")]
    public const string LookupNotFound = "lookup.not-found";

    /// <summary>The server has no kernel with a state store, so nothing can be read.</summary>
    [Text("en", "The server cannot read data right now.")]
    [Text("et", "Server ei saa praegu andmeid lugeda.")]
    public const string ReadUnavailable = "read.not-available";

    /// <summary>
    /// A list, lookup or record read more rows than its in-memory cap (5 000 per company): refused rather than
    /// answered with rows silently missing. A follow-up replaces the in-memory read.
    /// </summary>
    [Text("en", "The list has too many rows to show at once. Narrow it with a filter.")]
    [Text("et", "Loendis on korraga näitamiseks liiga palju ridu. Kitsenda seda filtriga.")]
    public const string ReadTooManyRows = "read.too-many-rows";

    /// <summary>
    /// A tool call to a declared route that was not mapped with <c>MapContract</c>, so nothing checks its route operation:
    /// it is not served as a tool (spec generated-module-routes GR30).
    /// </summary>
    [Text("en", "This read is not available to agents on this server.")]
    [Text("et", "See päring pole selles serveris agentidele saadaval.")]
    public const string UncheckedRoute = "contract.unchecked-route";

    /// <summary>No principal of the caller's tenant has that id (or the id is malformed).</summary>
    [Text("en", "There is no such user or agent.")]
    [Text("et", "Sellist kasutajat ega agenti pole.")]
    public const string PrincipalNotFound = "principal.not-found";
}

/// <summary>A plan as callers send it: commands that commit together, in order.</summary>
/// <param name="Steps">The commands, in order; at least one.</param>
/// <param name="PlanId">The plan's idempotency key; null means the first command's id.</param>
/// <param name="Provenance">
/// Why the plan is run and what it is based on, for every step (spec provenance-and-activity-log section 1): the reserved
/// envelope, read by the gateway (<see cref="ProvenanceEnvelope"/>); its schema is <c>components.schemas.Provenance</c>.
/// </param>
[Label("en", "Plan")]
[Hint("en", "Commands that run in order and commit together, or not at all.")]
public sealed record PlanRequest(
    [Hint("en", "The commands, in order. Later steps see the effects of earlier ones.")] IReadOnlyList<PlanStep> Steps,
    [Hint("en", "Idempotency key of the whole plan; leave it null to use the first command's id.")] Guid? PlanId = null,
    [Hint("en", "Why the plan is run and which records and inputs it is based on; it covers every step.")] JsonElement? Provenance = null);

/// <summary>One command of a plan.</summary>
/// <param name="Command">The command's contract name (e.g. <c>sales.post-invoice</c>) or its MCP tool name.</param>
/// <param name="Input">The command's input, exactly as its own schema describes it.</param>
public sealed record PlanStep(
    [Hint("en", "The command's contract name, e.g. sales.post-invoice, or its tool name.")] string Command,
    [Hint("en", "The command's input, exactly as the command's own tool schema describes it, including its commandId.")] JsonElement Input);

/// <summary>What simulating or executing a plan produced; the same shape for both.</summary>
/// <param name="PlanId">The plan's idempotency key.</param>
/// <param name="Mode">Whether this was a simulation or an execution.</param>
/// <param name="Committed">True when the plan committed; always false for a simulation or a refusal.</param>
/// <param name="Duplicate">True when the plan had already committed and this is the stored result.</param>
/// <param name="Succeeded">True when every step was accepted.</param>
/// <param name="Steps">One outcome per step that ran, including follow-up commands of sync reactors.</param>
/// <param name="Errors">Every step's errors, in order.</param>
/// <param name="Warnings">Every step's warnings, in order: advice the plan was accepted with, e.g. a VAT number another customer has (spec docs/specs/slice-4/parties.md decision 4).</param>
/// <param name="Policy">
/// What the company's policy decided for the plan (spec docs/specs/slice-4/policy-engine.md decision 12): the ladder level,
/// the rule and, when the plan waits for a person, the approval id; null when no rule matched and no consequence class applied.
/// </param>
public sealed record CommandResult(
    Guid PlanId,
    ExecutionMode Mode,
    bool Committed,
    bool Duplicate,
    bool Succeeded,
    IReadOnlyList<StepOutcome> Steps,
    IReadOnlyList<TypedError> Errors,
    IReadOnlyList<TypedError> Warnings,
    PolicyResult? Policy = null)
{
    /// <summary>Maps a kernel result to its wire shape.</summary>
    /// <param name="result">The kernel's result.</param>
    /// <param name="catalog">The installed modules, for contract names.</param>
    public static CommandResult From(ExecutionResult result, ModuleCatalog catalog) => From(result, catalog, null);

    /// <summary>
    /// Maps a kernel result to its wire shape; with <paramref name="context"/>, a journal line with a party is shown with
    /// its party's name after its stored text, read now from the step's events (ADR 0024, <see cref="PartyLineNames"/>).
    /// </summary>
    /// <param name="result">The kernel's result.</param>
    /// <param name="catalog">The installed modules, for contract names and line explainers.</param>
    /// <param name="context">The context the plan ran in, or null to show the stored line texts only.</param>
    /// <param name="onNameFailure">
    /// Told when a line explainer fails while naming a party (to log it); the line then shows its stored text, so a
    /// committed command never answers an error for a display name.
    /// </param>
    /// <param name="redact">
    /// True for a caller that does not see untrusted text: each event's data is redacted by its event type and each
    /// record's by its state type, and each says what was hidden (spec agent-redaction decisions 6 and 10).
    /// </param>
    /// <param name="readable">
    /// Whether the caller may read this (<see cref="IReadAccessPolicy.CheckContents"/>, spec identity I61): a saved record's
    /// state or an event, with its stream, or a step's command, with no stream. Null when the caller may read it all. A
    /// record or an event it may not read is named by its category only (its key belongs to its contents), and every member
    /// of its data is hidden. A step whose command it may not read is shown so whole, and its errors and warnings are given
    /// by code, field and rule. What a step posts and the numbers it draws are the books', which every member reads.
    /// </param>
    public static CommandResult From(
        ExecutionResult result,
        ModuleCatalog catalog,
        CommandContext? context,
        Action<Exception>? onNameFailure = null,
        bool redact = false,
        Func<StreamId?, object, bool>? readable = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(catalog);
        var steps = result.Steps.Select((step, index) =>
        {
            var open = readable is null || readable(null, step.Command);
            return new StepOutcome(
                catalog.CommandNameOf(step.Command) ?? ContractNameAttribute.Of(step.Command.GetType()) ?? step.Command.GetType().Name,
                step.Command.CommandId,
                step.Succeeded,
                step.Events.Select(e =>
                {
                    var (stream, data, hidden) = Contents(e.Stream, e.Event, open);
                    return new EventOutcome(
                        stream,
                        catalog.EventNameOf(e.Event) ?? ContractNameAttribute.Of(e.Event.GetType()) ?? e.Event.GetType().Name,
                        data) { Redacted = hidden };
                }).ToArray(),
                JournalEntries(step, index),
                step.Numbers,
                Shown(step.Errors, open),
                step.Records.Select(r =>
                {
                    var (record, data, hidden) = Contents(r.Record, r.State, open);
                    return new RecordOutcome(record, r.Version, data) { Redacted = hidden };
                }).ToArray(),
                Shown(step.Warnings, open));
        }).ToArray();
        var policy = result.Policy is { } p
            ? new PolicyResult(p.Level, p.Rule, p.PolicyVersion, p.ConsequenceClass, p.ApprovalId, p.NoticeId, p.FollowUp)
            : null;

        // The plan's own lists are those of its steps, as they are shown.
        return new CommandResult(
            result.PlanId,
            result.Mode,
            result.Committed,
            result.Duplicate,
            result.Succeeded,
            steps,
            [.. steps.SelectMany(s => s.Errors)],
            [.. steps.SelectMany(s => s.Warnings)],
            policy);

        // The text, the arguments and the suggestion of an error can quote the command, so none of them is sent when the
        // command may not be read. An error that quotes an outside file reaches a redacted reader with the fixed message (decision 8).
        IReadOnlyList<TypedError> Shown(IReadOnlyList<TypedError> errors, bool open) =>
            !open ? [.. errors.Select(e => new TypedError(e.Code, ContractEndpoints.ContentsHiddenMessage, e.Field, e.Rule))]
            : !redact || !errors.Any(e => e.QuotesOutside) ? errors
            : [.. errors.Select(e => e.QuotesOutside ? new TypedError(e.Code, ContractEndpoints.OutsideTextHiddenMessage, e.Field, e.Rule, e.Suggestion, e.Args) : e)];

        (string Stream, JsonElement Data, IReadOnlyList<string>? Redacted) Contents(StreamId stream, object value, bool open)
        {
            if (open && (readable is null || readable(stream, value)))
            {
                var (data, redacted) = Data(value);
                return (stream.ToString(), data, redacted);
            }

            string[] members = [.. JsonSerializer.SerializeToElement(value, value.GetType(), ContractJson.Options).EnumerateObject().Select(m => m.Name)];
            return (stream.Category, JsonSerializer.SerializeToElement(members.ToDictionary(m => m, _ => (string?)null), ContractJson.Options), members);
        }

        (JsonElement Data, IReadOnlyList<string>? Redacted) Data(object value)
        {
            if (!redact || !ReadRedaction.Redacts(value.GetType()) || JsonSerializer.SerializeToNode(value, value.GetType(), ContractJson.Options) is not { } node)
            {
                return (JsonSerializer.SerializeToElement(value, value.GetType(), ContractJson.Options), null);
            }

            // Stored commands (e.g. an approval's ProposedStep.Input) by their own command type (decision 6).
            var paths = ReadRedaction.Apply(node, value.GetType(), catalog.CommandType);
            return (JsonSerializer.SerializeToElement(node, ContractJson.Options), paths.Count > 0 ? paths : null);
        }

        JournalEntryOutcome[] JournalEntries(StepResult step, int index)
        {
            var texts = context is null ? null : PartyLineNames.Texts(catalog, context, result.PlanId, index, step, onNameFailure);
            return [.. step.JournalEntries.Select((e, j) => JournalEntryOutcome.From(e, step.AccountNames, texts?[j]))];
        }
    }
}

/// <summary>What the company's policy decided for a plan, as the wire carries it.</summary>
/// <param name="Level">The plan's ladder level: suggest-only, approval-required, auto-run-with-notice or auto-run-silent.</param>
/// <param name="Rule">The code of the rule that set the level; <c>consequence-class</c> when only a consequence class did.</param>
/// <param name="PolicyVersion">The version of the company's policy the decision read, or null when it has none.</param>
/// <param name="ConsequenceClass">True when a consequence class raised the level to approval required: a document-sourced change of a bank account, payment terms, VAT number, price or address, or an agent's general journal.</param>
/// <param name="ApprovalId">The pending approval the plan waits in (previewed in a simulation), or null.</param>
/// <param name="NoticeId">The notice the plan raised (previewed in a simulation), or null.</param>
/// <param name="FollowUp">
/// The command another command of the plan added (a sync-reactor follow-up) that set the level, with its id and the
/// submitted command it follows from; null when a submitted command set it (spec reactor-follow-up-policy decision 6).
/// </param>
public sealed record PolicyResult(
    AutonomyLevel Level,
    string? Rule,
    long? PolicyVersion,
    bool ConsequenceClass,
    Guid? ApprovalId,
    Guid? NoticeId,
    PolicyFollowUp? FollowUp = null);

/// <summary>The outcome of one step.</summary>
/// <param name="Command">The command's contract name.</param>
/// <param name="CommandId">The command's id.</param>
/// <param name="Succeeded">True when the step was accepted.</param>
/// <param name="Events">Events appended (previewed in a simulation).</param>
/// <param name="JournalEntries">Journal entries posted (previewed in a simulation).</param>
/// <param name="Numbers">Numbers drawn; in a simulation a preview, not consumed.</param>
/// <param name="Errors">Errors; non-empty means the step was refused.</param>
/// <param name="Records">Master-data record versions saved (previewed in a simulation).</param>
/// <param name="Warnings">Warnings the step was accepted with; empty for a refused step.</param>
public sealed record StepOutcome(
    string Command,
    Guid CommandId,
    bool Succeeded,
    IReadOnlyList<EventOutcome> Events,
    IReadOnlyList<JournalEntryOutcome> JournalEntries,
    IReadOnlyList<DrawnNumber> Numbers,
    IReadOnlyList<TypedError> Errors,
    IReadOnlyList<RecordOutcome> Records,
    IReadOnlyList<TypedError> Warnings);

/// <summary>A master-data record version a step saved.</summary>
/// <param name="Record">The record, <c>category/key</c>; its category alone when the caller may not read it.</param>
/// <param name="Version">The new version, from 1.</param>
/// <param name="Data">The record's state in that version.</param>
public sealed record RecordOutcome(string Record, long Version, JsonElement Data)
{
    /// <summary>The paths of <see cref="Data"/> hidden from this caller (spec agent-redaction decision 10); null (absent) when none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Redacted { get; init; }
}

/// <summary>An event a step appended.</summary>
/// <param name="Stream">The stream, <c>category/key</c>; its category alone when the caller may not read the event.</param>
/// <param name="Type">The event's contract name.</param>
/// <param name="Data">The event, as its schema describes it.</param>
public sealed record EventOutcome(string Stream, string Type, JsonElement Data)
{
    /// <summary>The paths of <see cref="Data"/> hidden from this caller (spec agent-redaction decision 10); null (absent) when none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Redacted { get; init; }
}

/// <summary>A journal entry a step posted.</summary>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentNo">The document number, or null.</param>
/// <param name="Description">The entry text, or null.</param>
/// <param name="Currency">The accounting currency (ISO 4217).</param>
/// <param name="Lines">The lines.</param>
/// <param name="Closing">True when the entry is a closing entry (docs/specs/year-end-close.md).</param>
/// <param name="Kind">The entry's kind as the posting module named it, e.g. <c>payments.payment</c> (ADR 0044), or null.</param>
public sealed record JournalEntryOutcome(
    DateOnly PostingDate,
    string? DocumentNo,
    string? Description,
    string Currency,
    IReadOnlyList<JournalLineOutcome> Lines,
    bool Closing = false,
    string? Kind = null)
{
    /// <summary>Maps a kernel journal entry, without account names.</summary>
    /// <param name="entry">The entry.</param>
    public static JournalEntryOutcome From(JournalEntry entry) => From(entry, null);

    /// <summary>Maps a kernel journal entry, naming its accounts.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="accountNames">Account names by number (<see cref="StepResult.AccountNames"/>), or null for none.</param>
    public static JournalEntryOutcome From(JournalEntry entry, IReadOnlyDictionary<string, string>? accountNames) => From(entry, accountNames, null);

    /// <summary>Maps a kernel journal entry, naming its accounts and showing its lines with the given texts.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="accountNames">Account names by number (<see cref="StepResult.AccountNames"/>), or null for none.</param>
    /// <param name="texts">The lines' display texts by index (<see cref="PartyLineNames.Texts"/>), or null for the stored texts.</param>
    public static JournalEntryOutcome From(JournalEntry entry, IReadOnlyDictionary<string, string>? accountNames, IReadOnlyList<string?>? texts)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new(
            entry.PostingDate,
            entry.DocumentNo,
            entry.Description,
            entry.Currency.Code,
            entry.Lines.Select((l, i) => new JournalLineOutcome(
                l.Account,
                l.Amount.Amount,
                l.Dimensions,
                l.TaxDate,
                l.SourceAmount?.Amount,
                l.SourceAmount?.Currency.Code,
                l.Ledger,
                texts is not null && i < texts.Count ? texts[i] : l.Description,
                accountNames?.GetValueOrDefault(l.Account))).ToArray(),
            entry.Closing,
            entry.Kind);
    }
}

/// <summary>One journal line.</summary>
/// <param name="Account">The G/L account.</param>
/// <param name="Amount">Amount in the accounting currency: debit positive, credit negative.</param>
/// <param name="Dimensions">The line's dimensions.</param>
/// <param name="TaxDate">The tax date when it differs from the posting date.</param>
/// <param name="SourceAmount">The amount in the transaction currency, when different.</param>
/// <param name="SourceCurrency">The transaction currency of <paramref name="SourceAmount"/>.</param>
/// <param name="Ledger">The parallel ledger; null is the primary ledger.</param>
/// <param name="Description">
/// The line text as shown: the stored text, followed by the party's name read now when the line has a party (ADR 0024;
/// the ledger stores the text without the name and names the party by reference only).
/// </param>
/// <param name="AccountName">The account's name as the plan stood after the posting step (earlier steps included), or null when the account has no record; the ledger keeps the number only.</param>
public sealed record JournalLineOutcome(
    string Account,
    decimal Amount,
    Dimensions Dimensions,
    DateOnly? TaxDate = null,
    decimal? SourceAmount = null,
    string? SourceCurrency = null,
    string? Ledger = null,
    string? Description = null,
    string? AccountName = null);

/// <summary>The body of a refusal that happened before the kernel ran (4xx, 503).</summary>
/// <param name="Errors">The errors.</param>
public sealed record ErrorResponse(IReadOnlyList<TypedError> Errors);

/// <summary>A company the caller may work in, as <c>GET /companies</c> lists it.</summary>
/// <param name="Id">The company id.</param>
/// <param name="Name">The company name.</param>
/// <param name="RegistrationNumber">The business register code, or null.</param>
/// <param name="BaseCurrency">The accounting (base) currency.</param>
/// <param name="Country">The country (ISO 3166-1 alpha-2) whose pack the company uses.</param>
/// <param name="TimeZone">The company's IANA time zone, or null when it has none (the web app then uses the browser's, with a note; spec company-time-zone Z15).</param>
/// <param name="Archived">True when the company is archived (spec company-archive CA28, CA29): listed only with <c>includeArchived</c>.</param>
public sealed record CompanyResponse(Guid Id, string Name, string? RegistrationNumber, string BaseCurrency, string Country, string? TimeZone = null, bool Archived = false);

/// <summary>One record as <c>GET /records/{entity}/{id}</c> returns it.</summary>
/// <param name="Id">The record's id, as the route takes it (e.g. a customer id, an invoice number).</param>
/// <param name="Entity">The entity name.</param>
/// <param name="Stream">The record's stream, <c>category/key</c>: <c>GET /history/{category}/{key}</c> lists its changes.</param>
/// <param name="Version">The current version.</param>
/// <param name="Values">The field values by camelCase name: decimals as JSON numbers, dates ISO, references as <c>{ id, label }</c>, lines as arrays.</param>
public sealed record RecordResponse(string Id, string Entity, string Stream, long Version, JsonElement Values)
{
    /// <summary>The JSON paths of the view hidden from this reader (spec agent-redaction decision 10); null (absent) when none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Redacted { get; init; }

    /// <summary>All streams composing a multi-stream record (e.g. BOM alternatives, #528); null (absent) for single-stream records.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Streams { get; init; }
}

/// <summary>An option of <c>GET /lookup/{entity}</c>.</summary>
/// <param name="Id">The value a reference stores.</param>
/// <param name="Label">The display text.</param>
/// <param name="Detail">A second line, or null.</param>
public sealed record LookupOptionResponse(string Id, string Label, string? Detail);

/// <summary>Who raised a queue item.</summary>
/// <param name="Kind"><c>agent</c> or <c>person</c>.</param>
/// <param name="Name">The display name.</param>
public sealed record QueueActor(string Kind, string Name);

/// <summary>
/// An item of the home queue (<c>GET /queue</c>): a plan waiting for a person's approval, or a notice of work an agent ran
/// by itself (spec docs/specs/slice-4/policy-engine.md decision 13), newest first.
/// </summary>
/// <param name="Id">The item id: the approval id or the notice id.</param>
/// <param name="Title">What it is about: the first command's label, and "+ n more" for the rest.</param>
/// <param name="Command">The first command's contract name, or null.</param>
/// <param name="Actor">Who raised it.</param>
/// <param name="CreatedAt">When (UTC).</param>
/// <param name="Status"><c>waiting</c> (an approval), <c>notice</c> (a notice) or <c>snoozed</c>.</param>
/// <param name="Kind">What it is (spec approval-review-card, A1): only an <see cref="QueueItemKind.Approval"/> has a card.</param>
/// <param name="Labels">The title in every language; null for a problem, whose title is English only.</param>
public sealed record QueueItemResponse(
    string Id,
    string Title,
    string? Command,
    QueueActor Actor,
    DateTimeOffset CreatedAt,
    string Status,
    QueueItemKind Kind = QueueItemKind.Problem,
    IReadOnlyDictionary<string, string>? Labels = null);

/// <summary>What a queue item is (spec docs/specs/approval-review-card.md, increment A1).</summary>
public enum QueueItemKind
{
    /// <summary>A request that waits for a person: <c>GET /approvals/{approvalId}</c> reads it.</summary>
    Approval,

    /// <summary>A notice of work that ran by itself.</summary>
    Notice,

    /// <summary>Something that did not run: a schedule, an e-mail, a contract's invoice.</summary>
    Problem,
}

/// <summary>
/// One request that a policy held for a person, waiting or answered (<c>GET /approvals/{approvalId}</c>, spec
/// docs/specs/approval-review-card.md, increment A1). It never holds the asker's token scopes or the stored policy facts.
/// </summary>
/// <param name="Id">The approval id.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Labels">The title in each language: the first command's label, then "+ n more".</param>
/// <param name="OpenedAt">When it was asked for (UTC); null when the store does not know.</param>
/// <param name="RequestedBy">The actor that sent the plan.</param>
/// <param name="OnBehalfOf">The person it acted for, or null.</param>
/// <param name="Own">True when the caller is the asker or the person it acted for.</param>
/// <param name="Steps">The stored commands, in order.</param>
/// <param name="FollowUps">What the asker was shown to run along; null when it was not recorded.</param>
/// <param name="Policy">The policy decision that held it.</param>
/// <param name="Reason">The asker's reason, or null.</param>
/// <param name="Sources">The inputs the asker named.</param>
/// <param name="Vouched">True when the system itself vouches for the sources.</param>
/// <param name="DecidedBy">Who approved or rejected it; null while pending.</param>
/// <param name="RejectionReason">Why it was rejected, or null.</param>
/// <param name="Note">The rejection's note, or null.</param>
/// <param name="OwnMayApprove">True when the request is the caller's own or their agent's and they may approve it now: an agent's general journals (spec docs/specs/agent-journals.md decision 6), or any such request while the company needs no second person (spec docs/specs/second-person-setting.md decision 9).</param>
public sealed record ApprovalResponse(
    string Id,
    ApprovalStatus Status,
    IReadOnlyDictionary<string, string> Labels,
    DateTimeOffset? OpenedAt,
    ApprovalActor RequestedBy,
    ApprovalActor? OnBehalfOf,
    bool Own,
    IReadOnlyList<ApprovalStepResponse> Steps,
    IReadOnlyList<ApprovalFollowUpResponse>? FollowUps,
    ApprovalPolicyResponse Policy,
    [UntrustedText("a principal's or outside channel's free text (provenance, persons only)")] string? Reason,
    IReadOnlyList<ApprovalSourceResponse> Sources,
    bool Vouched,
    ApprovalActor? DecidedBy,
    RejectionReason? RejectionReason,
    [AgentVisible(TrustReasons.CompanyText)] string? Note,
    bool OwnMayApprove = false);

/// <summary>An actor of a request.</summary>
/// <param name="Kind">Person, agent, plugin or system.</param>
/// <param name="Id">The principal's id: <c>GET /principals/{id}</c> names it.</param>
public sealed record ApprovalActor(ActorKind Kind, string Id);

/// <summary>A command a request holds.</summary>
/// <param name="Command">The contract name.</param>
/// <param name="CommandId">The command's id; null when the input is withheld as <c>not-permitted</c>.</param>
/// <param name="Labels">Its label in each language.</param>
/// <param name="PartnerModule">
/// The partner module that brought the command: its label and the names of its fields are that module's own. Null for the product's own
/// commands, and for a module that is no longer installed.
/// </param>
/// <param name="Input">The input as stored; null when <paramref name="Withheld"/>.</param>
/// <param name="Withheld">True when the caller may not see the input.</param>
/// <param name="WithheldReason">Why not; null when it is not withheld.</param>
/// <param name="Redacted">The paths within <paramref name="Input"/> hidden from this reader, e.g. <c>lines[].description</c>; null when none.</param>
public sealed record ApprovalStepResponse(
    string Command,
    Guid? CommandId,
    IReadOnlyDictionary<string, string> Labels,
    string? PartnerModule,
    [AgentVisible("a stored command, redacted by its own command type for a redacted reader (agent-redaction decision 6)")] JsonElement? Input,
    bool Withheld,
    WithheldReason? WithheldReason,
    IReadOnlyList<string>? Redacted);

/// <summary>Why the input of a stored command is withheld (spec docs/specs/approval-review-card.md, RVA4 and RVA8).</summary>
public enum WithheldReason
{
    /// <summary>It is about access or personal data, and the reader has no right to that (<see cref="IReadAccessPolicy.CheckContents"/>).</summary>
    NotPermitted,

    /// <summary>Nothing says which of its fields hold text from outside, so only a person sees them.</summary>
    OutsideTextUnknown,
}

/// <summary>A command that runs along with a request, as the asker was shown it.</summary>
/// <param name="Command">The contract name.</param>
/// <param name="Labels">Its label in each language.</param>
/// <param name="PartnerModule">As <see cref="ApprovalStepResponse.PartnerModule"/>.</param>
/// <param name="Input">As <see cref="ApprovalStepResponse.Input"/>.</param>
/// <param name="Withheld">As <see cref="ApprovalStepResponse.Withheld"/>.</param>
/// <param name="WithheldReason">As <see cref="ApprovalStepResponse.WithheldReason"/>.</param>
/// <param name="Redacted">As <see cref="ApprovalStepResponse.Redacted"/>.</param>
public sealed record ApprovalFollowUpResponse(
    string Command,
    IReadOnlyDictionary<string, string> Labels,
    string? PartnerModule,
    [AgentVisible("a stored command, redacted by its own command type for a redacted reader (agent-redaction decision 6)")] JsonElement? Input,
    bool Withheld,
    WithheldReason? WithheldReason,
    IReadOnlyList<string>? Redacted);

/// <summary>Why the policy held a request; the members are <see cref="PolicyResult"/>'s.</summary>
/// <param name="Rule">The rule's code; <c>consequence-class</c> when only a consequence class held it.</param>
/// <param name="PolicyVersion">The policy's version, or null.</param>
/// <param name="ConsequenceClass">True when a consequence class held it.</param>
/// <param name="FollowUp">The command running along that set the level, or null.</param>
public sealed record ApprovalPolicyResponse(string? Rule, long? PolicyVersion, bool ConsequenceClass, PolicyFollowUp? FollowUp);

/// <summary>An input the asker named.</summary>
/// <param name="Kind">Its kind, e.g. <c>email</c> or <c>file</c>.</param>
/// <param name="Id">Its id within its kind.</param>
/// <param name="Label">Its display text, or null.</param>
public sealed record ApprovalSourceResponse(
    string Kind,
    string Id,
    [UntrustedText("a principal's or outside channel's free text (provenance, persons only)")] string? Label);

/// <summary>
/// The input of the MCP <c>explain</c> tool: a flat form of the kernel's explain target, so every LLM
/// provider accepts its schema. <c>kind</c> picks the target: <c>document</c> (<c>documentNo</c>),
/// <c>balance</c> (<c>account</c> and/or <c>partyKind</c> + <c>partyId</c>, optional <c>from</c>/<c>to</c>),
/// <c>entry</c> (<c>sequence</c>) or <c>line</c> (<c>sequence</c> and <c>line</c>). The answer never
/// contains free text from outside (reasons, source labels): agents do not receive it (design rule 7).
/// </summary>
/// <param name="Kind">What to explain: document, balance, entry or line.</param>
/// <param name="DocumentNo">For a document: its number, e.g. SI-1.</param>
/// <param name="Account">For a balance: the G/L account, e.g. 1200; null for every account.</param>
/// <param name="PartyKind">For a balance: the party kind, e.g. customer; with <paramref name="PartyId"/>.</param>
/// <param name="PartyId">For a balance: the party id, e.g. the customer id.</param>
/// <param name="From">For a balance: the first posting date included, or null.</param>
/// <param name="To">For a balance: the last posting date included, or null.</param>
/// <param name="Sequence">For an entry or a line: the entry's sequence.</param>
/// <param name="Line">For a line: the line's index in the entry, from 0.</param>
/// <param name="MaxEntries">The most entries to list (1 to 1000); default 200.</param>
/// <param name="After">For paging: the last sequence of the previous page.</param>
/// <param name="WithoutCostObject">For a balance: when true, include only lines without a cost object.</param>
[Label("en", "Explain")]
[Hint("en", "Explains a number or a document: the journal entries behind it, each with the command, the principal (person or agent), the time and the source document.")]
public sealed record McpExplainInput(
    [Hint("en", "What to explain: document, balance, entry or line.")] string Kind,
    [Hint("en", "For kind 'document': the document number, e.g. SI-1.")] string? DocumentNo = null,
    [Hint("en", "For kind 'balance': the G/L account, e.g. 1200; omit for every account.")] string? Account = null,
    [Hint("en", "For kind 'balance': the party kind, e.g. customer.")] string? PartyKind = null,
    [Hint("en", "For kind 'balance': the party id, e.g. the customer id.")] string? PartyId = null,
    [Hint("en", "For kind 'balance': the first posting date included.")] DateOnly? From = null,
    [Hint("en", "For kind 'balance': the last posting date included.")] DateOnly? To = null,
    [Hint("en", "For kind 'entry' or 'line': the entry's sequence.")] long? Sequence = null,
    [Hint("en", "For kind 'line': the line's index in the entry, from 0.")] int? Line = null,
    [Hint("en", "The most entries to list, 1 to 1000; default 200.")] int? MaxEntries = null,
    [Hint("en", "For paging: the last sequence of the previous page.")] long? After = null,
    [Hint("en", "For kind 'balance': when true, include only lines without a cost object.")] bool? WithoutCostObject = null);
