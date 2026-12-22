using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md erratum #885, CA71: whoever approves a request to unarchive an archived company must be
/// allowed to unarchive it (policy-engine decision 16). The kernel's part is in <c>UnarchiveApprovalScenarios</c>.
/// </summary>
public sealed class UnarchiveApprovalSurfaceTests
{
    private const string Unarchive = "company.unarchive";

    /// <summary>Pia may approve but not unarchive; everybody else may do both.</summary>
    private sealed class Rights : ICommandAccessPolicy
    {
        public TypedError? Check(Caller caller, CommandContract command) =>
            caller.Context.Actor.Id == "pia" && command.Name == Unarchive ? AllowOnlyPolicy.Refusal(command.Name) : null;
    }

    private static CommandContext Person(string id) => new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor(id, ActorKind.Person), Provenance: new Provenance(Payloads.Reason), SignedInAt: DateTimeOffset.UtcNow);

    [Fact]
    public async Task CA71_the_approver_needs_the_right_to_unarchive()
    {
        // [SCENARIO] CA71
        IModule[] modules = [new PolicyModule(), new CompanyArchiveModule()];
        var kernel = new InMemoryKernel(modules);
        foreach (var command in new Command[]
        {
            new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("unarchive", ActorKind.Person, Unarchive, AutonomyLevel.ApprovalRequired)]),
            new ArchiveCompany(Guid.NewGuid()),
        })
        {
            var given = kernel.Execute(Person("owner"), CommandPlan.Of(command));
            Assert.True(given.Committed, KernelJson.Canonical(given.Errors));
        }

        var approval = kernel.Execute(Person("asker"), CommandPlan.Of(new UnarchiveCompany(Guid.NewGuid()))).Policy?.ApprovalId;
        Assert.NotNull(approval);
        bool Archived() => kernel.State<CompanyArchiveState>(CompanyArchive.RecordOf(FakeCallerContext.Company))!.Archived;

        var signedIn = "pia";
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICommandAccessPolicy>(new Rights());
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => new Caller(Person(signedIn), FakeCallerContext.Scopes("setup.admin", "approval.decide"))));
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        JsonObject Body() => new() { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval };

        foreach (var route in new[] { "/commands/approval.approve/simulate", "/commands/approval.approve" })
        {
            using var refused = await PostAsync(client, route, Body());
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            var error = await SingleErrorAsync(refused);
            Assert.Equal((AllowOnlyPolicy.Code, "scope:" + Unarchive), (error.Code, error.Rule));
            Assert.True(Archived());
        }

        signedIn = "ben";
        using var approved = await PostAsync(client, "/commands/approval.approve", Body());
        var text = await approved.Content.ReadAsStringAsync(Ct);
        Assert.True(approved.StatusCode == HttpStatusCode.OK && Bool(Obj(JsonNode.Parse(text))["committed"]), text);
        Assert.False(Archived());
    }
}
