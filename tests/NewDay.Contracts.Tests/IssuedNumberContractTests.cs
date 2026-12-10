using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md §4 (IN60–IN64, #409, #410) in the generated contracts of the shipped
/// distribution (design rule 5): the optional <c>issuedNo</c> of the sales posting commands, events and records, the
/// optional <c>confirmedWarnings</c> of filing, the snapshot's <c>naturalPerson</c>, and the texts of the new codes.
/// </summary>
public sealed partial class IssuedNumberContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static JsonObject UiCommandSchema(ContractSet contracts, string name) =>
        Obj(Obj(Arr(contracts.ToUiMetadata()["commands"]).Select(Obj).Single(c => Str(c["name"]) == name))["schema"]);

    private static JsonObject UiEventSchema(ContractSet contracts, string name) =>
        Obj(Obj(Arr(contracts.ToUiMetadata()["events"]).Select(Obj).Single(e => Str(e["name"]) == name))["schema"]);

    private static Dictionary<string, JsonObject> RecordFields(ContractSet contracts, string entity) =>
        Arr(Arr(contracts.ToUiMetadata()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity)["fields"])
            .Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

    private static string[] TypesOf(JsonNode? property) => Obj(property)["type"] switch
    {
        JsonArray array => [.. Strings(array).Order(StringComparer.Ordinal)],
        var single => [Str(single)],
    };

    private static (string En, string Et) Labels(JsonObject property) =>
        (Str(Obj(property["x-labels"])["en"]), Str(Obj(property["x-labels"])["et"]));

    [Theory]
    [InlineData("sales.post-invoice")]
    [InlineData("sales.post-credit-memo")]
    public void IN60_the_sales_posting_commands_take_an_optional_labelled_issued_number(string command)
    {
        // [SCENARIO] IN60.
        var contracts = Shipped();
        var schema = UiCommandSchema(contracts, command);
        var issuedNo = Obj(Obj(schema["properties"])["issuedNo"]);

        Assert.DoesNotContain("issuedNo", Strings(schema["required"]));
        Assert.Equal(["null", "string"], TypesOf(issuedNo));
        Assert.Equal(("Issued no.", "Väljastatud nr"), Labels(issuedNo));
        Assert.Contains("issuedNo", Keys(contracts.FindCommand(command)!.ToolInputSchema()["properties"]));
    }

    [Theory]
    [InlineData("sales.invoice-posted")]
    [InlineData("sales.credit-memo-posted")]
    public void IN60_the_posted_events_have_an_optional_nullable_issued_number(string eventName)
    {
        // [SCENARIO] IN60: optional, so an event stored before the change stays valid (IN17).
        var schema = UiEventSchema(Shipped(), eventName);

        Assert.DoesNotContain("issuedNo", Strings(schema["required"]));
        Assert.Equal(["null", "string"], TypesOf(Obj(schema["properties"])["issuedNo"]));
    }

    [Theory]
    [InlineData("vat.file-return")]
    [InlineData("vat.amend-return")]
    public void IN61_filing_takes_optional_confirmed_warnings_as_an_array_of_strings(string command)
    {
        // [SCENARIO] IN61.
        var contracts = Shipped();
        var schema = UiCommandSchema(contracts, command);
        var confirmed = Obj(Obj(schema["properties"])["confirmedWarnings"]);

        Assert.DoesNotContain("confirmedWarnings", Strings(schema["required"]));
        Assert.Equal(["array", "null"], TypesOf(confirmed));
        Assert.Equal("string", Str(Obj(confirmed["items"])["type"]));
        var (en, et) = Labels(confirmed);
        Assert.False(string.IsNullOrWhiteSpace(en) || string.IsNullOrWhiteSpace(et), "confirmedWarnings needs en and et labels.");
        Assert.Contains("confirmedWarnings", Keys(contracts.FindCommand(command)!.ToolInputSchema()["properties"]));
    }

    [Theory]
    [InlineData("vat.return-filed")]
    [InlineData("vat.return-amended")]
    public void IN61_the_filed_events_have_optional_nullable_confirmed_warnings(string eventName)
    {
        var schema = UiEventSchema(Shipped(), eventName);

        Assert.DoesNotContain("confirmedWarnings", Strings(schema["required"]));
        Assert.Equal(["array", "null"], TypesOf(Obj(schema["properties"])["confirmedWarnings"]));
    }

    [Theory]
    [InlineData("sales-invoice", new[] { "issuedNo" })]
    [InlineData("sales-credit-memo", new[] { "issuedNo", "invoiceIssuedNo" })]
    public void IN62_the_records_list_the_issued_numbers_optional_and_labelled(string entity, string[] names)
    {
        // [SCENARIO] IN62.
        var fields = RecordFields(Shipped(), entity);

        foreach (var name in names)
        {
            Assert.True(fields.ContainsKey(name), $"{entity} must show {name}.");
            Assert.False(fields[name]["required"]!.GetValue<bool>(), $"{entity}.{name} must be optional.");
            var label = Obj(fields[name]["label"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(label["en"])) || string.IsNullOrWhiteSpace(Str(label["et"])), $"{entity}.{name} needs en and et labels.");
        }

        Assert.Equal(("Issued no.", "Väljastatud nr"), (Str(Obj(fields["issuedNo"]["label"])["en"]), Str(Obj(fields["issuedNo"]["label"])["et"])));
    }

    [Theory]
    [InlineData("sales.invoice-posted", "customer")]
    [InlineData("sales.credit-memo-posted", "customer")]
    [InlineData("purchase.invoice-posted", "vendor")]
    [InlineData("purchase.credit-memo-posted", "vendor")]
    public void IN63_the_party_snapshot_has_an_optional_nullable_natural_person(string eventName, string member)
    {
        // [SCENARIO] IN63.
        var snapshot = Obj(Obj(UiEventSchema(Shipped(), eventName)["properties"])[member]);

        Assert.DoesNotContain("naturalPerson", Strings(snapshot["required"]));
        Assert.Equal(["boolean", "null"], TypesOf(Obj(snapshot["properties"])["naturalPerson"]));
    }

    // --- IN64 the error catalog ----------------------------------------------------------------------------------------

    [GeneratedRegex("\\{(amount|threshold)(?::([a-z]+))?\\}", RegexOptions.CultureInvariant)]
    private static partial Regex AmountPlaceholder();

    private static JsonObject Errors() => Obj(Obj(Shipped().ToUiMetadata()["messages"])["errors"]);

    public static TheoryData<string, string, string> Texts => new()
    {
        { "sales.issued-no-duplicate", "The issued number {issuedNo} is already used, by {no}.", "Väljastatud number {issuedNo} on juba kasutusel, dokumendil {no}." },
        { "sales.issued-no-series-number", "{issuedNo} is a number of the company's own series {series}, so it cannot be an issued number.", "{issuedNo} on ettevõtte enda numbriseeria {series} number, seega ei saa see olla väljastatud number." },
        { "sales.issued-no-too-long", "The issued number can be at most {max} characters long.", "Väljastatud number võib olla kuni {max} märki pikk." },
        // command-warnings.md section 7 replaced the {party} texts: the party is named by its number, never its name.
        { "vat.annex-identifier-missing", "A party[ ({partyNumber})] reaches the {annex} threshold with {amount:amount}, but has no registration number the annex can list, so its documents {documents} are left out.", "Osapool[ ({partyNumber})] ületab lisa {annex} piirmäära ({amount:amount}), kuid tal pole registrikoodi, mida lisas näidata, seega jäävad tema dokumendid {documents} lisast välja." },
        { "vat.annex-identifier-unconfirmed", "The return leaves a party[ ({partyNumber})] out of {annex}; confirm it or correct the party's documents first.", "Deklaratsioon jätab osapoole[ ({partyNumber})] lisast {annex} välja; kinnita see või paranda enne osapoole dokumendid." },
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void IN64_the_new_codes_have_the_specs_english_and_estonian_texts(string code, string en, string et)
    {
        // [SCENARIO] IN64.
        var message = Obj(Obj(Errors()[code])["message"]);

        Assert.Equal((en, et), (Str(message["en"]), Str(message["et"])));
    }

    [Theory]
    [InlineData("sales.issued-no-duplicate", "If {no} is wrong, credit it first; otherwise this document is already entered.", "Kui {no} on vale, tee sellele kõigepealt kreeditarve; muidu on see dokument juba sisestatud.")]
    [InlineData("vat.annex-identifier-missing", "Add the party's registration number and correct its documents with a credit memo and a new invoice, or confirm that the annex leaves them out.", "Lisa osapoole registrikood ja paranda tema dokumendid kreeditarve ja uue arvega või kinnita, et lisa jätab need välja.")]
    [InlineData("vat.annex-identifier-unconfirmed", "Confirm the listed parties on the VAT return and file again.", "Kinnita loetletud osapooled käibedeklaratsioonil ja esita uuesti.")]
    public void IN64_the_duplicate_and_the_two_vat_codes_have_next_steps(string code, string? en, string? et)
    {
        var next = Obj(Obj(Errors()[code])["nextStep"]);

        Assert.False(string.IsNullOrWhiteSpace(Str(next["en"])) || string.IsNullOrWhiteSpace(Str(next["et"])), $"{code} needs an en and et next step.");
        if (en is not null)
        {
            Assert.Equal((en, et), (Str(next["en"]), Str(next["et"])));
        }
    }

    [Fact]
    public void IN64_amount_and_threshold_are_typed_as_amounts_wherever_a_text_uses_them()
    {
        var entry = Obj(Errors()["vat.annex-identifier-missing"]);

        foreach (var part in new[] { "message", "nextStep" })
        {
            foreach (var language in new[] { "en", "et" })
            {
                var text = Str(Obj(entry[part])[language]);
                Assert.All(AmountPlaceholder().Matches(text), m => Assert.Equal("amount", m.Groups[2].Value));
            }
        }

        Assert.Contains("{amount:amount}", Str(Obj(entry["message"])["en"]), StringComparison.Ordinal);
    }
}
