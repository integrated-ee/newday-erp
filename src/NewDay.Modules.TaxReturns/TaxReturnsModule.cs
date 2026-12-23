using System.Globalization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// The tax returns module (spec <c>docs/specs/slice-3/tax-returns.md</c>): returns as projections over the tax lines of
/// posted sales and purchase documents, tax periods with open / filed / amended states, amended returns by difference,
/// and the extension points through which localizations supply return definitions, formats and filing channels.
/// Country-neutral.
/// <para>
/// It registers the period projection, the handlers of <c>vat.file-return</c>, <c>vat.amend-return</c> and
/// <c>vat.record-filing-result</c>, the pending settlement reversals and their reactor on opened, reopened and soft-closed
/// accounting periods (<c>vat.post-settlement-reversal</c>, spec durable-filing-answer), the tax-line rows a filing reads (one synchronous projection per document kind,
/// keyed by company and month, ADR 0018), the <c>vat.amendment-due</c> contributors on the four posting commands, the
/// period-status provider, the record read <see cref="TaxReturnReadNames.Period"/>, the VAT returns page view, the tax
/// period routes and the VAT reconciliation over a range of periods (<see cref="TaxReturnReader"/>, specs vat-returns-web and
/// standard-reports section 5; <see cref="TaxReturnReadOptions"/>). The I/O of electronic channels runs in
/// <see cref="TaxFilingWorker"/>, never in a handler.
/// </para>
/// </summary>
public sealed class TaxReturnsModule : IHostedModule
{
    /// <summary>The id of the VAT returns page view; a localization adds its own names for it with <see cref="IModuleBuilder.ViewKeywords"/>.</summary>
    public const string VatReturnsViewId = "tax-returns.vat-returns";

    /// <summary>
    /// The VAT returns page in the navigation (spec vat-returns-web VR40): a page view in the Finance section, after
    /// Reports, for people who may read reports. Its keywords are country-neutral; a localization adds its returns' names.
    /// </summary>
    internal const string VatReturnsView = """
        {
          "id": "tax-returns.vat-returns",
          "version": 1,
          "kind": "page",
          "title": { "en": "VAT returns", "et": "Käibemaksudeklaratsioonid" },
          "page": "vat-returns",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 45,
          "scope": "reporting.read",
          "keywords": {
            "en": ["vat", "vat return", "tax return"],
            "et": ["käibemaks", "käibedeklaratsioon", "maksudeklaratsioon"]
          }
        }
        """;

    private static readonly TaxReturnHandlers.PendingReversalReactor PendingReversals = new();

    private readonly TaxReturnReadOptions _options;

    /// <summary>The module with the default read options.</summary>
    public TaxReturnsModule()
        : this(new TaxReturnReadOptions())
    {
    }

    /// <summary>The module with the given read options (a test host lowers the ledger scan's cap).</summary>
    /// <param name="options">The read options.</param>
    public TaxReturnsModule(TaxReturnReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <inheritdoc />
    public string Name => "tax-returns";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Tax returns", "Maksudeklaratsioonid", "Tax periods, VAT returns and their filing, through the returns and channels localizations provide.", "Maksuperioodid, käibedeklaratsioonid ja nende esitamine lokaliseeringute pakutavate deklaratsioonide ja kanalite kaudu."));
        builder.ExtensionPoint(new ExtensionPointDefinition("tax-returns.vat-return", ModuleTexts.Of("VAT return", "Käibedeklaratsioon"), ModuleTexts.Of("The VAT return a company files, with its annexes.", "Ettevõtte käibedeklaratsioon koos lisadega.")));
        builder.ExtensionPoint(new ExtensionPointDefinition("tax-returns.filing-channel", ModuleTexts.Of("Tax return filing", "Deklaratsioonide esitamine"), ModuleTexts.Of("How returns reach the tax authority.", "Kuidas deklaratsioonid maksuhaldurini jõuavad.")));
        foreach (var endpoint in TaxPeriodRoutes.All)
        {
            builder.Endpoint(endpoint);
        }

        builder
            .Event<TaxReturnFiled>()
            .Event<TaxReturnAmended>()
            .Event<TaxFilingResultRecorded>()
            .Event<TaxReturnAmendmentDue>()
            .Event<TaxReturnAmendmentNotNeeded>()
            .Event<TaxReturnSettled>()
            .Event<TaxSettlementReversed>()
            .Event<TaxSettlementReversalPending>()
            .Event<TaxFirstPeriodSet>()
            .Projection<TaxPeriodState>(TaxReturnStreams.PeriodCategory, TaxReturnFolds.ApplyPeriod)
            .Projection<TaxReturnStartState>(TaxReturnStreams.StartCategory, TaxReturnStartHandlers.Apply)
            .SyncProjection<TaxLateLinesRow>(TaxReturnStreams.LateLinesCategory, TaxLateLines.EventTypes, TaxLateLines.Key, TaxLateLines.Apply)
            .SyncProjection<TaxFiledPeriods>(TaxReturnStreams.FiledCategory, TaxFiledPeriodsRow.Events, TaxFiledPeriodsRow.Key, TaxFiledPeriodsRow.Apply)
            .SyncProjection<TaxPendingReversals>(
                TaxReturnStreams.PendingReversalsCategory,
                [typeof(TaxSettlementReversalPending), typeof(TaxSettlementReversed)],
                TaxReturnFolds.PendingReversalsKey,
                TaxReturnFolds.ApplyPendingReversals)
            .SyncProjectionByKeys<SalesInvoicePosted, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[0], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .SyncProjectionByKeys<SalesCreditMemoPosted, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[1], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .SyncProjectionByKeys<PurchaseInvoicePosted, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[2], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .SyncProjectionByKeys<PurchaseCreditMemoPosted, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[3], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .SyncProjectionByKeys<BankEntryPostedToAccount, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[4], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .SyncProjectionByKeys<BankEntryPostingReversed, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[5], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .SyncProjectionByKeys<SalesCreditMemoReversed, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[6], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .SyncProjectionByKeys<PurchaseCreditMemoReversed, TaxReturnLineRow>(
                TaxReturnStreams.LineCategories[7], TaxReturnFolds.LineKeys, (key, row, e) => TaxReturnFolds.ApplyLines(key, row, e))
            .Handle<FileTaxReturn>(TaxReturnHandlers.File)
            .Handle<AmendTaxReturn>(TaxReturnHandlers.Amend)
            .Handle<RecordTaxFilingResult>(TaxReturnHandlers.RecordResult)
            .Handle<PostTaxSettlementReversal>(TaxReturnHandlers.PostReversal)
            .Handle<SetTaxFirstPeriod>(TaxReturnStartHandlers.Set)
            .React<PeriodOpened>(PendingReversals)
            .React<PeriodReopened>(PendingReversals)
            .React<PeriodSoftClosed>(PendingReversals)
            .Contribute(new AmendmentDueContributor<PostSalesInvoice>())
            .Contribute(new AmendmentDueContributor<PostSalesCreditMemo>())
            .Contribute(new AmendmentDueContributor<PostPurchaseInvoice>())
            .Contribute(new AmendmentDueContributor<PostPurchaseCreditMemo>())
            .Contribute(new AmendmentDueContributor<PostStandaloneSalesCreditMemo>())
            .Contribute(new AmendmentDueContributor<PostStandalonePurchaseCreditMemo>())
            .Contribute(new AmendmentDueContributor<ReverseSalesCreditMemo>())
            .Contribute(new AmendmentDueContributor<ReversePurchaseCreditMemo>())
            .Contribute(new AmendmentDueContributor<PostBankEntryToAccount>())
            .Contribute(new AmendmentDueContributor<ReverseBankEntryPosting>())
            .Contribute(new FirstPeriodOnCompanyCreate())
            .Validate(new CompanyCountryRules())
            .Contribute(new CompanyCountryRules())
            .Contribute(new InternalCorrectionAmendmentDueContributor<MarkSalesInternalCorrection>())
            .Contribute(new InternalCorrectionAmendmentDueContributor<UnmarkSalesInternalCorrection>())
            .Contribute(new InternalCorrectionAmendmentDueContributor<MarkPurchaseInternalCorrection>())
            .Contribute(new InternalCorrectionAmendmentDueContributor<UnmarkPurchaseInternalCorrection>())
            .Provide(TaxReturnSlots.PeriodStatus, new PeriodStatusProvider())
            .Provide(TaxReturnSlots.FirstPeriodChanges, new FirstPeriodChangesProvider())
            .Provide(PeriodSlots.CloseBlockers, new TaxReturnCloseBlockers())
            .View(VatReturnsView)
            .RecordRead(RecordReadDefinition.For<TaxPeriodView>(TaxReturnReadNames.Period, TaxReturnStreams.PeriodCategory, ReadPeriodAsync) with
            {
                TitleField = "id",
                StatusField = "status",
                History = true,
            })
            // A hybrid probe (#745, review M2), the one record type whose probe may run its read: a return whose first period
            // was recorded is located from its state row; a return the company's localization defines but nobody changed (a
            // company created before first periods were recorded) has no row, so the probe falls back to the full read, which
            // asks committed reads and the definitions slot. A read that fails for its own reason means "not located".
            .RecordRead((RecordReadDefinition.For<TaxReturnStartView>(TaxReturnReadNames.Start, TaxReturnStreams.StartCategory, ReadStartAsync) with
            {
                TitleField = "id",
                History = true,
            }).LocatedByRead(RecordReadDefinition.LocateRows((scope, id) => IsReturnCode(id) ? [TaxReturnStreams.Start(scope.Company, id)] : [])));
    }

    /// <summary>True when <paramref name="id"/> is a return code: 1 to 20 of <c>A-Z</c>, <c>0-9</c> and '-'.</summary>
    private static bool IsReturnCode(string? id) =>
        id is { Length: >= 1 and <= 20 } && id.All(ch => ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-');

    /// <summary>
    /// The first period record <c>{returnCode}</c> of the scope's company (spec vat-returns-history decision 13): the
    /// effective first period, where it comes from and every recorded change; null for a code that is no return's.
    /// </summary>
    private static async Task<RecordSnapshot?> ReadStartAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!IsReturnCode(id))
        {
            return null;
        }

        var committed = scope.Committed
            ?? scope.State as ICommittedReads
            ?? scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads
            ?? throw new InvalidOperationException($"Record {TaxReturnReadNames.Start} needs committed reads (ReadScope.Committed); the host did not provide them.");
        var company = scope.Company;
        var start = await committed.ReadCommittedAsync(
            new CommandContext(scope.Tenant, company, new Actor("tax-returns.read", ActorKind.System)),
            reads => TaxReturnStarts.Resolve(reads, company, id),
            cancellationToken).ConfigureAwait(false);
        if (start.Set is null)
        {
            return null;
        }

        var stream = TaxReturnStreams.Start(company, id);
        var row = await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(stream, row?.Version ?? 0, new TaxReturnStartView(id, id, start.FirstPeriod, start.Source, start.Changes));
    }

    /// <summary>The tax period record <c>{returnCode}:{yyyy-MM-dd}</c> of the scope's company; null when the period has no filing.</summary>
    private static async Task<RecordSnapshot?> ReadPeriodAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var colon = id.LastIndexOf(':');
        if (colon <= 0
            || !DateOnly.TryParseExact(id[(colon + 1)..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || id[..colon] is not { Length: >= 1 and <= 20 } code
            || !code.All(ch => ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-'))
        {
            return null;
        }

        var stream = TaxReturnStreams.Period(scope.Company, code, start);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: TaxPeriodState state } row)
        {
            return null;
        }

        return new RecordSnapshot(stream, row.Version, new TaxPeriodView(
            string.Create(CultureInfo.InvariantCulture, $"{state.ReturnCode}:{state.Start:yyyy-MM-dd}"),
            state.ReturnCode,
            state.Start,
            state.End,
            state.Status,
            [.. state.Filings.Select(f => new TaxFilingView(f.FilingNo, f.Kind, f.Channel, f.Status, f.Reference, f.File))],
            TaxReturnFolds.Counting(state)?.Return.Boxes ?? [],
            state.LateDocuments));
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        services.AddSingleton(_options);
        services.AddSingleton<VatReconciliationSlots>();
        TaxFilingServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        TaxPeriodRoutes.Map(routes);
    }
}

/// <summary>The names of the module's reads.</summary>
public static partial class TaxReturnReadNames
{
    /// <summary>The tax period record (<c>GET /records/tax-period/{returnCode}:{yyyy-MM-dd}</c>), spec K64.</summary>
    public const string Period = "tax-period";
}

/// <summary>One filing as the tax period record shows it.</summary>
/// <param name="FilingNo">The number in the period.</param>
/// <param name="Kind">Original or amendment.</param>
/// <param name="Channel">The channel code.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Reference">The authority's reference, or null.</param>
/// <param name="File">The exact file filed (to download).</param>
public sealed record TaxFilingView(
    [Label("en", "Filing no."), Label("et", "Esitamise nr")] int FilingNo,
    [Label("en", "Kind"), Label("et", "Liik")] TaxFilingKind Kind,
    [Label("en", "Channel"), Label("et", "Esitamise viis")] string Channel,
    [Label("en", "Status"), Label("et", "Olek")] TaxFilingStatus Status,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference,
    [Label("en", "File"), Label("et", "Fail")] TaxReturnFile File);

/// <summary>The tax period record (spec K64).</summary>
/// <param name="Id">The record id, <c>{returnCode}:{yyyy-MM-dd}</c>.</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="Status">Open, filed or amended.</param>
/// <param name="Filings">Every filing, in order.</param>
/// <param name="Boxes">The boxes of the last counting filing; empty when open.</param>
/// <param name="LateDocuments">Documents posted into the period after its last counting filing.</param>
[Label("en", "Tax return"), Label("et", "Maksudeklaratsioon")]
public sealed record TaxPeriodView(
    [Label("en", "Id"), Label("et", "Id")] string Id,
    [Label("en", "Return"), Label("et", "Deklaratsioon")] string ReturnCode,
    [Label("en", "Start"), Label("et", "Algus")] DateOnly Start,
    [Label("en", "End"), Label("et", "Lõpp")] DateOnly End,
    [Label("en", "Status"), Label("et", "Olek")] TaxPeriodStatus Status,
    [Label("en", "Filings"), Label("et", "Esitamised")] IReadOnlyList<TaxFilingView> Filings,
    [Label("en", "Boxes"), Label("et", "Lahtrid")] IReadOnlyList<TaxReturnBoxValue> Boxes,
    [Label("en", "Late documents"), Label("et", "Hilinenud dokumendid")] IReadOnlyList<TaxDocumentRef> LateDocuments);

/// <summary>
/// Submits filings through electronic channels and records their answers (spec K35–K43, K55, durable-filing-answer §2).
/// Reacts to committed <c>vat.return-filed</c> and <c>vat.return-amended</c> events whose channel is electronic; ignores
/// manual filings, filings that are no longer pending (a redelivered event submits nothing again) and any other event.
/// Before it submits, it asks the channel whether the authority already knows the submission
/// (<see cref="ITaxFilingChannel.FindAsync"/>) and records that answer instead, so a restart after the authority answered
/// never submits twice; when the submission throws it asks again, so an answer lost on the way back is recorded as the
/// authority gave it. Runs <c>vat.record-filing-result</c> as <see cref="Actor"/> with <see cref="ResultCommandId"/>, so a
/// retried record is a duplicate. No implementation of the channel records <c>failed</c> with problem
/// <c>channel-unavailable</c>. Only a submission the channel knows never reached the authority
/// (<see cref="TaxFilingDelivery.NotReceived"/>) records <c>failed</c> with <c>channel-error</c>. Whenever the authority
/// may have the submission but cannot say what it answered (the query fails, the authority is still processing it, or a
/// submission failed with an unknown delivery) the worker defers: it throws <see cref="TaxFilingDeferredException"/>,
/// nothing is submitted again or recorded, the filing stays pending and the event is delivered again. The worker keeps
/// nothing in memory between deliveries.
/// </summary>
public sealed class TaxFilingWorker
{
    private readonly IKernel _kernel;
    private readonly IStateStore _state;
    private readonly Dictionary<string, ITaxFilingChannel> _channels;
    private readonly TenantId _tenant;

    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">Committed state, to see whether a filing is still pending.</param>
    /// <param name="channels">The channel implementations the server registered.</param>
    /// <param name="tenant">The tenant whose events it handles.</param>
    public TaxFilingWorker(IKernel kernel, IStateStore state, IReadOnlyList<ITaxFilingChannel> channels, TenantId tenant)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(channels);
        _kernel = kernel;
        _state = state;
        _tenant = tenant;
        _channels = new Dictionary<string, ITaxFilingChannel>(StringComparer.Ordinal);
        foreach (var channel in channels)
        {
            _channels.TryAdd(channel.Code, channel);
        }
    }

    /// <summary>The system actor that records channel answers.</summary>
    public static Actor Actor { get; } = new("tax-returns.filing", ActorKind.System);

    /// <summary>
    /// Asked before the channel is asked about a filing and again before a filing is submitted; what it throws ends the work as
    /// it is, and the filing stays pending. Never asked once a filing was handed over, until its answer is recorded. A host that
    /// runs the worker under a lease asks here whether it still has the lease (#906). Null asks nothing.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeStep { get; init; }

    /// <summary>The id of the <c>vat.record-filing-result</c> command for a filing event: derived from the tenant and the event's stream and version.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="trigger">The committed filing event.</param>
    public static Guid ResultCommandId(TenantId tenant, RecordedEvent trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return DerivedIds.For(tenant, "tax-filing-result", trigger.Stream.ToString(), trigger.Version.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Handles one committed event.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome recorded, or null when the event needs nothing (not a filing, a manual one, or one already answered).</returns>
    public async Task<TaxFilingOutcome?> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        var filed = recorded.Event switch
        {
            TaxReturnFiled f => new Filed(f.ReturnCode, f.PeriodStart, f.FilingNo, TaxFilingKind.Original, f.Channel, f.Filer, f.File),
            TaxReturnAmended a => new Filed(a.ReturnCode, a.PeriodStart, a.FilingNo, TaxFilingKind.Amendment, a.Channel, a.Filer, a.File),
            _ => null,
        };
        if (filed is null)
        {
            return null;
        }

        // A manual filing never waits for an answer; a filing already answered was handled (a redelivered event).
        var row = await _state.GetStateAsync(_tenant, recorded.Stream, cancellationToken).ConfigureAwait(false);
        if ((row?.State as TaxPeriodState)?.Filings.FirstOrDefault(f => f.FilingNo == filed.FilingNo) is not { Status: TaxFilingStatus.Pending })
        {
            return null;
        }

        var company = TaxReturnStreams.CompanyOf(recorded.Stream);
        var receipt = await AnswerAsync(
            _channels.GetValueOrDefault(filed.Channel),
            new TaxFilingSubmission(_tenant, company, filed.ReturnCode, filed.PeriodStart, filed.FilingNo, filed.Kind, filed.Filer, filed.File),
            cancellationToken).ConfigureAwait(false);

        // The answer always commits (spec durable-filing-answer DF1): a void filing whose settlement has no open date to
        // be reversed on records the reversal as pending.
        var result = await _kernel.ExecuteAsync(
            new CommandContext(_tenant, company, Actor),
            new RecordTaxFilingResult(ResultCommandId(_tenant, recorded), filed.ReturnCode, filed.PeriodStart, filed.FilingNo, receipt.Outcome, receipt.Reference, receipt.Problems),
            cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result); // the answer is recorded on the redelivery (period-close decision 18)
        return result.Succeeded ? receipt.Outcome : null;
    }

    /// <summary>
    /// The authority's answer to the submission (spec durable-filing-answer, the channel side): the one it already gave
    /// when it knows the submission; otherwise the answer to submitting it now. A submission that fails is followed by a
    /// second query: an answer lost on the way back is recovered. Only a submission the channel knows did not reach the
    /// authority (<see cref="TaxFilingDelivery.NotReceived"/>) becomes failed with <c>channel-error</c>; whenever the
    /// authority may have the submission but cannot say what it answered, the delivery is deferred
    /// (<see cref="TaxFilingDeferredException"/>).
    /// </summary>
    private async Task<TaxFilingReceipt> AnswerAsync(ITaxFilingChannel? channel, TaxFilingSubmission submission, CancellationToken cancellationToken)
    {
        await MayGoOnAsync(cancellationToken).ConfigureAwait(false);
        if (channel is null)
        {
            return new TaxFilingReceipt(TaxFilingOutcome.Failed, null, ["channel-unavailable"]);
        }

        var before = await AskAsync(channel, submission, cancellationToken).ConfigureAwait(false)
            ?? throw Deferred(submission, TaxFilingDeferral.QueryFailed, null);
        switch (before.State)
        {
            case TaxFilingLookupState.Answered:
                return Normalized(before.Receipt!);
            case TaxFilingLookupState.InProgress:
                throw Deferred(submission, TaxFilingDeferral.InProgress, null);
        }

        await MayGoOnAsync(cancellationToken).ConfigureAwait(false);
        TaxFilingDelivery delivery;
        Exception failure;
        try
        {
            return Normalized(await channel.SubmitAsync(submission, cancellationToken).ConfigureAwait(false));
        }
        catch (TaxFilingSubmissionException e) when (!cancellationToken.IsCancellationRequested)
        {
            (delivery, failure) = (e.Delivery, e);
        }
#pragma warning disable CA1031 // Any other failure of the channel's I/O counts as an unknown delivery.
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            (delivery, failure) = (TaxFilingDelivery.Unknown, e);
        }

        var after = await AskAsync(channel, submission, cancellationToken).ConfigureAwait(false);
        if (after is { State: TaxFilingLookupState.Answered, Receipt: { } receipt })
        {
            return Normalized(receipt);
        }

        if (after is { State: TaxFilingLookupState.InProgress })
        {
            throw Deferred(submission, TaxFilingDeferral.InProgress, failure);
        }

        // Unknown, or the query failed: only a definite non-delivery may become a recorded failure.
        return delivery == TaxFilingDelivery.NotReceived
            ? new TaxFilingReceipt(TaxFilingOutcome.Failed, null, ["channel-error"])
            : throw Deferred(submission, TaxFilingDeferral.UnknownDelivery, failure);
    }

    private Task MayGoOnAsync(CancellationToken cancellationToken) => BeforeStep?.Invoke(cancellationToken) ?? Task.CompletedTask;

    /// <summary>The channel's lookup, or null when the query failed (the authority cannot be asked).</summary>
    private static async Task<TaxFilingLookup?> AskAsync(ITaxFilingChannel channel, TaxFilingSubmission submission, CancellationToken cancellationToken)
    {
        try
        {
            var lookup = await channel.FindAsync(submission, cancellationToken).ConfigureAwait(false);

            // No lookup, or an answer without its receipt, says nothing certain: treated like a failed query.
            return lookup is null || (lookup.State == TaxFilingLookupState.Answered && lookup.Receipt is null) ? null : lookup;
        }
#pragma warning disable CA1031 // A query that fails means the authority cannot be asked: the caller decides.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private static TaxFilingDeferredException Deferred(TaxFilingSubmission submission, TaxFilingDeferral reason, Exception? cause)
    {
        var why = reason switch
        {
            TaxFilingDeferral.InProgress => "the authority has not answered it yet",
            TaxFilingDeferral.UnknownDelivery => "its submission failed and the authority cannot say whether it received it",
            _ => "the authority cannot be asked about it",
        };
        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"Filing {submission.FilingNo} of {submission.ReturnCode} {submission.PeriodStart:yyyy-MM-dd} stays pending: {why}; the event is delivered again later.");
        return new TaxFilingDeferredException(message, submission, reason, cause);
    }

    private static TaxFilingReceipt Normalized(TaxFilingReceipt receipt) => receipt with { Problems = receipt.Problems ?? [] };

    private sealed record Filed(string ReturnCode, DateOnly PeriodStart, int FilingNo, TaxFilingKind Kind, string Channel, TaxReturnFiler Filer, TaxReturnFile File);
}
