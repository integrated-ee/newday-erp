using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Documents;
using NewDay.Kernel;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

/// <summary>The bank file formats of the installed modules (<see cref="IBankFileFormats"/>), for the upload and the downloads.</summary>
/// <param name="StatementFormats">Every statement format, in module order.</param>
/// <param name="PaymentFileFormats">Every payment file format, in module order.</param>
public sealed record InstalledBankFormats(IReadOnlyList<IBankStatementFormat> StatementFormats, IReadOnlyList<IPaymentFileFormat> PaymentFileFormats);

/// <summary>One statement of an uploaded file and what became of it.</summary>
/// <param name="StatementId">The bank's statement id.</param>
/// <param name="Iban">The IBAN the statement is for.</param>
/// <param name="BankAccount">The company bank account with that IBAN, or null when there is none.</param>
/// <param name="CommandId">The id of the <c>bank-statement.import</c> issued for it, or null when none was issued.</param>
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
/// <param name="Statements">Per statement in the file, in order.</param>
/// <param name="Simulated">True for <c>?simulate=true</c> (spec bank-web BW60): nothing was written.</param>
public sealed record StatementUploadResponse(string ContentHash, string Format, IReadOnlyList<StatementUploadResult> Statements, bool Simulated = false);

/// <summary>
/// The bank module's server edge (spec docs/specs/slice-3/bank.md "File drop, local first", B99; reached through
/// <see cref="IHostedModule"/>, spec docs/specs/platform-hooks-invites.md): the statement
/// upload <c>POST /bank/statements</c> (multipart field <c>file</c>, company in <c>X-Company-Id</c>) reads the file with
/// the installed formats and issues one <c>bank-statement.import</c> per statement, as the caller, with the file as
/// provenance; <c>GET /bank/payment-files/{id}</c> renders a payment file from its state, with the generation's commit
/// time as creation time, so a download is byte-identical every time. File I/O happens here, never in handlers; the
/// file's text never reaches a decision, only the typed fields the format read.
/// </summary>
public static class BankServer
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
        var results = new List<StatementUploadResult>();
        foreach (var statement in read.Result.Statements)
        {
            var account = (await state.GetStateAsync(context.Tenant, BankStreams.AccountIban(context.Company, statement.Iban), http.RequestAborted).ConfigureAwait(false))?.State as BankAccountIbanState;
            if (account is null)
            {
                results.Add(new StatementUploadResult(statement.StatementId, statement.Iban, null, null, false, [new TypedError(
                    BankErrors.AccountNotFound,
                    $"No bank account of the company has the IBAN {statement.Iban}.",
                    "iban",
                    "bank-account-exists",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateBankAccount))!, $"Create a bank account with IBAN {statement.Iban}, then upload the file again."))], StatementHash(statement)));
                continue;
            }

            var command = new ImportBankStatement(
                Guid.CreateVersion7(),
                account.BankAccount,
                statement.Iban,
                statement.StatementId,
                statement.FromDate,
                statement.ToDate,
                statement.Currency,
                statement.OpeningBalance,
                statement.ClosingBalance,
                statement.Lines);
            if (simulate)
            {
                var simulated = await kernel.SimulateAsync(context, CommandPlan.Of(command), http.RequestAborted).ConfigureAwait(false);
                var titles = services.GetService<ModuleCatalog>()?.DescribeSlot(BankSlots.EntryProposal.Name)?.RuleProviderTitles?
                    .ToDictionary(t => t.Key, t => t.Value.GetValueOrDefault("en") ?? t.Key, StringComparer.Ordinal);
                var preview = simulated.Succeeded ? await PreviewAsync(state, context, simulated, titles, http.RequestAborted).ConfigureAwait(false) : null;
                results.Add(new StatementUploadResult(statement.StatementId, statement.Iban, account.BankAccount, command.CommandId, false, simulated.Errors, StatementHash(statement), preview));
                continue;
            }

            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), http.RequestAborted).ConfigureAwait(false);
            results.Add(new StatementUploadResult(statement.StatementId, statement.Iban, account.BankAccount, command.CommandId, result.Committed && result.Succeeded, result.Errors, StatementHash(statement)));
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

    private static IResult Unreadable(string why) =>
        ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(BankFileErrors.Unreadable, why, "file", "bank-file-readable"));

    /// <summary>
    /// The uploaded file's name as a short label (untrusted: kept for display only), with a U+0000 the sender put in it
    /// shown as U+FFFD, which the provenance can keep (#201).
    /// </summary>
    private static string? Label(string? fileName) =>
        string.IsNullOrWhiteSpace(fileName) ? null : ProvenanceText.WithoutNul(fileName.Length > 200 ? fileName[..200] : fileName);
}
