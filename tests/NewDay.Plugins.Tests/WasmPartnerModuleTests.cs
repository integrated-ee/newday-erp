using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec <c>docs/specs/wasm-partner-modules.md</c> WPM1–WPM15 (#552): full partner modules defining their own
/// records, migrations, commands, events, list queries, record views, navigation entries and scopes through Wasm
/// and the same contract generator as in-process modules.
/// </summary>
public sealed class WasmPartnerModuleTests
{
    private static Guid Id() => Guid.NewGuid();

    private static Dictionary<string, string> L(string en, string et) =>
        new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static ExtensionPackageBundle CreateQualityInspectionBundle(
        ExtensionKeyPair keyPair,
        int schemaVersion = 1,
        IReadOnlyList<PartnerRecordMigration>? migrations = null,
        IReadOnlyList<PartnerFieldDefinition>? extraRecordFields = null,
        bool includeIllegalCommand = false)
    {
        var recordFields = new List<PartnerFieldDefinition>
        {
            new("id", "text") { Labels = L("Inspection ID", "Kontrolli ID"), Searchable = true, Sortable = true },
            new("itemCode", "text") { Labels = L("Item", "Kaup"), Filter = true, Searchable = true, Sortable = true },
            new("lotNo", "text") { Labels = L("Lot", "Partii"), Searchable = true },
            new("inspector", "text") { Labels = L("Inspector", "Kontrolör") },
            new("status", "enum") { Labels = L("Status", "Staatus"), Options = ["draft", "passed", "failed"], Filter = true, Sortable = true },
            new("passThreshold", "number") { Labels = L("Pass threshold", "Lävend"), Scale = 2 },
            new("measuredScore", "number") { Labels = L("Score", "Tulemus"), Nullable = true, Scale = 2, Sortable = true, Range = true },
            new("notes", "text") { Labels = L("Notes", "Märkused"), Nullable = true },
        };
        if (extraRecordFields is not null)
        {
            recordFields.AddRange(extraRecordFields);
        }

        var commands = new List<PartnerCommandManifest>
        {
            new("acme.quality.create-inspection", "create_inspection", L("Create quality inspection", "Loo kvaliteedikontroll"),
                [
                    new("id", "text") { Labels = L("Inspection ID", "Kontrolli ID") },
                    new("itemCode", "text") { Labels = L("Item code", "Kaubakood") },
                    new("lotNo", "text") { Labels = L("Lot number", "Partii number") },
                    new("inspector", "text") { Labels = L("Inspector", "Kontrolör") },
                    new("passThreshold", "number") { Labels = L("Pass threshold", "Lävend"), Scale = 2 },
                    new("notes", "text") { Labels = L("Notes", "Märkused"), Required = false, Nullable = true },
                ])
            {
                Hints = L("Opens a draft quality inspection protocol.", "Avab mustandi kvaliteedikontrolli protokolli."),
            },
            new("acme.quality.complete-inspection", "complete_inspection", L("Complete quality inspection", "Lõpeta kvaliteedikontroll"),
                [
                    new("id", "text") { Labels = L("Inspection ID", "Kontrolli ID") },
                    new("measuredScore", "number") { Labels = L("Measured score", "Mõõdetud tulemus"), Scale = 2 },
                    new("notes", "text") { Labels = L("Notes", "Märkused"), Required = false, Nullable = true },
                ]),
        };

        if (includeIllegalCommand)
        {
            commands.Add(new("acme.quality.illegal-write", "illegal_write_other_category", L("Illegal write", "Keelatud kirjutamine"), []));
        }

        var manifest = new ExtensionPackageManifest(
            ExtensionPackageManifest.CurrentSchemaVersion,
            "acme.quality",
            schemaVersion == 1 ? "1.0.0" : $"{schemaVersion}.0.0",
            ExtensionPackageManifest.CurrentAbiVersion,
            L("Quality inspection", "Kvaliteedikontroll"),
            L("Partner quality inspection protocol module.", "Partneri kvaliteedikontrolli protokolli moodul."),
            new ExtensionPublisher(keyPair.KeyId, "Acme Quality"),
            ExtensionSigner.DescribeLayer(PluginTestFixtures.QualityInspectionWasm),
            new ExtensionPermissions([]),
            [])
        {
            Records =
            [
                new PartnerRecordManifest("acme.quality.inspection", "quality-inspection", L("Quality inspection", "Kvaliteedikontroll"), recordFields, "itemCode")
                {
                    SchemaVersion = schemaVersion,
                    NumberField = "id",
                    StatusField = "status",
                    Migrations = migrations ?? [],
                    Actions =
                    [
                        new PartnerRecordActionManifest("acme.quality.complete-inspection", L("Complete", "Lõpeta"))
                        {
                            Prefill = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = "id" },
                            WhenStatus = ["draft"],
                        },
                    ],
                    List = new PartnerListManifest("acme.quality.inspection.list")
                    {
                        DefaultSort = "id",
                        NavSection = "quality",
                        NavSectionTitle = L("Quality", "Kvaliteet"),
                        NavSectionOrder = 55,
                        NavOrder = 10,
                        CreateCommand = "acme.quality.create-inspection",
                    },
                },
            ],
            Commands = commands,
            Events =
            [
                new PartnerEventManifest("acme.quality.inspection-created", L("Inspection created", "Kontroll loodud"),
                    [new("id", "text"), new("itemCode", "text"), new("lotNo", "text")]),
                new PartnerEventManifest("acme.quality.inspection-completed", L("Inspection completed", "Kontroll lõpetatud"),
                    [new("id", "text"), new("status", "enum") { Options = ["passed", "failed"] }, new("measuredScore", "number")]),
            ],
            Scopes =
            [
                new PartnerScopeManifest("acme.quality.write", "Create and complete quality inspections", ["acme.quality.*"])
                {
                    Labels = L("Quality inspections", "Kvaliteedikontrollid"),
                },
            ],
        };

        return ExtensionSigner.CreateSignedBundle(manifest, PluginTestFixtures.QualityInspectionWasm, keyPair);
    }

    private static PartnerCommand CreateCmd(Guid id, string inspId, string item, string lot, string inspector, decimal threshold, string? notes = null)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            commandId = id,
            id = inspId,
            itemCode = item,
            lotNo = lot,
            inspector,
            passThreshold = threshold,
            notes,
        }));
        return new PartnerCommand(id, "acme.quality.create-inspection", doc.RootElement.Clone());
    }

    private static PartnerCommand CompleteCmd(Guid id, string inspId, decimal score, string? notes = null)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            commandId = id,
            id = inspId,
            measuredScore = score,
            notes,
        }));
        return new PartnerCommand(id, "acme.quality.complete-inspection", doc.RootElement.Clone());
    }

    [Fact]
    public void WPM1_WPM2_WPM3_WPM4_partner_module_lifecycle_simulate_execute_refusal_and_read_set()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = CreateQualityInspectionBundle(key);
        using var quality = new WasmPluginModule(bundle, trust);

        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), quality]);
        Assert.Contains(catalog.PartnerCommands, c => c.Name == "acme.quality.create-inspection");
        Assert.Contains(catalog.PartnerCommands, c => c.Name == "acme.quality.complete-inspection");
        Assert.Contains(catalog.PartnerEvents, e => e.Name == "acme.quality.inspection-created");
        Assert.Contains(catalog.PartnerRecords, r => r.Category == "acme.quality.inspection");
        Assert.Contains(catalog.RecordReads, r => r.Entity == "quality-inspection");
        Assert.Contains(catalog.Queries, q => q.Name == "acme.quality.inspection.list");

        var kernel = new InMemoryKernel(new PluginTestDomainModule(), quality);
        var create = CreateCmd(Id(), "QI-001", "STEEL-10", "LOT-A", "Mati", 85.00m, "Initial check");

        // WPM2: Simulate == Execute, simulate writes nothing
        var sim = kernel.Simulate(TestContexts.Default, CommandPlan.Of(create));
        Assert.True(sim.Succeeded, string.Join("; ", sim.Errors.Select(e => e.Message)));
        Assert.False(sim.Committed);
        var recordStream = StreamId.For("acme.quality.inspection", $"{TestContexts.Default.Company.Value:D}:QI-001");
        Assert.Null(kernel.State<PartnerRecordState>(recordStream));

        var exec = kernel.Execute(TestContexts.Default, CommandPlan.Of(create));
        Assert.True(exec.Committed, string.Join("; ", exec.Errors.Select(e => e.Message)));
        Assert.Single(exec.Events, e => e.Event is PartnerEvent pe && pe.EventType == "acme.quality.inspection-created");
        var v1 = kernel.State<PartnerRecordState>(recordStream);
        Assert.NotNull(v1);
        Assert.Equal("draft", v1.Data.GetProperty("status").GetString());

        // WPM4: Complete reads record via read_stream_with_version and records VersionRead@1
        var complete = CompleteCmd(Id(), "QI-001", 92.50m, "Within tolerance");
        var simComplete = kernel.Simulate(TestContexts.Default, CommandPlan.Of(complete));
        Assert.True(simComplete.Succeeded);
        var read = Assert.Single(simComplete.Steps[0].Reads, r => r.Stream == recordStream);
        Assert.Equal(1L, Assert.IsType<VersionRead>(read).Version);

        var execComplete = kernel.Execute(TestContexts.Default, CommandPlan.Of(complete));
        Assert.True(execComplete.Committed);
        var v2 = kernel.State<PartnerRecordState>(recordStream);
        Assert.Equal("passed", v2!.Data.GetProperty("status").GetString());
        Assert.Equal("92.50", v2.Data.GetProperty("measuredScore").GetString());

        // WPM3: Completing again refuses with quality.already-completed; invalid score refuses with quality.invalid-score
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(CompleteCmd(Id(), "QI-001", 95m)));
        Assert.Equal("quality.already-completed", Assert.Single(again.Errors).Code);

        var badScore = kernel.Execute(TestContexts.Default, CommandPlan.Of(CompleteCmd(Id(), "QI-001", 150m)));
        Assert.Equal("quality.invalid-score", Assert.Single(badScore.Errors).Code);
    }

    [Fact]
    public void WPM5_partner_command_writing_into_another_modules_category_is_refused_reserved_stream()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = CreateQualityInspectionBundle(key, includeIllegalCommand: true);
        using var quality = new WasmPluginModule(bundle, trust);

        var kernel = new InMemoryKernel(new PluginTestDomainModule(), quality);
        var id = Id();
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { commandId = id }));
        var illegal = new PartnerCommand(id, "acme.quality.illegal-write", doc.RootElement.Clone());

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(illegal));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(result.Errors).Code);
        Assert.Null(kernel.State<ToySettings>(PluginTestDomainModule.Settings()));
    }

    [Fact]
    public void WPM6_namespace_violation_and_core_collision_are_refused()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var badManifest = new ExtensionPackageManifest(
            ExtensionPackageManifest.CurrentSchemaVersion,
            "acme.quality",
            "1.0.0",
            ExtensionPackageManifest.CurrentAbiVersion,
            L("Quality", "Kvaliteet"),
            L("Desc", "Kirjeldus"),
            new ExtensionPublisher(key.KeyId),
            ExtensionSigner.DescribeLayer(PluginTestFixtures.QualityInspectionWasm),
            new ExtensionPermissions([]),
            [])
        {
            Commands = [new PartnerCommandManifest("toy.deposit", "create_inspection", L("Hijack", "Kaaperdus"), [])],
        };
        var bundle = ExtensionSigner.CreateSignedBundle(badManifest, PluginTestFixtures.QualityInspectionWasm, key);

        var verification = ExtensionPackageVerifier.Verify(bundle, trust);
        Assert.False(verification.Succeeded);
        Assert.Contains(verification.Errors, e => e.Code == PluginErrorCodes.InvalidManifest);
    }

    [Fact]
    public void WPM7_WPM8_one_contract_generates_openapi_mcp_ui_metadata_and_command_reader_validates_strictly()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = CreateQualityInspectionBundle(key);
        using var quality = new WasmPluginModule(bundle, trust);

        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), quality]);
        var contracts = ContractSet.Generate(catalog);

        // OpenAPI contains partner commands
        var openApi = contracts.ToOpenApi();
        var paths = openApi["paths"]!.AsObject();
        Assert.True(paths.ContainsKey("/commands/acme.quality.create-inspection"));
        Assert.True(paths.ContainsKey("/commands/acme.quality.complete-inspection"));

        // MCP tools contain partner commands
        var mcpJson = contracts.ToMcpTools().ToJsonString();
        Assert.Contains("\"acme_quality_create_inspection\"", mcpJson, StringComparison.Ordinal);
        Assert.Contains("\"acme_quality_complete_inspection\"", mcpJson, StringComparison.Ordinal);

        // UI metadata contains commands, events, records, queries; catalog.Views holds the generated grid view
        var ui = contracts.ToUiMetadata();
        Assert.Contains(ui["commands"]!.AsArray(), c => c!["name"]!.GetValue<string>() == "acme.quality.create-inspection");
        Assert.Contains(ui["events"]!.AsArray(), e => e!["name"]!.GetValue<string>() == "acme.quality.inspection-created");
        Assert.Contains(ui["records"]!.AsArray(), r => r!["entity"]!.GetValue<string>() == "quality-inspection");
        Assert.Contains(ui["queries"]!.AsArray(), q => q!["name"]!.GetValue<string>() == "acme.quality.inspection.list");
        Assert.Contains(catalog.Views, v => JsonNode.Parse(v)!["id"]!.GetValue<string>() == "acme.quality.inspection.list");

        // WPM8: CommandReader validates partner command payloads strictly
        var contract = contracts.FindCommand("acme.quality.create-inspection")!;
        var validId = Id();
        using var validDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            commandId = validId,
            id = "QI-1",
            itemCode = "ITEM-1",
            lotNo = "L1",
            inspector = "Mari",
            passThreshold = 80.5m,
        }));
        var ok = CommandReader.Read(contract, validDoc.RootElement);
        Assert.True(ok.Succeeded, string.Join("; ", ok.Errors.Select(e => e.Message)));
        var parsed = Assert.IsType<PartnerCommand>(ok.Command);
        Assert.Equal((validId, "acme.quality.create-inspection"), (parsed.CommandId, parsed.ContractName));

        // Missing required field
        using var missingDoc = JsonDocument.Parse(JsonSerializer.Serialize(new { commandId = Id(), id = "QI-1" }));
        var missingRes = CommandReader.Read(contract, missingDoc.RootElement);
        Assert.False(missingRes.Succeeded);
        Assert.Equal(ContractErrorCodes.InvalidPayload, Assert.Single(missingRes.Errors).Code);

        // Unknown extra property
        using var extraDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            commandId = Id(),
            id = "QI-1",
            itemCode = "ITEM-1",
            lotNo = "L1",
            inspector = "Mari",
            passThreshold = 80,
            hack = true,
        }));
        var extraRes = CommandReader.Read(contract, extraDoc.RootElement);
        Assert.False(extraRes.Succeeded);
        Assert.Equal("hack", Assert.Single(extraRes.Errors).Field);

        // Too many decimals for scale 2
        using var scaleDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            commandId = Id(),
            id = "QI-1",
            itemCode = "ITEM-1",
            lotNo = "L1",
            inspector = "Mari",
            passThreshold = 80.123m,
        }));
        Assert.False(CommandReader.Read(contract, scaleDoc.RootElement).Succeeded);
    }

    [Fact]
    public async Task WPM9_WPM10_partner_record_read_and_list_query_support_company_isolation_filtering_search_and_sort()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = CreateQualityInspectionBundle(key);
        using var quality = new WasmPluginModule(bundle, trust);

        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), quality]);
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), quality);
        var companyA = TestContexts.Default;
        var companyB = TestContexts.Default with { Company = new CompanyId(Guid.NewGuid()) };

        Assert.True(kernel.Execute(companyA, CommandPlan.Of(
            CreateCmd(Id(), "QI-1", "STEEL-10", "LOT-1", "Mati", 80m),
            CompleteCmd(Id(), "QI-1", 95m),
            CreateCmd(Id(), "QI-2", "WOOD-20", "LOT-2", "Kati", 80m),
            CompleteCmd(Id(), "QI-2", 60m),
            CreateCmd(Id(), "QI-3", "STEEL-10", "LOT-3", "Mati", 80m),
            CompleteCmd(Id(), "QI-3", 88m))).Committed);
        Assert.True(kernel.Execute(companyB, CommandPlan.Of(
            CreateCmd(Id(), "QI-B", "OTHER-99", "LOT-B", "Jaan", 80m))).Committed);

        var scopeA = new ReadScope(companyA.Tenant, companyA.Company, kernel, kernel, new ExplainService(catalog, kernel));
        var ct = TestContext.Current.CancellationToken;

        // WPM9: Record read returns company A record, hides company B record
        var recordRead = catalog.RecordReads.Single(r => r.Entity == "quality-inspection");
        var snap = await recordRead.Read(scopeA, "QI-1", ct);
        Assert.NotNull(snap);
        Assert.Equal(2L, snap.Version);
        var values = Assert.IsType<JsonObject>(snap.Values);
        Assert.Equal("passed", values["status"]!.GetValue<string>());
        Assert.Null(await recordRead.Read(scopeA, "QI-B", ct));

        // WPM10: List query filters by status=passed, searches q="STEEL", sorts by -measuredScore
        var query = catalog.Queries.Single(q => q.Name == "acme.quality.inspection.list");
        var page = await query.Read(
            scopeA,
            new QueryRequest(new Dictionary<string, string>(StringComparer.Ordinal) { ["status"] = "passed" }, null, 50)
            {
                Search = "STEEL",
                Sort = QuerySort.Parse("-measuredScore"),
            },
            ct);

        var ids = page.Rows.Cast<JsonObject>().Select(r => r["id"]!.GetValue<string>()).ToArray();
        Assert.Equal(["QI-1", "QI-3"], ids);
    }

    [Fact]
    public async Task WPM11_WPM12_partner_record_migration_v1_to_v2_upcasts_on_read_and_invalid_chain_is_refused()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();

        // WPM12: Non-contiguous migration chain (schemaVersion 3, missing 2->3) refused at verify time
        var badMigrations = new[]
        {
            new PartnerRecordMigration(1, 2, [new PartnerRecordMigrationStep("add-field", "severity") { DefaultValue = JsonDocument.Parse("\"normal\"").RootElement.Clone() }]),
        };
        var invalidBundle = CreateQualityInspectionBundle(key, schemaVersion: 3, migrations: badMigrations);
        Assert.False(ExtensionPackageVerifier.Verify(invalidBundle, trust).Succeeded);

        // WPM11: Seed a v1 record directly (legacy field `lot`, missing `severity`), then mount v2 manifest!
        var v2Migrations = new[]
        {
            new PartnerRecordMigration(1, 2,
            [
                new PartnerRecordMigrationStep("rename-field", "lot") { NewName = "lotNo" },
                new PartnerRecordMigrationStep("add-field", "severity") { DefaultValue = JsonDocument.Parse("\"normal\"").RootElement.Clone() },
            ]),
        };
        var v2Bundle = CreateQualityInspectionBundle(
            key,
            schemaVersion: 2,
            migrations: v2Migrations,
            extraRecordFields: [new PartnerFieldDefinition("severity", "enum") { Options = ["low", "normal", "high"], Labels = L("Severity", "Tõsidus") }]);
        using var qualityV2 = new WasmPluginModule(v2Bundle, trust);
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), qualityV2]);
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), qualityV2);

        // Store a v1 record state (schemaVersion=1, legacy field "lot", no "severity") via a tiny seed module
        using var v1Data = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            id = "QI-OLD",
            itemCode = "PIPE-1",
            lot = "LEGACY-77",
            inspector = "Jüri",
            status = "draft",
            passThreshold = "80.00",
        }));
        var v1State = new PartnerRecordState("acme.quality.inspection", 1, v1Data.RootElement.Clone());
        var upcastDirect = catalog.PartnerRecordOf("acme.quality.inspection")!.Upcast(v1State);
        Assert.Equal(2, upcastDirect.SchemaVersion);
        Assert.Equal("LEGACY-77", upcastDirect.Data.GetProperty("lotNo").GetString());
        Assert.Equal("normal", upcastDirect.Data.GetProperty("severity").GetString());
        Assert.False(upcastDirect.Data.TryGetProperty("lot", out _));

        // Verify read-surface upcast & Wasm handler upcast over real stored v1 record!
        var seededKernel = new InMemoryKernel(new PluginTestDomainModule(), qualityV2);
        seededKernel.SeedRecord(StreamId.For("acme.quality.inspection", $"{TestContexts.Default.Company.Value:D}:QI-OLD"), v1State);

        // A foreign module attempting to write into a partner record category is refused (partner-owns-category).
        var foreignKernel = new InMemoryKernel(new PluginTestDomainModule(), qualityV2, new V1SeedModule(v1State));
        var foreignWrite = foreignKernel.Execute(TestContexts.Default, CommandPlan.Of(new SeedV1Record(Id(), $"{TestContexts.Default.Company.Value:D}:QI-FOREIGN")));
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(foreignWrite.Errors).Code);

        // Read surface sees upcast v2 fields
        var scope = new ReadScope(TestContexts.Default.Tenant, TestContexts.Default.Company, seededKernel, seededKernel, new ExplainService(catalog, seededKernel));
        var snap = await catalog.RecordReads.Single(r => r.Entity == "quality-inspection").Read(scope, "QI-OLD", TestContext.Current.CancellationToken);
        var snapObj = Assert.IsType<JsonObject>(snap!.Values);
        Assert.Equal("LEGACY-77", snapObj["lotNo"]!.GetValue<string>());
        Assert.Equal("normal", snapObj["severity"]!.GetValue<string>());

        // Wasm complete_inspection reads upcast v2 record and saves it at schemaVersion=2 preserving lotNo & severity!
        var completed = seededKernel.Execute(TestContexts.Default, CommandPlan.Of(CompleteCmd(Id(), "QI-OLD", 91m)));
        Assert.True(completed.Committed, string.Join("; ", completed.Errors.Select(e => e.Message)));
        var savedV2 = seededKernel.State<PartnerRecordState>(StreamId.For("acme.quality.inspection", $"{TestContexts.Default.Company.Value:D}:QI-OLD"));
        Assert.Equal(2, savedV2!.SchemaVersion);
        Assert.Equal("passed", savedV2.Data.GetProperty("status").GetString());
        Assert.Equal("LEGACY-77", savedV2.Data.GetProperty("lotNo").GetString());
        Assert.Equal("normal", savedV2.Data.GetProperty("severity").GetString());
    }

    [Fact]
    public void WPM13_WPM14_WPM15_partner_scopes_cross_plugin_hooks_and_extensions_install()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var qualityBundle = CreateQualityInspectionBundle(key);
        using var quality = new WasmPluginModule(qualityBundle, trust);

        // WPM13: Partner scope merges cleanly into ScopeCatalog
        var partnerScopes = quality.Manifest.Scopes
            .Select(s => new ScopeDefinition(s.Name, s.Description, s.Commands, s.Labels));
        var extendedScopes = ScopeCatalog.Default.WithScopes(partnerScopes);
        Assert.Equal("acme.quality.write", extendedScopes.ScopeFor("acme.quality.create-inspection"));
        Assert.Equal("acme.quality.write", extendedScopes.ScopeFor("acme.quality.complete-inspection"));
        Assert.Throws<ArgumentException>(() => extendedScopes.WithScopes(partnerScopes));

        // WPM14: A second Wasm plugin hooks the partner module's command (`acme.quality.create-inspection`)
        var lotGuardBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.lot-guard",
            PluginTestFixtures.QualityInspectionWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "acme.quality.create-inspection", "validate_lot_not_blocked")]);
        using var lotGuard = new WasmPluginModule(lotGuardBundle, trust);

        var kernel = new InMemoryKernel(new PluginTestDomainModule(), quality, lotGuard);
        var blocked = kernel.Execute(TestContexts.Default, CommandPlan.Of(CreateCmd(Id(), "QI-X", "STEEL-10", "BLOCKED-LOT", "Mati", 80m)));
        Assert.Equal("lot-guard.blocked", Assert.Single(blocked.Errors).Code);

        var allowed = kernel.Execute(TestContexts.Default, CommandPlan.Of(CreateCmd(Id(), "QI-OK", "STEEL-10", "GOOD-LOT", "Mati", 80m)));
        Assert.True(allowed.Committed);

        // WPM15: extensions.install verifies and installs the full partner module bundle (simulate == execute),
        // AND accepts installing a second extension hooking the partner module's command!
        var installKernel = new InMemoryKernel(new PluginTestDomainModule(), quality, new ExtensionsModule(trust));
        var installLotGuard = new InstallExtension(
            Id(),
            lotGuardBundle.ManifestJson,
            Convert.ToBase64String(lotGuardBundle.WasmBytes),
            lotGuardBundle.Signature.Value,
            lotGuardBundle.Signature.KeyId);
        Assert.True(installKernel.Execute(TestContexts.Default, CommandPlan.Of(installLotGuard)).Committed);

        var freshInstallKernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust));
        var installCmd = new InstallExtension(
            Id(),
            qualityBundle.ManifestJson,
            Convert.ToBase64String(qualityBundle.WasmBytes),
            qualityBundle.Signature.Value,
            qualityBundle.Signature.KeyId);
        var sim = freshInstallKernel.Simulate(TestContexts.Default, CommandPlan.Of(installCmd));
        Assert.True(sim.Succeeded, string.Join("; ", sim.Errors.Select(e => e.Message)));
        var exec = freshInstallKernel.Execute(TestContexts.Default, CommandPlan.Of(installCmd));
        Assert.True(exec.Committed);
    }

    [Fact]
    public async Task WPM16_security_policy_ranges_sort_wire_and_idempotency_hardening()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var qualityBundle = CreateQualityInspectionBundle(key);
        using var quality = new WasmPluginModule(qualityBundle, trust);
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), quality]);
        var kernel = new InMemoryKernel(catalog);

        // 1. Scope hijacking blocked in ScopeCatalog.WithScopes and ExtensionPackageVerifier
        Assert.Throws<ArgumentException>(() => ScopeCatalog.Default.WithScopes(
            [new ScopeDefinition("acme.evil.write", "Hijack", ["identity.assign-role"], L("Evil", "Kuri"))]));
        Assert.Throws<ArgumentException>(() => ScopeCatalog.Default.WithScopes(
            [new ScopeDefinition("acme.evil.write", "Hijack", ["approval.request"], L("Evil", "Kuri"))]));

        var badScopeManifest = quality.Manifest with
        {
            Scopes = [new PartnerScopeManifest("acme.quality.hijack", "Bad", ["identity.assign-role"]) { Labels = L("Bad", "Halb") }],
        };
        var badScopeBundle = ExtensionSigner.CreateSignedBundle(badScopeManifest, PluginTestFixtures.QualityInspectionWasm, key);
        Assert.False(ExtensionPackageVerifier.Verify(badScopeBundle, trust).Succeeded);

        // 2. Canonical idempotency retry (reordered JSON keys & 80.00 vs 80) + Wire contract names
        var cmdId = Id();
        using var docA = JsonDocument.Parse($$"""{"commandId":"{{cmdId:D}}","id":"QI-CANON","itemCode":"STEEL-1","lotNo":"LOT-1","inspector":"Mati","passThreshold":80.00}""");
        using var docB = JsonDocument.Parse($$"""{"passThreshold":80,"inspector":"Mati","lotNo":"LOT-1","itemCode":"STEEL-1","id":"QI-CANON","commandId":"{{cmdId:D}}"}""");
        var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PartnerCommand(cmdId, "acme.quality.create-inspection", docA.RootElement.Clone())));
        Assert.True(first.Committed);
        var wire = CommandResult.From(first, catalog, TestContexts.Default);
        Assert.Equal("acme.quality.create-inspection", wire.Steps[0].Command);
        Assert.Equal("acme.quality.inspection-created", wire.Steps[0].Events[0].Type);

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PartnerCommand(cmdId, "acme.quality.create-inspection", docB.RootElement.Clone())));
        Assert.True(retry.Duplicate);
        Assert.True(retry.Succeeded);

        // 3. record.restore-version refused on partner records
        var restore = kernel.Execute(
            TestContexts.Default,
            CommandPlan.Of(new RestoreRecordVersion(Id(), $"acme.quality.inspection/{TestContexts.Default.Company.Value:D}:QI-CANON", 1)));
        Assert.False(restore.Succeeded);
        Assert.Equal("partner-record-not-restorable", Assert.Single(restore.Errors).Rule);

        // 4. AmountRanges enforced on partner queries
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(CompleteCmd(Id(), "QI-CANON", 92m))).Committed);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(CreateCmd(Id(), "QI-LOW", "STEEL-1", "LOT-2", "Kati", 80m))).Committed);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(CompleteCmd(Id(), "QI-LOW", 60m))).Committed);

        var scope = new ReadScope(TestContexts.Default.Tenant, TestContexts.Default.Company, kernel, kernel, new ExplainService(catalog, kernel));
        var query = catalog.Queries.Single(q => q.Name == "acme.quality.inspection.list");
        var highScores = await query.Read(
            scope,
            new QueryRequest(new Dictionary<string, string>(StringComparer.Ordinal), null, 50)
            {
                AmountRanges = new Dictionary<string, QueryAmountRange>(StringComparer.Ordinal) { ["measuredScore"] = new(85m, 100m) },
            },
            TestContext.Current.CancellationToken);
        var highIds = highScores.Rows.Cast<JsonObject>().Select(r => r["id"]!.GetValue<string>()).ToArray();
        Assert.Equal(["QI-CANON"], highIds);

        // 5. ReadMetadata field shape matches web client expectations ("type", "required", enum objects)
        var contracts = ContractSet.Generate(catalog);
        var uiMeta = contracts.ToUiMetadata();
        var recMeta = uiMeta["records"]!.AsArray().Single(r => r!["entity"]!.GetValue<string>() == "quality-inspection")!.AsObject();
        var statusField = recMeta["fields"]!.AsArray().Single(f => f!["name"]!.GetValue<string>() == "status")!.AsObject();
        Assert.Equal("enum", statusField["type"]!.GetValue<string>());
        Assert.Equal("draft", statusField["options"]!.AsArray()[0]!["value"]!.GetValue<string>());
        var scoreField = recMeta["fields"]!.AsArray().Single(f => f!["name"]!.GetValue<string>() == "measuredScore")!.AsObject();
        Assert.Equal("decimal", scoreField["type"]!.GetValue<string>());

        // 6. SortValue handles extreme & negative decimals without overflow in strict mathematical order
        var numDef = new PartnerFieldDefinition("v", "number");
        var values = new[] { -1_000_000_000_000_000_000m, -1_500_000_000_000m, -10.5m, 0m, 10.5m, 1_000_000_000_000_000_000m };
        var keys = values.Select(v =>
        {
            using var d = JsonDocument.Parse(JsonSerializer.Serialize(new { v }));
            return PartnerRecordDefinition.SortValue(d.RootElement, numDef);
        }).ToArray();
        for (var i = 1; i < keys.Length; i++)
        {
            Assert.True(string.CompareOrdinal(keys[i - 1], keys[i]) < 0, $"Expected {values[i - 1]} < {values[i]}");
        }

        // 7. Policy rules match partner commands (AutoRunWithNotice commits cleanly with contract name in NoticeRaised)
        var recentCtx = TestContexts.Default with { SignedInAt = kernel.UtcNow };
        var policyUpdate = new UpdatePolicy(
            Id(),
            [new PolicyRule("r1", ActorKind.Person, "acme.quality.*", AutonomyLevel.AutoRunWithNotice)]);
        var policyRes = kernel.Execute(recentCtx, CommandPlan.Of(policyUpdate));
        Assert.True(policyRes.Committed, string.Join("; ", policyRes.Errors.Select(e => e.Message)));
        var withNotice = kernel.Execute(TestContexts.Default, CommandPlan.Of(CreateCmd(Id(), "QI-POL", "STEEL-1", "LOT-3", "Mati", 80m)));
        Assert.True(withNotice.Committed);
        Assert.Equal(AutonomyLevel.AutoRunWithNotice, withNotice.Policy?.Level);
        var noticeEv = Assert.Single(withNotice.Events.Select(e => e.Event).OfType<NoticeRaised>());
        Assert.Equal(["acme.quality.create-inspection"], noticeEv.Commands);

        // 8. RequiresReason enforced on partner commands and surfaced in OpenAPI/UI metadata
        var reasonManifest = quality.Manifest with
        {
            Commands = quality.Manifest.Commands.Select(c => c with { RequiresReason = true }).ToArray(),
        };
        var reasonBundle = ExtensionSigner.CreateSignedBundle(reasonManifest, PluginTestFixtures.QualityInspectionWasm, key);
        using var reasonMod = new WasmPluginModule(reasonBundle, trust);
        var reasonCatalog = ModuleCatalog.Build([new PluginTestDomainModule(), reasonMod]);
        var reasonContracts = ContractSet.Generate(reasonCatalog);
        Assert.True(reasonContracts.FindCommand("acme.quality.create-inspection")!.RequiresReason);
        var reasonKernel = new InMemoryKernel(reasonCatalog);
        var personNoReason = TestContexts.Default with { Actor = new Actor("person-1", ActorKind.Person), Provenance = null };
        var noReason = reasonKernel.Execute(personNoReason, CommandPlan.Of(CreateCmd(Id(), "QI-NR", "STEEL-1", "LOT-4", "Mati", 80m)));
        Assert.False(noReason.Succeeded);
        Assert.Equal(ReasonRules.MarkedRule, Assert.Single(noReason.Errors).Rule);
    }

    [ContractName("test-seed.v1-record")]
    private sealed record SeedV1Record(Guid CommandId, string Key) : Command(CommandId);

    private sealed class V1SeedModule(PartnerRecordState state) : IModule
    {
        public string Name => "test-seed";

        public void Register(IModuleBuilder builder) =>
            builder.Handle<SeedV1Record>((c, _) => Decision.Save(StreamId.For("acme.quality.inspection", c.Key), state));
    }
}
