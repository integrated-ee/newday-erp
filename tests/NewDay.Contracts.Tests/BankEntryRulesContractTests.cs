using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/bank-entry-rules.md on the shipped catalog (#549), no Docker: BER1 (the System page lists
/// <c>bank.entry-proposal</c>, module <c>bank</c>, built-in, no providers; nine rules in all), BER2 (the request and result
/// schemas, no counterparty name or remittance text at any depth, <c>bank-entry.propose</c> and <c>bank.entry-proposed</c>
/// in REST, MCP and UI metadata with en and et labels, scope <c>payment.post</c>), BER72's MCP half (the tool description
/// of *Reads and web*), *Reads and web* (the <c>proposedBy</c> column, the <c>custom</c> and <c>external</c> rule options,
/// the reference's Decision rules page) and the Labels table. These tests name contracts by string, so they compile before
/// the rule exists.
/// </summary>
public sealed class BankEntryRulesContractTests
{
    private const string Slot = "bank.entry-proposal";
    private const string Propose = "bank-entry.propose";
    private const string Proposed = "bank.entry-proposed";

    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    /// <summary>
    /// The other rules of the shipped catalog: main's nine (rule-bindings.md §6 as changed by this spec; planning.draft-order-join
    /// from #610, PX109) and the three of reservation-due-date-numbering-rules (#549), which lists twelve rules in all; reporting.annual-report-line from the annual report (#89, docs/specs/annual-report.md).
    /// </summary>
    private static readonly string[] MainRules =
    [
        "finance.due-date", "follow-up.signals", "manufacturing.reserve-material", "numbering.series",
        "planning.cut-candidate-order", "planning.demand-order", "planning.draft-order-join", "planning.lot-size", "planning.sourcing-choice", "planning.supply-order",
        "projects.invoice-line-text", "purchase.price", "reporting.annual-report-line", "sales.price",
    ];

    private static SystemCompanyInfo DemoCompany() =>
        SystemOverview.Build(Core, Catalog.Value, new CompanyCountryPacks("EE", []), []).Company!;

    private static JsonObject Schemas() => Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);

    private static JsonObject Schema(string name) =>
        Schemas()[name] as JsonObject ?? throw new Xunit.Sdk.XunitException($"No schema {name}.");

    private static string[] Members(JsonObject schema) =>
        [.. Obj(schema["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal)];

    /// <summary>Every property name at any depth of <paramref name="node"/> (schemas are inlined; $refs are followed once).</summary>
    private static HashSet<string> AllPropertyNames(JsonNode? node)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var schemas = Schemas();

        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    if (o["$ref"] is JsonValue r && r.GetValue<string>() is { } reference && seen.Add(reference))
                    {
                        Walk(schemas[reference.Split('/')[^1]]);
                    }

                    if (o["properties"] is JsonObject props)
                    {
                        foreach (var (key, value) in props)
                        {
                            names.Add(key);
                            Walk(value);
                        }
                    }

                    foreach (var (key, value) in o)
                    {
                        if (key != "properties")
                        {
                            Walk(value);
                        }
                    }

                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
            }
        }

        Walk(node);
        return names;
    }

    private static JsonObject UiNamed(string list, string name) =>
        Arr(Metadata.Value[list]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no {list} entry {name}.");

    private static JsonObject UiRule() =>
        Arr(Metadata.Value["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == Slot)
            ?? throw new Xunit.Sdk.XunitException($"No generated rule {Slot}.");

    private static JsonObject McpTool(string name) =>
        Arr(Contracts.Value.ToMcpTools()["tools"]).Select(Obj).SingleOrDefault(t => Str(t["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"No MCP tool {name}.");

    private static (string? En, string? Et) Labels(JsonNode? labels) => ((string?)labels?["en"], (string?)labels?["et"]);

    // ==== BER1 ================================================================================================================

    [Fact]
    public void BER1_the_system_page_lists_bank_entry_proposal_built_in_with_no_providers()
    {
        // [SCENARIO] BER1: Demo OÜ, no binding record.
        var rule = Assert.Single(DemoCompany().Rules, r => r.Slot == Slot);

        Assert.Equal("bank", rule.Module);
        Assert.Equal(RuleBindings.BuiltIn, rule.Provider);
        Assert.Null(rule.BindingVersion);
        Assert.False(rule.ProviderMissing);
        Assert.Empty(rule.Providers);
        Assert.Equal(SystemPointStatus.Provided, Assert.Single(DemoCompany().ExtensionPoints, p => p.Point == Slot).Status);
    }

    [Fact]
    public void BER1_the_catalog_has_mains_eight_rules_plus_exactly_bank_entry_proposal()
    {
        // [SCENARIO] BER1: "main's eight plus exactly this one (nine)"; twelve since reservation-due-date-numbering-rules RDN1.
        Assert.Equal(
            [.. MainRules.Append(Slot).Order(StringComparer.Ordinal)],
            DemoCompany().Rules.Select(r => r.Slot).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void BER1_the_rule_has_the_labels_title_and_description_in_en_and_et()
    {
        // Labels table: bank.entry-proposal and its description.
        var rule = Assert.Single(DemoCompany().Rules, r => r.Slot == Slot);

        Assert.Equal(("Bank match proposal", "Pangakande sobitamise ettepanek"), (rule.Title["en"], rule.Title["et"]));
        Assert.Equal(
            (
                "The match proposed for an imported bank entry. Built-in: for money in, the structured reference, then a valid reference in the remittance text; for money out, the end-to-end id, then the vendor's IBAN.",
                "Imporditud pangakandele pakutav sobitus. Sisseehitatud reegel: laekumisel viitenumber, seejärel selgituses olev kehtiv viide; väljamaksel maksetunnus (end-to-end id), seejärel hankija IBAN."
            ),
            (rule.Description["en"], rule.Description["et"]));
    }

    // ==== BER2 ================================================================================================================

    [Fact]
    public void BER2_the_request_and_result_schemas_have_the_spec_members()
    {
        // [SCENARIO] BER2
        Assert.Equal(
            [
                "amount", "amountDecimals", "bankAccount", "bankReference", "bookingDate", "company", "counterpartyIban", "currency",
                "endToEndId", "endToEndPayment", "entryId", "glAccount", "ibanVendors", "reference", "references", "valueDate",
            ],
            Members(Schema(Slot + "-request")));
        Assert.Equal(["match"], Members(Schema(Slot + "-result")));
    }

    [Theory]
    [InlineData(Slot + "-request")]
    [InlineData(Slot + "-result")]
    public void BER2_neither_schema_has_the_counterparty_name_or_the_remittance_text_at_any_depth(string schema)
    {
        // [SCENARIO] BER2 / decision on untrusted text: a provider is never given the name or the remittance text.
        var names = AllPropertyNames(Schema(schema));

        Assert.NotEmpty(names);
        Assert.DoesNotContain("counterpartyName", names);
        Assert.DoesNotContain("remittanceText", names);
        Assert.DoesNotContain(names, n => n.Contains("remittance", StringComparison.OrdinalIgnoreCase) || n.Contains("counterpartyname", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BER2_the_request_nests_the_candidates_documented_by_the_model()
    {
        // [SCENARIO] BER2 (the Model's candidate records, so the walk above looks into real nested members).
        var names = AllPropertyNames(Schema(Slot + "-request"));

        Assert.Contains("documentNo", names);
        Assert.Contains("party", names);
        Assert.Contains("source", names);
    }

    [Fact]
    public void BER2_bank_entry_propose_is_a_REST_command_with_simulate_and_an_MCP_tool()
    {
        // [SCENARIO] BER2
        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey("/commands/" + Propose), "REST: POST /commands/bank-entry.propose");
        Assert.True(paths.ContainsKey("/commands/" + Propose + "/simulate"), "REST: POST /commands/bank-entry.propose/simulate");

        var command = Contracts.Value.FindCommand(Propose) ?? throw new Xunit.Sdk.XunitException($"No command {Propose}.");
        Assert.Equal("bank_entry_propose", command.ToolName);
        Assert.Equal(
            ["applications", "commandId", "entryId", "externalRef", "kind", "partyId", "paymentNo", "source"],
            Keys(command.ToolInputSchema()["properties"]).Where(k => k != "provenance").Order(StringComparer.Ordinal).ToArray());
        McpTool("bank_entry_propose");
    }

    [Fact]
    public void BER2_bank_entry_propose_has_the_scope_payment_post()
    {
        // [SCENARIO] BER2
        Assert.Equal(NewDayScopes.PaymentPost, ScopeCatalog.Default.ScopeFor(Propose));
        Assert.Equal("payment.post", NewDayScopes.PaymentPost);
    }

    [Fact]
    public void BER2_bank_entry_propose_is_in_the_ui_metadata_with_the_labels_of_its_command_and_fields()
    {
        // [SCENARIO] BER2; Labels: bank-entry.propose and the fields kind, partyId, paymentNo, applications, source, externalRef.
        var ui = UiNamed("commands", Propose);
        Assert.Equal("bank", Str(ui["module"]));
        Assert.Equal(("Propose match", "Tee sobitamise ettepanek"), Labels(ui["labels"]));

        var fields = Arr(ui["fields"]).Select(Obj).ToDictionary(f => Str(f["path"]), f => Labels(f["labels"]), StringComparer.Ordinal);
        Assert.Equal(("Proposal kind", "Ettepaneku liik"), fields["kind"]);
        Assert.Equal(("Party", "Osapool"), fields["partyId"]);
        Assert.Equal(("Payment no.", "Makse nr"), fields["paymentNo"]);
        Assert.Equal(("Applications", "Seotud dokumendid"), fields["applications"]);
        Assert.Equal(("Source system", "Lähtesüsteem"), fields["source"]);
        Assert.Equal(("External reference", "Väline viide"), fields["externalRef"]);
    }

    [Fact]
    public void BER2_bank_entry_proposed_is_in_the_ui_metadata_with_the_labels_and_its_schema()
    {
        // [SCENARIO] BER2; Labels: bank.entry-proposed "Match proposed" / "Sobitamise ettepanek tehtud".
        var ui = UiNamed("events", Proposed);
        Assert.Equal("bank", Str(ui["module"]));
        Assert.Equal(("Match proposed", "Sobitamise ettepanek tehtud"), Labels(ui["labels"]));

        var names = AllPropertyNames(ui["schema"] ?? Schemas()[Proposed]);
        Assert.Contains("entryId", names);
        Assert.Contains("proposal", names);
        Assert.Contains("proposedBy", names);
        Assert.Contains("externalRef", names);
    }

    [Fact]
    public void BER2_the_ui_metadata_lists_the_rule_with_its_records_and_no_providers()
    {
        // [SCENARIO] BER2 / Reads and web (System page).
        var rule = UiRule();

        Assert.Equal("bank", Str(rule["module"]));
        Assert.Equal(("Bank match proposal", "Pangakande sobitamise ettepanek"), Labels(rule["labels"]));
        Assert.Equal((Slot + "-request", Slot + "-result"), (Str(rule["request"]), Str(rule["result"])));
        Assert.Empty(Arr(rule["providers"]));
    }

    [Fact]
    public void BER2_the_reference_decision_rules_page_lists_bank_entry_proposal()
    {
        // Reads and web: docs/system/reference/decision-rules.md, generated by tools/system-docs.py from the UI metadata.
        var page = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "docs", "system", "reference", "decision-rules.md"));

        Assert.Contains(Slot + "-request", page, StringComparison.Ordinal);
        Assert.Contains(Slot + "-result", page, StringComparison.Ordinal);
    }

    // ==== BER72 (MCP) =========================================================================================================

    [Fact]
    public void BER72_the_mcp_tool_says_it_posts_nothing_and_how_a_proposal_is_accepted()
    {
        // [SCENARIO] BER72: the sentence of Reads and web (Generated contracts), word for word.
        Assert.Contains(
            "Proposes how an open bank entry should be matched. It posts nothing; a person or agent accepts it by running the pre-filled payment or link command.",
            Str(McpTool("bank_entry_propose")["description"]),
            StringComparison.Ordinal);
    }

    // ==== Reads and web: bank-proposal.list ===================================================================================

    private static JsonObject ProposalColumn(string name) =>
        Arr(UiNamed("queries", "bank-proposal.list")["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"bank-proposal.list has no column {name}.");

    [Fact]
    public void The_proposal_list_has_the_proposedBy_column_labelled()
    {
        // Reads and web: bank-proposal.list gains proposedBy; Labels "Proposed by" / "Pakkuja".
        Assert.Equal(("Proposed by", "Pakkuja"), Labels(ProposalColumn("proposedBy")["label"]));
        Assert.DoesNotContain("proposedBy", Strings(UiNamed("queries", "bank-proposal.list")["filters"]));
    }

    [Fact]
    public void The_rule_filter_gains_custom_and_external_with_the_spec_labels_and_keeps_the_four()
    {
        // Reads and web: the rule filter gains custom (Other rule / Muu reegel) and external (External matcher / Väline sobitaja).
        var options = Arr(ProposalColumn("rule")["options"]).Select(Obj).ToDictionary(o => Str(o["value"]), o => Labels(o["label"]), StringComparer.Ordinal);

        Assert.Equal(
            ["custom", "end-to-end-id", "external", "reference", "remittance-reference", "vendor-iban"],
            options.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(("Other rule", "Muu reegel"), options["custom"]);
        Assert.Equal(("External matcher", "Väline sobitaja"), options["external"]);
        Assert.Equal(("Reference", "Viitenumber"), options["reference"]);
    }
}
