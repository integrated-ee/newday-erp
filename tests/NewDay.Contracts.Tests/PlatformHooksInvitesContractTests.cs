using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Scheduling;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/platform-hooks-invites.md W10 (#263): the shipped server keeps every scheduled input it declares (the
/// ECB rate import among them) and serves the documents routes through the documents module's hook. No Docker.
/// </summary>
public sealed class ShippedModuleHookTests
{
    private static WebApplication BuildServer() =>
        global::NewDay.Server.ServerApp.Build(["--environment=Testing", "--ExchangeRates:UseFixed=true"]);

    [Fact]
    public async Task W10_every_declared_scheduled_input_is_registered_in_the_shipped_server()
    {
        await using var app = BuildServer();

        var inputs = app.Services.GetServices<IScheduledInput>().ToArray();
        var missing = ScheduleWorker.MissingScheduledInputs(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()), inputs);

        Assert.NotEmpty(inputs);
        Assert.Empty(missing);
    }

    [Fact]
    public async Task W10_the_shipped_documents_routes_come_from_the_documents_module()
    {
        await using var app = BuildServer();
        IEndpointRouteBuilder routes = app;

        var documents = routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => (e.RoutePattern.RawText ?? "").TrimStart('/').StartsWith("documents/", StringComparison.Ordinal)
                || (e.RoutePattern.RawText ?? "").TrimStart('/').StartsWith("attachments/", StringComparison.Ordinal))
            .ToArray();

        Assert.True(documents.Length >= 3, "The shipped server serves the documents and attachment routes; found " + documents.Length);
        Assert.All(documents, e => Assert.Equal("documents", e.Metadata.GetMetadata<global::NewDay.Host.ModuleRouteMetadata>()?.Module));
    }
}

/// <summary>A command with an optional server-filled member (spec Q5).</summary>
[ContractName("fill.set")]
public sealed record FillSet(
    Guid CommandId,
    string Name,
    [ServerFilled] string? Secret = null) : Command(CommandId);

/// <summary>A command whose server-filled member has no default: a client could never send a valid payload (spec Q5).</summary>
[ContractName("fillbad.set")]
public sealed record FillBadSet(
    Guid CommandId,
    [ServerFilled] string Secret) : Command(CommandId);

public sealed class FillModule : IModule
{
    public string Name => "fill";

    public void Register(IModuleBuilder builder) => builder.Handle<FillSet>((_, _) => Decision.None);
}

public sealed class FillBadModule : IModule
{
    public string Name => "fillbad";

    public void Register(IModuleBuilder builder) => builder.Handle<FillBadSet>((_, _) => Decision.None);
}

/// <summary>
/// docs/specs/platform-hooks-invites.md Q4–Q6 (#264): a server-filled member is in no generated contract and a client
/// that sends it is refused; <c>identity.invite-person</c>'s link key hash is server-filled; the link command is
/// internal. No Docker.
/// </summary>
public sealed class ServerFilledMemberTests
{
    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor);

    private static CommandContract Invite() =>
        Shipped().FindCommand("identity.invite-person") ?? throw new InvalidOperationException("identity.invite-person must be shipped");

    private static JsonObject InvitePayload() => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["invitationId"] = Guid.NewGuid(),
        ["email"] = "new.person@example.com",
        ["expiresOn"] = "2026-12-07",
        ["roles"] = new JsonArray(new JsonObject { ["role"] = "Accountant" }),
    };

    private static CommandReadResult Read(CommandContract contract, JsonObject payload) =>
        CommandReader.Read(contract, JsonSerializer.SerializeToElement(payload));

    [Fact]
    public void Q4_the_invite_link_key_hash_is_in_no_generated_contract()
    {
        var shipped = Shipped();
        var invite = Invite();

        Assert.False(((JsonObject)invite.Schema()["properties"]!).ContainsKey("linkKeyHash"), "JSON Schema of identity.invite-person");
        Assert.DoesNotContain("linkKeyHash", invite.ToolInputSchema().ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(invite.Fields, f => f.Path.Contains("linkKeyHash", StringComparison.Ordinal));
        Assert.DoesNotContain("linkKeyHash", shipped.ToOpenApi().ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("linkKeyHash", shipped.ToMcpTools().ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("linkKeyHash", shipped.ToUiMetadata().ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Q4_a_payload_with_a_link_key_hash_is_refused_as_server_filled()
    {
        var payload = InvitePayload();
        payload["linkKeyHash"] = "ungWv48Bz-pBQUDeXa4iI7ADYaOWF3qctBD_YfIAFa0";

        var result = Read(Invite(), payload);

        Assert.Null(result.Command);
        var error = Assert.Single(result.Errors);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "linkKeyHash", "server-filled"), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public void Q4_a_null_link_key_hash_is_refused_too_because_naming_the_member_is_enough()
    {
        var payload = InvitePayload();
        payload["linkKeyHash"] = null;

        var result = Read(Invite(), payload);

        Assert.Null(result.Command);
        Assert.Contains(result.Errors, e => e.Code == ContractErrorCodes.InvalidPayload && e.Field == "linkKeyHash" && e.Rule == "server-filled");
    }

    [Fact]
    public void Q4_without_it_the_invitation_reads_with_no_link_key_hash()
    {
        var result = Read(Invite(), InvitePayload());

        Assert.Empty(result.Errors);
        var invite = Assert.IsType<global::NewDay.Host.Identity.InvitePerson>(result.Command);
        Assert.Null(invite.LinkKeyHash);
    }

    [Fact]
    public void Q5_any_optional_server_filled_member_is_left_out_and_refused_when_sent()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new FillModule()]));
        var set = contracts.FindCommand("fill.set")!;

        Assert.True(((JsonObject)set.Schema()["properties"]!).ContainsKey("name"));
        Assert.False(((JsonObject)set.Schema()["properties"]!).ContainsKey("secret"));
        Assert.DoesNotContain("secret", contracts.ToMcpTools().ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", contracts.ToUiMetadata().ToJsonString(), StringComparison.Ordinal);

        var sent = Read(set, new JsonObject { ["commandId"] = Guid.NewGuid(), ["name"] = "n", ["secret"] = "chosen-by-client" });
        Assert.Null(sent.Command);
        Assert.Contains(sent.Errors, e => e.Code == ContractErrorCodes.InvalidPayload && e.Field == "secret" && e.Rule == "server-filled");

        var plain = Read(set, new JsonObject { ["commandId"] = Guid.NewGuid(), ["name"] = "n" });
        Assert.Null(Assert.IsType<FillSet>(plain.Command).Secret);
    }

    [Fact]
    public void Q5_a_server_filled_member_without_a_default_is_refused_at_generation_naming_command_and_member()
    {
        var error = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new FillBadModule()])));

        Assert.Contains(error.Problems, p => p.Contains("fillbad.set", StringComparison.Ordinal) && p.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Q6_the_link_command_is_shipped_but_internal_so_no_client_surface_offers_it()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        var shipped = Shipped();

        Assert.Contains("identity.issue-invitation-link", catalog.Commands.Values);
        Assert.True(InternalCommandAttribute.IsOn(typeof(global::NewDay.Host.Identity.IssueInvitationLink)));

        // Its label stands among the names of what no surface describes (explain-palette-et 7a), and it stands nowhere else.
        var metadata = shipped.ToUiMetadata();
        var named = metadata["messages"]!["commands"]!.AsObject();
        Assert.Equal(["en", "et"], named["identity.issue-invitation-link"]!.AsObject().Select(l => l.Key));
        Assert.True(named.Remove("identity.issue-invitation-link"));
        Assert.DoesNotContain("identity.issue-invitation-link", metadata.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("identity_issue_invitation_link", shipped.ToMcpTools().ToJsonString(), StringComparison.Ordinal);
    }
}
