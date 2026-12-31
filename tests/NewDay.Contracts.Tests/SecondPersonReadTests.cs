using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/second-person-setting.md decision 9, SP19 (#1107): <c>ownMayApprove</c> of <c>GET /approvals/{approvalId}</c> and
/// <c>get_approval</c> while the company needs no second person, on the real host with the in-memory kernel, and the generated
/// contract of the command and of <c>secondPersonRequired</c>. No Docker. With real tokens it is in <c>SecondPersonHostTests</c>.
/// </summary>
public sealed class SecondPersonReadTests
{
    private static readonly Actor Ann = new("ann", ActorKind.Person);

    private static readonly Actor Ben = new("ben", ActorKind.Person);

    private static readonly Actor Bot = new("bot", ActorKind.Agent);

    private static readonly Lazy<ContractSet> Shipped = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels));

    private static Caller As(Actor actor, Actor? onBehalfOf = null) => new(
        new CommandContext(FakeCallerContext.Tenant, FakeCallerContext.Company, actor, OnBehalfOf: onBehalfOf, Provenance: new Provenance("test"), SignedInAt: actor.Kind == ActorKind.Person ? DateTimeOffset.UtcNow : null),
        FakeCallerContext.Scopes("approval.decide"),
        onBehalfOf?.Id);

    /// <summary>A waiting request that agent-journals gives its person no right to: only the setting can.</summary>
    private static Guid GivenStored(InMemoryKernel kernel, Actor requestedBy, Actor? onBehalfOf)
    {
        var id = Guid.NewGuid();
        var step = new ProposedStep("toy.deposit", JsonSerializer.SerializeToElement(new Deposit(Guid.NewGuid(), "A-1", 1m), ContractJson.Options));
        kernel.Seed(Approvals.Stream(FakeCallerContext.Company, id), new ApprovalRequested(
            id, Guid.NewGuid(), [step], requestedBy, onBehalfOf, null, new Provenance("why"),
            new PolicyDecision(AutonomyLevel.ApprovalRequired, Policies.ConsequenceClassRule, null, true, id, null), FollowUps: [], Facts: [], OwnPersonMayApprove: false));
        return id;
    }

    /// <summary>What the caller is told, over REST and over MCP alike: (own, ownMayApprove).</summary>
    private static async Task<(bool Own, bool May)> ReadAsync(WebApplication app, Guid approval)
    {
        using var client = app.GetTestClient();
        using var response = await client.GetAsync(new Uri("/approvals/" + approval.ToString("D"), UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        var rest = Obj(JsonNode.Parse(text));
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var tool = McpTestClient.Structured(await mcp.CallAsync("get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") }));
        return Assert.Single(new[] { rest, tool }.Select(b => (Bool(b["own"]), Bool(b["ownMayApprove"]))).Distinct());
    }

    [Fact]
    public async Task SP19_a_person_is_told_they_may_approve_their_own_only_while_no_second_person_is_needed()
    {
        // [SCENARIO] SP19
        IModule[] modules = [new ToyModule(), new PolicyModule()];
        var kernel = new InMemoryKernel(modules).Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        var reader = As(Ann);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => reader));
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        async Task<(bool Own, bool May)> SeesAsync(Caller caller, Guid approval)
        {
            reader = caller;
            return await ReadAsync(app, approval);
        }

        var bots = GivenStored(kernel, Bot, Ann);
        var anns = GivenStored(kernel, Ann, null);

        // No record: another person has to.
        Assert.Equal((true, false), await SeesAsync(As(Ann), bots));
        Assert.Equal((true, false), await SeesAsync(As(Ann), anns));

        kernel.SeedRecord(SecondPerson.Record(FakeCallerContext.Company), new SecondPersonState(false));
        Assert.Equal((true, true), await SeesAsync(As(Ann), bots));
        Assert.Equal((true, true), await SeesAsync(As(Ann), anns));
        foreach (var approval in new[] { bots, anns })
        {
            Assert.Equal((false, false), await SeesAsync(As(Ben), approval));
            Assert.False((await SeesAsync(As(Bot, Ann), approval)).May);
        }

        // Answered: no longer.
        kernel.Seed(Approvals.Stream(FakeCallerContext.Company, anns), new ApprovalApproved(anns, Ann));
        Assert.Equal((true, false), await SeesAsync(As(Ann), anns));

        // On again, at once.
        kernel.SeedRecord(SecondPerson.Record(FakeCallerContext.Company), new SecondPersonState(true));
        Assert.Equal((true, false), await SeesAsync(As(Ann), bots));
    }

    [Fact]
    public void SP21_the_system_read_answers_secondPersonRequired()
    {
        // Decision 9: always there, so an agent knows it without guessing.
        var schema = Obj(Obj(Obj(Shipped.Value.ToOpenApi()["components"])["schemas"])["SystemModulesResponse"]);

        Assert.Equal("boolean", Str(Obj(Obj(schema["properties"])["secondPersonRequired"])["type"]));
    }

    [Fact]
    public void The_command_is_offered_to_a_person_who_may_change_the_policy()
    {
        // Decisions 2 and 3: scope as policy.update, person only, with a reason, and `required` its one member.
        var command = Obj(Assert.Single(Arr(Shipped.Value.ToUiMetadata()["commands"]), c => Str(Obj(c)["name"]) == "policy.set-second-person"));

        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor("policy.set-second-person"));
        Assert.Equal(ScopeCatalog.Default.ScopeFor("policy.update"), ScopeCatalog.Default.ScopeFor("policy.set-second-person"));
        Assert.False(ScopeCatalog.Default.IsTenantLevel("policy.set-second-person"));
        Assert.True(Bool(command["personOnly"]));
        Assert.True(Bool(command["requiresReason"]));
        var input = Assert.IsType<JsonObject>(Shipped.Value.FindCommand("policy.set-second-person")!.ToolInputSchema()["properties"]);
        Assert.Equal(["commandId", "required"], input.Select(p => p.Key).Where(k => k != "provenance").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(
        "policy.second-person-off",
        "One person can now approve their own requests and confirm a vendor's new bank account alone. Keep calling the vendor on the number you have on file.",
        "Nüüd saab üks inimene oma taotlusi ise kinnitada ja tarnija uue pangakonto üksi kinnitada. Helista tarnijale alati numbril, mis sul juba on.")]
    [InlineData(
        "vendor.callback-phone-same-person",
        "Use a number from your own records, not from the request or the invoice.",
        "Kasuta numbrit oma andmetest, mitte taotlusest ega arvelt.")]
    public void The_warnings_say_what_the_spec_says(string code, string en, string et)
    {
        // Decisions 8 and 10
        var message = Obj(Obj(Obj(Obj(Shipped.Value.ToUiMetadata()["messages"])["errors"])[code])["message"]);

        Assert.Equal((en, et), (Str(message["en"]), Str(message["et"])));
    }
}
