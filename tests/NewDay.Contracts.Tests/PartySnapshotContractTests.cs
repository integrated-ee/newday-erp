using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S20 and S21: the posted-document events carry an optional party snapshot
/// (old events without it stay valid), the posting commands accept no snapshot from the caller, and the four record
/// views list the snapshot fields with English and Estonian labels. All generated from the C# records (design rule 5).
/// </summary>
public sealed class PartySnapshotContractTests
{
    private static readonly string[] SnapshotFields = ["address", "name", "registrationNumber", "vatNumber", "version"];

    /// <summary>
    /// Spec slice-4/parties decision 6 (changed by #248): the snapshot gains the structured address, optional, so an event
    /// stored with only the five fields above stays valid.
    /// </summary>
    private static readonly string[] AddressFields = ["city", "countryCode", "postalCode"];

    /// <summary>
    /// Amended by docs/specs/issued-numbers-and-annex-warnings.md IN63 (#410): the snapshot gains <c>naturalPerson</c>,
    /// optional (boolean or null), so an event stored before it stays valid.
    /// </summary>
    private static readonly string[] NaturalPersonFields = ["naturalPerson"];

    /// <summary>
    /// Amended by docs/specs/invoice-logo-and-address.md increment A (#503): the snapshot gains the buyer's second address
    /// line, region and the address line as printed, optional (text or null), so an event stored before them stays valid.
    /// </summary>
    private static readonly string[] BuyerAddressFields = ["printedAddress", "region", "street2"];

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Theory]
    [InlineData("sales.invoice-posted", "customer")]
    [InlineData("sales.credit-memo-posted", "customer")]
    [InlineData("purchase.invoice-posted", "vendor")]
    [InlineData("purchase.credit-memo-posted", "vendor")]
    public void S21_the_posted_document_event_has_an_optional_nullable_party_snapshot(string eventName, string member)
    {
        // [SCENARIO] S21: optional (not in required) and nullable, so an event stored before the change is still valid;
        // inside, every field is present on a new event (null where the party has none) and the version is an integer.
        var schema = Obj(Obj(Arr(Shipped().ToUiMetadata()["events"]).Select(Obj).Single(e => Str(e["name"]) == eventName))["schema"]);

        Assert.DoesNotContain(member, Strings(schema["required"]));
        var snapshot = Obj(Obj(schema["properties"])[member]);
        Assert.Equal(new[] { "null", "object" }, Strings(snapshot["type"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(SnapshotFields.Concat(AddressFields).Concat(NaturalPersonFields).Concat(BuyerAddressFields).Order(StringComparer.Ordinal), Keys(snapshot["properties"]));
        Assert.Equal(SnapshotFields, Strings(snapshot["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("integer", TypeOf(Obj(snapshot["properties"])["version"]));
        Assert.Equal("string", TypeOf(Obj(snapshot["properties"])["name"]));
    }

    [Theory]
    [InlineData("sales.post-invoice")]
    [InlineData("sales.post-credit-memo")]
    [InlineData("purchase.post-invoice")]
    [InlineData("purchase.post-credit-memo")]
    public void S21_the_posting_commands_take_no_party_data_from_the_caller(string command)
    {
        // [SCENARIO] S21: the snapshot is filled from the master data the handler read, never from input.
        var properties = Keys(Shipped().FindCommand(command)!.ToolInputSchema()["properties"]);

        Assert.Empty(properties.Intersect(
            ["customer", "vendor", "customerName", "vendorName", "registrationNumber", "vatNumber", "address", "party", "partySnapshot"],
            StringComparer.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("sales-invoice", "customer")]
    [InlineData("sales-credit-memo", "customer")]
    [InlineData("purchase-invoice", "vendor")]
    [InlineData("purchase-credit-memo", "vendor")]
    public void S20_the_record_views_list_the_snapshot_fields_optional_and_labelled_in_both_languages(string entity, string party)
    {
        // [SCENARIO] S20: the header shows the registration number, VAT number, address and record version the document
        // names; optional, because a document posted before snapshots has none (shown as "—").
        var record = Arr(Shipped().ToUiMetadata()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity);
        var fields = Arr(record["fields"]).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

        foreach (var suffix in new[] { "RegistrationNumber", "VatNumber", "Address", "Version" })
        {
            var name = party + suffix;
            Assert.True(fields.ContainsKey(name), $"{entity} must show {name}.");
            Assert.False(fields[name]["required"]!.GetValue<bool>(), $"{entity}.{name} must be optional.");
            var label = Obj(fields[name]["label"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(label["en"])), $"{entity}.{name} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace(Str(label["et"])), $"{entity}.{name} needs an Estonian label.");
        }
    }

    private static string TypeOf(JsonNode? property)
    {
        var type = Obj(property)["type"];
        return type is JsonArray array ? Strings(array).Single(t => t != "null") : Str(type);
    }
}
