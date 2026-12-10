using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/ui-hints.md UH31–UH36 (#199): the shipped command records carry the UI hint attributes, so
/// the forms generated from them are what the web adapter used to guess, or better, and the shipped views no longer
/// repeat what the contract says.
/// </summary>
public sealed class UiHintsShippedTests
{
    private static readonly Lazy<JsonObject> Metadata = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata());

    private static JsonObject Command(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new InvalidOperationException($"The shipped metadata has no command {name}.");

    private static JsonObject Field(string command, string path) =>
        Arr(Command(command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new InvalidOperationException($"{command} has no field {path}.");

    [Theory]
    [InlineData("bank-statement.import", "openingBalance")]
    [InlineData("bank-statement.import", "closingBalance")]
    [InlineData("bank-statement.import", "lines[].amount")]
    [InlineData("crm.create-opportunity", "amount")]
    [InlineData("crm.update-opportunity", "amount")]
    [InlineData("payment.record-made", "amount")]
    [InlineData("payment.record-made", "applications[].amount")]
    [InlineData("payment.record-received", "amount")]
    [InlineData("payment.record-received", "applications[].amount")]
    [InlineData("purchase.post-invoice", "lines[].unitPrice")]
    [InlineData("sales.post-invoice", "lines[].unitPrice")]
    [InlineData("sales.create-quote", "lines[].unitPrice")]
    [InlineData("sales.update-quote", "lines[].unitPrice")]
    public void UH31_amounts_in_the_commands_currency_are_money_with_its_currency_field(string command, string path)
    {
        // [SCENARIO] UH31: until #199 these were decimals in the contract and money only where a designed view said
        // "currencyField" (a second, hand-written definition).
        var field = Field(command, path);
        Assert.True(field["money"] is JsonValue money && money.GetValue<bool>(), $"{command} {path} must be money.");
        Assert.Equal("currency", Str(field["currencyField"]));
        Assert.Equal("number", Str(field["kind"]));
    }

    [Theory]
    [InlineData("project-entry.record-expense", "amount")]
    [InlineData("project-entry.record-expense", "billableAmount")]
    [InlineData("project.create", "budget[].unitCost")]
    [InlineData("project.create", "budget[].unitPrice")]
    [InlineData("project.create", "billingPlan[].amount")]
    [InlineData("project.create", "resourcePrices[].unitPrice")]
    [InlineData("project.update", "budget[].unitCost")]
    [InlineData("project.update", "budget[].unitPrice")]
    [InlineData("project.update", "billingPlan[].amount")]
    [InlineData("project.update", "resourcePrices[].unitPrice")]
    [InlineData("resource.create", "unitCost")]
    [InlineData("resource.create", "unitPrice")]
    [InlineData("resource.set-price", "unitCost")]
    [InlineData("resource.set-price", "unitPrice")]
    public void UH32_amounts_in_the_base_currency_are_money_without_a_currency_field(string command, string path)
    {
        // [SCENARIO] UH32: projects and resources are priced in the base currency (services spec), so no field holds it.
        var field = Field(command, path);
        Assert.True(field["money"] is JsonValue money && money.GetValue<bool>(), $"{command} {path} must be money.");
        Assert.False(field.ContainsKey("currencyField"), $"{command} {path} is in the base currency: no currencyField.");
    }

    [Theory]
    [InlineData("sales.post-invoice", "lines[].quantity")]
    [InlineData("purchase.post-invoice", "lines[].quantity")]
    [InlineData("sales.create-quote", "lines[].quantity")]
    [InlineData("project.create", "budget[].quantity")]
    [InlineData("project-entry.record-time", "hours")]
    [InlineData("calendar.create", "hoursPerDay")]
    [InlineData("currency.set-exchange-rate", "rate")]
    [InlineData("currency.import-rates", "rates[].rate")]
    [InlineData("tax.set-rate", "percent")]
    [InlineData("tax.create-category", "rates[].percent")]
    [InlineData("settlement.apply-payment", "applications[].amount")]
    [InlineData("settlement.apply-credit-memo", "applications[].amount")]
    public void UH33_quantities_rates_percents_and_settlement_amounts_are_not_money(string command, string path)
    {
        // [SCENARIO] UH33: a quantity shown as money would pad and append a currency; a settlement amount is in the applied
        // document's currency, which no field of the command holds.
        var field = Field(command, path);
        Assert.Equal("number", Str(field["kind"]));
        Assert.False(field.ContainsKey("money"), $"{command} {path} is not money.");
    }

    [Theory]
    [InlineData("company.create", "companyId")]
    [InlineData("contact.create", "contactId")]
    [InlineData("crm.create-opportunity", "opportunityId")]
    [InlineData("crm.log-interaction", "interactionId")]
    [InlineData("customer.create", "customerId")]
    [InlineData("resource.create", "resourceId")]
    [InlineData("sales.create-quote", "quoteId")]
    [InlineData("vendor.create", "vendorId")]
    [InlineData("identity.invite-person", "invitationId")]
    [InlineData("payment-file.create", "fileId")]
    [InlineData("project-entry.record-time", "entryId")]
    [InlineData("project-entry.record-expense", "entryId")]
    public void UH34_the_id_of_the_record_a_command_creates_is_a_new_id(string command, string path)
    {
        // [SCENARIO] UH34: the first eight the adapter guessed from the command name; the last four it missed and showed
        // a text box asking a person for a uuid.
        var field = Field(command, path);
        Assert.Equal("uuid", Str(field["kind"]));
        Assert.True(field["newId"] is JsonValue newId && newId.GetValue<bool>(), $"{command} {path} must be a new id.");
        Assert.False(field.ContainsKey("reference"));
    }

    [Theory]
    [InlineData("payment.record-made", "bankEntryId")]
    [InlineData("payment.record-received", "bankEntryId")]
    [InlineData("bank-entry.match-payment", "entryId")]
    [InlineData("settlement.unapply", "settlementId")]
    [InlineData("contact.link-party", "partyId")]
    [InlineData("identity.assign-role", "personId")]
    [InlineData("payment-file.cancel", "fileId")]
    [InlineData("customer.update", "customerId")]
    [InlineData("sales.update-quote", "quoteId")]
    public void UH34_ids_of_existing_records_are_not_new_ids(string command, string path) =>
        Assert.False(Field(command, path).ContainsKey("newId"), $"{command} {path} names an existing record.");

    [Fact]
    public void UH35_every_create_command_is_found_by_new_and_uus()
    {
        // [SCENARIO] UH35: the adapter added "new"/"uus" to every "<entity>.create" by name; the words now come from
        // [Keywords] on each record, so the palette still finds them.
        var creates = Arr(Metadata.Value["commands"]).Select(Obj).Where(c => Str(c["name"]).EndsWith(".create", StringComparison.Ordinal)).ToList();
        Assert.True(creates.Count >= 10, "The shipped distribution has create commands.");
        foreach (var command in creates)
        {
            Assert.Contains("new", Words(command, "en"));
            Assert.Contains("uus", Words(command, "et"));
        }

        static string[] Words(JsonObject command, string language) =>
            command["keywords"] is JsonObject keywords && keywords[language] is JsonArray words
                ? words.SelectMany(w => Str(w).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(w => w.ToLowerInvariant()).ToArray()
                : [];
    }

    [Fact]
    public void UH36_no_shipped_view_repeats_a_currency_field_the_contract_states()
    {
        // [SCENARIO] UH36: fieldHints.currencyField was a second definition of [Money]; design rule 5 allows one.
        var views = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views.Select(v => JsonElement.Parse(v)).ToList();
        var offenders = views
            .Where(v => v.TryGetProperty("fieldHints", out _))
            .SelectMany(v => v.GetProperty("fieldHints").EnumerateObject()
                .Where(h => h.Value.TryGetProperty("currencyField", out _))
                .Select(h => $"{v.GetProperty("id").GetString()} {h.Name}"))
            .ToList();
        Assert.True(offenders.Count == 0, "Views still hint currencyField: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("sales.invoice", "lines[].unitPrice")]
    [InlineData("purchase.invoice", "lines[].unitPrice")]
    [InlineData("payment.receive", "amount")]
    [InlineData("payment.receive", "applications[].amount")]
    public void UH36_the_designed_forms_money_comes_from_the_contract(string viewId, string path)
    {
        // [SCENARIO] UH36: with the hint gone, the designed form's command must say money itself (else the invoice form
        // would lose its currency next to the unit price).
        var view = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .Single(v => v.GetProperty("id").GetString() == viewId);
        var command = view.GetProperty("command").GetString()!;
        Assert.True(Field(command, path)["money"] is JsonValue money && money.GetValue<bool>(), $"{viewId}: {command} {path} must be money in the contract.");
    }
}
