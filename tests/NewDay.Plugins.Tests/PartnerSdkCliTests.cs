using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.PluginCli;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec <c>docs/specs/partner-sdk.md</c> PSDK1–PSDK7 (#127): end-to-end verification of the partner CLI
/// (<c>keygen</c>, <c>pack</c>, <c>verify</c>, <c>test</c>), local scenario runner (including replay determinism),
/// and installing a packed &amp; signed bundle through <c>extensions.install</c>.
/// </summary>
public sealed class PartnerSdkCliTests
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public void PSDK4_PSDK5_PSDK7_end_to_end_keygen_pack_verify_test_and_install_rust_partner_module()
    {
        var workDir = Path.Combine(Path.GetTempPath(), "newday-sdk-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var keysDir = Path.Combine(workDir, "keys");
            var manifestPath = Path.Combine(workDir, "manifest.json");
            var bundlePath = Path.Combine(workDir, "quality.bundle.json");
            var scenarioPath = Path.Combine(workDir, "scenario.json");
            var wasmPath = PluginTestFixtures.WasmPath("quality_inspection.wasm");

            // 1. keygen
            var (kgCode, kgOut, kgErr) = RunCli("keygen", "--key-id", "acme-2026", "--out", keysDir);
            Assert.Equal(0, kgCode);
            Assert.Equal("", kgErr);
            Assert.Contains("acme-2026", kgOut, StringComparison.Ordinal);

            var privKeyPath = Path.Combine(keysDir, "acme-2026.private.b64");
            var pubKeyPath = Path.Combine(keysDir, "acme-2026.public.b64");
            Assert.True(File.Exists(privKeyPath));
            Assert.True(File.Exists(pubKeyPath));

            // 2. pack (updates digest/size and signs canonical manifest)
            File.WriteAllText(manifestPath, """
            {
              "schemaVersion": 1,
              "id": "acme.quality",
              "version": "1.0.0",
              "abiVersion": "1",
              "title": { "en": "Quality inspection", "et": "Kvaliteedikontroll" },
              "description": { "en": "Partner quality module.", "et": "Partneri kvaliteedimoodul." },
              "publisher": { "keyId": "placeholder", "name": "Acme Quality" },
              "wasm": { "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000", "size": 1, "requiresWasi": false },
              "permissions": { "readCategories": [] },
              "hooks": [],
              "records": [
                {
                  "category": "acme.quality.inspection",
                  "entity": "quality-inspection",
                  "labels": { "en": "Quality inspection", "et": "Kvaliteedikontroll" },
                  "titleField": "itemCode",
                  "statusField": "status",
                  "fields": [
                    { "name": "id", "kind": "text", "labels": { "en": "ID", "et": "ID" } },
                    { "name": "itemCode", "kind": "text", "labels": { "en": "Item", "et": "Kaup" } },
                    { "name": "lotNo", "kind": "text", "labels": { "en": "Lot", "et": "Partii" } },
                    { "name": "inspector", "kind": "text", "labels": { "en": "Inspector", "et": "Kontrolör" } },
                    { "name": "status", "kind": "enum", "options": ["draft", "passed", "failed"], "labels": { "en": "Status", "et": "Staatus" } },
                    { "name": "passThreshold", "kind": "number", "scale": 2, "labels": { "en": "Threshold", "et": "Lävend" } }
                  ]
                }
              ],
              "commands": [
                {
                  "name": "acme.quality.create-inspection",
                  "function": "create_inspection",
                  "labels": { "en": "Create inspection", "et": "Loo kontroll" },
                  "fields": [
                    { "name": "id", "kind": "text" },
                    { "name": "itemCode", "kind": "text" },
                    { "name": "lotNo", "kind": "text" },
                    { "name": "inspector", "kind": "text" },
                    { "name": "passThreshold", "kind": "number", "scale": 2 }
                  ]
                }
              ],
              "events": [
                {
                  "name": "acme.quality.inspection-created",
                  "schemaVersion": 1,
                  "labels": { "en": "Inspection created", "et": "Kontroll loodud" },
                  "fields": [{ "name": "id", "kind": "text" }]
                }
              ]
            }
            """);

            var (pkCode, pkOut, pkErr) = RunCli(
                "pack",
                "--manifest", manifestPath,
                "--wasm", wasmPath,
                "--key", privKeyPath,
                "--key-id", "acme-2026",
                "--out", bundlePath);
            Assert.Equal(0, pkCode);
            Assert.Equal("", pkErr);
            Assert.Contains("acme.quality@1.0.0", pkOut, StringComparison.Ordinal);

            // 3. verify offline
            var (vfCode, vfOut, vfErr) = RunCli(
                "verify",
                "--bundle", bundlePath,
                "--public-key", pubKeyPath,
                "--key-id", "acme-2026");
            Assert.Equal(0, vfCode);
            Assert.Equal("", vfErr);
            Assert.Contains("Verification PASSED", vfOut, StringComparison.Ordinal);

            // 4. test local Wasm scenarios (create + duplicate check with seeded stream + replay determinism)
            File.WriteAllText(scenarioPath, """
            {
              "readCategories": ["acme.quality.inspection"],
              "cases": [
                {
                  "name": "Creates new draft inspection",
                  "function": "create_inspection",
                  "companyId": "00000000-0000-0000-0000-0000000000c1",
                  "input": {
                    "command": "acme.quality.create-inspection",
                    "input": { "id": "QI-CLI-1", "itemCode": "STEEL-10", "lotNo": "LOT-1", "inspector": "Mati", "passThreshold": "80.00" }
                  },
                  "expectSucceeded": true,
                  "expectOutputContains": ["\"status\":\"draft\"", "acme.quality.inspection-created"],
                  "expectReplayIdentical": true
                },
                {
                  "name": "Refuses duplicate inspection when seeded",
                  "function": "create_inspection",
                  "companyId": "00000000-0000-0000-0000-0000000000c1",
                  "seedStreams": {
                    "acme.quality.inspection/00000000-0000-0000-0000-0000000000c1:QI-DUP": {
                      "version": 1,
                      "data": { "id": "QI-DUP", "status": "draft" }
                    }
                  },
                  "input": {
                    "command": "acme.quality.create-inspection",
                    "input": { "id": "QI-DUP", "itemCode": "STEEL-10", "lotNo": "LOT-1", "inspector": "Mati", "passThreshold": "80.00" }
                  },
                  "expectSucceeded": true,
                  "expectOutputContains": ["quality.already-exists"],
                  "expectReplayIdentical": true
                }
              ]
            }
            """);

            var (tCode, tOut, tErr) = RunCli("test", "--wasm", wasmPath, "--scenario", scenarioPath);
            Assert.Equal(0, tCode);
            Assert.Equal("", tErr);
            Assert.Contains("2/2 passed", tOut, StringComparison.Ordinal);

            // 5. Install the packed bundle through extensions.install into New Day ERP
            using var bundleDoc = JsonDocument.Parse(File.ReadAllText(bundlePath));
            var root = bundleDoc.RootElement;
            var pubKeyBytes = Convert.FromBase64String(File.ReadAllText(pubKeyPath).Trim());
            var trustStore = new ExtensionTrustStore().Add("acme-2026", pubKeyBytes);

            var kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trustStore));
            var installCmd = new InstallExtension(
                Id(),
                root.GetProperty("manifestJson").GetString()!,
                root.GetProperty("wasmBase64").GetString()!,
                root.GetProperty("signature").GetProperty("value").GetString()!,
                root.GetProperty("signature").GetProperty("keyId").GetString()!);

            var sim = kernel.Simulate(TestContexts.Default, CommandPlan.Of(installCmd));
            Assert.True(sim.Succeeded, string.Join("; ", sim.Errors.Select(e => e.Message)));
            var exec = kernel.Execute(TestContexts.Default, CommandPlan.Of(installCmd));
            Assert.True(exec.Committed, string.Join("; ", exec.Errors.Select(e => e.Message)));
        }
        finally
        {
            Directory.Delete(workDir, recursive: true);
        }
    }

    [Fact]
    public void PSDK5_cli_test_runner_verifies_js_validator_with_command_supplied_clock_core_streams_and_replay()
    {
        var workDir = Path.Combine(Path.GetTempPath(), "newday-sdk-js-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var scenarioPath = Path.Combine(workDir, "js-scenario.json");
            File.WriteAllText(scenarioPath, """
            {
              "readCategories": ["toy.account"],
              "fuel": 200000000,
              "cases": [
                {
                  "name": "Deterministic JS clock and PRNG",
                  "function": "probe_determinism",
                  "clockIso": "2026-06-15T10:30:00Z",
                  "commandId": "11111111-2222-3333-4444-555555555555",
                  "input": {},
                  "expectSucceeded": true,
                  "expectOutputContains": ["2026-06-15T10:30:00.000Z"],
                  "expectReplayIdentical": true
                },
                {
                  "name": "Reads raw core stream state without PartnerRecordState wrapping",
                  "function": "validate_deposit",
                  "seedStreams": {
                    "toy.account/A-FROZEN": {
                      "version": 2,
                      "state": { "balance": "100.00", "frozen": true }
                    }
                  },
                  "input": {
                    "command": "toy.deposit",
                    "input": { "accountNo": "A-FROZEN", "amount": "50.00" }
                  },
                  "expectSucceeded": true,
                  "expectOutputContains": ["\"valid\":false", "js-guard.account-frozen"],
                  "expectReplayIdentical": true
                }
              ]
            }
            """);

            var (code, stdout, stderr) = RunCli(
                "test",
                $"--wasm={PluginTestFixtures.WasmPath("js_validator_shimmed.wasm")}",
                $"--scenario={scenarioPath}");
            Assert.True(code == 0, stderr);
            Assert.Equal("", stderr);
            Assert.Contains("2/2 passed", stdout, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(workDir, recursive: true);
        }
    }

    [Fact]
    public void PSDK4_PSDK5_cli_enforces_key_hygiene_package_verification_and_fuel_limits()
    {
        var workDir = Path.Combine(Path.GetTempPath(), "newday-sdk-err-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var keysDir = Path.Combine(workDir, "keys");
            var (kg1, _, _) = RunCli("keygen", "--key-id", "k1", "--out", keysDir);
            Assert.Equal(0, kg1);

            // Refuses silent overwrite without --force
            var (kg2, _, kg2Err) = RunCli("keygen", "--key-id", "k1", "--out", keysDir);
            Assert.Equal(1, kg2);
            Assert.Contains("--force", kg2Err, StringComparison.Ordinal);

            // Overwrites when --force is explicitly passed
            var (kg3, _, _) = RunCli("keygen", "--key-id", "k1", "--out", keysDir, "--force");
            Assert.Equal(0, kg3);

            // Rejects unexpected positional arguments
            var (posCode, _, posErr) = RunCli("keygen", "--key-id", "k2", "--out", keysDir, "stray-arg");
            Assert.Equal(1, posCode);
            Assert.Contains("Unexpected positional", posErr, StringComparison.Ordinal);

            // Rejects invalid private key length (64 bytes instead of 32)
            var badKeyPath = Path.Combine(workDir, "bad.private.b64");
            File.WriteAllText(badKeyPath, Convert.ToBase64String(new byte[64]));
            var manifestPath = Path.Combine(workDir, "manifest.json");
            File.WriteAllText(manifestPath, """
            {
              "schemaVersion": 1,
              "id": "acme.broken",
              "version": "1.0.0",
              "abiVersion": "1",
              "title": { "en": "Broken" },
              "description": { "en": "Broken" },
              "publisher": { "keyId": "k1", "name": "Acme" },
              "wasm": { "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000", "size": 1, "requiresWasi": false },
              "permissions": { "readCategories": [] },
              "hooks": [{ "kind": "validator", "target": "toy.deposit", "function": "does_not_exist_in_wasm" }]
            }
            """);

            var badOut = Path.Combine(workDir, "bad.bundle.json");
            var (badKeyCode, _, badKeyErr) = RunCli(
                "pack",
                "--manifest", manifestPath,
                "--wasm", PluginTestFixtures.WasmPath("quality_inspection.wasm"),
                "--key", badKeyPath,
                "--key-id", "k1",
                "--out", badOut);
            Assert.Equal(1, badKeyCode);
            Assert.Contains("32 bytes", badKeyErr, StringComparison.Ordinal);
            Assert.False(File.Exists(badOut));

            // Pack fails fast when manifest declares an export missing from the Wasm binary
            var (missCode, _, missErr) = RunCli(
                "pack",
                "--manifest", manifestPath,
                "--wasm", PluginTestFixtures.WasmPath("quality_inspection.wasm"),
                "--key", Path.Combine(keysDir, "k1.private.b64"),
                "--key-id", "k1",
                "--out", badOut);
            Assert.Equal(1, missCode);
            Assert.Contains("does_not_exist_in_wasm", missErr, StringComparison.Ordinal);
            Assert.False(File.Exists(badOut));

            // Rejects invalid --fuel values and values above PluginLimits.Ceiling.Fuel
            var scenarioPath = Path.Combine(workDir, "s.json");
            File.WriteAllText(scenarioPath, """
            {
              "cases": [{ "function": "probe_determinism", "input": {} }]
            }
            """);
            foreach (var badFuel in new[] { "abc", "0", "-5", "500000000" })
            {
                var (fCode, _, fErr) = RunCli(
                    "test",
                    "--wasm", PluginTestFixtures.WasmPath("js_validator_shimmed.wasm"),
                    "--scenario", scenarioPath,
                    "--fuel", badFuel);
                Assert.Equal(1, fCode);
                Assert.Contains("--fuel", fErr, StringComparison.Ordinal);
            }

            // Tampered bundle & wrong key-id fail offline verify
            var validManifest = Path.Combine(workDir, "valid-manifest.json");
            File.WriteAllText(validManifest, """
            {
              "schemaVersion": 1,
              "id": "acme.ok",
              "version": "1.0.0",
              "abiVersion": "1",
              "title": { "en": "Ok" },
              "description": { "en": "Ok" },
              "publisher": { "keyId": "k1", "name": "Acme" },
              "wasm": { "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000", "size": 1, "requiresWasi": false },
              "permissions": { "readCategories": [] },
              "hooks": []
            }
            """);
            var okOut = Path.Combine(workDir, "ok.bundle.json");
            var (pkOk, _, pkOkErr) = RunCli(
                "pack",
                "--manifest", validManifest,
                "--wasm", PluginTestFixtures.WasmPath("quality_inspection.wasm"),
                "--key", Path.Combine(keysDir, "k1.private.b64"),
                "--key-id", "k1",
                "--out", okOut);
            Assert.True(pkOk == 0, pkOkErr);

            // Wrong key-id fails verify
            var (wrongKeyCode, _, _) = RunCli(
                "verify",
                "--bundle", okOut,
                "--public-key", Path.Combine(keysDir, "k1.public.b64"),
                "--key-id", "wrong-key");
            Assert.Equal(1, wrongKeyCode);

            // Tampered manifest fails verify
            var tampered = File.ReadAllText(okOut).Replace("acme.ok", "acme.tampered", StringComparison.Ordinal);
            var tamperedPath = Path.Combine(workDir, "tampered.bundle.json");
            File.WriteAllText(tamperedPath, tampered);
            var (tamperCode, _, _) = RunCli(
                "verify",
                "--bundle", tamperedPath,
                "--public-key", Path.Combine(keysDir, "k1.public.b64"),
                "--key-id", "k1");
            Assert.Equal(1, tamperCode);
        }
        finally
        {
            Directory.Delete(workDir, recursive: true);
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = PluginCliApp.Run(args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }
}
