using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests.Toy;

/// <summary>A kind of toy ledger read (spec generated-module-routes GR1, GR4): kebab-case on the wire.</summary>
public enum ToyLedgerKind
{
    /// <summary>Opening balances.</summary>
    Opening,

    /// <summary>Closing balances.</summary>
    ClosingBalance,
}

/// <summary>The query parameters of <c>GET /toy/ledger/{account}</c> (spec GR1).</summary>
/// <param name="From">The first day; required.</param>
/// <param name="To">The last day; optional.</param>
/// <param name="KnownAt">The instant to read as of; optional.</param>
/// <param name="Dimension">Repeatable <c>CODE:VALUE</c> filters; optional.</param>
/// <param name="Limit">The most lines; optional.</param>
/// <param name="Kind">What to read; optional.</param>
public sealed record ToyLedgerQuery(
    DateOnly From,
    DateOnly? To,
    DateTimeOffset? KnownAt,
    [Hint("en", ToyLedgerQuery.DimensionHint)] IReadOnlyList<string>? Dimension,
    int? Limit,
    ToyLedgerKind? Kind)
{
    /// <summary>The hint on <see cref="Dimension"/> (spec GR35).</summary>
    public const string DimensionHint = "Dimension filters as CODE:VALUE, repeatable.";
}

/// <summary>A toy ledger line (spec GR2).</summary>
/// <param name="Account">The account.</param>
/// <param name="Amount">The amount.</param>
/// <param name="PostingDate">The posting date.</param>
public sealed record ToyLedgerLine(string Account, decimal Amount, DateOnly PostingDate);

/// <summary>The answer of the toy ledger reads.</summary>
/// <param name="Account">The account read.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Echo">What the handler received, normalised, so a test sees how the arguments reached it.</param>
public sealed record ToyLedgerPage(string Account, IReadOnlyList<ToyLedgerLine> Lines, string Echo);

/// <summary>The body of <c>POST /toy/ledger/explain</c> (spec GR7).</summary>
/// <param name="Line">The line to explain.</param>
/// <param name="MaxLines">The most lines; optional.</param>
public sealed record ToyExplainRequest(ToyLedgerLine Line, int? MaxLines);

/// <summary>The body of <c>POST /toy/ledger/preview</c> (not agent-readable).</summary>
/// <param name="Line">The line to preview.</param>
/// <param name="MaxLines">The most lines; optional.</param>
public sealed record ToyPreviewRequest(ToyLedgerLine Line, int? MaxLines);

/// <summary>The toy ledger route declarations (spec docs/specs/generated-module-routes.md sections 1–3).</summary>
public static class ToyLedgerEndpoints
{
    public const string Operation = "toy.read";

    public const string LedgerPath = "/toy/ledger/{account}";

    public const string AccountsPath = "/toy/ledger-accounts";

    public const string ExplainPath = "/toy/ledger/explain";

    public const string PreviewPath = "/toy/ledger/preview";

    private static readonly EndpointRefusal[] Refusals =
        [new EndpointRefusal(400, "Bad input (contract.invalid-payload)."), new EndpointRefusal(403, "Not permitted (toy.operation-refused).")];

    /// <summary><c>GET /toy/ledger/{account}</c>, agent-readable, with a query record.</summary>
    public static EndpointContract Ledger(string? operation = Operation, bool agentReadable = true) =>
        new("GET", LedgerPath, "get_toy_ledger", "Toy ledger", "Reads a toy account's ledger lines.", null, typeof(ToyLedgerPage), "The lines.",
            [new EndpointParameter("account", typeof(string), "The account.")], Refusals)
        {
            Query = typeof(ToyLedgerQuery),
            Operation = operation,
            AgentReadable = agentReadable,
        };

    /// <summary><c>GET /toy/ledger-accounts</c>, agent-readable, answering a list.</summary>
    public static EndpointContract Accounts() =>
        new("GET", AccountsPath, "list_toy_accounts", "Toy accounts", "Lists the toy accounts with their balances.", null, typeof(IReadOnlyList<ToyLedgerLine>), "The accounts.", [], Refusals)
        {
            Operation = Operation,
            AgentReadable = true,
        };

    /// <summary><c>POST /toy/ledger/explain</c>, agent-readable, with a body.</summary>
    public static EndpointContract Explain() =>
        new("POST", ExplainPath, "explain_toy_line", "Explain a toy line", "Explains one toy ledger line.", typeof(ToyExplainRequest), typeof(ToyLedgerPage), "The explanation.", [], Refusals)
        {
            Operation = Operation,
            AgentReadable = true,
        };

    /// <summary><c>POST /toy/ledger/preview</c>: read-only but not for agents.</summary>
    public static EndpointContract Preview() =>
        new("POST", PreviewPath, "preview_toy_ledger", "Preview a toy ledger", "Previews a toy ledger from an unsaved line.", typeof(ToyPreviewRequest), typeof(ToyLedgerPage), "The preview.", [], Refusals)
        {
            Operation = Operation,
            AgentReadable = false,
        };

    /// <summary>All four, in the order the module declares them.</summary>
    public static EndpointContract[] All() => [Ledger(), Accounts(), Explain(), Preview()];
}

/// <summary>
/// A hosted toy module that declares the toy ledger routes and maps each from its declaration with
/// <see cref="EndpointContractRoutes.MapContract"/>. The handlers do not authorize: the declared operation must be
/// checked by the host before they run (spec GR9, GR10). Counts the handler runs.
/// </summary>
public sealed class ToyLedgerRoutesModule : IHostedModule
{
    public const string ModuleName = "toy.ledger";

    private readonly ConcurrentQueue<string> _runs = new();

    /// <summary>The operation ids of the handler runs, in order.</summary>
    public IReadOnlyList<string> Runs => [.. _runs];

    public string Name => ModuleName;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var endpoint in ToyLedgerEndpoints.All())
        {
            builder.Endpoint(endpoint);
        }
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        // Deliberately no RouteOperation service: GET /me/commands must learn toy.read from the declarations (GR11).
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        routes.MapContract(ToyLedgerEndpoints.Ledger(), (Delegate)Ledger);
        routes.MapContract(ToyLedgerEndpoints.Accounts(), (Delegate)Accounts);
        routes.MapContract(ToyLedgerEndpoints.Explain(), (Delegate)ExplainAsync);
        routes.MapContract(ToyLedgerEndpoints.Preview(), (Delegate)PreviewAsync);
    }

    private IResult Ledger(HttpContext http, string account)
    {
        _runs.Enqueue("get_toy_ledger");
        var query = http.Request.Query;
        if (!DateOnly.TryParseExact(query["from"].ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from))
        {
            return Results.Json(
                new ErrorResponse([new TypedError(ContractErrorCodes.InvalidPayload, "from is required, as yyyy-MM-dd.", "from", "toy-request")]),
                ContractJson.Options,
                contentType: null,
                statusCode: StatusCodes.Status400BadRequest);
        }

        // Normalised, so the echo does not depend on how a caller spells an instant.
        var knownAt = DateTimeOffset.TryParse(query["knownAt"].ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
            ? instant.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
            : "";
        var echo = string.Join(
            ";",
            "from=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "to=" + query["to"],
            "knownAt=" + knownAt,
            "dimension=" + string.Join("|", query["dimension"].ToArray()),
            "limit=" + query["limit"],
            "kind=" + query["kind"]);
        return Results.Json(new ToyLedgerPage(account, [new ToyLedgerLine(account, 12.50m, from)], echo), ContractJson.Options);
    }

    private IResult Accounts()
    {
        _runs.Enqueue("list_toy_accounts");
        IReadOnlyList<ToyLedgerLine> accounts =
        [
            new ToyLedgerLine("A-1", 1.10m, new DateOnly(2026, 11, 1)),
            new ToyLedgerLine("B-2", 2.20m, new DateOnly(2026, 11, 2)),
        ];
        return Results.Json(accounts, ContractJson.Options);
    }

    private async Task<IResult> ExplainAsync(HttpContext http)
    {
        _runs.Enqueue("explain_toy_line");
        var body = await JsonSerializer.DeserializeAsync<ToyExplainRequest>(http.Request.Body, ContractJson.Options, http.RequestAborted);
        if (body?.Line is null)
        {
            return Results.Json(
                new ErrorResponse([new TypedError(ContractErrorCodes.InvalidPayload, "The body needs a line.", "line", "toy-request")]),
                ContractJson.Options,
                contentType: null,
                statusCode: StatusCodes.Status400BadRequest);
        }

        return Results.Json(new ToyLedgerPage(body.Line.Account, [body.Line], "maxLines=" + body.MaxLines?.ToString(CultureInfo.InvariantCulture)), ContractJson.Options);
    }

    private async Task<IResult> PreviewAsync(HttpContext http)
    {
        _runs.Enqueue("preview_toy_ledger");
        var body = await JsonSerializer.DeserializeAsync<ToyPreviewRequest>(http.Request.Body, ContractJson.Options, http.RequestAborted);
        return Results.Json(new ToyLedgerPage(body?.Line.Account ?? "", body is null ? [] : [body.Line], "preview"), ContractJson.Options);
    }
}

/// <summary>
/// A command access policy that decides route operations by a rule and records every <see cref="CheckOperation"/> call
/// (who asked, for what). Commands are all allowed, so the toy command tools stay listed.
/// </summary>
public sealed class OperationPolicy(Func<Caller, string, bool> permits) : ICommandAccessPolicy
{
    /// <summary>The policy's own refusal code, so a test can tell its error from a generic one.</summary>
    public const string Code = "toy.operation-refused";

    private readonly ConcurrentQueue<(string Actor, ActorKind Kind, string Operation)> _checked = new();

    /// <summary>Every operation check: the caller's actor and the operation.</summary>
    public IReadOnlyList<(string Actor, ActorKind Kind, string Operation)> Checked => [.. _checked];

    public static OperationPolicy PermitAll() => new((_, _) => true);

    public static OperationPolicy RefuseAll() => new((_, _) => false);

    /// <summary>Permits people and refuses agents.</summary>
    public static OperationPolicy PeopleOnly() => new((caller, _) => caller.Context.Actor.Kind != ActorKind.Agent);

    public TypedError? Check(Caller caller, CommandContract command) => null;

    public TypedError? CheckOperation(Caller caller, string operation)
    {
        ArgumentNullException.ThrowIfNull(caller);
        _checked.Enqueue((caller.Context.Actor.Id, caller.Context.Actor.Kind, operation));
        return permits(caller, operation) ? null : new TypedError(Code, $"{operation} is not permitted.", rule: "operation:" + operation);
    }

    public bool PermitsOperation(Caller caller, string operation) => permits(caller, operation);
}

/// <summary>
/// A hosted toy module that declares an agent-readable route with an operation and maps it by hand
/// (<c>MapGet(...).WithMetadata(contract)</c>) instead of with <c>MapContract</c>, so nothing checks the operation
/// (spec generated-module-routes GR29, GR30).
/// </summary>
public sealed class UncheckedRouteModule : IHostedModule
{
    public const string OperationId = "get_toy_unchecked";

    public const string Path = "/toy/unchecked";

    /// <summary>The refusal the MCP surface gives for such a route (spec GR30).</summary>
    public const string RefusalCode = "contract.unchecked-route";

    private int _runs;

    public static EndpointContract Contract { get; } =
        new("GET", Path, OperationId, "Unchecked toy", "A toy read mapped without MapContract.", null, typeof(ToyLedgerPage), "The page.", [], [])
        {
            Operation = ToyLedgerEndpoints.Operation,
            AgentReadable = true,
        };

    public int Runs => Volatile.Read(ref _runs);

    public string Name => "toy.unchecked";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Endpoint(Contract);
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
    }

    public void MapRoutes(IEndpointRouteBuilder routes) =>
        routes.MapGet(Path, () =>
        {
            Interlocked.Increment(ref _runs);
            return Results.Json(new ToyLedgerPage("X", [], "unchecked"), ContractJson.Options);
        }).WithMetadata(Contract);
}
