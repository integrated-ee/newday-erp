using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #859, "nothing changes on the MCP surface": a person's own token there still counts as a person, so a command only a
/// person signed in now may run (<see cref="RequiresSignedInPersonAttribute"/>) commits for them over MCP too, and is
/// recorded as theirs. An agent's token there gets the command's own refusal, also when it acts for that person, and so
/// does a person's token that does not say when they signed in. The real host with every shipped module on the in-memory
/// kernel; no Docker.
/// </summary>
public sealed class PersonOnlyMcpTests
{
    private const string Phone = "+37255550101";

    private const string NewIban = "EE382200221020145685";

    private static readonly TimeSpan JustNow = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan ThreeDays = TimeSpan.FromDays(3);

    private static Caller Token(Actor actor, TimeSpan? signedInAgo, Actor? onBehalfOf = null) =>
        new(
            new CommandContext(BankWorld.Tenant, BankWorld.Company, actor, OnBehalfOf: onBehalfOf, SignedInAt: signedInAgo is { } ago ? DateTimeOffset.UtcNow - ago : null),
            FakeCallerContext.Scopes(),
            onBehalfOf?.Id);

    /// <summary>The own token of a person, who signed in that long ago or, when null, whose token does not say when.</summary>
    private static Caller OwnToken(string person, TimeSpan? signedInAgo) => Token(new Actor(person, ActorKind.Person), signedInAgo);

    /// <summary>An agent acting for that person, with the person's sign-in time.</summary>
    private static Caller AgentFor(string person) => Token(new Actor("agent-7", ActorKind.Agent), JustNow, new Actor(person, ActorKind.Person));

    /// <summary>The company of <see cref="BankWorld"/> behind the host's MCP endpoint; every call is made with <see cref="Caller"/>'s token.</summary>
    private sealed class Server : IAsyncDisposable
    {
        public required BankWorld World { get; init; }

        public required WebApplication App { get; init; }

        public required McpTestClient Mcp { get; init; }

        public required FakeCallerContext Callers { get; init; }

        public required Func<Caller?, Caller?> SetCaller { get; init; }

        public InMemoryKernel Kernel => World.Kernel;

        public static async Task<Server> StartAsync()
        {
            var world = BankWorld.Build();
            Caller? current = OwnToken("connecting", JustNow);
            var callers = new FakeCallerContext(_ => current);
            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [.. global::NewDay.Server.Distribution.Modules()]);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(world.Kernel);
            builder.Services.AddSingleton<ICallerContext>(callers);
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(ToyHost.Ct);
            return new Server { World = world, App = app, Mcp = await McpTestClient.ConnectAsync(app), Callers = callers, SetCaller = caller => current = caller };
        }

        public Task<CallToolResult> CallAsync(Caller caller, string tool, JsonObject arguments)
        {
            SetCaller(caller);
            return Mcp.CallAsync(tool, arguments);
        }

        public void Given(string person, Command command)
        {
            var context = OwnToken(person, JustNow).Context with { Provenance = new Provenance(Payloads.Reason) };
            var result = Kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit: {KernelJson.Canonical(result.Errors)}");
        }

        public async ValueTask DisposeAsync()
        {
            await Mcp.DisposeAsync();
            await App.DisposeAsync();
        }
    }

    /// <summary>The command as a client sends it: its wire JSON.</summary>
    private static JsonObject Input(Command command) => Obj(JsonNode.Parse(ToyHost.Wire(command)));

    /// <summary>The tool and the simulation of the same command are both refused with exactly this, and nothing is written.</summary>
    private static async Task AssertRefusedAsync(Server server, Caller caller, string command, Command input, (string Code, string? Field, string? Rule) expected)
    {
        var before = server.World.Written();
        var audit = server.Kernel.Audit.Count;

        var simulated = await server.CallAsync(caller, McpToolSchema.SimulateTool, Payloads.Because(Payloads.Plan(Payloads.Step(command, Input(input)))));
        var executed = await server.CallAsync(caller, Tool(command), Payloads.Because(Input(input)));

        foreach (var result in new[] { simulated, executed })
        {
            Assert.True(result.IsError, $"{command} by {caller.Context.Actor} over MCP must be refused, but got {McpTestClient.Text(result)}");
            Assert.True(McpTestClient.Structured(result).ContainsKey("steps"), $"{command}: the kernel must answer, but got {McpTestClient.Text(result)}");
            var error = Assert.Single(McpTestClient.Result(result).Errors);
            Assert.Equal(expected, (error.Code, error.Field, error.Rule));
            Assert.Null(error.Suggestion);
        }

        Assert.Equal((before, audit), (server.World.Written(), server.Kernel.Audit.Count));
    }

    /// <summary>The tool commits, over the MCP surface, and the command is recorded as the person's own.</summary>
    private static async Task AssertCommitsAsync(Server server, Caller caller, string command, Command input)
    {
        var result = await server.CallAsync(caller, Tool(command), Payloads.Because(Input(input)));

        Assert.False(result.IsError ?? false, $"{command} by {caller.Context.Actor} over MCP must commit, but got {McpTestClient.Text(result)}");
        Assert.True(McpTestClient.Result(result).Committed, McpTestClient.Text(result));
        var audit = Assert.Single(server.Kernel.Audit, a => a.CommandId == input.CommandId);
        Assert.Equal((caller.Context.Actor, null), (audit.Actor, audit.OnBehalfOf));
        Assert.Equal(ApiSurface.Mcp, server.Callers.Surfaces[^1]);
    }

    private static string Tool(string command) => command.Replace('.', '_').Replace('-', '_');

    /// <summary>S's callback phone and Q's request for the new account, the given of a callback; returns the vendor's version.</summary>
    private static long GivenPendingChange(Server server)
    {
        server.Given("person-s", new SetVendorCallbackPhone(Guid.NewGuid(), BankWorld.VendorV, Phone));
        return GivenRequest(server);
    }

    private static long GivenRequest(Server server)
    {
        server.Given("person-q", new RequestVendorBankAccountChange(Guid.NewGuid(), BankWorld.VendorV, [new VendorBankAccount(NewIban)]));
        return Vendor(server).Version;
    }

    private static RecordVendorBankAccountCallback Callback(long version) =>
        new(Guid.NewGuid(), BankWorld.VendorV, version, Phone, DateTimeOffset.UtcNow.AddMinutes(-10), CallbackOutcome.Confirmed, "Mari");

    [Fact]
    public async Task Persons_change_a_vendors_bank_account_with_their_own_MCP_tokens_and_an_agent_cannot_do_any_of_the_three_steps()
    {
        // [SCENARIO] The three vendor commands of #859 on MCP, as before it. The callback has no window (three days ago is
        // known); the two step-up commands need a sign-in of the last 15 minutes.
        await using var server = await Server.StartAsync();

        var phone = new SetVendorCallbackPhone(Guid.NewGuid(), BankWorld.VendorV, Phone);
        await AssertRefusedAsync(server, AgentFor("person-s"), "vendor.set-callback-phone", phone with { CommandId = Guid.NewGuid() }, (PurchaseErrors.VendorCallbackPhoneNeedsPerson, "phone", "callback-phone-by-person"));
        await AssertCommitsAsync(server, OwnToken("person-s", JustNow), "vendor.set-callback-phone", phone);

        var version = GivenRequest(server);
        await AssertRefusedAsync(server, AgentFor("person-p"), "vendor.record-bank-account-callback", Callback(version), (PurchaseErrors.VendorCallbackNeedsPerson, null, "callback-by-person"));
        await AssertCommitsAsync(server, OwnToken("person-p", ThreeDays), "vendor.record-bank-account-callback", Callback(version));

        var confirm = new ConfirmVendorBankAccountChange(Guid.NewGuid(), BankWorld.VendorV, version);
        await AssertRefusedAsync(server, AgentFor("person-r"), "vendor.confirm-bank-account-change", confirm with { CommandId = Guid.NewGuid() }, (PurchaseErrors.VendorBankAccountChangeNeedsPerson, null, "confirm-by-person"));
        await AssertCommitsAsync(server, OwnToken("person-r", JustNow), "vendor.confirm-bank-account-change", confirm);

        Assert.Equal(NewIban, Assert.Single(Vendor(server).BankAccounts).Iban);
    }

    [Fact]
    public async Task A_person_unarchives_their_company_with_their_own_MCP_token_and_an_agent_cannot()
    {
        // [SCENARIO] company.unarchive on MCP (docs/specs/company-archive.md CA2, CA9), as before #859.
        await using var server = await Server.StartAsync();
        server.Given("person-3", new ArchiveCompany(Guid.NewGuid()));
        Assert.True(Archived(server));

        await AssertRefusedAsync(server, AgentFor("person-3"), "company.unarchive", new UnarchiveCompany(Guid.NewGuid()), UnarchiveRefusal);
        await AssertCommitsAsync(server, OwnToken("person-3", ThreeDays), "company.unarchive", new UnarchiveCompany(Guid.NewGuid()));

        Assert.False(Archived(server));
    }

    [Fact]
    public async Task A_persons_MCP_token_that_does_not_say_when_they_signed_in_is_refused()
    {
        // [SCENARIO] New with #859: being a person is not enough, on MCP as on every other route.
        await using var server = await Server.StartAsync();
        var version = GivenPendingChange(server);

        await AssertRefusedAsync(server, OwnToken("person-p", null), "vendor.record-bank-account-callback", Callback(version), (PurchaseErrors.VendorCallbackNeedsPerson, null, "callback-by-person"));

        server.Given("person-3", new ArchiveCompany(Guid.NewGuid()));
        await AssertRefusedAsync(server, OwnToken("person-3", null), "company.unarchive", new UnarchiveCompany(Guid.NewGuid()), UnarchiveRefusal);
        Assert.True(Archived(server));
    }

    private static readonly (string Code, string? Field, string? Rule) UnarchiveRefusal = (CompanyArchiveErrorCodes.UnarchiveNeedsPerson, null, "person-required");

    private static VendorState Vendor(Server server) =>
        server.Kernel.State<VendorState>(PurchaseStreams.Vendor(BankWorld.Company, BankWorld.VendorV)) ?? throw new InvalidOperationException("Vendor V is not there.");

    private static bool Archived(Server server) =>
        server.Kernel.State<CompanyArchiveState>(CompanyArchive.RecordOf(BankWorld.Company))?.Archived == true;
}
