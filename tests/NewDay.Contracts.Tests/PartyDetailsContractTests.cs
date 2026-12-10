using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P48: the new party members, the blocked flag, the record fields, the
/// snapshot's address and the result's warnings are generated from the C# records (design rule 5); no party command
/// carries a number (decision 1); every new error and warning code has its texts in both languages; the list views lead
/// with the number.
/// </summary>
public sealed class PartyDetailsContractTests
{
    private static readonly string[] NewMembers = ["city", "contactName", "countryCode", "email", "languageCode", "phone", "postalCode"];

    private static readonly string[] RecordFields = ["blocked", "city", "contactName", "countryCode", "email", "languageCode", "number", "phone", "postalCode"];

    private static readonly Lazy<ContractSet> Set = new(() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())));

    private static JsonObject Ui() => Set.Value.ToUiMetadata();

    private static JsonObject Command(string name) =>
        Arr(Ui()["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name) ?? throw new Xunit.Sdk.XunitException($"No generated command {name}.");

    private static JsonObject Properties(string command) => Obj(Set.Value.FindCommand(command)!.ToolInputSchema()["properties"]);

    private static string[] Required(string command) =>
        [.. Strings(Set.Value.FindCommand(command)!.ToolInputSchema()["required"] ?? new JsonArray()).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("customer.create")]
    [InlineData("customer.update")]
    [InlineData("vendor.create")]
    [InlineData("vendor.update")]
    public void P48_create_and_update_carry_the_new_members_optional_and_labelled_in_both_languages(string command)
    {
        var properties = Properties(command);
        var fields = Arr(Command(command)["fields"]).Select(Obj).ToDictionary(f => Str(f["path"]), StringComparer.Ordinal);

        foreach (var member in NewMembers)
        {
            Assert.True(properties.ContainsKey(member), $"{command} must have {member}.");
            Assert.Contains("null", Types(Obj(properties[member])["type"]));
            Assert.DoesNotContain(member, Required(command));
            var labels = Obj(fields[member]["labels"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["en"])), $"{command}.{member} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["et"])), $"{command}.{member} needs an Estonian label.");
        }
    }

    [Theory]
    [InlineData("customer.update")]
    [InlineData("vendor.update")]
    public void P48_blocked_is_a_boolean_or_null_on_update(string command)
    {
        var blocked = Obj(Properties(command)["blocked"]);

        Assert.Equal(new[] { "boolean", "null" }, Types(blocked["type"]).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("blocked", Required(command));
    }

    [Theory]
    [InlineData("customer.create")]
    [InlineData("vendor.create")]
    public void P48_a_new_party_cannot_be_created_blocked(string command) =>
        Assert.False(Properties(command).ContainsKey("blocked"));

    [Theory]
    [InlineData("customer.create")]
    [InlineData("customer.update")]
    [InlineData("customer.restore-version")]
    [InlineData("vendor.create")]
    [InlineData("vendor.update")]
    [InlineData("vendor.restore-version")]
    public void P48_no_party_command_takes_a_number_from_the_caller(string command) =>
        // [SCENARIO] P5, decision 1: the kernel draws it; a person or an agent never types it.
        Assert.Empty(Properties(command).Select(p => p.Key).Intersect(["number", "no", "customerNo", "vendorNo", "customerNumber", "vendorNumber"], StringComparer.OrdinalIgnoreCase));

    [Theory]
    [InlineData("customer")]
    [InlineData("vendor")]
    public void P48_the_records_show_the_number_and_the_new_fields_labelled_in_both_languages(string entity)
    {
        var record = Arr(Ui()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity);
        var fields = Arr(record["fields"]).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

        foreach (var name in RecordFields)
        {
            Assert.True(fields.ContainsKey(name), $"{entity} must show {name}.");
            var label = Obj(fields[name]["label"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(label["en"])), $"{entity}.{name} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace(Str(label["et"])), $"{entity}.{name} needs an Estonian label.");
        }
    }

    [Theory]
    [InlineData("sales-invoice", "customer")]
    [InlineData("sales-credit-memo", "customer")]
    [InlineData("purchase-invoice", "vendor")]
    [InlineData("purchase-credit-memo", "vendor")]
    public void P48_the_posted_document_records_show_the_snapshots_address(string entity, string party)
    {
        var record = Arr(Ui()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity);
        var fields = Arr(record["fields"]).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

        foreach (var suffix in new[] { "PostalCode", "City", "CountryCode" })
        {
            var name = party + suffix;
            Assert.True(fields.ContainsKey(name), $"{entity} must show {name}.");
            Assert.False(fields[name]["required"]!.GetValue<bool>(), $"{entity}.{name} must be optional.");
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(fields[name]["label"])["et"])), $"{entity}.{name} needs an Estonian label.");
        }
    }

    [Theory]
    [InlineData("customer.invalid-email")]
    [InlineData("customer.invalid-phone")]
    [InlineData("customer.invalid-country-code")]
    [InlineData("customer.invalid-language-code")]
    [InlineData("customer.invalid-registration-number")]
    [InlineData("customer.invalid-vat-number")]
    [InlineData("customer.blocked")]
    [InlineData("customer.duplicate-registration-number")]
    [InlineData("customer.duplicate-vat-number")]
    [InlineData("vendor.invalid-email")]
    [InlineData("vendor.invalid-country-code")]
    [InlineData("vendor.invalid-language-code")]
    [InlineData("vendor.invalid-registration-number")]
    [InlineData("vendor.invalid-vat-number")]
    [InlineData("vendor.blocked")]
    [InlineData("vendor.duplicate-registration-number")]
    [InlineData("vendor.duplicate-vat-number")]
    [InlineData("customer.registration-number-too-long")]
    [InlineData("customer.vat-number-too-long")]
    [InlineData("customer.unblock-needs-person")]
    [InlineData("vendor.registration-number-too-long")]
    [InlineData("vendor.vat-number-too-long")]
    [InlineData("vendor.unblock-needs-person")]
    [InlineData("localization.ee.invalid-registration-number")]
    [InlineData("localization.ee.invalid-vat-number")]
    public void P48_every_new_code_has_a_message_and_a_next_step_in_both_languages(string code)
    {
        var entry = Obj(Obj(Obj(Ui()["messages"])["errors"])[code]);

        foreach (var language in new[] { "en", "et" })
        {
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(entry["message"])[language])), $"{code} needs a {language} message.");
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(entry["nextStep"])[language])), $"{code} needs a {language} next step.");
        }
    }

    [Theory]
    [InlineData("customer.duplicate-vat-number")]
    [InlineData("customer.duplicate-registration-number")]
    [InlineData("vendor.duplicate-vat-number")]
    [InlineData("vendor.duplicate-registration-number")]
    public void P48_a_duplicate_warning_names_the_other_party_by_number_only_in_both_languages(string code)
    {
        // Review of #248 (decision 4): the caller may lack read access to the other party, so no name.
        var message = Obj(Obj(Obj(Obj(Ui()["messages"])["errors"])[code])["message"]);

        Assert.All(new[] { "en", "et" }, l => Assert.DoesNotContain("{name}", Str(message[l]), StringComparison.Ordinal));
        Assert.All(new[] { "en", "et" }, l => Assert.Contains("{number}", Str(message[l]), StringComparison.Ordinal));
    }

    [Fact]
    public void P48_the_command_result_and_each_step_carry_warnings()
    {
        var schemas = Obj(Obj(Set.Value.ToOpenApi()["components"])["schemas"]);
        var result = Obj(schemas["CommandResult"]);
        var step = Obj(Obj(Obj(result["properties"])["steps"])["items"]);

        Assert.True(Obj(result["properties"]).ContainsKey("warnings"));
        Assert.True(Obj(step["properties"]).ContainsKey("warnings"));
        Assert.Equal("array", Types(Obj(Obj(result["properties"])["warnings"])["type"]).Single(t => t != "null"));
    }

    [Theory]
    [InlineData("customer.list")]
    [InlineData("vendor.list")]
    public void P48_the_party_lists_lead_with_the_number(string view)
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        var json = catalog.Views.Select(v => JsonNode.Parse(v)!.AsObject()).Single(v => Str(v["id"]) == view);

        Assert.Equal("number", Str(Obj(Arr(json["columns"])[0])["field"]));
    }
}
