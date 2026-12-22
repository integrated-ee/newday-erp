using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/sales-invoice-drafts.md in the generated contracts of the shipped distribution (#350, design rule 5): DR59,
/// DR59a, the errors table, the record, list, actions and views of the section <i>Reads</i> and <i>Web</i>.
/// </summary>
public sealed class InvoiceDraftContractTests
{
    private const string Save = "sales.save-invoice-draft";

    private const string Discard = "sales.discard-invoice-draft";

    private const string Post = "sales.post-invoice";

    private const string Entity = "sales-invoice-draft";

    private static readonly Lazy<ContractSet> Contracts = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Ui = new(() => Contracts.Value.ToUiMetadata());

    private static JsonObject Named(string list, string key, string name) =>
        Arr(Ui.Value[list]).Select(Obj).SingleOrDefault(c => Str(c[key]) == name)
            ?? throw new InvalidOperationException($"The shipped metadata has no {name} in {list}.");

    private static Dictionary<string, JsonObject> CommandFields(string command) =>
        Arr(Named("commands", "name", command)["fields"]).Select(Obj).ToDictionary(f => Str(f["path"]), StringComparer.Ordinal);

    private static Dictionary<string, JsonObject> Members(JsonNode? fields) => Arr(fields).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

    private static (string En, string Et) Text(JsonNode? labels) => (Str(Obj(labels)["en"]), Str(Obj(labels)["et"]));

    private static bool Hidden(JsonObject field) => field["hints"] is JsonObject hints && hints["hidden"] is JsonValue hidden && hidden.GetValue<bool>();

    private static JsonObject McpSchema(string command) => Contracts.Value.FindCommand(command)?.ToolInputSchema() ?? throw new InvalidOperationException($"No command {command}.");

    private static JsonObject OpenApiSchema(string command) => Obj(Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"])[command]);

    // --- DR59 ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Post, "Draft", "Draft version")]
    [InlineData(Save, "Draft", "Draft version")]
    [InlineData(Discard, "Draft", "Draft version")]
    public void DR59_a_caller_without_the_ui_sees_the_draft_and_its_version_with_title_and_hint(string command, string draft, string version)
    {
        // [SCENARIO] DR59: an agent that is not told of the version could never post a draft.
        foreach (var schema in new[] { McpSchema(command), OpenApiSchema(command) })
        {
            var properties = Obj(schema["properties"]);
            foreach (var (member, title) in new[] { ("draftId", draft), ("draftVersion", version) })
            {
                Assert.True(properties.ContainsKey(member), $"{command} must show {member}.");
                Assert.Equal(title, Str(Obj(properties[member])["title"]));
                Assert.False(string.IsNullOrWhiteSpace(Str(Obj(properties[member])["description"])), $"{command}.{member} needs a hint.");
            }

            Assert.False(properties.ContainsKey("on"), "The saving date is filled by the server and never sent.");
            Assert.Contains("integer", TypesOf(properties["draftVersion"]));
        }

        var fields = CommandFields(command);
        Assert.True(HiddenOnForms(fields["draftVersion"]), $"{command}.draftVersion must be hidden on forms.");
        Assert.Equal(command != Discard, HiddenOnForms(fields["draftId"]));
        Assert.Equal(Entity, Str(fields["draftId"]["reference"]));
        var hints = fields["draftId"]["hints"] as JsonObject;
        Assert.False(string.IsNullOrWhiteSpace(Str(hints?["en"])) || string.IsNullOrWhiteSpace(Str(hints?["et"])), $"{command}.draftId needs an en and an et hint.");
        Assert.DoesNotContain("on", fields.Keys);

        // A command's field carries its layout hints under "ui" (its "hints" are the texts).
        static bool HiddenOnForms(JsonObject field) => field["ui"] is JsonObject ui && ui["hidden"] is JsonValue hidden && hidden.GetValue<bool>();
    }

    [Fact]
    public void DR59_the_posting_command_gains_two_optional_nullable_members_and_requires_what_it_did()
    {
        // [SCENARIO] DR59, Contracts: JsonIgnore affects writing only.
        foreach (var schema in new[] { McpSchema(Post), OpenApiSchema(Post) })
        {
            Assert.Equal(["integer", "null"], TypesOf(Obj(schema["properties"])["draftVersion"]));
            Assert.Equal(["null", "string"], TypesOf(Obj(schema["properties"])["draftId"]));
            Assert.Equal("uuid", Str(Obj(Obj(schema["properties"])["draftId"])["format"]));
            Assert.Equal(["customerId", "lines", "postingDate"], Strings(schema["required"]).Where(r => r != "commandId").Order(StringComparer.Ordinal));
        }

        var names = Contracts.Value.FindCommand(Post)!.Schema()["properties"]!.AsObject().Select(p => p.Key).Where(n => n != "commandId").ToArray();
        Assert.Equal(["issuedNo", "draftId", "draftVersion"], names[^3..]);
    }

    [Fact]
    public void DR59_saving_requires_the_customer_only_and_no_member_of_a_line()
    {
        // [SCENARIO] DR59 with decision 8: an unfinished draft must pass the schema.
        var schema = McpSchema(Save);
        Assert.Equal(["customerId"], Strings(schema["required"]).Where(r => r != "commandId"));
        Assert.Equal(["draftId"], Strings(McpSchema(Discard)["required"]).Where(r => r != "commandId"));

        var line = Obj(Obj(Obj(schema["properties"])["lines"])["items"]);
        Assert.Empty(line["required"] is null ? [] : Strings(line["required"]));
        Assert.Equal(
            ["description", "dimensions", "productGroup", "quantity", "shipmentLineNo", "shipmentNo", "supplyDate", "taxCategory", "unitPrice"],
            Obj(line["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_draft_command_has_every_content_member_of_the_posting_with_its_label()
    {
        // [SCENARIO] Web, What is sent: the form's values are matched to the draft command by name.
        var post = CommandFields(Post);
        var save = CommandFields(Save);

        foreach (var (path, field) in post.Where(f => !f.Key.StartsWith("lines[].personText", StringComparison.Ordinal)))
        {
            Assert.True(save.ContainsKey(path), $"{Save} must have {path}.");
            Assert.Equal((path, Str(field["kind"]), field["labels"]!.ToJsonString()), (path, Str(save[path]["kind"]), save[path]["labels"]!.ToJsonString()));
        }

        Assert.DoesNotContain(save.Keys, p => p.StartsWith("lines[].personText", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Save, "Save invoice draft", "Salvesta arve mustand", "sales_save_invoice_draft")]
    [InlineData(Discard, "Discard invoice draft", "Loobu arve mustandist", "sales_discard_invoice_draft")]
    public void The_draft_commands_are_labelled_tools_under_sales_post(string command, string en, string et, string tool)
    {
        // [SCENARIO] decision 2 and Contracts.
        var metadata = Named("commands", "name", command);

        Assert.Equal((en, et), Text(metadata["labels"]));
        Assert.Equal(tool, Str(metadata["tool"]));
        Assert.Equal([NewDayScopes.SalesPost], Strings(metadata["scopes"]));
        ProviderSchema.AssertSafe(McpSchema(command), tool);
    }

    [Fact]
    public void The_three_events_are_in_the_contracts()
    {
        // [SCENARIO] Events and state.
        foreach (var name in new[] { "sales.invoice-draft-saved", "sales.invoice-draft-discarded", "sales.invoice-draft-posted" })
        {
            Assert.Contains(Contracts.Value.Events, e => e.Name == name);
        }
    }

    // --- DR59a ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void DR59a_the_records_custom_values_are_a_hidden_field_of_type_custom()
    {
        // [SCENARIO] DR59a: not "lines" of key and value.
        var custom = Members(Named("records", "entity", Entity)["fields"])["custom"];

        Assert.Equal("custom", Str(custom["type"]));
        Assert.True(Hidden(custom), "custom must be hidden.");
        Assert.False(custom.ContainsKey("fields"), "custom has no fields.");
    }

    [Fact]
    public void DR59a_a_shown_custom_values_member_of_a_view_is_a_generation_problem()
    {
        // [SCENARIO] DR59a: the web app has no display for it yet.
        var problems = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new CustomViewModule<ShownCustomView>()]))).Problems;

        Assert.Contains(problems, p => p.Contains(nameof(ShownCustomView), StringComparison.Ordinal) && p.Contains("Custom", StringComparison.Ordinal) && p.Contains("Hidden", StringComparison.Ordinal));
    }

    [Fact]
    public void DR59a_a_hidden_custom_values_member_of_any_view_is_type_custom()
    {
        // [SCENARIO] DR59a, the counterpart: the rule is the generator's, not the draft's.
        var ui = ContractSet.Generate(ModuleCatalog.Build([new CustomViewModule<HiddenCustomView>()])).ToUiMetadata();

        var custom = Members(Assert.Single(Arr(ui["records"]).Select(Obj))["fields"])["custom"];
        Assert.Equal(("custom", true, false), (Str(custom["type"]), Hidden(custom), custom.ContainsKey("fields")));
    }

    public sealed record ShownCustomView([property: Hidden] string Id, [property: Label("en", "Custom"), Label("et", "Lisaväljad")] CustomValues? Custom);

    public sealed record HiddenCustomView([property: Hidden] string Id, [property: Hidden] CustomValues? Custom);

    private sealed class CustomViewModule<TView> : IModule
        where TView : class
    {
        public string Name => "custom-view";

        public void Register(IModuleBuilder builder) =>
            builder.RecordRead(RecordReadDefinition.For<TView>("custom-thing", "custom-view.thing", (_, _, _) => Task.FromResult<RecordSnapshot?>(null)) with { TitleField = "id" });
    }

    // --- the record, its actions and the list ----------------------------------------------------------------------------------

    [Fact]
    public void The_record_shows_the_draft_without_vat_or_total()
    {
        // [SCENARIO] Reads: the record sales-invoice-draft.
        var record = Named("records", "entity", Entity);
        var fields = Members(record["fields"]);

        Assert.Equal(
            ["currency", "custom", "customer", "documentDate", "dueDate", "id", "invoiceNo", "issuedNo", "lines", "net", "netCurrency", "postingDate", "quoteId", "reference", "savedOn", "status", "supplyDate"],
            fields.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("status", true, false), (Str(record["statusField"]), record["history"]!.GetValue<bool>(), record["journal"]!.GetValue<bool>()));
        Assert.False(record.ContainsKey("document"), "A draft has no document yet.");
        Assert.False(record["attachments"] is JsonValue a && a.GetValue<bool>(), "A draft has no attachments.");
        Assert.Equal(
            [("draft", "Draft", "Mustand"), ("posted", "Posted", "Kinnitatud"), ("discarded", "Discarded", "Loobutud")],
            Arr(fields["status"]["options"]).Select(Obj).Select(o => (Str(o["value"]), Text(o["label"]).En, Text(o["label"]).Et)));
        Assert.Equal(("reference", "customer"), (Str(fields["customer"]["type"]), Str(Obj(fields["customer"]["reference"])["entity"])));
        Assert.Equal(("reference", "sales-invoice"), (Str(fields["invoiceNo"]["type"]), Str(Obj(fields["invoiceNo"]["reference"])["entity"])));
        Assert.Equal(("money", "netCurrency"), (Str(fields["net"]["type"]), Str(fields["net"]["currencyField"])));
        Assert.True(Hidden(fields["netCurrency"]) && !Hidden(fields["currency"]), "netCurrency is hidden and currency is shown.");

        var line = Members(fields["lines"]["fields"]);
        Assert.Equal(
            ["amount", "description", "dimensions", "productGroup", "quantity", "shipmentLineNo", "shipmentNo", "supplyDate", "taxCategory", "unitPrice"],
            line.Keys.Order(StringComparer.Ordinal));
        Assert.All(new[] { "amount", "unitPrice" }, m => Assert.Equal(("money", "netCurrency"), (Str(line[m]["type"]), Str(line[m]["currencyField"]))));
    }

    [Fact]
    public void The_record_opens_the_invoice_form_with_everything_and_can_be_discarded_only_while_open()
    {
        // [SCENARIO] Reads, Record actions (DR72, DR75, DR78, DR81, DR83): every content member is prefilled.
        var actions = Arr(Named("records", "entity", Entity)["actions"]).Select(Obj).ToArray();
        Assert.Equal([Post, Discard], actions.Select(a => Str(a["command"])));
        Assert.All(actions, a => Assert.Equal(("status", "draft"), (Str(Obj(a["when"])["field"]), Str(Obj(a["when"])["equals"]))));
        Assert.Equal(("Open in the invoice form", "Ava arve vormis"), Text(actions[0]["label"]));
        Assert.Equal(("Discard draft", "Loobu mustandist"), Text(actions[1]["label"]));

        Assert.Equal(
            [
                "currency=currency", "custom=custom", "customerId=customer", "documentDate=documentDate", "draftId=$self", "draftVersion=$version", "dueDate=dueDate", "issuedNo=issuedNo",
                "lines=lines", "postingDate=postingDate", "quoteId=quoteId", "reference=reference", "supplyDate=supplyDate",
            ],
            Prefill(actions[0]));
        Assert.Equal(["draftId=$self", "draftVersion=$version"], Prefill(actions[1]));

        static string[] Prefill(JsonObject action) => [.. Obj(action["prefill"]).Select(p => $"{p.Key}={Str(p.Value)}").Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void The_list_has_the_specs_columns_and_hides_the_customer_id()
    {
        // [SCENARIO] Reads, the query.
        var query = Named("queries", "name", "sales.invoice-draft-list");
        var columns = Members(query["columns"]);

        Assert.Equal(Entity, Str(query["entity"]));
        Assert.Equal(["currency", "customerId", "customerName", "id", "net", "postingDate", "reference", "savedOn"], columns.Keys.Order(StringComparer.Ordinal));
        Assert.True(Hidden(columns["customerId"]), "customerId is a filter, not a shown column.");
        Assert.Equal(("money", "currency"), (Str(columns["net"]["type"]), Str(columns["net"]["currencyField"])));
    }

    // --- the errors table --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("sales.invoice-draft-not-found", "The invoice draft does not exist.", "Arve mustandit ei ole olemas.", null, null)]
    [InlineData(
        "sales.invoice-draft-closed", "The draft is closed[: it was posted as {invoiceNo}].", "Mustand on suletud[: see on kinnitatud arvena {invoiceNo}].",
        "Save a new draft if you need one.", "Vajadusel salvesta uus mustand.")]
    [InlineData("sales.invoice-draft-version-required", "Name the version of the draft you worked on.", "Nimeta mustandi versioon, millega töötasid.", null, null)]
    [InlineData(
        "sales.invoice-draft-version-conflict", "The draft is at version {version}; reload it and try again.", "Mustand on versioonis {version}; laadi see uuesti ja proovi uuesti.", null, null)]
    public void The_error_catalog_has_the_specs_texts(string code, string en, string et, string? nextEn, string? nextEt)
    {
        // [SCENARIO] Errors.
        var error = Obj(Obj(Obj(Ui.Value["messages"])["errors"])[code]);

        Assert.Equal((en, et), Text(error["message"]));
        Assert.Equal(nextEn is not null, error["nextStep"] is JsonObject);
        if (nextEn is not null)
        {
            Assert.Equal((nextEn, nextEt), Text(error["nextStep"]));
        }
    }

    // --- views --------------------------------------------------------------------------------------------------------------------

    private static JsonObject View(string id) =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views.Select(v => JsonNode.Parse(v)!.AsObject()).SingleOrDefault(v => Str(v["id"]) == id)
            ?? throw new InvalidOperationException($"No view {id} is shipped.");

    [Fact]
    public void The_invoice_form_names_its_draft_command()
    {
        // [SCENARIO] Web, View metadata: what gives the form its Save draft button.
        var view = View("sales.invoice");

        Assert.Equal((Post, Save), (Str(view["command"]), Str(view["draft"])));
        Assert.Equal("$today", Str(Obj(view["defaults"])["postingDate"]));
    }

    [Fact]
    public void The_invoice_drafts_list_is_shipped_and_creates_an_invoice()
    {
        // [SCENARIO] Web, List; its place is pinned by NavigationSectionsContractTests (RN60).
        var view = View("sales.invoice-draft-list");

        Assert.Equal(("grid", "sales.invoice-draft-list"), (Str(view["kind"]), Str(view["query"])));
        Assert.Equal(("Invoice drafts", "Arvete mustandid"), Text(view["title"]));
        Assert.Equal("sales.invoice", Str(Obj(view["create"])["view"]));
    }

    private static string[] TypesOf(JsonNode? property) => Obj(property)["type"] switch
    {
        JsonArray array => [.. Strings(array).Order(StringComparer.Ordinal)],
        var single => [Str(single)],
    };
}
