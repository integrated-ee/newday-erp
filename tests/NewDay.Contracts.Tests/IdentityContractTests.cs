using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/slice-2/identity.md, I59: the generated contracts, as the server serves them (with the scope each
/// command needs, from <c>ScopeCatalog.Default</c>), list every public identity command under
/// <c>identity.admin</c>; the token service's own <c>identity.accept-invitation</c> is in no generated contract.
/// </summary>
public sealed class IdentityContractTests
{
    private static ContractSet Contracts() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor);

    private static JsonArray UiCommands() =>
        Contracts().ToUiMetadata()["commands"] as JsonArray ?? throw new InvalidOperationException("ui-metadata has no commands array");

    [Theory]
    [InlineData("identity.define-permission-set")]
    [InlineData("identity.define-role")]
    [InlineData("identity.invite-person")]
    [InlineData("identity.cancel-invitation")]
    [InlineData("identity.assign-role")]
    [InlineData("identity.remove-role")]
    [InlineData("identity.revoke-membership")]
    public void I59_each_public_identity_command_is_in_the_ui_metadata_under_identity_admin(string name)
    {
        var command = UiCommands().SingleOrDefault(c => c?["name"]?.GetValue<string>() == name);

        Assert.True(command is not null, $"ui-metadata must list {name}");
        Assert.Equal("identity", command["module"]?.GetValue<string>());
        Assert.Equal(["identity.admin"], (command["scopes"] as JsonArray ?? []).Select(s => s!.GetValue<string>()).ToArray());
    }

    [Fact]
    public void I59_the_acceptance_command_of_the_token_service_is_in_neither_the_ui_metadata_nor_the_MCP_tools()
    {
        var contracts = Contracts();

        Assert.DoesNotContain(UiCommands(), c => c?["name"]?.GetValue<string>() == "identity.accept-invitation");
        var tools = contracts.ToMcpTools().ToJsonString();
        Assert.Contains("identity_invite_person", tools, StringComparison.Ordinal);
        Assert.DoesNotContain("identity_accept_invitation", tools, StringComparison.Ordinal);
        Assert.DoesNotContain("identity.accept-invitation", tools, StringComparison.Ordinal);
    }
}
