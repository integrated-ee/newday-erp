using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/general-journal-ui.md (#363) in the generated contracts and shipped views of the distribution (design rule
/// 5: the UI metadata comes from the C# row and view records): the <c>journal.list</c> query (GJU1), the
/// <c>general-journal</c> record and its Reverse action (GJU22), the source link of an account's lines (GJU52), the form
/// view <c>journal.general</c> (GJU30), the list view and navigation (GJU60) and the labels in both languages (GJU61).
/// The web app reads <c>contracts/ui-metadata.json</c>, so the checked-in file must carry them too.
/// </summary>
public sealed class GeneralJournalUiContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static JsonObject UiQuery(JsonObject metadata, string name) =>
        Arr(metadata["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (spec general-journal-ui).");

    private static JsonObject UiRecord(JsonObject metadata, string entity) =>
        Arr(metadata["records"]).Select(Obj).SingleOrDefault(r => Str(r["entity"]) == entity)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no record '{entity}' (spec general-journal-ui).");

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

    private static Dictionary<string, JsonElement> Views() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static JsonElement View(string id) =>
        Views().TryGetValue(id, out var view) ? view : throw new Xunit.Sdk.XunitException($"No shipped view '{id}' (spec general-journal-ui GJU30, GJU60).");

    private static string[] Fields(JsonElement array) => [.. array.EnumerateArray().Select(f => f.GetProperty("field").GetString()!)];

    private static string[] Keywords(JsonElement view, string language) =>
        view.TryGetProperty("keywords", out var k) && k.TryGetProperty(language, out var words) ? [.. words.EnumerateArray().Select(w => w.GetString()!)] : [];

    // ---- GJU1: the list ------------------------------------------------------------------------------------------

    [Fact]
    public void GJU1_the_journal_list_says_its_entity_label_columns_search_sort_filters_and_ranges()
    {
        // [SCENARIO] GJU1
        var query = UiQuery(Shipped().ToUiMetadata(), "journal.list");
        var columns = ByName(query["columns"]);

        Assert.Equal("general-journal", Str(query["entity"]));
        Assert.Equal(("General journals", "Pearaamatu kanded"), (Str(Obj(query["label"])["en"]), Str(Obj(query["label"])["et"])));
        Assert.True(Hidden(columns["id"]));
        Assert.Equal(
            ["number", "postingDate", "description", "total", "status", "reverseOn", "reversedOn", "recurringCode"],
            Arr(query["columns"]).Select(Obj).Where(c => !Hidden(c)).Select(c => Str(c["name"])).ToArray());
        Assert.Equal(["number", "description"], Strings(query["search"]));
        Assert.Equal(["number", "postingDate"], Strings(query["sortable"]));
        Assert.Equal("-postingDate", Str(query["defaultSort"]));
        // Amended by recurring-journal-ui RJ26 (#366): a template's posted journals are journal.list filtered by recurringCode.
        Assert.Equal(["status", "recurringCode"], Strings(query["filters"]));
        Assert.Equal(["postingDate"], Strings(query["ranges"]));

        Assert.Equal(("Number", "Number"), Label(columns["number"]));
        Assert.Equal(("Posting date", "Kande kuupäev"), Label(columns["postingDate"]));
        Assert.Equal(("Description", "Kirjeldus"), Label(columns["description"]));
        Assert.Equal(("Total", "Kokku"), Label(columns["total"]));
        Assert.Equal(("Status", "Olek"), Label(columns["status"]));
        Assert.Equal(("Reverses itself on", "Tühistub kuupäeval"), Label(columns["reverseOn"]));
        Assert.Equal(("Reversed on", "Storneeritud kuupäeval"), Label(columns["reversedOn"]));
        Assert.Equal(("Recurring journal", "Korduv kanne"), Label(columns["recurringCode"]));
    }

    [Fact]
    public void GJU1_the_total_is_base_currency_money_that_explains_the_document_and_the_status_has_two_options()
    {
        var columns = ByName(UiQuery(Shipped().ToUiMetadata(), "journal.list")["columns"]);

        Assert.Equal("money", Str(columns["total"]["type"]));
        Assert.Null(columns["total"]["currencyField"]);
        var explain = Obj(Obj(columns["total"]["hints"])["explain"]);
        Assert.Equal(("document", "number"), (Str(explain["kind"]), Str(explain["numberField"])));

        var options = Arr(columns["status"]["options"]).Select(Obj).ToArray();
        Assert.Equal(["posted", "reversed"], options.Select(o => Str(o["value"])).ToArray());
        Assert.Equal(("Posted", "Kinnitatud"), (Str(Obj(options[0]["label"])["en"]), Str(Obj(options[0]["label"])["et"])));
        Assert.Equal(("Reversed", "Storneeritud"), (Str(Obj(options[1]["label"])["en"]), Str(Obj(options[1]["label"])["et"])));
        Assert.Equal("date", Str(columns["reverseOn"]["type"]));
        Assert.False(Bool(columns["reverseOn"]["required"]));
    }

    // ---- GJU20-GJU22: the record --------------------------------------------------------------------------------

    [Fact]
    public void GJU22_the_general_journal_record_is_a_numbered_document_with_status_entries_and_history()
    {
        // [SCENARIO] GJU22, GJU26
        var record = UiRecord(Shipped().ToUiMetadata(), "general-journal");

        Assert.Equal(("General journal", "Pearaamatu kanne"), (Str(Obj(record["label"])["en"]), Str(Obj(record["label"])["et"])));
        Assert.Equal("ledger.journal", Str(record["stream"]));
        Assert.Equal(("number", "number", "status"), (Str(record["titleField"]), Str(record["numberField"]), Str(record["statusField"])));
        Assert.True(Bool(record["journal"]), "the record lists the entries of its number (posting and reversals).");
        Assert.True(Bool(record["history"]));
    }

    [Fact]
    public void GJU20_the_record_fields_and_its_lines_with_account_reference_name_debit_credit_and_dimensions()
    {
        // [SCENARIO] GJU20 (metadata half; values in NewDay.Modules.Ledger.Tests)
        var fields = ByName(UiRecord(Shipped().ToUiMetadata(), "general-journal")["fields"]);

        foreach (var name in new[] { "number", "status", "postingDate", "description", "reverseOn", "reversedOn", "recurringCode", "total", "lines" })
        {
            Assert.True(fields.ContainsKey(name), $"the record has no field '{name}'.");
        }

        Assert.Equal(["posted", "reversed"], Arr(fields["status"]["options"]).Select(o => Str(Obj(o)["value"])).ToArray());
        var explain = Obj(Obj(fields["total"]["hints"])["explain"]);
        Assert.Equal(("document", "number"), (Str(explain["kind"]), Str(explain["numberField"])));

        Assert.Equal("lines", Str(fields["lines"]["type"]));
        Assert.Equal(("Lines", "Read"), Label(fields["lines"]));
        var line = ByName(fields["lines"]["fields"]);
        Assert.True(Hidden(line["lineNo"]));
        Assert.Equal(
            ["account", "accountName", "description", "debit", "credit", "dimensions"],
            Arr(fields["lines"]["fields"]).Select(Obj).Where(f => !Hidden(f)).Select(f => Str(f["name"])).ToArray());
        Assert.Equal("account", Reference(line["account"]["reference"]));
        Assert.Equal(("Account", "Konto"), Label(line["account"]));
        Assert.Equal(("Account name", "Konto nimi"), Label(line["accountName"]));
        Assert.Equal(("Description", "Kirjeldus"), Label(line["description"]));
        Assert.Equal(("Debit", "Deebet"), Label(line["debit"]));
        Assert.Equal(("Credit", "Kreedit"), Label(line["credit"]));
        Assert.Equal(("Dimensions", "Dimensioonid"), Label(line["dimensions"]));
        Assert.Equal(("money", "money"), (Str(line["debit"]["type"]), Str(line["credit"]["type"])));
    }

    [Fact]
    public void GJU22_the_record_offers_Reverse_prefilled_with_the_number_and_today_only_while_posted()
    {
        // [SCENARIO] GJU22, GJU27
        var record = UiRecord(Shipped().ToUiMetadata(), "general-journal");

        var action = Assert.Single(Arr(record["actions"]).Select(Obj));
        Assert.Equal("journal.reverse", Str(action["command"]));
        Assert.Equal(("Reverse", "Storneeri"), (Str(Obj(action["label"])["en"]), Str(Obj(action["label"])["et"])));
        Assert.Equal(["journalNo", "postingDate"], Keys(action["prefill"]));
        Assert.Equal(("$self", "$today"), (Str(Obj(action["prefill"])["journalNo"]), Str(Obj(action["prefill"])["postingDate"])));
        Assert.Equal(("status", "posted"), (Str(Obj(action["when"])["field"]), Str(Obj(action["when"])["equals"])));
        Assert.Null(record["restore"]);
    }

    // ---- GJU52: an account's lines link to their source --------------------------------------------------------

    [Fact]
    public void GJU52_an_accounts_lines_carry_their_source_hidden_and_the_document_number_links_to_it()
    {
        // [SCENARIO] GJU52
        var columns = ByName(UiQuery(Shipped().ToUiMetadata(), "account.journal-line-list")["columns"]);

        Assert.True(columns.ContainsKey("sourceEntity") && columns.ContainsKey("sourceId"), "account.journal-line-list has no sourceEntity / sourceId columns.");
        Assert.True(Hidden(columns["sourceEntity"]));
        Assert.True(Hidden(columns["sourceId"]));
        var link = Obj(Obj(columns["documentNo"]["hints"])["link"]);
        Assert.Equal(("sourceEntity", "sourceId"), (Str(link["entityField"]), Str(link["idField"])));
    }

    // ---- GJU30: the form view -----------------------------------------------------------------------------------

    [Fact]
    public void GJU30_the_designed_general_journal_form_posts_journal_post_with_a_preview_today_and_debit_credit_lines()
    {
        // [SCENARIO] GJU30
        var view = View("journal.general");

        Assert.Equal(("form", "journal.post"), (view.GetProperty("kind").GetString(), view.GetProperty("command").GetString()));
        Assert.Equal(("New general journal", "Uus pearaamatu kanne"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        Assert.Equal("journal-lines", view.GetProperty("preview").GetString());
        Assert.Equal("$today", view.GetProperty("defaults").GetProperty("postingDate").GetString());
        Assert.True(view.GetProperty("fieldHints").GetProperty("lines[].amount").GetProperty("debitCredit").GetBoolean());

        var sections = view.GetProperty("sections").EnumerateArray().ToArray();
        Assert.Equal(2, sections.Length);
        Assert.Equal(["description", "postingDate", "reverseOn"], Fields(sections[0].GetProperty("fields")).Order(StringComparer.Ordinal).ToArray());
        var description = sections[0].GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "description");
        Assert.True(description.TryGetProperty("wide", out var wide) && wide.GetBoolean(), "the description takes the full row.");
        Assert.Equal(["lines"], Fields(sections[1].GetProperty("fields")));
        Assert.Equal(("Journal lines", "Kanderead"), (sections[1].GetProperty("title").GetProperty("en").GetString(), sections[1].GetProperty("title").GetProperty("et").GetString()));
        Assert.Contains("general journal", Keywords(view, "en"));
        Assert.Contains("žurnaal", Keywords(view, "et"));
    }

    [Fact]
    public void GJU30_the_form_names_only_fields_of_journal_post()
    {
        // The web app refuses a view naming a field the command lacks (validateView); the server side checks the same.
        var command = Obj(Arr(Shipped().ToUiMetadata()["commands"]).Select(Obj).Single(c => Str(c["name"]) == "journal.post"));
        var paths = Arr(command["fields"]).Select(f => Str(Obj(f)["path"])).ToHashSet(StringComparer.Ordinal);
        var view = View("journal.general");

        foreach (var section in view.GetProperty("sections").EnumerateArray())
        {
            Assert.All(Fields(section.GetProperty("fields")), f => Assert.Contains(f, paths));
        }

        Assert.All(view.GetProperty("fieldHints").EnumerateObject().Select(p => p.Name), p => Assert.Contains(p, paths));
        Assert.All(view.GetProperty("defaults").EnumerateObject().Select(p => p.Name), p => Assert.Contains(p, paths));
    }

    // ---- GJU60: the list view and navigation --------------------------------------------------------------------

    [Fact]
    public void GJU60_the_general_journals_list_is_in_the_main_navigation_with_its_filters_and_the_new_journal_form()
    {
        // [SCENARIO] GJU60
        var view = View("journal.list");

        Assert.Equal(("grid", "journal.list"), (view.GetProperty("kind").GetString(), view.GetProperty("query").GetString()));
        Assert.Equal(("General journals", "Pearaamatu kanded"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        Assert.Equal(["number", "postingDate", "description", "total", "status", "reverseOn", "reversedOn"], Fields(view.GetProperty("columns")));
        Assert.Equal(["status", "postingDate"], Fields(view.GetProperty("filters")));
        Assert.Equal("journal.general", view.GetProperty("create").GetProperty("view").GetString());
        // Amended by reports-and-navigation-ui RN60 (#365): the main navigation is grouped, and General journals sit in
        // Finance at navOrder 20, not under Setup.
        Assert.True(view.TryGetProperty("section", out var section), "General journals name their navigation section (RN60).");
        Assert.Equal(("finance", 20), (section.GetProperty("id").GetString(), view.GetProperty("navOrder").GetInt32()));
        Assert.False(view.TryGetProperty("scope", out _), "every user sees the list; the server refuses agents (month-end G52).");
        Assert.Contains("general journal", Keywords(view, "en"));
        Assert.Contains("žurnaal", Keywords(view, "et"));
        Assert.Contains("pearaamat", Keywords(view, "et"));
    }

    // ---- The checked-in file the web app reads -----------------------------------------------------------------

    [Fact]
    public void GJU1_GJU22_GJU52_the_checked_in_ui_metadata_carries_the_list_the_record_and_the_source_link()
    {
        // The web tests read contracts/ui-metadata.json; regenerate it with the change (ContractDriftTests).
        var path = Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json");
        var metadata = Obj(JsonNode.Parse(File.ReadAllText(path)));

        Assert.Equal("general-journal", Str(UiQuery(metadata, "journal.list")["entity"]));
        Assert.Equal("ledger.journal", Str(UiRecord(metadata, "general-journal")["stream"]));
        var documentNo = ByName(UiQuery(metadata, "account.journal-line-list")["columns"])["documentNo"];
        Assert.Equal("sourceEntity", Str(Obj(Obj(documentNo["hints"])["link"])["entityField"]));
    }
}
