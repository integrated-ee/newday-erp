using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md on the shipped catalog (#549), no Docker: RDN1 (the System page
/// lists <c>manufacturing.reserve-material</c> with Manufacturing's provider <c>manufacturing.reserve-none</c>,
/// <c>finance.due-date</c> and <c>numbering.series</c>; twelve rules in all), RDN2 for the reservation and due-date
/// halves (the request and result schemas, the UI metadata rules, the reference's Decision rules page, the new event
/// members <c>rule</c> and <c>dueDateRule</c>) and the Labels table for the two rules and the provider. The numbering half
/// of RDN2 belongs with the numbering tests. These tests name contracts by string, so they compile before the rules exist.
/// </summary>
public sealed class ReservationDueDateRulesContractTests
{
    private const string ReserveSlot = "manufacturing.reserve-material";
    private const string DueDateSlot = "finance.due-date";
    private const string NumberingSlot = "numbering.series";
    private const string ReserveNone = "manufacturing.reserve-none";

    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    /// <summary>Main's nine rules at 97c4ff59 (rule-bindings.md §6 as bank-entry-rules left it) and planning.draft-order-join (#610, PX109) and reporting.annual-report-line (#89, docs/specs/annual-report.md).</summary>
    private static readonly string[] MainRules =
    [
        "bank.entry-proposal", "follow-up.signals", "planning.cut-candidate-order", "planning.demand-order", "planning.draft-order-join", "planning.lot-size", "planning.sourcing-choice",
        "planning.supply-order", "projects.invoice-line-text", "purchase.price", "reporting.annual-report-line", "sales.price",
    ];

    private static SystemCompanyInfo DemoCompany() =>
        SystemOverview.Build(Core, Catalog.Value, new CompanyCountryPacks("EE", []), []).Company!;

    private static JsonObject Schemas() => Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);

    private static string[] Members(string schema) =>
        [.. Obj(Obj(Schemas()[schema] ?? throw new Xunit.Sdk.XunitException($"No schema {schema}."))["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal)];

    private static JsonObject UiRule(string slot) =>
        Arr(Metadata.Value["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == slot)
            ?? throw new Xunit.Sdk.XunitException($"No generated rule {slot}.");

    private static string ProviderName(JsonNode? provider) =>
        provider is JsonObject o ? Str(o["name"]) : Str(provider);

    /// <summary>The two rules of this part with their Labels (en, et).</summary>
    public static TheoryData<string, string, string, string, string, string> Rules() => new()
    {
        {
            ReserveSlot, "manufacturing", "Material reservation", "Materjali reserveerimine",
            "What a production order's component line reserves when the order is released, reopened or its quantity raised. Built-in: its planned lots first, then any lot, up to what is open and free.",
            "Mida tootmistellimuse komponendirida reserveerib, kui tellimus väljastatakse, taasavatakse või selle kogust suurendatakse. Sisseehitatud reegel: esmalt plaanitud partiid, siis mis tahes partii, kuni avatud ja vaba koguseni."
        },
        {
            DueDateSlot, "finance", "Due date", "Maksetähtaeg",
            "The due date of an invoice posted without one. Built-in: the document date plus the party's payment terms.",
            "Ilma maksetähtajata sisestatud arve maksetähtaeg. Sisseehitatud reegel: dokumendi kuupäev pluss osapoole maksetingimuse päevad."
        },
    };

    // ==== RDN1 ================================================================================================================

    [Fact]
    public void RDN1_the_catalog_has_mains_nine_rules_plus_exactly_the_three_new_ones()
    {
        // [SCENARIO] RDN1: "Twelve rules in all: main's nine plus these three".
        Assert.Equal(
            [.. MainRules.Concat([ReserveSlot, DueDateSlot, NumberingSlot]).Order(StringComparer.Ordinal)],
            DemoCompany().Rules.Select(r => r.Slot).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(15, DemoCompany().Rules.Count); // RDN1's twelve; planning C1 (#610, PX109) adds planning.draft-order-join, so thirteen; the annual report (#89, docs/specs/annual-report.md) adds reporting.annual-report-line, so fourteen; sales-assistant (#582) adds follow-up.signals, so fifteen.
    }

    [Theory]
    [InlineData(ReserveSlot, "manufacturing")]
    [InlineData(DueDateSlot, "finance")]
    [InlineData(NumberingSlot, "kernel")]
    public void RDN1_each_new_rule_is_declared_by_its_module_built_in_and_provided(string slot, string module)
    {
        // [SCENARIO] RDN1: Demo OÜ, no binding record.
        var company = DemoCompany();
        var rule = Assert.Single(company.Rules, r => r.Slot == slot);

        Assert.Equal(module, rule.Module);
        Assert.Equal(RuleBindings.BuiltIn, rule.Provider);
        Assert.Null(rule.BindingVersion);
        Assert.False(rule.ProviderMissing);
        Assert.Equal(SystemPointStatus.Provided, Assert.Single(company.ExtensionPoints, p => p.Point == slot).Status);
    }

    [Fact]
    public void RDN1_reserve_material_lists_manufacturing_reserve_none_and_the_other_two_list_no_provider()
    {
        // [SCENARIO] RDN1; Labels: manufacturing.reserve-none "Reserve nothing automatically" / "Ära reserveeri automaatselt".
        var company = DemoCompany();

        var provider = Assert.Single(Assert.Single(company.Rules, r => r.Slot == ReserveSlot).Providers);
        Assert.Equal((ReserveNone, "manufacturing"), (provider.Name, provider.Module));
        Assert.Equal(("Reserve nothing automatically", "Ära reserveeri automaatselt"), (provider.Title["en"], provider.Title["et"]));
        Assert.Empty(Assert.Single(company.Rules, r => r.Slot == DueDateSlot).Providers);
        Assert.Empty(Assert.Single(company.Rules, r => r.Slot == NumberingSlot).Providers);
    }

    [Fact]
    public void RDN1_the_reserve_none_provider_has_the_labels_description()
    {
        // Labels table: manufacturing.reserve-none's description, as the System page shows it.
        var definition = Assert.Single(Assert.Single(DemoCompany().Rules, r => r.Slot == ReserveSlot).Providers, p => p.Name == ReserveNone);

        Assert.Equal(
            (
                "Release reserves nothing; a person or an outside planner sets reservations with *Reserve material*.",
                "Väljastamisel ei reserveerita midagi; reserveeringud teeb inimene või väline planeerija käsuga *Reserveeri materjal*."
            ),
            (definition.Description["en"], definition.Description["et"]));
    }

    [Theory]
    [MemberData(nameof(Rules))]
    public void RDN1_each_rule_has_the_spec_title_and_description_in_en_and_et(string slot, string module, string en, string et, string enDescription, string etDescription)
    {
        // Labels table.
        _ = module;
        var rule = Assert.Single(DemoCompany().Rules, r => r.Slot == slot);

        Assert.Equal((en, et), (rule.Title["en"], rule.Title["et"]));
        Assert.Equal((enDescription, etDescription), (rule.Description["en"], rule.Description["et"]));
    }

    // ==== RDN2 ================================================================================================================

    [Fact]
    public void RDN2_the_reservation_request_and_result_schemas_have_the_spec_members()
    {
        // [SCENARIO] RDN2
        Assert.Equal(
            [.. new[]
            {
                "company", "trigger", "orderNo", "orderItemNo", "startDate", "dueDate", "postingDate", "componentLineNo", "itemNo",
                "locationCode", "expectedQuantity", "consumedQuantity", "open", "held", "plannedLots", "free", "lots",
            }.Order(StringComparer.Ordinal)],
            Members(ReserveSlot + "-request"));
        Assert.Equal(["lots"], Members(ReserveSlot + "-result"));
    }

    [Fact]
    public void RDN2_the_due_date_request_and_result_schemas_have_the_spec_members_and_no_name_or_amount()
    {
        // [SCENARIO] RDN2; decision 14: "No name, no amount".
        Assert.Equal(
            [.. new[] { "company", "side", "party", "documentDate", "postingDate", "currency", "paymentTermsDays", "command" }.Order(StringComparer.Ordinal)],
            Members(DueDateSlot + "-request"));
        Assert.Equal(["dueDate"], Members(DueDateSlot + "-result"));
    }

    [Theory]
    [MemberData(nameof(Rules))]
    public void RDN2_the_ui_metadata_lists_each_rule_with_its_records_and_providers(string slot, string module, string en, string et, string enDescription, string etDescription)
    {
        // [SCENARIO] RDN2
        _ = (enDescription, etDescription);
        var rule = UiRule(slot);

        Assert.Equal(module, Str(rule["module"]));
        Assert.Equal((en, et), (Str(Obj(rule["labels"])["en"]), Str(Obj(rule["labels"])["et"])));
        Assert.Equal((slot + "-request", slot + "-result"), (Str(rule["request"]), Str(rule["result"])));
        Assert.Equal(slot == ReserveSlot ? [ReserveNone] : [], Arr(rule["providers"]).Select(ProviderName).ToArray());
    }

    [Fact]
    public void RDN2_the_reference_decision_rules_page_lists_both_rules()
    {
        // [SCENARIO] RDN2: docs/system/reference/decision-rules.md, generated by tools/system-docs.py from the UI metadata.
        var page = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "docs", "system", "reference", "decision-rules.md"));

        foreach (var slot in new[] { ReserveSlot, DueDateSlot })
        {
            Assert.Contains(slot + "-request", page, StringComparison.Ordinal);
            Assert.Contains(slot + "-result", page, StringComparison.Ordinal);
        }

        Assert.Contains(ReserveNone, page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("production.material-reserved", "rule")]
    [InlineData("sales.invoice-posted", "dueDateRule")]
    [InlineData("purchase.invoice-posted", "dueDateRule")]
    public void RDN2_the_events_gain_an_optional_nullable_string_marker(string eventName, string member)
    {
        // [SCENARIO] RDN2 and Model §4 Generated contracts: decision 11 (`string? Rule = null`) and decision 14
        // (`string? DueDateRule = null`), additive JSON, so events stored before the change stay valid.
        var schema = Contracts.Value.Events.Single(e => e.Name == eventName).Schema();

        Assert.True(Obj(schema["properties"]).ContainsKey(member), $"{eventName} must have the member {member}: {schema.ToJsonString()}");
        Assert.DoesNotContain(member, schema["required"] is JsonArray r ? Strings(r) : []);
    }

    [Fact]
    public void RDN2_the_due_date_side_and_reservation_trigger_are_enums_of_the_spec_values()
    {
        // Model §1 and §2: ReserveMaterialTrigger { Release, Reopen, Change }, DueDateSide { Receivable, Payable }, in the
        // contract's wire form (kebab-case, as every enum).
        var trigger = Obj(Obj(Schemas()[ReserveSlot + "-request"]!["properties"])["trigger"]);
        var side = Obj(Obj(Schemas()[DueDateSlot + "-request"]!["properties"])["side"]);

        Assert.Equal(["change", "release", "reopen"], EnumOf(trigger).Order(StringComparer.Ordinal));
        Assert.Equal(["payable", "receivable"], EnumOf(side).Order(StringComparer.Ordinal));
    }

    /// <summary>The enum values of a property schema, inline or through one $ref.</summary>
    private static string[] EnumOf(JsonObject property)
    {
        if (property["enum"] is JsonArray values)
        {
            return [.. values.Select(v => Str(v))];
        }

        if (property["$ref"] is JsonValue reference)
        {
            return EnumOf(Obj(Schemas()[reference.GetValue<string>().Split('/')[^1]]));
        }

        foreach (var key in new[] { "oneOf", "anyOf", "allOf" })
        {
            if (property[key] is JsonArray options)
            {
                foreach (var option in options.OfType<JsonObject>())
                {
                    var found = EnumOf(option);
                    if (found.Length > 0)
                    {
                        return found;
                    }
                }
            }
        }

        return [];
    }
}
