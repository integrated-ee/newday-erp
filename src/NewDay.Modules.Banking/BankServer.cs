using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Documents;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

/// <summary>The bank file formats of the installed modules (<see cref="IBankFileFormats"/>), for the upload and the downloads.</summary>
/// <param name="StatementFormats">Every statement format, in module order.</param>
/// <param name="PaymentFileFormats">Every payment file format, in module order.</param>
public sealed record InstalledBankFormats(IReadOnlyList<IBankStatementFormat> StatementFormats, IReadOnlyList<IPaymentFileFormat> PaymentFileFormats);

/// <summary>One statement of an uploaded file, or one part of a statement split into parts, and what became of it.</summary>
/// <param name="StatementId">The bank's statement id; for a part, the part's id <c>{statement id}~{j}</c>.</param>
/// <param name="Iban">The IBAN the statement is for.</param>
/// <param name="BankAccount">The company bank account with that IBAN, or null when there is none.</param>
/// <param name="CommandId">The id of the <c>bank-statement.import</c> issued for it, or null when none was issued (no bank account, or the statement was refused before it was split).</param>
/// <param name="Committed">True when it was imported.</param>
/// <param name="Errors">Why it was not imported; empty when it was.</param>
/// <param name="ContentHash">The statement's own content hash (<see cref="BankServer.StatementHash"/>), what the import de-duplicates by.</param>
/// <param name="Preview">On a simulated upload (spec bank-web BW60), what the import would write when it would import; null otherwise.</param>
public sealed record StatementUploadResult(string StatementId, string Iban, string? BankAccount, Guid? CommandId, bool Committed, IReadOnlyList<TypedError> Errors, string ContentHash, StatementUploadPreview? Preview = null);

/// <summary>What a statement of a simulated upload would import (spec bank-web BW60): its dates, balances and lines with their proposals.</summary>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="Currency">The currency.</param>
/// <param name="OpeningBalance">Opening balance.</param>
/// <param name="ClosingBalance">Closing balance.</param>
/// <param name="Lines">The entries it would import, in order.</param>
public sealed record StatementUploadPreview(DateOnly FromDate, DateOnly ToDate, string Currency, decimal OpeningBalance, decimal ClosingBalance, IReadOnlyList<StatementUploadPreviewLine> Lines);

/// <summary>One entry a simulated upload would import.</summary>
/// <param name="Line">The line number, from 1.</param>
/// <param name="BookingDate">The booking date.</param>
/// <param name="Amount">The signed amount.</param>
/// <param name="BankReference">The bank's reference, or null.</param>
/// <param name="CounterpartyName">The counterparty as the bank names it (shown to the person who uploaded the file).</param>
/// <param name="Reference">The structured reference, or null.</param>
/// <param name="RemittanceText">The remittance text, or null.</param>
/// <param name="DuplicateOf">The entry it would duplicate, or null.</param>
/// <param name="Proposal">The proposal it would get, or null.</param>
/// <param name="ProposalPartyName">The proposed customer's or vendor's name, or null.</param>
/// <param name="ProposedBy">Who would propose it: <c>Built-in rule</c> or the bound provider's title (docs/specs/bank-entry-rules.md BER16); null without a proposal.</param>
public sealed record StatementUploadPreviewLine(
    int Line,
    DateOnly BookingDate,
    decimal Amount,
    string? BankReference,
    [UntrustedText("a bank file: the counterparty as the bank names it")] string? CounterpartyName,
    string? Reference,
    [UntrustedText("a bank file: the payer's unstructured remittance text")] string? RemittanceText,
    Guid? DuplicateOf,
    BankEntryProposal? Proposal,
    [AgentVisible("master data of the company's customer or vendor, or the company itself")] string? ProposalPartyName,
    string? ProposedBy = null);

/// <summary>What <c>POST /bank/statements</c> returns.</summary>
/// <param name="ContentHash">The SHA-256 of the file.</param>
/// <param name="Format">The format that read it, e.g. <c>camt.053</c>.</param>
/// <param name="Statements">Per statement in the file, in order; per part tried for a statement split into parts.</param>
/// <param name="Simulated">True for <c>?simulate=true</c> (spec bank-web BW60): nothing was written.</param>
public sealed record StatementUploadResponse(string ContentHash, string Format, IReadOnlyList<StatementUploadResult> Statements, bool Simulated = false);

/// <summary>
/// The bank module's server edge (spec docs/specs/slice-3/bank.md "File drop, local first", B99; reached through
/// <see cref="IHostedModule"/>, spec docs/specs/platform-hooks-invites.md): the statement
/// upload <c>POST /bank/statements</c> (multipart field <c>file</c>, company in <c>X-Company-Id</c>) reads the file with
/// the installed formats and issues one <c>bank-statement.import</c> per statement (per part of a statement of more than
/// 500 lines, bank.md decision 28), as the caller, with the file as provenance; <c>GET /bank/payment-files/{id}</c> renders a payment file from its state, with the generation's commit
/// time as creation time, so a download is byte-identical every time. File I/O happens here, never in handlers; the
/// file's text never reaches a decision, only the typed fields the format read.
/// </summary>
public static partial class BankServer
{
    /// <summary>The largest statement file accepted.</summary>
    public const long MaxStatementBytes = 50L * 1024 * 1024;


    /// <summary>Registers the installed formats.</summary>
    /// <param name="services">The services.</param>
    /// <param name="context">The host context; its installed modules provide the formats.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        var formats = context.Modules.OfType<IBankFileFormats>().ToArray();
        services.AddSingleton(new InstalledBankFormats(
            [.. formats.SelectMany(f => f.StatementFormats)],
            [.. formats.SelectMany(f => f.PaymentFileFormats)]));

        // Statements that come to the inbox become pending imports a person confirms (spec inbox-hand-on §2).
        if (context.HasDatabase && context.Modules.Any(m => m.Name == InboxModule.ModuleName))
        {
            InboxHandOnService.Add(services, InboxSubscriberName, InboundKinds.BankStatement, BankInboxWorker.Actor, BankInboxWorker.ProposeCommand, (sp, kernel, tenant) =>
                new BankInboxWorker(kernel, kernel, sp.GetRequiredService<ContentStore>(), sp.GetRequiredService<InstalledBankFormats>().StatementFormats, tenant).HandleAsync);
        }
    }

    /// <summary>The name of the subscriber that hands inbox statements on; its position in the event log is kept under it.</summary>
    public const string InboxSubscriberName = "bank.inbox";

    /// <summary>Maps the bank routes; the host's group requires a signed-in caller.</summary>
    /// <param name="routes">Where to map them.</param>
    internal static void MapRoutes(IEndpointRouteBuilder routes)
    {
        // Declared and mapped from its declaration, which checks bank-statement.import before the handler, with the request
        // limit of its file limit and the multipart framing (spec mcp-parity decision 5).
        routes.MapContract(BankRoutes.UploadStatement, (Delegate)UploadAsync)
            .WithMetadata(new StatementSizeLimit())
            .DisableAntiforgery();
        routes.MapContract(BankRoutes.DownloadPaymentFile, (Delegate)DownloadAsync);
    }

    /// <summary>The request size limit of <c>POST /bank/statements</c>: the largest statement file and its framing.</summary>
    private sealed class StatementSizeLimit : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => MultipartUpload.RequestLimit(MaxStatementBytes);
    }

    /// <summary>
    /// <c>POST /bank/statements</c>: one import per statement of the uploaded file (B99). With <c>?simulate=true</c> each
    /// import is simulated instead (spec bank-web BW60): nothing is written, and a statement that would import comes back
    /// with a preview of its entries and their proposals.
    /// </summary>
    private static async Task<IResult> UploadAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        // bank-statement.import was checked before the handler (MapContract, or the MCP tool before it read its arguments),
        // refused as POST /commands/bank-statement.import refuses (spec mcp-parity decision 5).
        var services = http.RequestServices;

        // Only true or false (or nothing) is taken, so a typo never imports (BW63).
        var simulate = false;
        if (http.Request.Query.TryGetValue("simulate", out var simulateValues))
        {
            switch (simulateValues.LastOrDefault())
            {
                case "true":
                    simulate = true;
                    break;
                case "false":
                    break;
                default:
                    return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                        BankFileErrors.InvalidParameter,
                        $"simulate takes true or false, not '{simulateValues.LastOrDefault()}'.",
                        "simulate",
                        "upload-simulate-true-or-false"));
            }
        }

        if (!http.Request.HasFormContentType)
        {
            return Unreadable("Send the statement as multipart/form-data with the file in the field 'file'.");
        }

        // The form is read to a temporary file first, then the file is buffered in one of the upload slots, as the inbox and
        // attachment uploads do (spec mcp-parity decision 5). The caller's reason (the multipart field reason) is checked
        // once the form is read, before a slot is taken; an agent must give one, so it is never satisfied by the upload's
        // own words (review of #368, PV97).
        string? reason = null;
        var (lease, failure, refused) = await MultipartUpload.ReadFileAsync(http, MaxStatementBytes, form =>
        {
            var (given, invalidReason) = ProvenanceEnvelope.ReadUploadReason(form[ProvenanceEnvelope.UploadReasonField].FirstOrDefault(), caller.Context.Actor);
            reason = given;
            return invalidReason is null ? null : ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, invalidReason);
        }).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        if (lease is null)
        {
            return MultipartUpload.Refusal(
                failure,
                noFile: () => Unreadable("The request has no file in the field 'file'."),
                empty: () => Unreadable("The request has no file in the field 'file'."),
                tooLarge: () => Unreadable(FormattableString.Invariant($"The file is larger than {MaxStatementBytes / (1024 * 1024)} MB.")));
        }

        // The slot (and the file's memory) is held until the statements are imported.
        using var held = lease;
        var upload = lease.File;
        var bytes = upload.Bytes;
        var formats = services.GetRequiredService<InstalledBankFormats>().StatementFormats;
        var reads = formats.Select(f => (Format: f, Result: f.Read(bytes))).ToArray();
        if (reads.FirstOrDefault(r => r.Result.Succeeded) is not { Format: not null } read)
        {
            var why = reads.Length == 0
                ? "No installed module reads bank statements."
                : string.Join(" ", reads.Select(r => $"{r.Format.Code}: {r.Result.Error?.Message}"));

            // The readers' messages quote the file (spec agent-redaction decision 8): a redacted reader gets the catalog text.
            return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(BankFileErrors.Unreadable, why, "file", "bank-file-readable").QuotesOutsideText());
        }

        if (services.GetService<IKernel>() is not { } kernel || services.GetService<IKernel>() as IStateStore is not { } state)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.KernelUnavailable, "No kernel is configured on this server.", rule: "kernel-configured"));
        }

        // The file is the import's evidence; its name is a label from outside, kept out of decisions (design rule 7).
        var hash = read.Result.ContentHash;
        var context = caller.Context with
        {
            Provenance = new Provenance(
                reason ?? "Bank statement upload",
                [new SourceReference("file", hash, hash, Label(upload.FileName))]),
            Scopes = services.GetService<ICommandAccess>() is null ? caller.Context.Scopes : [.. caller.Scopes.Order(StringComparer.Ordinal)],
        };
        var aborted = http.RequestAborted;
        var hook = services.GetService<IStatementUploadPartHook>();
        var titles = simulate
            ? services.GetService<ModuleCatalog>()?.DescribeSlot(BankSlots.EntryProposal.Name)?.RuleProviderTitles?
                .ToDictionary(t => t.Key, t => t.Value.GetValueOrDefault("en") ?? t.Key, StringComparer.Ordinal)
            : null;
        var results = new List<StatementUploadResult>();
        foreach (var statement in read.Result.Statements)
        {
            aborted.ThrowIfCancellationRequested();
            var account = (await state.GetStateAsync(context.Tenant, BankStreams.AccountIban(context.Company, statement.Iban), aborted).ConfigureAwait(false))?.State as BankAccountIbanState;
            if (account is null)
            {
                results.Add(new StatementUploadResult(statement.StatementId, statement.Iban, null, null, false, [new TypedError(
                    BankErrors.AccountNotFound,
                    $"No bank account of the company has the IBAN {statement.Iban}.",
                    "iban",
                    "bank-account-exists",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateBankAccount))!, BankRules.CreateAccountReason(statement.Iban, "then upload the file again.")))], StatementHash(statement)));
                continue;
            }

            // A statement of more than the cap (bank.md decision 28, #787): first checked against committed state as a whole
            // (it may have been imported whole before the cap), then split into parts imported one after another. Both
            // refusals come before any plan, also on a simulated upload.
            IReadOnlyList<BankStatementData> parts = [statement];
            if ((statement.Lines?.Count ?? 0) > BankStatementParts.MaxLines)
            {
                var whole = await PreCheckAsync(state, context, account.BankAccount, statement, aborted).ConfigureAwait(false);
                if (whole.Count == 0)
                {
                    var split = BankStatementParts.Split(statement, await DecimalsAsync(state, context, account.BankAccount, aborted).ConfigureAwait(false));
                    whole = split.Errors;
                    parts = split.Parts;
                }

                if (whole.Count > 0)
                {
                    results.Add(new StatementUploadResult(statement.StatementId, statement.Iban, account.BankAccount, null, false, whole, StatementHash(statement)));
                    continue;
                }
            }

            // Every upload draws new command ids (decision 20); a part's is derived from its statement's and its number.
            var statementCommandId = Guid.CreateVersion7();
            for (var j = 1; j <= parts.Count; j++)
            {
                aborted.ThrowIfCancellationRequested();
                var part = parts[j - 1];
                var command = new ImportBankStatement(
                    parts.Count == 1 ? statementCommandId : PartCommandId(context, statementCommandId, j),
                    account.BankAccount,
                    part.Iban,
                    part.StatementId,
                    part.FromDate,
                    part.ToDate,
                    part.Currency,
                    part.OpeningBalance,
                    part.ClosingBalance,
                    part.Lines);
                StatementUploadResult result;
                bool goOn;
                try
                {
                    if (simulate)
                    {
                        // Each part alone against committed state; a part that would be refused does not stop the next (B121).
                        var simulated = await kernel.SimulateAsync(context, CommandPlan.Of(command), aborted).ConfigureAwait(false);
                        var preview = simulated.Succeeded ? await PreviewAsync(state, context, simulated, titles, aborted).ConfigureAwait(false) : null;
                        result = new StatementUploadResult(part.StatementId, part.Iban, account.BankAccount, command.CommandId, false, simulated.Errors, StatementHash(part), preview);
                        goOn = true;
                    }
                    else
                    {
                        var executed = await kernel.ExecuteAsync(context, CommandPlan.Of(command), aborted).ConfigureAwait(false);
                        var committed = executed.Committed && executed.Succeeded;
                        result = new StatementUploadResult(part.StatementId, part.Iban, account.BankAccount, command.CommandId, committed, executed.Errors, StatementHash(part));
                        goOn = committed || await InTheBooksAsync(state, context, account.BankAccount, part, executed.Errors, aborted).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (!aborted.IsCancellationRequested)
                {
                    // A thrown error stops the statement at this part, listed with the error (B127); the file's next statement goes on.
                    LogPartFailed(services.GetService<ILoggerFactory>()?.CreateLogger(typeof(BankServer).FullName!) ?? NullLogger.Instance, part.StatementId, e);
                    result = new StatementUploadResult(part.StatementId, part.Iban, account.BankAccount, command.CommandId, false, [ImportFailed(part.StatementId, e)], StatementHash(part));
                    goOn = false;
                }

                results.Add(result);
                if (hook is not null)
                {
                    await hook.AfterPartAsync(result, aborted).ConfigureAwait(false);
                }

                // A part refused for any reason but being in the books already stops its statement: later parts are not tried.
                if (!goOn)
                {
                    break;
                }
            }
        }

        // Through the read surface's one writer: a redacted reader gets the preview without names and texts (agent-redaction AR17).
        return ContractEndpoints.ReadJson(http, caller, new StatementUploadResponse(hash, read.Format.Code, results, simulate), typeof(StatementUploadResponse));
    }

    /// <summary>
    /// What a simulated import would write (BW60): the statement's dates and balances, and each entry with its proposal
    /// and the proposed customer's or vendor's name, read from committed state.
    /// </summary>
    private static async Task<StatementUploadPreview?> PreviewAsync(
        IStateStore state, CommandContext context, ExecutionResult simulated, IReadOnlyDictionary<string, string>? titles, CancellationToken cancellationToken)
    {
        if (simulated.Events.Select(e => e.Event).OfType<BankStatementImported>().FirstOrDefault() is not { } imported)
        {
            return null;
        }

        var lines = new List<StatementUploadPreviewLine>();
        foreach (var entry in simulated.Events.Select(e => e.Event).OfType<BankEntryImported>().OrderBy(e => e.Line))
        {
            lines.Add(new StatementUploadPreviewLine(
                entry.Line,
                entry.BookingDate,
                entry.Amount,
                entry.BankReference,
                entry.CounterpartyName,
                entry.Reference,
                entry.RemittanceText,
                entry.DuplicateOf,
                entry.Proposal,
                await PartyNameAsync(state, context, entry.Proposal?.Party, cancellationToken).ConfigureAwait(false),
                BankReads.ProposedBy(entry.Proposal, titles)));
        }

        return new StatementUploadPreview(imported.FromDate, imported.ToDate, imported.Currency, imported.OpeningBalance, imported.ClosingBalance, lines);
    }

    private static async Task<string?> PartyNameAsync(IStateStore state, CommandContext context, PartyRef? party, CancellationToken cancellationToken)
    {
        if (party is null || !Guid.TryParse(party.Id, out var id))
        {
            return null;
        }

        var stream = party.Kind == Sales.SalesStreams.CustomerPartyKind ? Sales.SalesStreams.Customer(context.Company, id)
            : party.Kind == Purchasing.PurchaseStreams.VendorPartyKind ? Purchasing.PurchaseStreams.Vendor(context.Company, id)
            : (StreamId?)null;
        return stream is { } s
            ? (await state.GetStateAsync(context.Tenant, s, cancellationToken).ConfigureAwait(false))?.State switch
            {
                Sales.CustomerState customer => customer.Name,
                Purchasing.VendorState vendor => vendor.Name,
                _ => null,
            }
            : null;
    }

    /// <summary><c>GET /bank/payment-files/{id}</c>: the file's current generation, written by the installed payment file format.</summary>
    private static async Task<IResult> DownloadAsync(HttpContext http, string fileId)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        // Who may download is who may make a payment file: MapContract checked the command payment-file.create (role,
        // scope and an agent's allow-list) before this ran (spec mcp-parity decision 6).
        var services = http.RequestServices;

        var formats = services.GetRequiredService<InstalledBankFormats>().PaymentFileFormats;
        var format = formats.Count > 0 ? formats[0] : null;
        if (!Guid.TryParse(fileId, out var id)
            || services.GetService<IKernel>() is not IStreamLog history
            || services.GetService<IKernel>() is not IStateStore state
            || (await state.GetStateAsync(caller.Context.Tenant, BankStreams.PaymentFile(caller.Context.Company, id), http.RequestAborted).ConfigureAwait(false))?.State is not PaymentFileState file)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status404NotFound, new TypedError(BankErrors.FileNotFound, $"No payment file has the id '{fileId}'.", "fileId", "file-exists"));
        }

        if (file.Status == PaymentFileStatus.Cancelled)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status409Conflict, new TypedError(
                BankErrors.FileCancelled, $"Payment file {id:D} was cancelled; it is not handed to a bank any more.", "fileId", "file-not-cancelled"));
        }

        if (format is null)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                BankFileErrors.Unreadable, "No installed module writes payment files.", rule: "payment-file-format-installed"));
        }

        // The creation time is the commit time of the generation the state is at, so every download is the same bytes.
        var events = await history.ReadStreamAsync(caller.Context.Tenant, BankStreams.PaymentFile(caller.Context.Company, id), http.RequestAborted).ConfigureAwait(false);
        var generation = events.LastOrDefault(e => e.Event is PaymentFileCreated or PaymentFileRegenerated);
        var bytes = format.Write(PaymentFiles.Document(file, generation?.CommittedAt ?? DateTimeOffset.UnixEpoch));
        http.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentDisposition = DocumentsHosting.AttachmentDisposition(file.MessageId + ".xml");
        return Results.Bytes(bytes, "application/xml");
    }

    /// <summary>
    /// The content hash of one statement of a file (spec open question 20): <see cref="BankStatementHash.Of(BankStatementData)"/>,
    /// the same value <c>bank-statement.import</c> computes. A file with several statements of one account (daily
    /// statements) imports them all, and the same statement uploaded again, alone or in another file, is refused.
    /// </summary>
    /// <param name="statement">The statement as a format read it.</param>
    public static string StatementHash(BankStatementData statement) => BankStatementHash.Of(statement);

    /// <summary>The id of part <paramref name="j"/>'s import: derived from the tenant, company, the statement's command id and j.</summary>
    private static Guid PartCommandId(CommandContext context, Guid statementCommandId, int j) =>
        DerivedIds.For(context.Tenant, "bank.statement-upload-part", context.Company.ToString(), statementCommandId.ToString("D"), j.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// The upload's check of a statement of more than the cap against committed state, before it is split (bank.md
    /// decision 28, B120): a statement of the account under its own id that is not void (<c>bank-statement.duplicate</c>),
    /// or another one, not void, with the whole statement's content hash (<c>bank-statement.duplicate-file</c>). It catches
    /// statements imported whole before the cap, which part ids and part hashes cannot match. A read outside any plan.
    /// </summary>
    private static async Task<IReadOnlyList<TypedError>> PreCheckAsync(IStateStore state, CommandContext context, string bankAccount, BankStatementData statement, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(statement.StatementId) && await LiveStatementAsync(state, context, bankAccount, statement.StatementId, cancellationToken).ConfigureAwait(false) is not null)
        {
            return [BankStatementHandlers.Duplicate(statement.StatementId, bankAccount)];
        }

        var index = (await state.GetStateAsync(context.Tenant, BankStreams.StatementHash(context.Company, bankAccount, StatementHash(statement)), cancellationToken).ConfigureAwait(false))?.State as BankStatementHashIndex;
        foreach (var other in (index?.StatementIds ?? []).Where(id => id != statement.StatementId))
        {
            if (await LiveStatementAsync(state, context, bankAccount, other, cancellationToken).ConfigureAwait(false) is not null)
            {
                return [BankStatementHandlers.DuplicateFile(statement.StatementId, other, bankAccount)];
            }
        }

        return [];
    }

    /// <summary>
    /// True when a refused part is in the books already, so the upload goes on with the next part (bank.md decision 28):
    /// refused <c>bank-statement.duplicate-file</c> (its content is committed under another id), or refused
    /// <c>bank-statement.duplicate</c> while the committed statement under its id has the part's content hash (B128: a
    /// statement re-issued under the same id with other content stops). Read outside a plan.
    /// </summary>
    private static async Task<bool> InTheBooksAsync(IStateStore state, CommandContext context, string bankAccount, BankStatementData part, IReadOnlyList<TypedError> errors, CancellationToken cancellationToken)
    {
        if (errors.Count == 0)
        {
            return false;
        }

        if (errors.All(e => e.Code == BankErrors.StatementDuplicateFile))
        {
            return true;
        }

        return errors.All(e => e.Code == BankErrors.StatementDuplicate)
            && await LiveStatementAsync(state, context, bankAccount, part.StatementId, cancellationToken).ConfigureAwait(false) is { } committed
            && committed.Statement.ContentHash == StatementHash(part);
    }

    /// <summary>The account's statement <paramref name="statementId"/> when it is imported and not void; otherwise null.</summary>
    private static async Task<BankStatementState?> LiveStatementAsync(IStateStore state, CommandContext context, string bankAccount, string statementId, CancellationToken cancellationToken) =>
        (await state.GetStateAsync(context.Tenant, BankStreams.Statement(context.Company, bankAccount, statementId), cancellationToken).ConfigureAwait(false))?.State is BankStatementState { Voided: false } live
            ? live
            : null;

    /// <summary>
    /// The decimals of the bank account's currency, read as the import reads them (the company's base currency or a created
    /// currency, 2 when it has none), so the split and every part's import judge amounts alike.
    /// </summary>
    private static async Task<int> DecimalsAsync(IStateStore state, CommandContext context, string bankAccount, CancellationToken cancellationToken)
    {
        if ((await state.GetStateAsync(context.Tenant, BankStreams.Account(context.Company, bankAccount), cancellationToken).ConfigureAwait(false))?.State is not BankAccountState account
            || (await state.GetStateAsync(context.Tenant, FinanceStreams.Company(context.Company), cancellationToken).ConfigureAwait(false))?.State is not CompanyState company)
        {
            return 2;
        }

        if (account.Currency == company.BaseCurrency)
        {
            return company.BaseCurrencyDecimals;
        }

        return FinanceCodes.IsValid(account.Currency)
            && (await state.GetStateAsync(context.Tenant, FinanceStreams.Currency(context.Company, account.Currency), cancellationToken).ConfigureAwait(false))?.State is CurrencyState currency
            ? currency.Decimals
            : 2;
    }

    /// <summary>The error of a part whose run threw (B127): nothing of it was written, and uploading the file again finishes it.</summary>
    private static TypedError ImportFailed(string statementId, Exception e) => new(
        BankFileErrors.ImportFailed,
        e is KernelConflictException
            ? $"The import of statement {statementId} conflicted with concurrent commits too many times; nothing of it was written. Upload the file again."
            : $"The import of statement {statementId} failed on the server ({e.GetType().Name}); nothing of it was written. Upload the file again.",
        "statementId",
        "statement-import-runs");

    [LoggerMessage(Level = LogLevel.Warning, Message = "The upload's import of statement {StatementId} failed; the statement stops there.")]
    private static partial void LogPartFailed(ILogger logger, string statementId, Exception exception);

    private static IResult Unreadable(string why) =>
        ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(BankFileErrors.Unreadable, why, "file", "bank-file-readable"));

    /// <summary>
    /// The uploaded file's name as a short label (untrusted: kept for display only), with a U+0000 the sender put in it
    /// shown as U+FFFD, which the provenance can keep (#201).
    /// </summary>
    private static string? Label(string? fileName) =>
        string.IsNullOrWhiteSpace(fileName) ? null : ProvenanceText.WithoutNul(fileName.Length > 200 ? fileName[..200] : fileName);
}
