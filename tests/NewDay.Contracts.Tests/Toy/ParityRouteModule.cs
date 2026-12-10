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

/// <summary>The body of <c>POST /toy/transfer</c>, an agent-writable toy route (spec mcp-parity decision 8).</summary>
/// <param name="Account">The account.</param>
/// <param name="Amount">The amount.</param>
/// <param name="Note">An optional note.</param>
public sealed record ToyTransferRequest(string Account, decimal Amount, string? Note);

/// <summary>
/// The toy routes of docs/specs/mcp-parity.md decision 8 (#578): a read authorized by a <b>command</b>
/// (<see cref="EndpointContract.Command"/> = <c>toy.deposit</c>, agent-readable) and an <b>agent-writable</b> POST authorized
/// by an operation.
/// </summary>
public static class ToyParityEndpoints
{
    /// <summary>The command that authorizes the balance read.</summary>
    public const string Command = "toy.deposit";

    /// <summary>The operation that authorizes the transfer.</summary>
    public const string WriteOperation = "toy.write";

    public const string BalancePath = "/toy/balance/{account}";

    public const string TransferPath = "/toy/transfer";

    private static readonly EndpointRefusal[] Refusals =
        [new EndpointRefusal(400, "Bad input (contract.invalid-payload)."), new EndpointRefusal(403, "Not permitted.")];

    /// <summary><c>GET /toy/balance/{account}</c>: authorized by the command <c>toy.deposit</c>, agent-readable.</summary>
    public static EndpointContract Balance() =>
        new("GET", BalancePath, "get_toy_balance", "Toy balance", "Reads a toy account's balance before a deposit.", null, typeof(ToyLedgerPage), "The balance.",
            [new EndpointParameter("account", typeof(string), "The account.")], Refusals)
        {
            Command = Command,
            AgentReadable = true,
        };

    /// <summary><c>POST /toy/transfer</c>: authorized by the operation <c>toy.write</c>, agent-writable.</summary>
    public static EndpointContract Transfer() =>
        new("POST", TransferPath, "post_toy_transfer", "Toy transfer", "Moves money between toy accounts through commands.", typeof(ToyTransferRequest), typeof(ToyLedgerPage), "The transfer.", [], Refusals)
        {
            Operation = WriteOperation,
            AgentWritable = true,
        };

    /// <summary>Both, in the order the module declares them.</summary>
    public static EndpointContract[] All() => [Balance(), Transfer()];
}

/// <summary>
/// A hosted toy module that declares <see cref="ToyParityEndpoints"/> and maps each with <c>MapContract</c>. The handlers
/// authorize nothing themselves; they record that they ran.
/// </summary>
public sealed class ToyParityRoutesModule : IHostedModule
{
    public const string ModuleName = "toy.parity";

    private readonly ConcurrentQueue<string> _runs = new();

    /// <summary>The operation ids of the handler runs, in order.</summary>
    public IReadOnlyList<string> Runs => [.. _runs];

    public string Name => ModuleName;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var endpoint in ToyParityEndpoints.All())
        {
            builder.Endpoint(endpoint);
        }
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        routes.MapContract(ToyParityEndpoints.Balance(), (Delegate)Balance);
        routes.MapContract(ToyParityEndpoints.Transfer(), (Delegate)TransferAsync);
    }

    private IResult Balance(string account)
    {
        _runs.Enqueue("get_toy_balance");
        return Results.Json(new ToyLedgerPage(account, [new ToyLedgerLine(account, 7.25m, new DateOnly(2026, 11, 5))], "balance"), ContractJson.Options);
    }

    private async Task<IResult> TransferAsync(HttpContext http)
    {
        _runs.Enqueue("post_toy_transfer");
        var body = await JsonSerializer.DeserializeAsync<ToyTransferRequest>(http.Request.Body, ContractJson.Options, http.RequestAborted);
        if (body is null || string.IsNullOrEmpty(body.Account))
        {
            return Results.Json(
                new ErrorResponse([new TypedError(ContractErrorCodes.InvalidPayload, "The body needs an account.", "account", "toy-request")]),
                ContractJson.Options,
                contentType: null,
                statusCode: StatusCodes.Status400BadRequest);
        }

        var echo = "amount=" + body.Amount.ToString(CultureInfo.InvariantCulture) + ";note=" + body.Note;
        return Results.Json(new ToyLedgerPage(body.Account, [new ToyLedgerLine(body.Account, body.Amount, new DateOnly(2026, 11, 6))], echo), ContractJson.Options);
    }
}

/// <summary>
/// A command access policy deciding commands and route operations by rules, recording every <see cref="Check"/> and
/// <see cref="CheckOperation"/> call (who asked, for what). <see cref="Permits"/> and <see cref="PermitsOperation"/>
/// decide alike but record nothing: they are what <c>tools/list</c> and <c>GET /me/commands</c> ask.
/// </summary>
public sealed class CommandRulePolicy(Func<Caller, string, bool> commands, Func<Caller, string, bool> operations) : ICommandAccessPolicy
{
    /// <summary>The policy's own refusal code for a command, so a test can tell its error from any other.</summary>
    public const string CommandCode = "toy.command-refused";

    /// <summary>The policy's own refusal code for a route operation.</summary>
    public const string OperationCode = "toy.operation-refused";

    private readonly ConcurrentQueue<(string Actor, ActorKind Kind, string Command)> _checked = new();

    private readonly ConcurrentQueue<(string Actor, ActorKind Kind, string Operation)> _checkedOperations = new();

    /// <summary>Every command check: the caller's actor and the command's contract name.</summary>
    public IReadOnlyList<(string Actor, ActorKind Kind, string Command)> Checked => [.. _checked];

    /// <summary>Every route operation check.</summary>
    public IReadOnlyList<(string Actor, ActorKind Kind, string Operation)> CheckedOperations => [.. _checkedOperations];

    /// <summary>Everything permitted.</summary>
    public static CommandRulePolicy PermitAll() => new((_, _) => true, (_, _) => true);

    /// <summary>Agents may run no command and no operation; people may run everything.</summary>
    public static CommandRulePolicy NothingForAgents() =>
        new((caller, _) => caller.Context.Actor.Kind != ActorKind.Agent, (caller, _) => caller.Context.Actor.Kind != ActorKind.Agent);

    /// <summary>Everyone may run every operation; agents only the listed commands, people every command.</summary>
    public static CommandRulePolicy AgentCommands(params string[] allowed) =>
        new((caller, command) => caller.Context.Actor.Kind != ActorKind.Agent || allowed.Contains(command, StringComparer.Ordinal), (_, _) => true);

    /// <summary>Nobody may run any command or operation.</summary>
    public static CommandRulePolicy RefuseAll() => new((_, _) => false, (_, _) => false);

    /// <summary>The refusal this policy gives for <paramref name="command"/>.</summary>
    public static TypedError Refusal(string command) => new(CommandCode, $"{command} is not permitted to this caller.", rule: "command:" + command);

    public TypedError? Check(Caller caller, CommandContract command)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(command);
        _checked.Enqueue((caller.Context.Actor.Id, caller.Context.Actor.Kind, command.Name));
        return commands(caller, command.Name) ? null : Refusal(command.Name);
    }

    public bool Permits(Caller caller, CommandContract command)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(command);
        return commands(caller, command.Name);
    }

    public TypedError? CheckOperation(Caller caller, string operation)
    {
        ArgumentNullException.ThrowIfNull(caller);
        _checkedOperations.Enqueue((caller.Context.Actor.Id, caller.Context.Actor.Kind, operation));
        return operations(caller, operation) ? null : new TypedError(OperationCode, $"{operation} is not permitted.", rule: "operation:" + operation);
    }

    public bool PermitsOperation(Caller caller, string operation) => operations(caller, operation);
}
