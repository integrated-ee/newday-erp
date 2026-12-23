using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

/// <summary>One statement of a file handed on from the inbox, as the format read it: the fields of <see cref="ImportBankStatement"/> without the bank account.</summary>
/// <param name="Iban">The IBAN the statement is for, as the file states it.</param>
/// <param name="StatementId">The bank's statement id.</param>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="Currency">The currency.</param>
/// <param name="OpeningBalance">Opening balance, signed.</param>
/// <param name="ClosingBalance">Closing balance, signed.</param>
/// <param name="Lines">The lines in the file's order.</param>
public sealed record ProposedBankStatement(
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "Statement id"), Label("et", "Väljavõtte tunnus")] string StatementId,
    [Label("en", "From"), Label("et", "Alates")] DateOnly FromDate,
    [Label("en", "To"), Label("et", "Kuni")] DateOnly ToDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Opening balance"), Label("et", "Algsaldo")] decimal OpeningBalance,
    [Label("en", "Closing balance"), Label("et", "Lõppsaldo")] decimal ClosingBalance,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<BankStatementLine> Lines);

/// <summary>One statement of a pending import: the bank account found by its IBAN, and the statement.</summary>
/// <param name="BankAccount">The company bank account's code.</param>
/// <param name="Iban">The IBAN, without spaces, upper case.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="Currency">The currency.</param>
/// <param name="OpeningBalance">Opening balance.</param>
/// <param name="ClosingBalance">Closing balance.</param>
/// <param name="Lines">The lines in the file's order.</param>
public sealed record BankImportStatement(
    string BankAccount,
    string Iban,
    string StatementId,
    DateOnly FromDate,
    DateOnly ToDate,
    string Currency,
    decimal OpeningBalance,
    decimal ClosingBalance,
    IReadOnlyList<BankStatementLine> Lines);

/// <summary>A statement a confirmation imported.</summary>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement id.</param>
public sealed record BankImportedStatementRef(string BankAccount, string StatementId);

/// <summary>Where a pending bank import stands.</summary>
public enum BankImportStatus
{
    /// <summary>Waiting for a person.</summary>
    Pending,

    /// <summary>A person confirmed it: its statements are imported.</summary>
    Confirmed,

    /// <summary>Set aside with a reason; nothing imported.</summary>
    Rejected,
}

/// <summary>
/// Records a pending bank import from an inbox item (spec docs/specs/slice-4/inbox-hand-on.md IN70, IN79). Internal:
/// run by <see cref="BankInboxWorker"/> only. Checks every statement as <see cref="ImportBankStatement"/> would (the bank
/// account by IBAN, currency, balance, dates, duplicates), records the proposal and completes the item in the same
/// commit. Imports nothing.
/// </summary>
/// <param name="CommandId">The idempotency key (<see cref="BankInboxWorker.ProposeCommandId"/>).</param>
/// <param name="InboxItemId">The inbox item; also the proposal's id.</param>
/// <param name="ContentSha256">The item's SHA-256, lowercase hex.</param>
/// <param name="Format">The statement format's code.</param>
/// <param name="Statements">The statements in the file's order; at least one.</param>
[ContractName("bank-import.propose")]
[InternalCommand]
[Label("en", "Propose bank statement import")]
[Label("et", "Paku välja pangaväljavõtte import")]
public sealed record ProposeBankImport(
    Guid CommandId,
    [Label("en", "Inbox item"), Label("et", "Sisendkausta kirje"), Reference(InboxReadNames.ItemEntity)] Guid InboxItemId,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string ContentSha256,
    [Label("en", "Format"), Label("et", "Vorming")] string Format,
    [Label("en", "Statements"), Label("et", "Väljavõtted")] IReadOnlyList<ProposedBankStatement> Statements) : Command(CommandId);

/// <summary>
/// Imports the statements of a pending bank import (spec IN71, IN72, IN74). Only a person signed in now confirms (the
/// kernel refuses anyone else, #859): a mailed statement is untrusted, and nothing of it reaches the bank books without one.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProposalId">The proposal (the inbox item's id).</param>
[ContractName("bank-import.confirm")]
[RequiresSignedInPerson(BankErrors.ImportNeedsPerson, "import-confirmed-by-person", Field = "proposalId")]
[Label("en", "Confirm bank statement import")]
[Label("et", "Kinnita pangaväljavõtte import")]
public sealed record ConfirmBankImport(
    Guid CommandId,
    [Label("en", "Proposal"), Label("et", "Ettepanek"), Reference(BankImportReadNames.Proposal)] Guid ProposalId) : Command(CommandId);

/// <summary>Sets a pending bank import aside (spec IN73): the compensating command of <see cref="ProposeBankImport"/>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProposalId">The proposal.</param>
/// <param name="Reason">Why; required.</param>
[ContractName("bank-import.reject")]
[Label("en", "Reject bank statement import")]
[Label("et", "Lükka pangaväljavõtte import tagasi")]
public sealed record RejectBankImport(
    Guid CommandId,
    [Label("en", "Proposal"), Label("et", "Ettepanek"), Reference(BankImportReadNames.Proposal)] Guid ProposalId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>A bank import was proposed from an inbox item (stream <see cref="BankStreams.ImportProposal"/>).</summary>
/// <param name="ProposalId">The proposal's id (= the item's).</param>
/// <param name="InboxItemId">The inbox item.</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Format">The format's code.</param>
/// <param name="Statements">The statements with their bank accounts, in the file's order.</param>
[ContractName("bank.import-proposed")]
[Label("et", "Pangaväljavõtte import välja pakutud")]
public sealed record BankImportProposed(Guid ProposalId, Guid InboxItemId, string ContentSha256, string Format, IReadOnlyList<BankImportStatement> Statements) : Event;

/// <summary>A person confirmed a bank import; the statements' import events follow in the same commit.</summary>
/// <param name="ProposalId">The proposal.</param>
/// <param name="Statements">The statements imported.</param>
[ContractName("bank.import-confirmed")]
[Label("et", "Pangaväljavõtte import kinnitatud")]
public sealed record BankImportConfirmed(Guid ProposalId, IReadOnlyList<BankImportedStatementRef> Statements) : Event;

/// <summary>A bank import was rejected.</summary>
/// <param name="ProposalId">The proposal.</param>
/// <param name="Reason">Why.</param>
[ContractName("bank.import-rejected")]
[Label("et", "Pangaväljavõtte import tagasi lükatud")]
public sealed record BankImportRejected(Guid ProposalId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>The state of a pending bank import (stream <see cref="BankStreams.ImportProposal"/>).</summary>
/// <param name="ProposalId">The id.</param>
/// <param name="InboxItemId">The inbox item.</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Format">The format.</param>
/// <param name="Statements">The statements.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Reason">The rejection's reason, or null.</param>
public sealed record BankImportProposalState(
    Guid ProposalId,
    Guid InboxItemId,
    string ContentSha256,
    string Format,
    IReadOnlyList<BankImportStatement> Statements,
    BankImportStatus Status,
    [AgentVisible(TrustReasons.CompanyText)] string? Reason);

/// <summary>Names of the bank import reads.</summary>
public static class BankImportReadNames
{
    /// <summary>The entity of pending bank imports (record read).</summary>
    public const string Proposal = "bank-import-proposal";
}

/// <summary>One statement of a pending import as its record shows it.</summary>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="Iban">The IBAN.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="Currency">The currency.</param>
/// <param name="OpeningBalance">Opening balance.</param>
/// <param name="ClosingBalance">Closing balance.</param>
/// <param name="Lines">How many lines it has.</param>
public sealed record BankImportStatementView(
    [Label("en", "Bank account"), Label("et", "Pangakonto")] string BankAccount,
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "Statement id"), Label("et", "Väljavõtte tunnus")] string StatementId,
    [Label("en", "From"), Label("et", "Alates")] DateOnly FromDate,
    [Label("en", "To"), Label("et", "Kuni")] DateOnly ToDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Opening balance"), Label("et", "Algsaldo"), Money("currency")] decimal OpeningBalance,
    [Label("en", "Closing balance"), Label("et", "Lõppsaldo"), Money("currency")] decimal ClosingBalance,
    [Label("en", "Lines"), Label("et", "Ridu")] int Lines);

/// <summary>A pending bank import as its record shows it (<c>GET /records/bank-import-proposal/{id}</c>, spec inbox-hand-on IN80).</summary>
/// <param name="Title">The statements it holds, e.g. <c>LHV LHV-IN-1</c>.</param>
/// <param name="Status"><c>pending</c>, <c>confirmed</c> or <c>rejected</c>.</param>
/// <param name="InboxItemId">The inbox item it came from.</param>
/// <param name="Format">The statement format.</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Statements">The statements, in the file's order.</param>
/// <param name="Reason">The rejection's reason, or null.</param>
[Label("en", "Bank statement import"), Label("et", "Pangaväljavõtte import")]
public sealed record BankImportProposalView(
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Statements"), Label("et", "Väljavõtted"), Importance(FieldImportance.Primary)] string Title,
    [Label("en", "Status"), Label("et", "Olek"), Importance(FieldImportance.Primary),
     Option("pending", "en", "Pending"), Option("pending", "et", "Ootel"),
     Option("confirmed", "en", "Confirmed"), Option("confirmed", "et", "Kinnitatud"),
     Option("rejected", "en", "Rejected"), Option("rejected", "et", "Tagasi lükatud")] string Status,
    [Label("en", "Inbox item"), Label("et", "Sisendkausta kirje"), Reference(InboxReadNames.ItemEntity)] Guid InboxItemId,
    [Label("en", "Format"), Label("et", "Vorming")] string Format,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string ContentSha256,
    [Label("en", "Statements"), Label("et", "Väljavõtted")] IReadOnlyList<BankImportStatementView> Statements,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason);

/// <summary>
/// The handlers and fold of pending bank imports (spec docs/specs/slice-4/inbox-hand-on.md §2). Pure: state in, events or
/// typed errors out. Propose and confirm check every statement with the rules of <see cref="ImportBankStatement"/>
/// (<see cref="BankStatementHandlers.Import(ImportBankStatement, IReadContext)"/>), reporting each error under the
/// statement's place in the file (<c>statements[1].closingBalance</c>); the whole file or nothing (open question 3).
/// </summary>
internal static class BankImportHandlers
{
    private const string Pending = "pending";

    private static readonly string ImportCommand = BankRules.Name<ImportBankStatement>();

    public static Decision Propose(ProposeBankImport c, IReadContext reads)
    {
        if (BankRules.Company(reads) is null)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        // One proposal per item: a reopened item is not proposed again (open question 7). An item that has a proposal was
        // completed by it, so this answer comes before the item check's completed-before rule (IN79, IN106).
        var company = reads.Context.Company;
        var stream = BankStreams.ImportProposal(company, c.InboxItemId);
        var exists = reads.Get<BankImportProposalState>(stream) is not null;
        var itemError = InboxHandOn.Check(reads, c.InboxItemId, c.ContentSha256, InboundKinds.BankStatement, c.Format);
        var reopened = reads.Get<InboxItemState>(InboxStreams.Item(company, c.InboxItemId)) is { Status: InboxItemStatus.New };
        // Defensive: a proposal completes its item, so itemError is null with a proposal only if that ever changes.
        if (exists && (itemError is null || (itemError.Code == InboxErrors.ItemNotNew && reopened)))
        {
            return Decision.Refuse(new TypedError(
                BankErrors.ImportExists, $"Inbox item {c.InboxItemId:D} has a bank statement import already.", "inboxItemId", "import-once-per-item"));
        }

        if (itemError is not null)
        {
            return Decision.Refuse(itemError);
        }

        if (c.Statements is not { Count: > 0 })
        {
            return Decision.Refuse(new TypedError(BankErrors.ImportEmpty, "The file has no bank statement to import.", "statements", "import-has-statements"));
        }

        // The bank account of each statement is the one its IBAN names (the account-by-IBAN index).
        var errors = new List<TypedError>();
        var statements = new List<(int Index, BankImportStatement Statement)>();
        for (var i = 0; i < c.Statements.Count; i++)
        {
            if (c.Statements[i] is not { } s)
            {
                errors.Add(new TypedError(BankErrors.StatementIdRequired, "A statement is missing.", At(i, "statementId"), "statement-id-required"));
                continue;
            }

            var iban = BankIdentifiers.Compact(s.Iban);
            if (iban.Length == 0 || reads.Get<BankAccountIbanState>(BankStreams.AccountIban(company, iban)) is not { } account)
            {
                errors.Add(new TypedError(
                    BankErrors.AccountNotFound,
                    $"No bank account of the company has the IBAN {iban}.",
                    At(i, "iban"),
                    "bank-account-exists",
                    new SuggestedCommand(
                        BankRules.Name<CreateBankAccount>(),
                        BankRules.CreateAccountReason(iban, "then import the file through the bank statement import (POST /bank/statements)."))));
                continue;
            }

            statements.Add((i, new BankImportStatement(
                account.BankAccount, iban, s.StatementId, s.FromDate, s.ToDate, s.Currency, s.OpeningBalance, s.ClosingBalance, s.Lines ?? [])));
        }

        // A file of more than the cap in total is uploaded, not handed on (bank.md decision 28, #787).
        if (errors.Count == 0 && TooManyLines(statements, c.CommandId, reads, ProposeCapSuggestion) is { } cap)
        {
            return Decision.Refuse(cap);
        }

        var (importErrors, _) = ImportAll(statements, c.CommandId, reads);
        errors.AddRange(importErrors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var completion = InboxHandOn.Completion(company, c.InboxItemId, stream);
        return Decision
            .Emit(stream, new BankImportProposed(c.InboxItemId, c.InboxItemId, c.ContentSha256, c.Format, [.. statements.Select(s => s.Statement)]))
            .AndEmit(completion.Stream, completion.Event);
    }

    public static Decision Confirm(ConfirmBankImport c, IReadContext reads)
    {
        // A mailed statement is untrusted: nothing reaches the bank books without a person (open question 2). The kernel
        // refuses anyone but a person signed in now before this runs (#859).
        var stream = BankStreams.ImportProposal(reads.Context.Company, c.ProposalId);
        if (CheckPending(reads, stream, c.ProposalId) is { } refusal)
        {
            return refusal;
        }

        if (BankRules.Company(reads) is null)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        // Checked again, exactly as an import: a statement imported, an account blocked meanwhile refuses (IN74).
        var proposal = reads.Get<BankImportProposalState>(stream)!;
        if (TooManyLines([.. proposal.Statements.Select((s, i) => (i, s))], c.CommandId, reads, ConfirmCapSuggestion) is { } cap)
        {
            return Decision.Refuse(cap);
        }

        var (errors, imported) = ImportAll([.. proposal.Statements.Select((s, i) => (i, s))], c.CommandId, reads);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var decision = Decision.Emit(stream, new BankImportConfirmed(c.ProposalId, [.. proposal.Statements.Select(s => new BankImportedStatementRef(s.BankAccount, s.StatementId))]));
        return imported.Aggregate(decision, (d, e) => d.AndEmit(e.Stream, e.Event));
    }

    public static Decision Reject(RejectBankImport c, IReadContext reads)
    {
        var stream = BankStreams.ImportProposal(reads.Context.Company, c.ProposalId);
        if (CheckPending(reads, stream, c.ProposalId) is { } refusal)
        {
            return refusal;
        }

        return string.IsNullOrWhiteSpace(c.Reason)
            ? Decision.Refuse(new TypedError(BankErrors.ImportReasonRequired, "Rejecting a bank statement import needs a reason.", "reason", "reason-required"))
            : Decision.Emit(stream, new BankImportRejected(c.ProposalId, c.Reason.Trim()));
    }

    /// <summary>The fold of a proposal's stream.</summary>
    public static BankImportProposalState? Fold(BankImportProposalState? state, Event @event) => @event switch
    {
        BankImportProposed p => new BankImportProposalState(p.ProposalId, p.InboxItemId, p.ContentSha256, p.Format, p.Statements, BankImportStatus.Pending, null),
        BankImportConfirmed when state is not null => state with { Status = BankImportStatus.Confirmed },
        BankImportRejected r when state is not null => state with { Status = BankImportStatus.Rejected, Reason = r.Reason },
        _ => state,
    };

    /// <summary><c>pending</c>, <c>confirmed</c> or <c>rejected</c>.</summary>
    public static string Status(BankImportStatus status) => status.ToString().ToLowerInvariant();

    /// <summary>Registers the record read of proposals (spec IN80).</summary>
    public static IModuleBuilder Register(IModuleBuilder builder)
    {
        var self = new Dictionary<string, string> { ["proposalId"] = "$self" };
        return builder.RecordRead(RecordReadDefinition.For<BankImportProposalView>(BankImportReadNames.Proposal, BankStreams.ImportProposalCategory, ReadAsync) with
        {
            GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
            TitleField = "title",
            StatusField = "status",
            History = true,
            Actions =
            [
                new RecordAction(BankRules.Name<ConfirmBankImport>(), self, WhenField: "status", WhenEquals: Pending),
                new RecordAction(BankRules.Name<RejectBankImport>(), self, WhenField: "status", WhenEquals: Pending),
            ],
        });
    }

    private static async Task<RecordSnapshot?> ReadAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var proposalId))
        {
            return null;
        }

        var stream = BankStreams.ImportProposal(scope.Company, proposalId);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: BankImportProposalState state } row)
        {
            return null;
        }

        return new RecordSnapshot(stream, row.Version, new BankImportProposalView(
            string.Join(", ", state.Statements.Select(s => s.BankAccount + " " + s.StatementId)),
            Status(state.Status),
            state.InboxItemId,
            state.Format,
            state.ContentSha256,
            [.. state.Statements.Select(s => new BankImportStatementView(s.BankAccount, s.Iban, s.StatementId, s.FromDate, s.ToDate, s.Currency, s.OpeningBalance, s.ClosingBalance, s.Lines.Count))],
            state.Reason));
    }

    /// <summary>The refusal when the company has no proposal <paramref name="proposalId"/>, or it is not pending; or null.</summary>
    private static Decision? CheckPending(IReadContext reads, StreamId stream, Guid proposalId) =>
        reads.Get<BankImportProposalState>(stream) switch
        {
            null => Decision.Refuse(new TypedError(BankErrors.ImportNotFound, $"There is no bank statement import {proposalId:D}.", "proposalId", "import-exists")),
            { Status: not BankImportStatus.Pending } => Decision.Refuse(new TypedError(
                BankErrors.ImportNotPending, $"The bank statement import {proposalId:D} was confirmed or rejected already.", "proposalId", "import-pending")),
            _ => null,
        };

    /// <summary>
    /// Each statement as <c>bank-statement.import</c> checks and imports it, in the file's order, in one commit: the errors
    /// under <c>statements[i]</c>, and the events the imports give. A statement repeated within the file (same bank account
    /// and statement id, or the same content) is a duplicate, as it would be when imported one after the other.
    /// </summary>
    private static (List<TypedError> Errors, List<EmittedEvent> Events) ImportAll(IReadOnlyList<(int Index, BankImportStatement Statement)> statements, Guid commandId, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var events = new List<EmittedEvent>();
        var earlier = new Dictionary<(string BankAccount, string Reference), Guid>();
        var seen = new HashSet<(string BankAccount, string StatementId)>();
        var seenContent = new HashSet<(string BankAccount, string ContentHash)>();
        foreach (var (index, s) in statements)
        {
            var import = new ImportBankStatement(commandId, s.BankAccount, s.Iban, s.StatementId, s.FromDate, s.ToDate, s.Currency, s.OpeningBalance, s.ClosingBalance, s.Lines);
            if (!seen.Add((s.BankAccount, s.StatementId ?? "")))
            {
                errors.Add(new TypedError(
                    BankErrors.StatementDuplicate, $"Statement {s.StatementId} of bank account {s.BankAccount} is in the file twice.", At(index, "statementId"), "statement-imported-once"));
                continue;
            }

            if (!seenContent.Add((s.BankAccount, BankStatementHash.Of(import))))
            {
                errors.Add(new TypedError(
                    BankErrors.StatementDuplicateFile, $"Statement {s.StatementId} has the same content as another statement of the file.", At(index, "statementId"), "statement-content-imported-once"));
                continue;
            }

            var decision = BankStatementHandlers.Import(import, reads, earlier);
            if (decision.IsRefused)
            {
                errors.AddRange(decision.Errors.Select(e => new TypedError(
                    e.Code, e.Message, e.Field is null ? At(index) : At(index) + "." + e.Field, e.Rule, Suggestion(e.Suggestion), e.Args)));
            }
            else
            {
                events.AddRange(decision.Events);
            }
        }

        return (errors, events);
    }

    /// <summary>Propose's next step for a file over the cap: the upload, which splits it.</summary>
    private static readonly SuggestedCommand ProposeCapSuggestion = new(ImportCommand, "Upload the file with POST /bank/statements, which splits it.");

    /// <summary>Confirm's next step for a proposal over the cap (one recorded before the cap): reject it, then upload the file.</summary>
    private static readonly SuggestedCommand ConfirmCapSuggestion = new(BankRules.Name<RejectBankImport>(), "Reject the proposal, then upload the file with POST /bank/statements.");

    /// <summary>
    /// <c>bank-statement.too-many-lines</c> on <c>statements</c> when the file has more than
    /// <see cref="BankStatementParts.MaxLines"/> lines in total and every statement passes the checks that read nothing per
    /// line (its bank account, B12, B16, B17); null otherwise, so a file with such errors is refused with them as before
    /// (IN99). No per-statement import runs for the refusal, so its plan stays small.
    /// </summary>
    private static TypedError? TooManyLines(IReadOnlyList<(int Index, BankImportStatement Statement)> statements, Guid commandId, IReadContext reads, SuggestedCommand suggestion)
    {
        var total = statements.Sum(s => s.Statement.Lines?.Count ?? 0);
        if (total <= BankStatementParts.MaxLines)
        {
            return null;
        }

        foreach (var (_, s) in statements)
        {
            var lines = s.Lines ?? [];
            var import = new ImportBankStatement(commandId, s.BankAccount, s.Iban, s.StatementId, s.FromDate, s.ToDate, s.Currency, s.OpeningBalance, s.ClosingBalance, lines);
            var (account, errors) = BankStatementHandlers.Check(import, reads);
            if (account is null || errors.Count > 0 || BankStatementHandlers.Unbalanced(s.OpeningBalance, lines, s.ClosingBalance) is not null)
            {
                return null;
            }
        }

        return new TypedError(
            BankErrors.StatementTooManyLines,
            string.Create(CultureInfo.InvariantCulture, $"The file has {total} statement lines; a file handed on from the inbox has at most {BankStatementParts.MaxLines}."),
            "statements",
            "document-max-lines",
            suggestion,
            ErrorArgs.Of(("max", "500")));
    }

    /// <summary>A suggestion of an import error, except to run the import itself (the proposal does that).</summary>
    private static SuggestedCommand? Suggestion(SuggestedCommand? suggestion) => suggestion?.Command == ImportCommand ? null : suggestion;

    private static string At(int index) => string.Create(CultureInfo.InvariantCulture, $"statements[{index}]");

    private static string At(int index, string member) => At(index) + "." + member;
}

/// <summary>
/// Hands inbox items of kind <c>bank-statement</c> on as a pending bank import (spec docs/specs/slice-4/inbox-hand-on.md
/// §2): reacts to a committed <c>inbox.item-received</c> or <c>inbox.item-reopened</c> (IN96), reads the item's stored bytes with the installed statement
/// format whose code is the item's format (typed fields only) and runs <c>bank-import.propose</c> as <see cref="Actor"/>;
/// the proposal completes the item in the same commit. Nothing is imported until a person confirms. A refusal is recorded
/// on the item.
/// </summary>
public sealed class BankInboxWorker
{
    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store (items).</param>
    /// <param name="content">The content store holding the items' bytes.</param>
    /// <param name="formats">The installed statement formats.</param>
    /// <param name="tenant">The tenant.</param>
    public BankInboxWorker(IKernel kernel, IStateStore state, ContentStore content, IReadOnlyList<IBankStatementFormat> formats, TenantId tenant)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(content);
        _formats = formats ?? throw new ArgumentNullException(nameof(formats));
        _tenant = tenant;
        _runner = new InboxHandOnRunner(
            kernel, state, content, tenant, Actor, InboundKinds.BankStatement, ProposeCommand, InboxHandOnOutcomeKind.Proposed, BankStreams.ImportProposal);
    }

    /// <summary>The contract name of the hand-on command, <c>bank-import.propose</c>.</summary>
    public static string ProposeCommand { get; } = BankRules.Name<ProposeBankImport>();

    private readonly IReadOnlyList<IBankStatementFormat> _formats;
    private readonly TenantId _tenant;
    private readonly InboxHandOnRunner _runner;

    /// <summary>The system actor the worker commits as.</summary>
    public static Actor Actor { get; } = new("bank.inbox", ActorKind.System);

    /// <summary>
    /// Asked before an item is proposed or its refusal recorded, once the item was read; what it throws ends the step as it is
    /// (see <see cref="InboxHandOnRunner.HandleAsync"/>). Null asks nothing.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeStep { get; init; }

    /// <summary>The id of an item's <c>bank-import.propose</c>, derived from the tenant, company and item.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="itemId">The inbox item.</param>
    public static Guid ProposeCommandId(TenantId tenant, CompanyId company, Guid itemId) =>
        DerivedIds.For(tenant, "bank.import-propose", company.ToString(), itemId.ToString("D"));

    /// <summary>Handles one committed event: proposes the import of a <c>bank-statement</c> item, ignores anything else.</summary>
    /// <param name="recorded">The event as committed.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    public Task<InboxHandOnOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default) =>
        _runner.HandleAsync(recorded, (input, ct) => Task.FromResult(Build(input, ct)), BeforeStep, cancellationToken);

    /// <summary>The proposal of one item: its bytes read by the format the classifier named (typed fields only).</summary>
    private InboxHandOnStep Build(InboxHandOnInput input, CancellationToken cancellationToken)
    {
        var item = input.Item;
        if (_formats.FirstOrDefault(f => f.Code == item.Format) is not { } format)
        {
            return InboxHandOnStep.Refuse([Unreadable($"No installed module reads bank statements of the format '{item.Format}'.")]);
        }

        BankStatementReadResult read;
        try
        {
            read = format.Read(input.Content);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return InboxHandOnStep.Refuse([Unreadable($"The file could not be read as {format.Code} ({e.GetType().Name}).")]);
        }

        if (!read.Succeeded)
        {
            return InboxHandOnStep.Refuse([Unreadable($"The file is not a {format.Code} statement this server can read.")]);
        }

        var command = new ProposeBankImport(
            ProposeCommandId(_tenant, input.Company, item.ItemId),
            item.ItemId,
            item.ContentSha256,
            format.Code,
            [.. read.Statements.Select(s => new ProposedBankStatement(s.Iban, s.StatementId, s.FromDate, s.ToDate, s.Currency, s.OpeningBalance, s.ClosingBalance, s.Lines))]);
        return InboxHandOnStep.Run(command, BankStreams.ImportProposal(input.Company, item.ItemId));
    }

    private static TypedError Unreadable(string message) => new(BankFileErrors.Unreadable, message, "file", "bank-file-readable");
}
