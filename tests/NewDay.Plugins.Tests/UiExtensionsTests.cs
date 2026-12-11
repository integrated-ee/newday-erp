using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec <c>docs/specs/ui-extensions.md</c> UIX1–UIX7 (#553): metadata-driven actions, sections, field order,
/// hidden fields, grid columns/filters/listActions and form sections across in-process modules, signed Wasm
/// partner manifests and company-level audited configuration commands.
/// </summary>
public sealed class UiExtensionsTests
{
    private static Guid Id() => Guid.NewGuid();

    private static Dictionary<string, string> L(string en, string et) =>
        new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    [Fact]
    public void UIX1_UIX2_UIX3_extend_record_merges_sections_actions_layout_and_validates_conflicts()
    {
        var catalog = ModuleCatalog.Build([new UiTestDomainModule(), new UiTestExtenderModule()]);
        var contracts = ContractSet.Generate(catalog);
        var uiMeta = contracts.ToUiMetadata();
        var rec = uiMeta["records"]!.AsArray().Single(r => r!["entity"]!.GetValue<string>() == "widget")!.AsObject();

        // Extended action merged alongside original actions
        var actions = rec["actions"]!.AsArray().Select(a => a!["command"]!.GetValue<string>()).ToArray();
        Assert.Contains("ui-test.archive-widget", actions);

        // Sections ordered by Order (10 before 50)
        var sections = rec["sections"]!.AsArray();
        Assert.Equal(2, sections.Count);
        Assert.Equal("classification", sections[0]!["id"]!.GetValue<string>());
        Assert.Equal("audit-notes", sections[1]!["id"]!.GetValue<string>());
        Assert.True(sections[1]!["collapsed"]!.GetValue<bool>());

        // FieldOrder and HiddenFields emitted
        Assert.Equal(["category", "notes"], rec["fieldOrder"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
        Assert.Equal(["internalCode"], rec["hiddenFields"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());

        // UIX3: Hiding titleField is refused at catalog build
        Assert.Throws<ModuleCatalogException>(() =>
            ModuleCatalog.Build([new UiTestDomainModule(), new BadHideTitleModule()]));

        // UIX3: Duplicate section id is refused at catalog build
        Assert.Throws<ModuleCatalogException>(() =>
            ModuleCatalog.Build([new UiTestDomainModule(), new UiTestExtenderModule(), new DuplicateSectionModule()]));

        // UIX3: Section referencing an unknown non-custom field fails contract generation
        var unknownFieldCatalog = ModuleCatalog.Build([new UiTestDomainModule(), new UnknownSectionFieldModule()]);
        Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(unknownFieldCatalog));

        // UIX2: Extending an absent record logs a notice and does not fail startup
        var orphanCatalog = ModuleCatalog.Build([new UiTestExtenderModule()]);
        Assert.Contains(orphanCatalog.Notices, n => n.Contains("widget", StringComparison.Ordinal));
    }

    [Fact]
    public void UIX4_extend_view_merges_grid_columns_order_filters_list_actions_and_form_sections()
    {
        var catalog = ModuleCatalog.Build([new UiTestDomainModule(), new UiTestExtenderModule()]);

        // Grid view extended: column added after "name", relabeled, "internalCode" hidden, reordered, filter + listAction added
        // All columns are canonical { "field": "..." } objects matching web/src/views/validateView.ts!
        var gridJson = catalog.Views.Single(v => v.Contains("\"ui-test.widgets\"", StringComparison.Ordinal));
        var grid = JsonNode.Parse(gridJson)!.AsObject();

        var columns = grid["columns"]!.AsArray();
        Assert.All(columns, c => Assert.IsType<JsonObject>(c));
        var colNames = columns.Select(c => c!["field"]!.GetValue<string>()).ToArray();
        Assert.Equal(["status", "name", "category", "notes"], colNames);
        Assert.DoesNotContain("internalCode", colNames);

        var catCol = columns.OfType<JsonObject>().Single(c => c["field"]!.GetValue<string>() == "category");
        Assert.Equal("Kategooria", catCol["label"]!["et"]!.GetValue<string>());

        var filters = grid["filters"]!.AsArray().Select(f => f!["field"]!.GetValue<string>()).ToArray();
        Assert.Contains("category", filters);

        var listAction = Assert.Single(grid["listActions"]!.AsArray())!.AsObject();
        Assert.Equal("ui-test.archive-widget", listAction["command"]!.GetValue<string>());

        // Form view extended: extra section inserted ordered by Order, fields as { "field": "..." } objects
        var formJson = catalog.Views.Single(v => v.Contains("\"ui-test.create-widget-form\"", StringComparison.Ordinal));
        var form = JsonNode.Parse(formJson)!.AsObject();
        var formSections = form["sections"]!.AsArray();
        Assert.Equal(2, formSections.Count);
        Assert.Equal("extra-details", formSections[0]!["id"]!.GetValue<string>());
        Assert.Equal("notes", formSections[0]!["fields"]!.AsArray()[0]!["field"]!.GetValue<string>());
        Assert.Equal("main", formSections[1]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void UIX5_wasm_partner_manifest_mounts_record_and_view_extensions_and_verifier_rejects_bad_ones()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();

        using var prefillDoc = JsonDocument.Parse("""{"id":"$first.id"}""");
        var manifest = new ExtensionPackageManifest(
            ExtensionPackageManifest.CurrentSchemaVersion,
            "acme.widget-ext",
            "1.0.0",
            ExtensionPackageManifest.CurrentAbiVersion,
            L("Widget UI Extension", "Vidina UI laiendus"),
            L("Extends widget views through metadata.", "Laiendab vidina vaateid metaandmete abil."),
            new ExtensionPublisher(key.KeyId, "Acme"),
            ExtensionSigner.DescribeLayer(PluginTestFixtures.InvoiceGuardWasm),
            new ExtensionPermissions([]),
            [])
        {
            RecordExtensions =
            [
                new PartnerRecordExtensionManifest("widget")
                {
                    Actions =
                    [
                        new PartnerRecordActionManifest("ui-test.archive-widget", L("Archive", "Arhiveeri"))
                        {
                            Prefill = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = "$self" },
                            WhenField = "status",
                            WhenEquals = "active",
                        },
                    ],
                    Sections =
                    [
                        new RecordSection("partner-compliance", L("Compliance", "Vastavus"), ["category", "notes"], Order: 20),
                    ],
                    HiddenFields = ["internalCode"],
                },
            ],
            ViewExtensions =
            [
                new ViewExtension("ui-test.widgets")
                {
                    AddColumns = [new ViewColumnExtension("notes", L("Partner notes", "Partneri märkused"), AfterField: "name")],
                    HideColumns = ["internalCode"],
                    AddListActions = [new ViewListActionExtension("ui-test.archive-widget", L("Archive batch", "Arhiveeri pakk"), prefillDoc.RootElement.Clone())],
                },
            ],
        };

        var bundle = ExtensionSigner.CreateSignedBundle(manifest, PluginTestFixtures.InvoiceGuardWasm, key);
        Assert.True(ExtensionPackageVerifier.Verify(bundle, trust).Succeeded);

        using var plugin = new WasmPluginModule(bundle, trust);
        var catalog = ModuleCatalog.Build([new UiTestDomainModule(), plugin]);
        var contracts = ContractSet.Generate(catalog);
        var uiMeta = contracts.ToUiMetadata();
        var rec = uiMeta["records"]!.AsArray().Single(r => r!["entity"]!.GetValue<string>() == "widget")!.AsObject();
        Assert.Contains(rec["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == "partner-compliance");
        Assert.Contains(rec["actions"]!.AsArray(), a => a!["command"]!.GetValue<string>() == "ui-test.archive-widget");

        var gridJson = catalog.Views.Single(v => v.Contains("\"ui-test.widgets\"", StringComparison.Ordinal));
        var grid = JsonNode.Parse(gridJson)!.AsObject();
        var colNames = grid["columns"]!.AsArray().Select(c => c is JsonValue v ? v.GetValue<string>() : c!["field"]!.GetValue<string>()).ToArray();
        Assert.Contains("notes", colNames);
        Assert.DoesNotContain("internalCode", colNames);

        // Invalid record extension (blank entity) fails verification
        var badManifest = manifest with { RecordExtensions = [new PartnerRecordExtensionManifest("NOT_VALID!")] };
        var badBundle = ExtensionSigner.CreateSignedBundle(badManifest, PluginTestFixtures.InvoiceGuardWasm, key);
        Assert.False(ExtensionPackageVerifier.Verify(badBundle, trust).Succeeded);
    }

    [Fact]
    public void UIX6_UIX7_company_ui_extension_commands_and_contract_set_overlay()
    {
        var (_, trust) = PluginTestFixtures.CreateTrust();
        var catalog = ModuleCatalog.Build([new UiTestDomainModule(), new ExtensionsModule(trust)]);
        var kernel = new InMemoryKernel(catalog);

        var recExt = new RecordExtension
        {
            Sections = [new RecordSection("company-ops", L("Operations", "Operatsioonid"), ["category", "notes"], Order: 15)],
            FieldOrder = ["notes", "category"],
            HiddenFields = ["internalCode", "name"], // "name" is titleField and must be ignored by overlay!
        };
        var setCmd = new SetUiExtension(Id(), UiExtensionTargetKind.Record, "widget", RecordExtension: recExt);

        // Agent refused (person-only)
        var agentCtx = TestContexts.Default with { Actor = new Actor("agent-1", ActorKind.Agent) };
        var agentRes = kernel.Execute(agentCtx, CommandPlan.Of(setCmd));
        Assert.False(agentRes.Succeeded);
        Assert.Equal(PluginErrorCodes.PersonRequired, Assert.Single(agentRes.Errors).Code);

        // Simulate == Execute for person
        var sim = kernel.Simulate(TestContexts.Default, CommandPlan.Of(setCmd));
        Assert.True(sim.Succeeded);
        var exec = kernel.Execute(TestContexts.Default, CommandPlan.Of(setCmd));
        Assert.True(exec.Committed);

        var saved = kernel.State<UiExtensionState>(ExtensionStreams.UiExtension(TestContexts.Default.Company, UiExtensionTargetKind.Record, "widget"));
        Assert.NotNull(saved);
        Assert.True(saved.Active);

        // record.restore-version is blocked on extensions.ui
        var restore = kernel.Execute(
            TestContexts.Default,
            CommandPlan.Of(new RestoreRecordVersion(Id(), ExtensionStreams.UiExtension(TestContexts.Default.Company, UiExtensionTargetKind.Record, "widget").ToString(), 1)));
        Assert.False(restore.Succeeded);
        Assert.Equal(PluginErrorCodes.RestoreNotSupported, Assert.Single(restore.Errors).Code);

        // UIX7: ContractSet.WithUiExtensions overlays company extension & updates version deterministically
        var baseContracts = ContractSet.Generate(catalog);
        var overlaid = baseContracts.WithUiExtensions(new Dictionary<string, RecordExtension>(StringComparer.Ordinal) { ["widget"] = saved.RecordExtension! });
        Assert.StartsWith(baseContracts.Version + "~ui:", overlaid.Version, StringComparison.Ordinal);

        var rec = overlaid.ToUiMetadata()["records"]!.AsArray().Single(r => r!["entity"]!.GetValue<string>() == "widget")!.AsObject();
        Assert.Equal("company-ops", Assert.Single(rec["sections"]!.AsArray())!["id"]!.GetValue<string>());
        Assert.Equal(["notes", "category"], rec["fieldOrder"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
        // TitleField ("name") was stripped out of hiddenFields by the overlay guard
        Assert.Equal(["internalCode"], rec["hiddenFields"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());

        // ScopeCatalog: extensions.install/uninstall are tenant-level, while set/remove-ui-extension are company-scoped
        Assert.True(NewDay.Host.Identity.ScopeCatalog.Default.IsTenantLevel("extensions.install"));
        Assert.False(NewDay.Host.Identity.ScopeCatalog.Default.IsTenantLevel("extensions.set-ui-extension"));
        Assert.False(NewDay.Host.Identity.ScopeCatalog.Default.IsTenantLevel("extensions.remove-ui-extension"));

        // TargetId containing '/' is refused cleanly (never throws ArgumentException)
        var slashRes = kernel.Execute(TestContexts.Default, CommandPlan.Of(new SetUiExtension(Id(), UiExtensionTargetKind.Record, "a/b", RecordExtension: recExt)));
        Assert.False(slashRes.Succeeded);
        Assert.Equal("target-id-required", Assert.Single(slashRes.Errors).Rule);

        // UIX7: ContractSet.WithUiExtensions emits canonical action shape ({ field } for unless/whenPresent, personOnly)
        var actionExt = new RecordExtension
        {
            Actions =
            [
                new RecordAction(
                    "ui-test.archive-widget",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = "notes" },
                    L("Archive", "Arhiveeri"),
                    UnlessField: "status",
                    WhenPresentField: "notes"),
            ],
            FieldOrder = ["notes", "category"],
        };
        var overlaidActions = baseContracts.WithUiExtensions(new Dictionary<string, RecordExtension>(StringComparer.Ordinal) { ["widget"] = actionExt });
        var recWithAction = overlaidActions.ToUiMetadata()["records"]!.AsArray().Single(r => r!["entity"]!.GetValue<string>() == "widget")!.AsObject();
        var actNode = Assert.Single(recWithAction["actions"]!.AsArray())!.AsObject();
        Assert.True(actNode["personOnly"]!.GetValue<bool>());
        Assert.Equal("status", actNode["unless"]!["field"]!.GetValue<string>());
        Assert.Equal("notes", actNode["whenPresent"]!["field"]!.GetValue<string>());

        // Remove UI extension marks Active = false
        var rem = kernel.Execute(TestContexts.Default, CommandPlan.Of(new RemoveUiExtension(Id(), UiExtensionTargetKind.Record, "widget")));
        Assert.True(rem.Committed);
        var afterRemove = kernel.State<UiExtensionState>(ExtensionStreams.UiExtension(TestContexts.Default.Company, UiExtensionTargetKind.Record, "widget"));
        Assert.False(afterRemove!.Active);
    }

    // --- Minimal test domain module ---

    [Label("en", "Widget"), Label("et", "Vidin")]
    private sealed record WidgetView(
        [property: Label("en", "ID"), Label("et", "ID")] string Id,
        [property: Label("en", "Name"), Label("et", "Nimi")] string Name,
        [property: Label("en", "Status"), Label("et", "Staatus")] string Status,
        [property: Label("en", "Category"), Label("et", "Kategooria")] string Category,
        [property: Label("en", "Internal code"), Label("et", "Sisekood")] string InternalCode,
        [property: Label("en", "Notes"), Label("et", "Märkused")] string Notes);

    [ContractName("ui-test.archive-widget")]
    [Label("en", "Archive widget"), Label("et", "Arhiveeri vidin")]
    private sealed record ArchiveWidget(Guid CommandId, [property: Label("en", "ID"), Label("et", "ID")] string Id) : Command(CommandId);

    private sealed class UiTestDomainModule : IModule
    {
        public string Name => "ui-test";

        public void Register(IModuleBuilder builder)
        {
            builder
                .Handle<ArchiveWidget>((_, _) => Decision.None)
                .RecordRead(RecordReadDefinition.For<WidgetView>("widget", "ui-test.widget", (_, _, _) => Task.FromResult<RecordSnapshot?>(null)) with
                {
                    TitleField = "name",
                    StatusField = "status",
                })
                .Query(QueryDefinition.For<WidgetView>("ui-test.widgets", "widget", (_, _, _) => Task.FromResult(new QueryPage([], null))))
                .View("""{"id":"ui-test.widgets","version":1,"kind":"grid","title":{"en":"Widgets","et":"Vidinad"},"query":"ui-test.widgets","columns":[{"field":"name"},{"field":"status"},{"field":"internalCode"}]}""")
                .View("""{"id":"ui-test.create-widget-form","version":1,"kind":"form","title":{"en":"Create widget","et":"Loo vidin"},"command":"ui-test.archive-widget","sections":[{"id":"main","title":{"en":"Main","et":"Põhi"},"fields":[{"field":"id"}],"order":50}]}""");
        }
    }

    private sealed class UiTestExtenderModule : IModule
    {
        public string Name => "ui-extender";

        public void Register(IModuleBuilder builder)
        {
            using var prefill = JsonDocument.Parse("""{"id":"$first.id"}""");
            builder
                .ExtendRecord("widget", new RecordExtension
                {
                    Actions = [new RecordAction("ui-test.archive-widget", new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = "$self" }, L("Archive", "Arhiveeri"))],
                    Sections =
                    [
                        new RecordSection("audit-notes", L("Notes", "Märkused"), ["notes"], Order: 50, Collapsed: true),
                        new RecordSection("classification", L("Classification", "Klassifikatsioon"), ["category"], Order: 10),
                    ],
                    FieldOrder = ["category", "notes"],
                    HiddenFields = ["internalCode"],
                })
                .ExtendView(new ViewExtension("ui-test.widgets")
                {
                    AddColumns =
                    [
                        new ViewColumnExtension("category", L("Category", "Kategooria"), AfterField: "name"),
                        new ViewColumnExtension("notes"),
                    ],
                    HideColumns = ["internalCode"],
                    ColumnOrder = ["status", "name"],
                    AddFilters = ["category"],
                    AddListActions = [new ViewListActionExtension("ui-test.archive-widget", L("Archive", "Arhiveeri"), prefill.RootElement.Clone())],
                })
                .ExtendView(new ViewExtension("ui-test.create-widget-form")
                {
                    AddFormSections = [new ViewFormSectionExtension("extra-details", L("Extra", "Lisa"), ["notes"], Order: 10)],
                });
        }
    }

    private sealed class BadHideTitleModule : IModule
    {
        public string Name => "bad-hide";

        public void Register(IModuleBuilder builder) =>
            builder.ExtendRecord("widget", new RecordExtension { HiddenFields = ["name"] });
    }

    private sealed class DuplicateSectionModule : IModule
    {
        public string Name => "dup-sec";

        public void Register(IModuleBuilder builder) =>
            builder.ExtendRecord("widget", new RecordExtension { Sections = [new RecordSection("classification", L("Dup", "Duplikaat"), ["category"])] });
    }

    private sealed class UnknownSectionFieldModule : IModule
    {
        public string Name => "unk-sec";

        public void Register(IModuleBuilder builder) =>
            builder.ExtendRecord("widget", new RecordExtension { Sections = [new RecordSection("ghost", L("Ghost", "Kummitus"), ["nonExistentField"])] });
    }
}
