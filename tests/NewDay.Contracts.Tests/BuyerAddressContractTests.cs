using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c>, <i>Public signatures (A)</i> and the labels after them (#503): the
/// customer's second address line and region, their places on the posted documents' records (BA31) and the snapshot's three
/// new members are generated from the C# records (design rule 5). They are optional, so older events and callers stay valid,
/// and labelled as the spec says; <c>customer.update</c> clears them with null.
/// </summary>
public sealed class BuyerAddressContractTests
{
    private static readonly Lazy<JsonObject> Ui = new(() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata());

    private static JsonObject Single(string list, string key, string value) => Arr(Ui.Value[list]).Select(Obj).Single(e => Str(e[key]) == value);

    private static JsonObject Field(JsonObject owner, string key, string name) =>
        Arr(owner["fields"]).Select(Obj).SingleOrDefault(f => Str(f[key]) == name) ?? throw new Xunit.Sdk.XunitException($"No field {name}.");

    private static (string?, string?) Labels(JsonNode? labels) => (Obj(labels)["en"]?.GetValue<string>(), Obj(labels)["et"]?.GetValue<string>());

    [Theory]
    [InlineData("customer.create", "street2", "Address line 2", "Aadressi 2. rida", false)]
    [InlineData("customer.create", "region", "Region", "Maakond", false)]
    [InlineData("customer.update", "street2", "Address line 2", "Aadressi 2. rida", true)]
    [InlineData("customer.update", "region", "Region", "Maakond", true)]
    public void The_customers_commands_take_the_second_line_and_the_region_as_optional_texts(string command, string member, string en, string et, bool nullClears)
    {
        var field = Field(Single("commands", "name", command), "path", member);

        Assert.Equal((en, et), Labels(field["labels"]));
        Assert.Equal(("text", false, true), (Str(field["kind"]), field["required"]!.GetValue<bool>(), field["nullable"]!.GetValue<bool>()));
        Assert.Equal(nullClears, field["nullClears"]?.GetValue<bool>() ?? false);
    }

    [Theory]
    [InlineData("customer", "street2", "Address line 2", "Aadressi 2. rida")]
    [InlineData("customer", "region", "Region", "Maakond")]
    [InlineData("sales-invoice", "customerStreet2", "Customer address line 2", "Kliendi aadressi 2. rida")]
    [InlineData("sales-invoice", "customerRegion", "Customer region", "Kliendi maakond")]
    [InlineData("sales-credit-memo", "customerStreet2", "Customer address line 2", "Kliendi aadressi 2. rida")]
    [InlineData("sales-credit-memo", "customerRegion", "Customer region", "Kliendi maakond")]
    public void BA31_the_records_show_them_optional_and_with_the_specs_labels(string entity, string name, string en, string et)
    {
        // [SCENARIO] BA31, and the customer's own record (BA30 reads its region there).
        var field = Field(Single("records", "entity", entity), "name", name);

        Assert.Equal((en, et), Labels(field["label"]));
        Assert.Equal(("text", false), (Str(field["type"]), field["required"]!.GetValue<bool>()));
    }

    [Theory]
    [InlineData("sales.invoice-posted", "customer")]
    [InlineData("sales.credit-memo-posted", "customer")]
    [InlineData("purchase.invoice-posted", "vendor")]
    [InlineData("purchase.credit-memo-posted", "vendor")]
    public void The_posted_snapshots_new_members_are_optional_and_nullable_so_older_events_stay_valid(string eventName, string party)
    {
        // Decisions 2 and 5: one snapshot record for both kinds of party; BA16's stored event has none of the three.
        var schema = Obj(Single("events", "name", eventName)["schema"]);
        var snapshot = Obj(Obj(schema["properties"])[party]);
        var properties = Obj(snapshot["properties"]);

        foreach (var (member, en, et) in new[] { ("street2", "Address line 2", "Aadressi 2. rida"), ("region", "Region", "Maakond"), ("printedAddress", "Printed address", "Trükitud aadress") })
        {
            Assert.True(properties.ContainsKey(member), $"{eventName}.{party} must have {member}.");
            var property = Obj(properties[member]);
            Assert.True(property.ContainsKey("x-labels"), $"{eventName}.{party}.{member} needs its labels.");
            Assert.Equal((en, et), Labels(property["x-labels"]));
            Assert.Equal(["null", "string"], Strings(property["type"]).Order(StringComparer.Ordinal));
            Assert.DoesNotContain(member, Strings(snapshot["required"]));
        }
    }

    [Theory]
    [InlineData("vendor.create")]
    [InlineData("vendor.update")]
    public void A_vendors_commands_do_not_take_them(string command)
    {
        // Decision 2: customers only.
        var paths = Arr(Single("commands", "name", command)["fields"]).Select(Obj).Select(f => Str(f["path"])).ToArray();

        Assert.Contains("city", paths); // guards the setup
        Assert.Empty(paths.Intersect(["street2", "region", "printedAddress"]));
    }
}
