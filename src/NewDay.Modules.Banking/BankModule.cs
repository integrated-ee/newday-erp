using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Banking;

/// <summary>
/// The bank module (spec docs/specs/slice-3/bank.md): company bank accounts, statement import into bank entries with
/// deterministic proposals, matching through the payment commands, and payment files to vendor accounts in effect.
/// Country-neutral: statement and payment file formats are <see cref="IBankStatementFormat"/> and
/// <see cref="IPaymentFileFormat"/> implementations a localization ships.
/// </summary>
public sealed class BankModule : IHostedModule, IInboundClassifierSource
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "bank";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Bank", "Pank", "Bank accounts, statements, reconciliation and payment files.", "Pangakontod, väljavõtted, sobitamine ja maksefailid."));
        builder.ExtensionPoint(new ExtensionPointDefinition("bank.file-format", ModuleTexts.Of("Bank statement and payment file formats", "Pangaväljavõtete ja maksefailide vormingud"), ModuleTexts.Of("The bank file formats read and written.", "Loetavad ja kirjutatavad pangafailide vormingud.")));
        builder
            // A bank statement entry may be named as a provenance source (spec provenance-and-activity-log section 1).
            .SourceKind(new SourceKindDefinition("bank-entry", BankEntryExistsAsync))
            .Event<BankStatementImported>()
            .Event<BankStatementVoided>()
            .Event<BankEntryImported>()
            .Event<BankEntryMatched>()
            .Event<BankEntryUnmatched>()
            .Event<BankEntryVoided>()
            .Event<PaymentFileCreated>()
            .Event<PaymentFileRegenerated>()
            .Event<PaymentFileSent>()
            .Event<PaymentFileCancelled>()
            .Event<BankImportProposed>()
            .Event<BankImportConfirmed>()
            .Event<BankImportRejected>()
            .Event<BankEntryPostedToAccount>()
            .Event<BankEntryPostingReversed>()
            .Event<BankEntryProposalRejected>()
            .Event<BankEntryProposed>()
            .Record<BankAccountState>(BankStreams.AccountCategory)
            .Record<BankPostingJournal>(BankStreams.PostingCategory)
            .Record<BankAccountIbanState>(BankStreams.AccountIbanCategory)
            .RecordProjection<BankAccountState, BankAccountGlState>(BankStreams.AccountGlCategory, BankStreams.AccountCategory, BankFolds.AccountGlKeys, BankFolds.AccountGl)
            .Projection<BankStatementState>(BankStreams.StatementCategory, BankFolds.Statement)
            .Projection<BankEntryState>(BankStreams.EntryCategory, BankFolds.Entry)
            .Projection<PaymentFileState>(BankStreams.PaymentFileCategory, BankFolds.PaymentFile)
            .Projection<BankImportProposalState>(BankStreams.ImportProposalCategory, BankImportHandlers.Fold)
            .SyncProjection<BankStatementImported, BankStatementHashIndex>(BankStreams.StatementHashCategory, BankFolds.StatementHashKey, BankFolds.StatementHash)
            .SyncProjection<BankEntryImported, BankEntryReferenceIndex>(BankStreams.EntryReferenceCategory, BankFolds.EntryReferenceKey, BankFolds.EntryReference)
            .SyncProjection<BankEntryMatched, BankPaymentEntryIndex>(BankStreams.PaymentEntryCategory, BankFolds.PaymentEntryKey, BankFolds.PaymentEntry)
            .SyncProjection<PaymentFileCreated, PaymentFileDayIndex>(BankStreams.PaymentFileDayCategory, BankFolds.PaymentFileDayKey, BankFolds.PaymentFileDay)
            .SyncProjection<OpenItemOpened, VendorInvoiceIndex>(BankStreams.VendorInvoiceCategory, BankFolds.VendorInvoiceKey, BankFolds.VendorInvoice)
            .SyncProjection<BankEntryImported, BankEntryMonthIndex>(BankStreams.EntryMonthCategory, BankFolds.EntryMonthKey, BankFolds.EntryMonth)
            .SyncProjection<BankStatementImported, BankAccountStatementsIndex>(BankStreams.AccountStatementsCategory, BankFolds.AccountStatementsKey, BankFolds.AccountStatements)
            .SyncProjection<BankUnclearedState>(BankAccountFigures.UnclearedCategory, BankAccountFigures.EntryEvents, BankAccountFigures.UnclearedKey, BankAccountFigures.Uncleared)

            // The open entries the period-close warning reads (#773), counted per bank account and booking date (#867); one row per company.
            .SyncProjection<BankOpenCountsRow>(BankOpenEntries.Category, BankOpenEntries.Events, BankOpenEntries.Key, BankOpenEntries.Fold)
            .SyncProjection<CustomerPostingGroupCreated, BankSetupCodes>(BankStreams.CustomerGroupCodesCategory, (s, _) => BankFolds.SetupCodesKey(s), (row, e) => BankFolds.SetupCodes(row, e.Code))
            .SyncProjection<VendorPostingGroupCreated, BankSetupCodes>(BankStreams.VendorGroupCodesCategory, (s, _) => BankFolds.SetupCodesKey(s), (row, e) => BankFolds.SetupCodes(row, e.Code))
            .SyncProjection<TaxCategoryCreated, BankSetupCodes>(BankStreams.TaxCategoryCodesCategory, (s, _) => BankFolds.SetupCodesKey(s), (row, e) => BankFolds.SetupCodes(row, e.Code))
            .Handle<CreateBankAccount>(BankAccountHandlers.Create)
            .Handle<UpdateBankAccount>(BankAccountHandlers.Update)
            .Validate(new BankAccountHandlers.GenericRestoreGuard())
            .Provide(CompanyBankAccounts.Slot, new BankAccountHandlers.CompanyBankAccountProvider())
            .Handle<ImportBankStatement>(BankStatementHandlers.Import)
            .Handle<VoidBankStatement>(BankStatementHandlers.Void)
            .Handle<MatchBankEntryToPayment>(BankMatching.Match)
            .Handle<UnmatchBankEntry>(BankMatching.Unmatch)
            .Handle<PostBankEntryToAccount>(BankPostingHandlers.Post)
            .Handle<ReverseBankEntryPosting>(BankPostingHandlers.Reverse)
            .Handle<RejectBankEntryProposal>(BankPostingHandlers.RejectProposal)
            .Handle<ProposeBankEntryMatch>(BankEntryProposing.Propose)

            // The bank match proposal (docs/specs/bank-entry-rules.md, ADR 0041): asked by the import for each open entry.
            .DecisionRule(
                BankSlots.EntryProposal,
                ModuleTexts.Of("Bank match proposal", "Pangakande sobitamise ettepanek"),
                ModuleTexts.Of(
                    "The match proposed for an imported bank entry. Built-in: for money in, the structured reference, then a valid reference in the remittance text; for money out, the end-to-end id, then the vendor's IBAN.",
                    "Imporditud pangakandele pakutav sobitus. Sisseehitatud reegel: laekumisel viitenumber, seejärel selgituses olev kehtiv viide; väljamaksel maksetunnus (end-to-end id), seejärel hankija IBAN."))
            .Provide(PeriodSlots.CloseBlockers, new BankCloseWarnings())
            .Validate<RecordReceivedPayment>(Matching)
            .Validate<RecordMadePayment>(Matching)
            .Contribute<RecordReceivedPayment>(Matching)
            .Contribute<RecordMadePayment>(Matching)
            .Validate<RecordVendorRefund>(Matching)
            .Validate<RecordCustomerRefund>(Matching)
            .Contribute<RecordVendorRefund>(Matching)
            .Contribute<RecordCustomerRefund>(Matching)
            .Contribute(new BankMatching.ReversedPayment())
            .Handle<CreatePaymentFile>(PaymentFileHandlers.Create)
            .Handle<RegeneratePaymentFile>(PaymentFileHandlers.Regenerate)
            .Handle<MarkPaymentFileSent>(PaymentFileHandlers.MarkSent)
            .Handle<CancelPaymentFile>(PaymentFileHandlers.Cancel)
            .Handle<ProposeBankImport>(BankImportHandlers.Propose)
            .Handle<ConfirmBankImport>(BankImportHandlers.Confirm)
            .Handle<RejectBankImport>(BankImportHandlers.Reject);
        BankImportHandlers.Register(builder);
        BankReads.Register(builder);

        // The statement upload and the payment file download, declared once (spec mcp-parity decisions 5 and 6): the MCP
        // tools upload_bank_statement and download_payment_file.
        foreach (var endpoint in BankRoutes.All)
        {
            builder.Endpoint(endpoint);
        }
    }

    private static readonly BankMatching.RecordedPayment Matching = new();

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        BankServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        BankServer.MapRoutes(routes);
    }

    /// <summary>
    /// One inbox classifier per installed statement format (kind <c>bank-statement</c>, spec inbound channels IN40, IN45):
    /// a file is a statement when the format claims it by its root and then reads it. Only the structure decides;
    /// nothing is imported (open question 4).
    /// </summary>
    /// <param name="installed">The installed modules, which bring the formats.</param>
    public IReadOnlyList<IInboundClassifier> InboundClassifiers(IReadOnlyList<IModule> installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        return [.. installed.OfType<IBankFileFormats>().SelectMany(f => f.StatementFormats).Select(f => (IInboundClassifier)new StatementClassifier(f))];
    }

    private sealed class StatementClassifier(IBankStatementFormat format) : IInboundClassifier
    {
        public InboundClassification? Classify(ReadOnlySpan<byte> content)
        {
            if (!format.Recognizes(content))
            {
                return null;
            }

            // Up to 5 MiB the file is read to see it is a statement; a larger one is classified by its root alone and
            // read only when someone imports it (spec inbound channels IN56): classification is a structural guess.
            return content.Length > InboxLimits.MaxStatementParseBytes || format.Read(content.ToArray()) is { Succeeded: true, Statements.Count: > 0 }
                ? new InboundClassification(InboundKinds.BankStatement, format.Code)
                : null;
        }
    }

    /// <summary>True when the scope's company has the bank statement entry with this id.</summary>
    private static async Task<bool> BankEntryExistsAsync(ReadScope scope, string id, CancellationToken cancellationToken) =>
        Guid.TryParse(id, out var entryId)
        && await scope.State.GetStateAsync(scope.Tenant, BankStreams.Entry(scope.Company, entryId), cancellationToken).ConfigureAwait(false) is not null;
}
