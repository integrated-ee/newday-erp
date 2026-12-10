using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/recurring-journal-ui.md (#366) in the generated contracts and shipped views of the distribution (design
/// rule 5: the UI metadata comes from the C# row and view records): the <c>journal.recurring-list</c> query (RJ1), the
/// <c>recurring-journal</c> record with its lines, posted journals and actions (RJ20, RJ25), the lookup and the code
/// references (RJ32), the <c>recurringCode</c> filter and link of the general journal (RJ26, RJ66), the three form views
/// (RJ40), the list view and navigation (RJ70) and the labels in both languages (RJ73). The web app reads
/// <c>contracts/ui-metadata.json</c>, so the checked-in file must carry them too.
/// </summary>
public sealed class RecurringJournalUiContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static JsonObject UiQuery(JsonObject metadata, string name) =>
        Arr(metadata["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (spec recurring-journal-ui).");

    private static JsonObject UiRecord(JsonObject metadata, string entity) =>
        Arr(metadata["records"]).Select(Obj).SingleOrDefault(r => Str(r["entity"]) == entity)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no record '{entity}' (spec recurring-journal-ui).");

    private static JsonObject UiCommand(JsonObject metadata, string name) =>
        Arr(metadata["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{name}'.");

    private static Dictionary<string, JsonObject> ByName(JsonNode? fields) =>
        Arr(fields).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

    private static bool Hidden(JsonObject field) => field["hints"] is JsonObject hints && hints["hidden"] is JsonValue v && v.GetValue<bool>();

    private static (string En, string Et) Label(JsonObject field) => (Str(Obj(field["label"])["en"]), Str(Obj(field["label"])["et"]));

    private static string? Reference(JsonNode? reference) => reference switch
    {
        JsonObject o => o["entity"] is JsonValue v ? v.GetValue<string>() : null,
        JsonValue v => v.GetValue<string>(),
        _ => null,
    };

    private static string? CommandFieldReference(JsonObject command, string path) =>
        Reference(Arr(command["fields"]).Select(Obj).Single(f => Str(f["path"]) == path)["reference"]);

    private static Dictionary<string, JsonElement> Views() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static JsonElement View(string id) =>
        Views().TryGetValue(id, out var view) ? view : throw new Xunit.Sdk.XunitException($"No shipped view '{id}' (spec recurring-journal-ui RJ40, RJ70).");

    private static string[] Fields(JsonElement array) => [.. array.EnumerateArray().Select(f => f.GetProperty("field").GetString()!)];

    private static string[] Keywords(JsonElement view, string language) =>
        view.TryGetProperty("keywords", out var k) && k.TryGetProperty(language, out var words) ? [.. words.EnumerateArray().Select(w => w.GetString()!)] : [];

    private static (string? En, string? Et) Title(JsonElement view) =>
        (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString());

    // ---- RJ1: the list ----------------------------------------------------------------------------------------------

    [Fact]
    public void RJ1_the_template_list_says_its_entity_label_columns_search_and_sort()
    {
        // [SCENARIO] RJ1
        var query = UiQuery(Shipped().ToUiMetadata(), "journal.recurring-list");
        var columns = ByName(query["columns"]);

        Assert.Equal("recurring-journal", Str(query["entity"]));
        Assert.Equal(("Recurring journals", "Korduvad kanded"), (Str(Obj(query["label"])["en"]), Str(Obj(query["label"])["et"])));
        Assert.True(Hidden(columns["id"]));
        Assert.Equal(["code", "description", "total", "reverseNextDay"], Arr(query["columns"]).Select(Obj).Where(c => !Hidden(c)).Select(c => Str(c["name"])).ToArray());
        Assert.Equal(["code", "description"], Strings(query["search"]));
        Assert.Equal(["code"], Strings(query["sortable"]));
        Assert.Equal("code", Str(query["defaultSort"]));
        Assert.Empty(Strings(query["filters"]));
        Assert.Empty(Strings(query["ranges"]));

        Assert.Equal(("Code", "Kood"), Label(columns["code"]));
        Assert.Equal(("Description", "Kirjeldus"), Label(columns["description"]));
        Assert.Equal(("Total", "Kokku"), Label(columns["total"]));
        Assert.Equal(("Reverse next day", "Tühista järgmisel päeval"), Label(columns["reverseNextDay"]));
        Assert.Equal("money", Str(columns["total"]["type"]));
        Assert.Null(columns["total"]["currencyField"]);
        Assert.Equal("boolean", Str(columns["reverseNextDay"]["type"]));
    }

    // ---- RJ20, RJ25: the record -------------------------------------------------------------------------------------

    [Fact]
    public void RJ25_the_recurring_journal_record_is_titled_by_its_code_with_history_and_no_entries()
    {
        // [SCENARIO] RJ25
        var record = UiRecord(Shipped().ToUiMetadata(), "recurring-journal");

        Assert.Equal(("Recurring journal", "Korduv kanne"), (Str(Obj(record["label"])["en"]), Str(Obj(record["label"])["et"])));
        Assert.Equal("ledger.recurring-journal", Str(record["stream"]));
        Assert.Equal("code", Str(record["titleField"]));
        Assert.Null(record["numberField"]);
        Assert.Null(record["statusField"]);
        Assert.False(Bool(record["journal"]), "a template posts nothing.");
        Assert.True(Bool(record["history"]));
        Assert.Null(record["restore"]);
    }

    [Fact]
    public void RJ20_the_record_fields_and_its_lines_show_debit_and_credit_and_keep_the_commands_members_hidden()
    {
        // [SCENARIO] RJ20 (metadata half; values in NewDay.Modules.Ledger.Tests)
        var fields = ByName(UiRecord(Shipped().ToUiMetadata(), "recurring-journal")["fields"]);

        Assert.Equal(["code", "description", "reverseNextDay", "total", "lines"], fields.Keys.ToArray());
        Assert.Equal(("Code", "Kood"), Label(fields["code"]));
        Assert.Equal(("Reverse next day", "Tühista järgmisel päeval"), Label(fields["reverseNextDay"]));
        Assert.Equal(("Total", "Kokku"), Label(fields["total"]));
        Assert.Equal("money", Str(fields["total"]["type"]));
        Assert.Equal("lines", Str(fields["lines"]["type"]));
        Assert.Equal(("Lines", "Read"), Label(fields["lines"]));

        var line = ByName(fields["lines"]["fields"]);
        Assert.True(Hidden(line["lineNo"]));
        Assert.True(Hidden(line["amount"]), "the signed amount is carried for Edit, not shown.");
        Assert.True(Hidden(line["dimensions"]), "the dimension list is carried for Edit, not shown.");
        Assert.Equal(
            ["account", "accountName", "description", "debit", "credit", "dimensionValues"],
            Arr(fields["lines"]["fields"]).Select(Obj).Where(f => !Hidden(f)).Select(f => Str(f["name"])).ToArray());
        Assert.Equal("account", Reference(line["account"]["reference"]));
        Assert.Equal(("Account", "Konto"), Label(line["account"]));
        Assert.Equal(("Account name", "Konto nimi"), Label(line["accountName"]));
        Assert.Equal(("Description", "Kirjeldus"), Label(line["description"]));
        Assert.False(Bool(line["description"]["required"]), "a line may have no text of its own.");
        Assert.Equal(("Debit", "Deebet"), Label(line["debit"]));
        Assert.Equal(("Credit", "Kreedit"), Label(line["credit"]));
        Assert.Equal(("Dimensions", "Dimensioonid"), Label(line["dimensionValues"]));
        Assert.Equal(("money", "money"), (Str(line["debit"]["type"]), Str(line["credit"]["type"])));
    }

    [Fact]
    public void RJ25_the_record_lists_its_posted_journals_through_journal_list_filtered_by_recurringCode()
    {
        // [SCENARIO] RJ25, RJ26
        var record = UiRecord(Shipped().ToUiMetadata(), "recurring-journal");

        var related = Assert.Single(Arr(record["related"]).Select(Obj));
        Assert.Equal(("postings", "journal.list", "recurringCode"), (Str(related["id"]), Str(related["query"]), Str(related["filter"])));
        Assert.Equal(("Posted journals", "Kirjendatud kanded"), (Str(Obj(related["label"])["en"]), Str(Obj(related["label"])["et"])));
        Assert.Equal(["number", "postingDate", "status", "total", "reversedOn"], Strings(related["columns"]));
    }

    [Fact]
    public void RJ25_the_record_offers_Post_now_and_Edit_with_their_prefills_and_no_conditions()
    {
        // [SCENARIO] RJ25, RJ48, RJ60
        var record = UiRecord(Shipped().ToUiMetadata(), "recurring-journal");
        var actions = Arr(record["actions"]).Select(Obj).ToArray();

        Assert.Equal(["journal.post-recurring", "journal.update-recurring"], actions.Select(a => Str(a["command"])).ToArray());

        var post = actions[0];
        Assert.Equal(("Post now", "Kirjenda kohe"), (Str(Obj(post["label"])["en"]), Str(Obj(post["label"])["et"])));
        Assert.Equal(["code", "postingDate"], Keys(post["prefill"]));
        Assert.Equal(("$self", "$today"), (Str(Obj(post["prefill"])["code"]), Str(Obj(post["prefill"])["postingDate"])));
        Assert.Null(post["when"]);
        Assert.Null(post["unless"]);

        var edit = actions[1];
        Assert.Equal(("Edit", "Muuda"), (Str(Obj(edit["label"])["en"]), Str(Obj(edit["label"])["et"])));
        var prefill = Obj(edit["prefill"]);
        Assert.Equal(["code", "description", "expectedVersion", "lines", "reverseNextDay"], Keys(edit["prefill"]));
        Assert.Equal(
            ("$self", "description", "lines", "reverseNextDay", "$version"),
            (Str(prefill["code"]), Str(prefill["description"]), Str(prefill["lines"]), Str(prefill["reverseNextDay"]), Str(prefill["expectedVersion"])));
        Assert.Null(edit["when"]);
    }

    [Fact]
    public void RJ25_every_line_member_journal_update_recurring_takes_is_a_line_field_of_the_record_with_the_same_name()
    {
        // #352 / services J76: Edit copies lines by name, so the record's lines must carry the command's line members.
        var metadata = Shipped().ToUiMetadata();
        var command = UiCommand(metadata, "journal.update-recurring");
        var commandLineMembers = Arr(command["fields"]).Select(Obj)
            .Select(f => Str(f["path"]))
            .Where(p => p.StartsWith("lines[].", StringComparison.Ordinal) && p.IndexOf('.', "lines[].".Length) < 0)
            .Select(p => p["lines[].".Length..])
            .ToArray();
        var recordLine = ByName(ByName(UiRecord(metadata, "recurring-journal")["fields"])["lines"]["fields"]);

        Assert.Equal(["account", "amount", "description", "dimensions"], commandLineMembers.Order(StringComparer.Ordinal).ToArray());
        Assert.All(commandLineMembers, m => Assert.True(recordLine.ContainsKey(m), $"the record line has no '{m}' for Edit to copy."));
    }

    // ---- RJ26, RJ66: the general journal's template link and filter ------------------------------------------------

    [Fact]
    public void RJ26_RJ66_journal_list_filters_by_recurringCode_and_the_journal_links_to_its_template()
    {
        // [SCENARIO] RJ26, RJ66 (amends GJU1 and GJU20)
        var metadata = Shipped().ToUiMetadata();
        var list = UiQuery(metadata, "journal.list");
        var journal = ByName(UiRecord(metadata, "general-journal")["fields"]);

        Assert.Equal(["status", "recurringCode"], Strings(list["filters"]));
        Assert.Equal("recurring-journal", Reference(ByName(list["columns"])["recurringCode"]["reference"]));
        Assert.Equal("recurring-journal", Reference(journal["recurringCode"]["reference"]));
    }

    // ---- RJ32: the lookup and the code references -------------------------------------------------------------------

    [Fact]
    public void RJ32_the_recurring_journal_lookup_serves_the_code_of_post_and_update_not_create()
    {
        // [SCENARIO] RJ32
        var metadata = Shipped().ToUiMetadata();

        Assert.Contains("recurring-journal", Arr(metadata["lookups"]).Select(l => Str(Obj(l)["entity"])));
        Assert.Equal("recurring-journal", CommandFieldReference(UiCommand(metadata, "journal.post-recurring"), "code"));
        Assert.Equal("recurring-journal", CommandFieldReference(UiCommand(metadata, "journal.update-recurring"), "code"));
        Assert.Null(CommandFieldReference(UiCommand(metadata, "journal.create-recurring"), "code"));
    }

    [Fact]
    public void RJ52_journal_update_recurring_takes_an_optional_expected_version()
    {
        // [SCENARIO] RJ52 (open question 3)
        var command = UiCommand(Shipped().ToUiMetadata(), "journal.update-recurring");
        var field = Arr(command["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == "expectedVersion")
            ?? throw new Xunit.Sdk.XunitException("journal.update-recurring has no expectedVersion (spec recurring-journal-ui RJ52).");

        Assert.False(Bool(field["required"]));
        Assert.True(Bool(field["nullable"]));
    }

    [Fact]
    public void RJ65_none_of_the_template_commands_asks_for_a_reason()
    {
        // [SCENARIO] RJ65, open question 7: the forms ask for no Reason (provenance-and-activity-log section 3).
        var metadata = Shipped().ToUiMetadata();

        foreach (var name in new[] { "journal.create-recurring", "journal.update-recurring", "journal.post-recurring" })
        {
            var command = UiCommand(metadata, name);
            Assert.True(command["requiresReason"] is null || !Bool(command["requiresReason"]), $"{name} must not require a reason.");
        }
    }

    // ---- RJ40: the form views ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("journal.recurring", "journal.create-recurring", "New recurring journal", "Uus korduv kanne")]
    [InlineData("journal.update-recurring", "journal.update-recurring", "Change recurring journal", "Muuda korduvat kannet")]
    public void RJ40_the_template_forms_have_a_header_and_debit_credit_lines(string id, string command, string en, string et)
    {
        // [SCENARIO] RJ40
        var view = View(id);

        Assert.Equal(("form", command), (view.GetProperty("kind").GetString(), view.GetProperty("command").GetString()));
        Assert.Equal((en, et), Title(view));
        Assert.True(view.GetProperty("fieldHints").GetProperty("lines[].amount").GetProperty("debitCredit").GetBoolean());
        Assert.False(view.TryGetProperty("preview", out _), "a template posts nothing: no journal preview.");

        var sections = view.GetProperty("sections").EnumerateArray().ToArray();
        Assert.Equal(2, sections.Length);
        Assert.Equal(["code", "description", "reverseNextDay"], Fields(sections[0].GetProperty("fields")));
        var description = sections[0].GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "description");
        Assert.True(description.TryGetProperty("wide", out var wide) && wide.GetBoolean(), "the description takes the full row.");
        Assert.Equal(["lines"], Fields(sections[1].GetProperty("fields")));
        Assert.Equal(("Journal lines", "Kanderead"), (sections[1].GetProperty("title").GetProperty("en").GetString(), sections[1].GetProperty("title").GetProperty("et").GetString()));
    }

    [Fact]
    public void RJ40_the_create_form_has_the_keywords_people_search_with()
    {
        var view = View("journal.recurring");

        Assert.Contains("recurring journal", Keywords(view, "en"));
        Assert.Contains("korduv kanne", Keywords(view, "et"));
    }

    [Fact]
    public void RJ40_the_post_form_previews_the_journal_and_defaults_the_posting_date_to_today()
    {
        // [SCENARIO] RJ40, RJ60
        var view = View("journal.post-recurring");

        Assert.Equal(("form", "journal.post-recurring"), (view.GetProperty("kind").GetString(), view.GetProperty("command").GetString()));
        Assert.Equal(("Post recurring journal", "Kirjenda korduv kanne"), Title(view));
        Assert.Equal("journal-lines", view.GetProperty("preview").GetString());
        Assert.Equal("$today", view.GetProperty("defaults").GetProperty("postingDate").GetString());
        Assert.Equal(
            ["code", "postingDate"],
            view.GetProperty("sections").EnumerateArray().SelectMany(s => Fields(s.GetProperty("fields"))).ToArray());
    }

    [Theory]
    [InlineData("journal.recurring")]
    [InlineData("journal.update-recurring")]
    [InlineData("journal.post-recurring")]
    public void RJ40_each_form_names_only_fields_of_its_command(string id)
    {
        // The web app refuses a view naming a field the command lacks (validateView); the server side checks the same.
        var view = View(id);
        var command = UiCommand(Shipped().ToUiMetadata(), view.GetProperty("command").GetString()!);
        var paths = Arr(command["fields"]).Select(f => Str(Obj(f)["path"])).ToHashSet(StringComparer.Ordinal);

        foreach (var section in view.GetProperty("sections").EnumerateArray())
        {
            Assert.All(Fields(section.GetProperty("fields")), f => Assert.Contains(f, paths));
        }

        if (view.TryGetProperty("fieldHints", out var hints))
        {
            Assert.All(hints.EnumerateObject().Select(p => p.Name), p => Assert.Contains(p, paths));
        }

        if (view.TryGetProperty("defaults", out var defaults))
        {
            Assert.All(defaults.EnumerateObject().Select(p => p.Name), p => Assert.Contains(p, paths));
        }
    }

    // ---- RJ70: the list view and navigation -------------------------------------------------------------------------

    [Fact]
    public void RJ70_recurring_journals_sit_in_Finance_right_after_general_journals_and_open_the_new_template_form()
    {
        // [SCENARIO] RJ70
        var view = View("journal.recurring-list");
        var journals = View("journal.list");

        Assert.Equal(("grid", "journal.recurring-list"), (view.GetProperty("kind").GetString(), view.GetProperty("query").GetString()));
        Assert.Equal(("Recurring journals", "Korduvad kanded"), Title(view));
        Assert.Equal(["code", "description", "total", "reverseNextDay"], Fields(view.GetProperty("columns")));
        Assert.True(!view.TryGetProperty("filters", out var filters) || filters.GetArrayLength() == 0, "the template list has no filters.");
        Assert.Equal("journal.recurring", view.GetProperty("create").GetProperty("view").GetString());
        Assert.False(view.TryGetProperty("scope", out _), "every user reads the list; the server refuses what they may not run.");

        var section = view.GetProperty("section");
        var finance = journals.GetProperty("section");
        Assert.Equal("finance", section.GetProperty("id").GetString());
        Assert.Equal(finance.GetProperty("order").GetInt32(), section.GetProperty("order").GetInt32());
        Assert.Equal(finance.GetProperty("title").GetRawText(), section.GetProperty("title").GetRawText());
        Assert.Equal(25, view.GetProperty("navOrder").GetInt32());

        Assert.Contains("recurring journal", Keywords(view, "en"));
        Assert.Contains("standard journal", Keywords(view, "en"));
        Assert.Contains("korduv kanne", Keywords(view, "et"));
        Assert.Contains("püsikanne", Keywords(view, "et"));
    }

    [Fact]
    public void RJ70_no_other_finance_entry_takes_navOrder_25()
    {
        // reports-and-navigation-ui RN61: a new list takes a place of its own.
        var finance = Views().Values
            .Where(v => v.TryGetProperty("section", out var s) && s.GetProperty("id").GetString() == "finance" && v.TryGetProperty("navOrder", out _))
            .Select(v => (Id: v.GetProperty("id").GetString()!, Order: v.GetProperty("navOrder").GetInt32()))
            .ToArray();

        Assert.Equal(["journal.recurring-list"], finance.Where(f => f.Order == 25).Select(f => f.Id).ToArray());
    }

    // ---- The checked-in file the web app reads ----------------------------------------------------------------------

    [Fact]
    public void RJ1_RJ25_RJ32_the_checked_in_ui_metadata_carries_the_list_the_record_and_the_lookup()
    {
        // The web tests read contracts/ui-metadata.json; regenerate it with the change (ContractDriftTests).
        var path = Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json");
        var metadata = Obj(JsonNode.Parse(File.ReadAllText(path)));

        Assert.Equal("recurring-journal", Str(UiQuery(metadata, "journal.recurring-list")["entity"]));
        Assert.Equal("ledger.recurring-journal", Str(UiRecord(metadata, "recurring-journal")["stream"]));
        Assert.Contains("recurring-journal", Arr(metadata["lookups"]).Select(l => Str(Obj(l)["entity"])));
        Assert.Equal(["status", "recurringCode"], Strings(UiQuery(metadata, "journal.list")["filters"]));
    }
}
