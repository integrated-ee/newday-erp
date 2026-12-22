using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 16, PE97–PE101 and PE103 (#921). What the gateway asks about the person whose plan
/// approves another approval, when the approver has every right: the scopes stored with their plan, their role now, and what an
/// installation that cannot answer does. And that a caller's own rights are checked whenever they send the command.
/// </summary>
public sealed class NestedApprovalAskerTests
{
    private const string DepositMoney = "toy.deposit";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What an asker lacks now, for every right or for <see cref="Right"/> only, everyone or <see cref="Who"/> only; null when they may run everything.</summary>
    private sealed class Askers : ISchedulePrincipals
    {
        public TypedError? Lack { get; set; }

        public string? Right { get; init; }

        public string? Who { get; init; }

        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(Lack is null || (Right is not null && Right != contractName) || (Who is not null && Who != runAs.Id) ? AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)) : AccessDecision.Deny(AccessDenial.Forbidden, Lack));
    }

    /// <summary>Y may do everything here, Z may approve and open accounts but neither deposit nor upload a stamp.</summary>
    private sealed class Rights : ICommandAccessPolicy
    {
        public TypedError? Check(Caller caller, CommandContract command) =>
            caller.Context.Actor.Id == "z" && command.Name == DepositMoney ? AllowOnlyPolicy.Refusal(command.Name) : null;

        public TypedError? CheckOperation(Caller caller, string operation) =>
            caller.Context.Actor.Id == "z" || operation != StampModule.Upload ? AllowOnlyPolicy.Refusal(operation) : null;
    }

    /// <summary>The scope catalog: a deposit needs <c>money.write</c>, uploading a stamp <c>stamp.write</c>, nothing else needs any.</summary>
    private sealed class DepositScope : ICommandAccess
    {
        public string? RequiredScope(string contractName) => contractName switch { DepositMoney => "money.write", StampModule.Upload => "stamp.write", _ => null };

        public bool IsVisible(ClaimsPrincipal caller, string contractName) => true;

        public Task<AccessDecision> AuthorizeAsync(ClaimsPrincipal caller, string contractName, CompanyId? company, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>The kernel's states; <see cref="After"/> runs right after a stream was read, as another request may.</summary>
    private sealed class Reads(IStateStore kernel) : IStateStore
    {
        public Action<StreamId>? After { get; set; }

        public async Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            var row = await kernel.GetStateAsync(tenant, stream, cancellationToken);
            After?.Invoke(stream);
            return row;
        }

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            kernel.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

        public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
            kernel.ListIndexAsync(tenant, read, cancellationToken);

        public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
            kernel.LastNumberAsync(tenant, company, series, cancellationToken);
    }

    private sealed class Host(WebApplication app, InMemoryKernel kernel, Reads reads, Action<string> signIn) : IAsyncDisposable
    {
        private readonly HttpClient _client = app.GetTestClient();

        public InMemoryKernel Kernel => kernel;

        public Reads Reads => reads;

        public int Deposits => kernel.Log.Count(e => e.ContractName == "toy.deposited");

        /// <summary>A plan as the kernel stored it, whatever the gateway would say of it: the kernel knows no scopes or roles.</summary>
        public Guid Ask(CommandContext who, params Command[] commands) =>
            kernel.Execute(who, new CommandPlan(Guid.NewGuid(), commands)).Policy?.ApprovalId ?? throw new InvalidOperationException("The plan must wait.");

        public (Guid Inner, Guid Outer) Wrapped(params string[]? wrapperScopes)
        {
            var inner = Ask(Person("asker"), NewDeposit());
            return (inner, Ask(Person("x") with { Scopes = wrapperScopes }, new ApproveApproval(Guid.NewGuid(), inner), NewAccount()));
        }

        public ApprovalStatus? Status(Guid approval) =>
            ((ApprovalState?)kernel.Load(Approvals.Stream(FakeCallerContext.Company, approval)).State)?.Status;

        public async Task<(HttpStatusCode Status, JsonObject Body)> SendAsync(string person, Guid approval, Guid commandId, bool simulate = false)
        {
            signIn(person);
            using var response = await PostAsync(_client, "/commands/approval.approve" + (simulate ? "/simulate" : ""), new JsonObject { ["commandId"] = commandId, ["approvalId"] = approval });
            return (response.StatusCode, Obj(await BodyAsync(response)));
        }

        /// <summary>The one error it is refused with, simulated and executed; nothing is written.</summary>
        public async Task<TypedError> RefusedAsync(string person, Guid approval, Guid? commandId = null)
        {
            var log = kernel.Log.Count;
            TypedError? error = null;
            foreach (var simulate in new[] { true, false })
            {
                var (status, body) = await SendAsync(person, approval, commandId ?? Guid.NewGuid(), simulate);
                Assert.Equal(HttpStatusCode.Forbidden, status);
                error = Assert.Single(ErrorsOf(body));
                Assert.Equal(["errors"], body.Select(m => m.Key));
            }

            Assert.Equal(log, kernel.Log.Count);
            return error!;
        }

        public async Task ApprovedAsync(string person, Guid approval, Guid? commandId = null)
        {
            var (status, body) = await SendAsync(person, approval, commandId ?? Guid.NewGuid());
            Assert.True(status == HttpStatusCode.OK, body.ToJsonString());
            Assert.Equal(ApprovalStatus.Approved, Status(approval));
        }

        public ValueTask DisposeAsync()
        {
            _client.Dispose();
            return app.DisposeAsync();
        }
    }

    private static Deposit NewDeposit() => new(Guid.NewGuid(), "A-1", 25m);

    private static OpenAccount NewAccount() => new(Guid.NewGuid(), "N-" + Guid.NewGuid().ToString("N"), "New", AccountKind.Current);

    private static TypedError[] ErrorsOf(JsonObject body) =>
        JsonSerializer.Deserialize<TypedError[]>(Arr(body["errors"]).ToJsonString(), ContractJson.Options)!;

    private static CommandContext Person(string id) => new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor(id, ActorKind.Person), Provenance: new Provenance(Payloads.Reason), SignedInAt: DateTimeOffset.UtcNow);

    private static async Task<Host> StartAsync(ISchedulePrincipals? askers)
    {
        IModule[] modules = [new ToyModule(), new PolicyModule(), new StampModule()];
        var kernel = new InMemoryKernel(modules)
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        Assert.True(kernel.Execute(Person("owner"), CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("people", ActorKind.Person, "toy.*", AutonomyLevel.ApprovalRequired), new PolicyRule("stamps", ActorKind.Person, "stamp.*", AutonomyLevel.ApprovalRequired)]))).Committed);
        var reads = new Reads(kernel);
        var signedIn = "nobody";
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<IStateStore>(reads);
        builder.Services.AddSingleton<ICommandAccess>(new DepositScope());
        builder.Services.AddSingleton<ICommandAccessPolicy>(new Rights());
        if (askers is not null)
        {
            builder.Services.AddSingleton(askers);
        }

        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => new Caller(Person(signedIn), FakeCallerContext.Scopes("money.write", "approval.decide"))));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return new Host(app, kernel, reads, person => signedIn = person);
    }

    private static void IsAboutAnAsker(TypedError error, string command = DepositMoney)
    {
        Assert.Equal((ApprovalErrorCodes.AskerNotPermitted, "asker-may-run-the-commands"), (error.Code, error.Rule));
        Assert.Equal([new KeyValuePair<string, string>("command", command)], error.Args!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PE97_a_plan_stored_without_the_scope_is_refused(bool stored)
    {
        // [SCENARIO] PE97: X's plan was stored with scopes that lack the deposit's, or with none.
        await using var host = await StartAsync(new Askers());
        var (inner, outer) = host.Wrapped(stored ? ["other", "approval.decide"] : null);

        IsAboutAnAsker(await host.RefusedAsync("y", outer));

        Assert.Equal((ApprovalStatus.Pending, ApprovalStatus.Pending), (host.Status(inner), host.Status(outer)));
        await host.ApprovedAsync("y", inner);
    }

    [Fact]
    public async Task PE97_a_plan_stored_with_the_scope_runs()
    {
        await using var host = await StartAsync(new Askers());
        var (inner, outer) = host.Wrapped("money.write", "approval.decide");

        await host.ApprovedAsync("y", outer);

        Assert.Equal((ApprovalStatus.Approved, 1), (host.Status(inner), host.Deposits));
    }

    [Theory]
    [InlineData(AccessErrorCodes.NoMembership)]
    [InlineData(AccessErrorCodes.NotPermitted)]
    public async Task PE98_an_asker_who_has_left_or_lost_the_role_is_the_same_refusal(string reason)
    {
        // [SCENARIO] PE98
        await using var host = await StartAsync(new Askers { Lack = new TypedError(reason, "Not any more.") });
        var (_, outer) = host.Wrapped("money.write", "approval.decide");

        IsAboutAnAsker(await host.RefusedAsync("y", outer));
        Assert.Equal(ApprovalStatus.Pending, host.Status(outer));
    }

    [Fact]
    public async Task PE99_an_installation_that_cannot_check_the_askers_approves_no_nested_approval()
    {
        // [SCENARIO] PE99: fails closed, with one error; an approval with nothing inside it needs no such check.
        await using var host = await StartAsync(askers: null);
        var (inner, outer) = host.Wrapped("money.write", "approval.decide");
        var around = host.Ask(Person("w"), new ApproveApproval(Guid.NewGuid(), outer), NewAccount());

        foreach (var approval in new[] { outer, around })
        {
            var error = await host.RefusedAsync("y", approval);
            Assert.Equal((AccessErrorCodes.AskersNotCheckable, "askers-checked"), (error.Code, error.Rule));
        }

        await host.ApprovedAsync("y", inner);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PE100_the_stored_result_is_only_for_who_may_run_what_ran(bool nested)
    {
        // [SCENARIO] PE100: the same command sent again answers with the stored result, but not to a person without the right.
        var askers = new Askers();
        await using var host = await StartAsync(askers);
        var (inner, outer) = host.Wrapped("money.write", "approval.decide");
        var approval = nested ? outer : inner;
        var commandId = Guid.NewGuid();
        await host.ApprovedAsync("y", approval, commandId);

        var error = await host.RefusedAsync("z", approval, commandId);
        Assert.Equal((AllowOnlyPolicy.Code, "scope:" + DepositMoney), (error.Code, error.Rule));

        // The approver gets it, whatever the asker may do by now: that was decided when the plan ran.
        askers.Lack = new TypedError(AccessErrorCodes.NotPermitted, "Not any more.");
        var (status, body) = await host.SendAsync("y", approval, commandId);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(Bool(body["duplicate"]));
        Assert.Equal(1, host.Deposits);
    }

    [Fact]
    public async Task PE101_an_approval_the_gateway_did_not_find_is_never_run()
    {
        // [SCENARIO] PE101: the approval is asked for right after the gateway looked for it.
        await using var host = await StartAsync(new Askers());
        var plan = Guid.NewGuid();
        var approval = Approvals.Id(FakeCallerContext.Tenant, FakeCallerContext.Company, plan);
        var asked = 0;
        host.Reads.After = stream =>
        {
            if (stream == Approvals.Stream(FakeCallerContext.Company, approval) && asked++ == 0)
            {
                Assert.NotNull(host.Kernel.Execute(Person("asker"), new CommandPlan(plan, [NewDeposit()])).Policy?.ApprovalId);
            }
        };

        var (status, body) = await host.SendAsync("z", approval, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        var error = Assert.Single(ErrorsOf(body));
        Assert.Equal((ApprovalErrorCodes.NotFound, "approvalId"), (error.Code, error.Field));
        Assert.True(asked > 0);
        Assert.Equal((ApprovalStatus.Pending, 0), (host.Status(approval), host.Deposits));
        Assert.Equal(AllowOnlyPolicy.Code, (await host.RefusedAsync("z", approval)).Code);
    }

    // --- An internal command with an approver operation (#503) -----------------------------------------------------------------------

    private static (Guid Inner, Guid Outer) WrappedStamp(Host host, params string[] wrapperScopes)
    {
        var inner = host.Ask(Person("asker"), new SetStamp(Guid.NewGuid(), "k"));
        return (inner, host.Ask(Person("x") with { Scopes = wrapperScopes }, new ApproveApproval(Guid.NewGuid(), inner), NewAccount()));
    }

    [Fact]
    public async Task PE103_the_caller_needs_the_approver_operation_of_an_inner_command()
    {
        // [SCENARIO] PE103: a route runs the command for its caller, so its approver needs the route's operation, at any depth.
        await using var host = await StartAsync(new Askers());
        var (inner, outer) = WrappedStamp(host, "stamp.write");
        var around = host.Ask(Person("w") with { Scopes = ["stamp.write"] }, new ApproveApproval(Guid.NewGuid(), outer), NewAccount());

        foreach (var approval in new[] { inner, outer, around })
        {
            var error = await host.RefusedAsync("z", approval);
            Assert.Equal((AllowOnlyPolicy.Code, "scope:" + StampModule.Upload), (error.Code, error.Rule));
        }

        await host.ApprovedAsync("y", around);
        Assert.Equal((ApprovalStatus.Approved, ApprovalStatus.Approved), (host.Status(inner), host.Status(outer)));
        Assert.Single(host.Kernel.Log, e => e.Event is StampSet);
    }

    [Theory]
    [InlineData("role")]
    [InlineData("scope")]
    public async Task PE103_an_asker_needs_the_approver_operation_of_an_inner_command(string lacks)
    {
        // [SCENARIO] PE103: the asker is asked about the operation, not about the command's own name, which nobody may send.
        await using var host = await StartAsync(new Askers
        {
            Right = StampModule.Upload,
            Lack = lacks == "role" ? new TypedError(AccessErrorCodes.NotPermitted, "Not any more.") : null,
        });
        var (inner, outer) = WrappedStamp(host, lacks == "scope" ? "other" : "stamp.write");

        IsAboutAnAsker(await host.RefusedAsync("y", outer), "stamp.set");

        Assert.Equal((ApprovalStatus.Pending, ApprovalStatus.Pending), (host.Status(inner), host.Status(outer)));
        await host.ApprovedAsync("y", inner);
    }

    [Theory]
    [InlineData("role")]
    [InlineData("scope")]
    public async Task PE103_the_outermost_of_two_askers_needs_the_approver_operation_too(string lacks)
    {
        // [SCENARIO] PE103: the asker next to the command has the operation, the one around them does not.
        await using var host = await StartAsync(new Askers
        {
            Right = StampModule.Upload,
            Who = "w",
            Lack = lacks == "role" ? new TypedError(AccessErrorCodes.NotPermitted, "Not any more.") : null,
        });
        var (inner, outer) = WrappedStamp(host, "stamp.write");
        var around = host.Ask(Person("w") with { Scopes = [lacks == "scope" ? "other" : "stamp.write"] }, new ApproveApproval(Guid.NewGuid(), outer), NewAccount());

        IsAboutAnAsker(await host.RefusedAsync("y", around), "stamp.set");

        Assert.Equal((ApprovalStatus.Pending, ApprovalStatus.Pending, ApprovalStatus.Pending), (host.Status(inner), host.Status(outer), host.Status(around)));
        await host.ApprovedAsync("y", outer);
        Assert.Single(host.Kernel.Log, e => e.Event is StampSet);
    }
}

/// <summary>A command a route runs for its caller, for PE103.</summary>
[ContractName("stamp.set")]
[InternalCommand(ApproverOperation = StampModule.Upload)]
[Label("en", "Set stamp")]
[Label("et", "Määra tempel")]
public sealed record SetStamp(Guid CommandId, [Label("en", "Key"), Label("et", "Võti")] string Key) : Command(CommandId);

[ContractName("stamp.was-set")]
[Label("en", "Stamp set")]
[Label("et", "Tempel määratud")]
public sealed record StampSet(string Key) : Event;

public sealed class StampModule : IModule
{
    /// <summary>The operation of the route that sets a stamp.</summary>
    public const string Upload = "stamp.upload";

    public string Name => "stamp";

    public void Register(IModuleBuilder builder) => builder
        .Event<StampSet>()
        .Projection<StampSet>("stamp.thing", (_, e) => e as StampSet)
        .Handle<SetStamp>((c, _) => Decision.Emit(StreamId.For("stamp.thing", c.Key), new StampSet(c.Key)));
}
