using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c> T71 (decision 10): the proposal, acceptance and rejection of a
/// party's VAT treatment are generated from the C# records like any command (design rule 5): MCP tools an agent can
/// call, a required treatment on the proposal, a required version on the acceptance, the scope of the party's other
/// commands, and the customer and vendor records show the pending proposal.
/// </summary>
public sealed class VatTreatmentPersonOnlyContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
        .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor);

    private static JsonObject Ui() => Shipped().ToUiMetadata();

    private static JsonObject Command(string name) =>
        Arr(Ui()["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name) ?? throw new Xunit.Sdk.XunitException($"No generated command {name}.");

    private static string[] Required(string command) =>
        [.. Strings(Shipped().FindCommand(command)!.ToolInputSchema()["required"] ?? new JsonArray()).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("customer.propose-vat-treatment", "customer_propose_vat_treatment")]
    [InlineData("customer.accept-vat-treatment", "customer_accept_vat_treatment")]
    [InlineData("customer.reject-vat-treatment", "customer_reject_vat_treatment")]
    [InlineData("vendor.propose-vat-treatment", "vendor_propose_vat_treatment")]
    [InlineData("vendor.accept-vat-treatment", "vendor_accept_vat_treatment")]
    [InlineData("vendor.reject-vat-treatment", "vendor_reject_vat_treatment")]
    public void T71_the_distribution_ships_each_treatment_command_as_a_provider_safe_MCP_tool(string contract, string tool)
    {
        var command = Shipped().FindCommand(contract);

        Assert.NotNull(command);
        Assert.Equal(tool, command.ToolName);
        ProviderSchema.AssertSafe(command.ToolInputSchema(), command.ToolName);
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(Command(contract)["labels"])["et"])), $"{contract} needs an Estonian title.");
    }

    [Theory]
    [InlineData("customer.propose-vat-treatment", "customerId")]
    [InlineData("vendor.propose-vat-treatment", "vendorId")]
    public void T71_a_proposal_requires_the_treatment_with_the_three_options(string contract, string party)
    {
        Assert.Equal(new[] { "commandId", party, "vatTreatment" }.Order(StringComparer.Ordinal), Required(contract));
        var field = Arr(Command(contract)["fields"]).Select(Obj).Single(f => Str(f["path"]) == "vatTreatment");
        Assert.Equal(new[] { "domestic", "eu", "non-eu" }, Strings(field["options"]));
    }

    [Theory]
    [InlineData("customer.accept-vat-treatment", "customerId")]
    [InlineData("vendor.accept-vat-treatment", "vendorId")]
    public void T71_an_acceptance_requires_the_version_the_person_looked_at(string contract, string party) =>
        // [SCENARIO] T61: without expectedVersion an acceptance could take a proposal swapped in afterwards.
        Assert.Equal(new[] { "commandId", "expectedVersion", party }.Order(StringComparer.Ordinal), Required(contract));

    [Theory]
    [InlineData("customer.reject-vat-treatment", "customerId")]
    [InlineData("vendor.reject-vat-treatment", "vendorId")]
    public void T71_a_rejection_needs_only_the_party(string contract, string party) =>
        Assert.Equal(new[] { "commandId", party }.Order(StringComparer.Ordinal), Required(contract));

    [Theory]
    [InlineData("customer.propose-vat-treatment", "customer.write")]
    [InlineData("customer.accept-vat-treatment", "customer.write")]
    [InlineData("customer.reject-vat-treatment", "customer.write")]
    [InlineData("vendor.propose-vat-treatment", "vendor.write")]
    [InlineData("vendor.accept-vat-treatment", "vendor.write")]
    [InlineData("vendor.reject-vat-treatment", "vendor.write")]
    public void T71_each_command_has_the_scope_of_the_partys_other_commands(string contract, string scope) =>
        Assert.Equal(scope, global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor(contract));

    [Theory]
    [InlineData("customer")]
    [InlineData("vendor")]
    public void T71_the_customer_and_vendor_records_show_the_pending_proposal(string entity)
    {
        // [SCENARIO] Decision 10: a person sees what was proposed before accepting it.
        var record = Arr(Ui()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity);

        var field = Arr(record["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == "pendingVatTreatment");
        Assert.NotNull(field);
        Assert.Equal(("Proposed VAT treatment", "Pakutud käibemaksukohtlemine"), (Str(Obj(field["label"])["en"]), Str(Obj(field["label"])["et"])));
    }

    [Theory]
    [InlineData("customer", "customerId")]
    [InlineData("vendor", "vendorId")]
    public void T71_the_records_offer_accept_and_reject_only_while_a_proposal_is_pending(string entity, string party)
    {
        // [SCENARIO] Decision 10: the person accepts the version they see; the buttons are not shown with nothing pending.
        var record = Arr(Ui()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity);
        var actions = Arr(record["actions"]).Select(Obj).ToArray();

        foreach (var command in new[] { entity + ".accept-vat-treatment", entity + ".reject-vat-treatment" })
        {
            var action = actions.SingleOrDefault(a => Str(a["command"]) == command);
            Assert.True(action is not null, $"The {entity} record must offer {command}.");
            Assert.Equal(("$self", "$version"), (Str(Obj(action["prefill"])[party]), Str(Obj(action["prefill"])["expectedVersion"])));
            Assert.True(action["when"] is JsonObject, $"{command} must be shown only while a proposal is pending.");
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(action["label"])["et"])));
        }
    }
}
