using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// The sales assistant module (spec <c>docs/specs/sales-assistant.md</c>, #582): sales accounts, settings, the stored
/// list of follow-ups and its feedback, the decision rule <c>follow-up.signals</c>, the activity read model and the
/// reads. Reads the states and events of Finance, Sales, CRM, Orders and Payments; no other module learns about it.
/// </summary>
public sealed class SalesAssistantModule : IHostedModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "sales-assistant";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(
            null,
            "Sales assistant",
            "Müügiabi",
            "Who to contact today and why: follow-ups from quotes, opportunities, ordering rhythm, turnover and key customers, with feedback by stated rules.",
            "Kellega täna ühendust võtta ja miks: järelkontaktid pakkumistest, müügivõimalustest, tellimisrütmist, käibest ja võtmeklientidest, tagasisidega kindlate reeglite järgi."));
        builder
            .Event<FollowUpOpened>()
            .Event<FollowUpRefreshed>()
            .Event<FollowUpResolved>()
            .Event<FollowUpCompleted>()
            .Event<FollowUpSnoozed>()
            .Event<FollowUpDismissed>()
            .Event<FollowUpReopened>()
            .Record<SalesAccountState>(SalesAssistantStreams.AccountCategory)
            .Record<FollowUpSettings>(SalesAssistantStreams.SettingsCategory)
            .Record<FollowUpRunState>(SalesAssistantStreams.RunCategory)
            .Record<FollowUpKeyState>(SalesAssistantStreams.KeyCategory)
            .Record<FollowUpFeedbackState>(SalesAssistantStreams.FeedbackCategory)
            .Record<OpenFollowUpsState>(SalesAssistantStreams.OpenCategory)
            .Projection<FollowUpState>(SalesAssistantStreams.FollowUpCategory, FollowUpFolds.Apply)
            .Handle<SetSalesAccount>(AccountHandlers.Set)
            .Handle<SetFollowUpSettings>(AccountHandlers.SetSettings)
            .Handle<RecordFollowUps>(RecordHandler.Record)
            .Handle<CompleteFollowUps>(FeedbackHandlers.Complete)
            .Handle<SnoozeFollowUps>(FeedbackHandlers.Snooze)
            .Handle<DismissFollowUp>(FeedbackHandlers.Dismiss)
            .Handle<ReopenFollowUp>(FeedbackHandlers.Reopen)
            .Validate(new AccountHandlers.RestoreGuard())
            .ReadModel<ActivityRow>(SalesAssistantReadNames.Activity, Activity.Version, Activity.Apply)
            .DecisionRule(
                FollowUpSlots.Signals,
                ModuleTexts.Of("Follow-up signals", "Järelkontaktide signaalid"),
                ModuleTexts.Of(
                    "Which reasons to contact a customer or a prospect a day gives, and their scores: quotes, opportunities, ordering rhythm, turnover, product groups, key customers and seasonal reminders. Facts are checked against the books; only the scores and the choice of signals are the provider's.",
                    "Milliseid põhjusi kliendi või huvilisega ühendust võtta päev annab ja nende skoorid: pakkumised, müügivõimalused, tellimisrütm, käive, tootegrupid, võtmekliendid ja hooajalised meeldetuletused. Faktid kontrollitakse raamatupidamise vastu; teenusepakkuja valib ainult skoorid ja signaalid."))
            .Query(QueryDefinition.For<FollowUpListRow>(SalesAssistantReadNames.FollowUpList, "follow-up", ListPageAsync))
            .Query(QueryDefinition.For<FollowUpHistoryRow>(SalesAssistantReadNames.FollowUpHistory, "follow-up", HistoryPageAsync))
            .Query(QueryDefinition.For<SalesAccountRow>(SalesAssistantReadNames.SalesAccountList, "customer", SalesAccountPageAsync))
            .Lookup(new LookupDefinition(SalesAssistantReadNames.TargetContact, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([]))
            {
                Filters = ["targetId"],
                FilteredSearch = FollowUpReads.TargetContactsAsync,
            })
            .ExtendRecord(
                "customer",
                related:
                [
                    new RelatedList("salesperson", SalesAssistantReadNames.SalesAccountList, "customerId", Labels("Salesperson", "Müügiesindaja")),
                    new RelatedList("follow-ups", SalesAssistantReadNames.FollowUpHistory, "targetId", Labels("Follow-ups", "Järelkontaktid")),
                ],
                actions:
                [
                    new RecordAction("sales-account.set", new Dictionary<string, string>(StringComparer.Ordinal) { ["customerId"] = "$self" }, Labels("Set salesperson", "Määra müügiesindaja")),
                ])
            .Endpoint(SalesAssistantEndpoints.Preview);
        foreach (var view in SalesAssistantViews.All)
        {
            builder.View(view);
        }
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        // The reads use the host's kernel; no services of their own.
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => routes.MapContract(SalesAssistantEndpoints.Preview, (Delegate)SalesAssistantEndpoints.PreviewAsync);

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static async Task<QueryPage> ListPageAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var reader = await SalesAssistantEndpoints.ReaderOfAsync(scope).ConfigureAwait(false);
        return Page(reader is null ? [] : await FollowUpReads.ListAsync(scope, reader, request.Filters, ct).ConfigureAwait(false), request);
    }

    private static async Task<QueryPage> HistoryPageAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var reader = await SalesAssistantEndpoints.ReaderOfAsync(scope).ConfigureAwait(false);
        return Page(reader is null ? [] : await FollowUpReads.HistoryAsync(scope, reader, request.Filters, ct).ConfigureAwait(false), request);
    }

    private static async Task<QueryPage> SalesAccountPageAsync(ReadScope scope, QueryRequest request, CancellationToken ct) =>
        Page(await FollowUpReads.SalesAccountsAsync(scope, request.Filters, ct).ConfigureAwait(false), request);

    /// <summary>A page of rows in their order; the cursor is the offset of the next row.</summary>
    private static QueryPage Page<TRow>(IReadOnlyList<TRow> rows, QueryRequest request)
        where TRow : class
    {
        var offset = int.TryParse(request.After, NumberStyles.None, CultureInfo.InvariantCulture, out var after) ? after : 0;
        var limit = Math.Clamp(request.Limit, 1, QueryDefinition.MaxLimit);
        var page = rows.Skip(offset).Take(limit).ToArray<object>();
        var next = offset + page.Length < rows.Count ? (offset + page.Length).ToString(CultureInfo.InvariantCulture) : null;
        return new QueryPage(page, next);
    }
}

/// <summary>The sales assistant's route (spec "Reads", <c>follow-up.preview</c>) and how a read learns its reader.</summary>
internal static class SalesAssistantEndpoints
{
    /// <summary>
    /// <c>POST /follow-ups/preview</c>: what <c>follow-up.record</c> would do for a day with the stored or unsaved
    /// settings. A member read, filtered like the list; writes nothing.
    /// </summary>
    public static readonly EndpointContract Preview = new(
        "POST",
        "/follow-ups/preview",
        "preview_follow_ups",
        "Preview follow-ups",
        "The signals follow-up.record would be given for a day (asOf, default today) with the stored settings or unsaved ones, each marked open, refresh or unchanged, and the open follow-ups it would resolve. Works while the sales assistant is off. Writes nothing. A salesperson sees only their own signals; follow-up.manage-all sees every one.",
        typeof(FollowUpPreviewRequest),
        typeof(FollowUpPreviewResult),
        "The signals and the follow-ups that would resolve.",
        [],
        [
            new EndpointRefusal(400, "The request is refused (follow-up.settings-invalid, follow-up.activity-not-ready, or a company decision rule's kernel.rule-provider-missing, kernel.rule-provider-failed, kernel.rule-result-invalid, kernel.rule-reads-exceeded)."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller has no membership ({AccessErrorCodes.NoMembership}) or no role in the company ({AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows})."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable})."),
        ])
    {
        // The CRM read of crm.write (#743 m1): a salesperson previews their own signals; follow-up.manage-all sees all.
        Operation = SalesAssistantReadNames.FollowUpPreview,
        AgentReadable = true,
    };

    /// <summary>Answers the route: the caller's read access, then the preview; a refusal is 400 as on <c>/queries/{name}</c>.</summary>
    public static async Task<IResult> PreviewAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        if (await ContractEndpoints.ReadScopeOfAsync(http, caller).ConfigureAwait(false) is not { } scope)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.ReadUnavailable, "Reading is not available on this server: no kernel is configured.", rule: "kernel-installed"));
        }

        FollowUpPreviewRequest? request;
        try
        {
            request = await http.Request.ReadFromJsonAsync<FollowUpPreviewRequest>(ContractJson.Options, http.RequestAborted).ConfigureAwait(false);
        }
        catch (System.Text.Json.JsonException)
        {
            request = null;
        }

        if (request is null)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                FollowUpErrors.SettingsInvalid, "The request body is not a follow-up preview request.", "body", "preview-request"));
        }

        var policy = http.RequestServices.GetRequiredService<ICommandAccessPolicy>();
        var reader = new FollowUpReader(PersonOf(caller), op => policy.PermitsOperation(caller, op), LanguageOf(http));
        try
        {
            return Results.Json(await FollowUpReads.PreviewAsync(scope, reader, request, http.RequestAborted).ConfigureAwait(false), ContractJson.Options);
        }
        catch (QueryRefusedException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, e.Error);
        }
    }

    /// <summary>
    /// The reader of a catalog query: in the host, the HTTP caller (an agent's on-behalf-of person, the session's
    /// permits and language). Anywhere else it fails closed (#743 M4): the read scope's reader with no permits, so only
    /// that person's own rows, and no rows without a reader. Null when the host's caller is refused (no rows).
    /// </summary>
    public static async Task<FollowUpReader?> ReaderOfAsync(ReadScope scope)
    {
        if (scope.Services?.GetService(typeof(IHttpContextAccessor)) is IHttpContextAccessor { HttpContext: { } http }
            && scope.Services.GetService(typeof(ICommandAccessPolicy)) is ICommandAccessPolicy policy)
        {
            var (caller, _) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
            return caller is null ? null : new FollowUpReader(PersonOf(caller), op => policy.PermitsOperation(caller, op), LanguageOf(http));
        }

        return new FollowUpReader(scope.Reader?.Id, static _ => false);
    }

    private static string PersonOf(Caller caller) => caller.OnBehalfOf ?? caller.Context.OnBehalfOf?.Id ?? caller.Context.Actor.Id;

    /// <summary><c>et</c> when the request's first language is <c>et</c>, else <c>en</c>.</summary>
    private static string LanguageOf(HttpContext http)
    {
        var accept = http.Request.Headers.AcceptLanguage.ToString();
        return accept.TrimStart().StartsWith("et", StringComparison.OrdinalIgnoreCase) ? "et" : "en";
    }
}
