using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Plugins;

namespace NewDay.PluginCli;

/// <summary>
/// Command-line interface for New Day ERP WebAssembly partners (#127, spec <c>docs/specs/partner-sdk.md</c>):
/// <c>keygen</c>, <c>pack</c>, <c>verify</c>, and <c>test</c> (local Wasmtime/Extism scenario runner).
/// </summary>
public static class PluginCliApp
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private static readonly HashSet<string> BooleanFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "merge-wasi",
        "allow-wasi",
        "force",
        "help",
    };

    /// <summary>Executes a CLI invocation and returns a POSIX-style exit code (0 = success, non-zero = failure).</summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="stdout">Standard output writer.</param>
    /// <param name="stderr">Standard error writer.</param>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp(stdout);
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        if (!TryParseOptions(args[1..], out var options, out var parseError))
        {
            return Fail(stderr, parseError!);
        }

        try
        {
            return command switch
            {
                "keygen" => RunKeygen(options, stdout, stderr),
                "pack" => RunPack(options, stdout, stderr),
                "verify" => RunVerify(options, stdout, stderr),
                "test" => RunTest(options, stdout, stderr),
                _ => Fail(stderr, $"Unknown command '{command}'. Run with --help for usage."),
            };
        }
#pragma warning disable CA1031 // CLI top-level boundary converts operational errors to exit code 1.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return Fail(stderr, ex.Message);
        }
    }

    private static int RunKeygen(Dictionary<string, string?> options, TextWriter stdout, TextWriter stderr)
    {
        if (!TryRequire(options, "key-id", out var keyId, stderr)
            || !TryRequire(options, "out", out var outDir, stderr))
        {
            return 1;
        }

        if (keyId.Contains('/') || keyId.Contains('\\') || keyId.Contains("..", StringComparison.Ordinal))
        {
            return Fail(stderr, $"Invalid key-id '{keyId}': must not contain path separators.");
        }

        var privatePath = Path.Combine(outDir, $"{keyId}.private.b64");
        var publicPath = Path.Combine(outDir, $"{keyId}.public.b64");
        var force = options.ContainsKey("force");
        if (!force && (File.Exists(privatePath) || File.Exists(publicPath)))
        {
            return Fail(stderr, $"Key files for '{keyId}' already exist in '{outDir}'. Pass --force to overwrite.");
        }

        Directory.CreateDirectory(outDir);
        var pair = ExtensionKeyPair.Generate(keyId);
        File.WriteAllText(privatePath, Convert.ToBase64String(pair.PrivateKey));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(privatePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.WriteAllText(publicPath, Convert.ToBase64String(pair.PublicKey));

        stdout.WriteLine($"Generated Ed25519 keypair '{keyId}':");
        stdout.WriteLine($"  private: {privatePath}");
        stdout.WriteLine($"  public:  {publicPath}");
        return 0;
    }

    private static int RunPack(Dictionary<string, string?> options, TextWriter stdout, TextWriter stderr)
    {
        if (!TryRequire(options, "manifest", out var manifestPath, stderr)
            || !TryRequire(options, "wasm", out var wasmPath, stderr)
            || !TryRequire(options, "key", out var keyPath, stderr)
            || !TryRequire(options, "out", out var outPath, stderr))
        {
            return 1;
        }

        var manifestRaw = File.ReadAllText(manifestPath);
        if (!ExtensionPackageManifest.TryParse(manifestRaw, out var manifest, out var parseErr) || manifest is null)
        {
            return Fail(stderr, $"Manifest error: {parseErr}");
        }

        var wasmBytes = File.ReadAllBytes(wasmPath);
        var mergeWasi = options.ContainsKey("merge-wasi");
        if (mergeWasi)
        {
            options.TryGetValue("wasm-merge", out var mergeExe);
            var merger = new BinaryenWasiMerger(mergeExe);
            wasmBytes = merger.Merge(wasmBytes);
        }

        var keyId = options.TryGetValue("key-id", out var explicitKeyId) && !string.IsNullOrWhiteSpace(explicitKeyId)
            ? explicitKeyId
            : manifest.Publisher?.KeyId ?? string.Empty;
        if (string.IsNullOrWhiteSpace(keyId))
        {
            return Fail(stderr, "Specify --key-id or set publisher.keyId in the manifest.");
        }

        var privateKeyBytes = Convert.FromBase64String(File.ReadAllText(keyPath).Trim());
        if (privateKeyBytes.Length != 32)
        {
            return Fail(stderr, $"Invalid Ed25519 private key length: expected 32 bytes, got {privateKeyBytes.Length}.");
        }

        var publicKeyBytes = DerivePublicKey(privateKeyBytes);
        var keyPair = new ExtensionKeyPair(keyId, publicKeyBytes, privateKeyBytes);

        var inspected = WasmBinaryInspector.TryInspect(wasmBytes, out var info, out var inspectErr);
        if (!inspected || info is null)
        {
            return Fail(stderr, $"WebAssembly binary is invalid: {inspectErr}");
        }

        var updatedManifest = manifest with
        {
            Publisher = new ExtensionPublisher(keyId, manifest.Publisher?.Name ?? keyId),
            Wasm = ExtensionSigner.DescribeLayer(wasmBytes, requiresWasi: !mergeWasi && info.ImportsWasi),
        };
        var bundle = ExtensionSigner.CreateSignedBundle(updatedManifest, wasmBytes, keyPair);

        // Verify the signed package before writing it so broken manifests/binaries fail fast at pack time.
        var verifyTrust = new ExtensionTrustStore().Add(keyId, publicKeyBytes);
        var verification = ExtensionPackageVerifier.Verify(bundle, verifyTrust, allowWasi: updatedManifest.Wasm.RequiresWasi);
        if (!verification.Succeeded)
        {
            stderr.WriteLine($"Package failed verification ({verification.Errors.Count} error(s)):");
            foreach (var err in verification.Errors)
            {
                stderr.WriteLine($"  [{err.Code}] {err.Message}");
            }

            return 1;
        }

        var portable = new PortableBundleDto(
            bundle.ManifestJson,
            Convert.ToBase64String(bundle.WasmBytes),
            bundle.Signature);
        var parentDir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        File.WriteAllText(outPath, JsonSerializer.Serialize(portable, JsonOptions));
        stdout.WriteLine($"Packed and signed '{updatedManifest.Id}@{updatedManifest.Version}' -> {outPath}");
        stdout.WriteLine($"  digest: {updatedManifest.Wasm.Digest}");
        stdout.WriteLine($"  size:   {updatedManifest.Wasm.Size} bytes (requiresWasi={updatedManifest.Wasm.RequiresWasi})");
        return 0;
    }

    private static int RunVerify(Dictionary<string, string?> options, TextWriter stdout, TextWriter stderr)
    {
        if (!TryRequire(options, "bundle", out var bundlePath, stderr)
            || !TryRequire(options, "public-key", out var pubKeyPath, stderr)
            || !TryRequire(options, "key-id", out var keyId, stderr))
        {
            return 1;
        }

        var portable = JsonSerializer.Deserialize<PortableBundleDto>(File.ReadAllText(bundlePath), JsonOptions);
        if (portable is null || string.IsNullOrWhiteSpace(portable.ManifestJson) || string.IsNullOrWhiteSpace(portable.WasmBase64) || portable.Signature is null)
        {
            return Fail(stderr, "Bundle JSON is malformed.");
        }

        var pubKey = Convert.FromBase64String(File.ReadAllText(pubKeyPath).Trim());
        var trustStore = new ExtensionTrustStore().Add(keyId, pubKey);
        var bundle = new ExtensionPackageBundle(
            portable.ManifestJson,
            Convert.FromBase64String(portable.WasmBase64),
            portable.Signature);

        var allowWasi = options.ContainsKey("allow-wasi");
        var result = ExtensionPackageVerifier.Verify(bundle, trustStore, allowWasi);
        if (!result.Succeeded || result.Package is null)
        {
            stderr.WriteLine($"Verification FAILED ({result.Errors.Count} error(s)):");
            foreach (var err in result.Errors)
            {
                stderr.WriteLine($"  [{err.Code}] {err.Message}");
            }

            return 1;
        }

        stdout.WriteLine($"Verification PASSED: {result.Package.Manifest.Id}@{result.Package.Manifest.Version}");
        stdout.WriteLine($"  hooks:    {result.Package.Manifest.Hooks.Count}");
        stdout.WriteLine($"  commands: {result.Package.Manifest.Commands.Count}");
        stdout.WriteLine($"  records:  {result.Package.Manifest.Records.Count}");
        stdout.WriteLine($"  wasi:     {(result.Package.WasmInfo.ImportsWasi ? "present" : "off")}");
        return 0;
    }

    private static int RunTest(Dictionary<string, string?> options, TextWriter stdout, TextWriter stderr)
    {
        if (!TryRequire(options, "wasm", out var wasmPath, stderr)
            || !TryRequire(options, "scenario", out var scenarioPath, stderr))
        {
            return 1;
        }

        var wasmBytes = File.ReadAllBytes(wasmPath);
        var scenario = JsonSerializer.Deserialize<ScenarioFileDto>(File.ReadAllText(scenarioPath), JsonOptions);
        if (scenario is null || scenario.Cases is null || scenario.Cases.Count == 0)
        {
            return Fail(stderr, "Scenario JSON must contain a non-empty 'cases' array.");
        }

        var readCategories = new HashSet<string>(scenario.ReadCategories ?? [], StringComparer.Ordinal);
        if (options.TryGetValue("read-categories", out var cliCats) && !string.IsNullOrWhiteSpace(cliCats))
        {
            foreach (var cat in cliCats.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                readCategories.Add(cat);
            }
        }

        var maxFuel = PluginLimits.Ceiling.Fuel;
        var fuel = maxFuel;
        if (scenario.Fuel is not null)
        {
            if (scenario.Fuel.Value <= 0 || scenario.Fuel.Value > maxFuel)
            {
                return Fail(stderr, $"Scenario 'fuel' must be between 1 and {maxFuel} (PluginLimits.Ceiling.Fuel), got {scenario.Fuel.Value}.");
            }

            fuel = scenario.Fuel.Value;
        }

        if (options.TryGetValue("fuel", out var cliFuel))
        {
            if (!long.TryParse(cliFuel, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedFuel)
                || parsedFuel <= 0
                || parsedFuel > maxFuel)
            {
                return Fail(stderr, $"Invalid --fuel '{cliFuel}': must be an integer between 1 and {maxFuel}.");
            }

            fuel = parsedFuel;
        }

        var limits = new PluginLimits(
            Fuel: fuel,
            MaxMemoryPages: PluginLimits.Ceiling.MaxMemoryPages,
            Timeout: PluginLimits.Ceiling.Timeout);
        using var host = new WasmPluginHost("cli.local-test", wasmBytes, readCategories, limits, withWasi: false);

        var failed = 0;
        foreach (var c in scenario.Cases)
        {
            var caseName = string.IsNullOrWhiteSpace(c.Name) ? c.Function : c.Name;
            var companyId = Guid.TryParse(c.CompanyId, out var cid) ? new CompanyId(cid) : new CompanyId(Guid.Parse("00000000-0000-0000-0000-0000000000c1"));
            var tenantId = new TenantId(Guid.Parse("00000000-0000-0000-0000-0000000000a1"));
            var cmdId = Guid.TryParse(c.CommandId, out var gid) ? gid : Guid.Parse("11111111-1111-1111-1111-111111111111");
            var determinism = !string.IsNullOrWhiteSpace(c.ClockIso)
                && DateTimeOffset.TryParse(c.ClockIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
                    ? WasmCallDeterminism.FromTimestamp(ts, cmdId, tenantId, companyId)
                    : new WasmCallDeterminism(WasmCallDeterminism.DefaultClockTimeNs, WasmCallDeterminism.DeriveSeed(cmdId, tenantId, companyId));

            var context = new CommandContext(tenantId, companyId, new Actor(c.ActorId ?? "local-dev", ActorKind.Person));
            var (reads, lookup) = BuildScenarioReads(context, readCategories, c.SeedStreams);
            var inputJson = c.Input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : c.Input.GetRawText();

            var res1 = host.Call(c.Function, inputJson, reads, lookup, determinism: determinism);
            var caseProblems = new List<string>();

            var expectSucceeded = c.ExpectSucceeded ?? true;
            if (res1.Succeeded != expectSucceeded)
            {
                caseProblems.Add($"expected Succeeded={expectSucceeded}, got {res1.Succeeded} (error={res1.Error?.Code}: {res1.Error?.Message})");
            }

            if (!string.IsNullOrWhiteSpace(c.ExpectErrorCode) && !string.Equals(res1.Error?.Code, c.ExpectErrorCode, StringComparison.Ordinal))
            {
                caseProblems.Add($"expected ErrorCode '{c.ExpectErrorCode}', got '{res1.Error?.Code}'");
            }

            foreach (var needle in c.ExpectOutputContains ?? [])
            {
                if (res1.Output is null || !res1.Output.Contains(needle, StringComparison.Ordinal))
                {
                    caseProblems.Add($"output did not contain expected substring '{needle}'; actual: {res1.Output}");
                }
            }

            if (c.ExpectReplayIdentical == true)
            {
                var res2 = host.Call(c.Function, inputJson, reads, lookup, determinism: determinism);
                if (res1.Succeeded != res2.Succeeded || !string.Equals(res1.Output, res2.Output, StringComparison.Ordinal) || !string.Equals(res1.Error?.Code, res2.Error?.Code, StringComparison.Ordinal))
                {
                    caseProblems.Add("replay produced different output or status");
                }
            }

            if (caseProblems.Count == 0)
            {
                stdout.WriteLine($"  PASS  {caseName} ({res1.Elapsed.TotalMilliseconds:F1} ms)");
            }
            else
            {
                failed++;
                stderr.WriteLine($"  FAIL  {caseName}: {string.Join("; ", caseProblems)}");
            }
        }

        stdout.WriteLine($"Scenario summary: {scenario.Cases.Count - failed}/{scenario.Cases.Count} passed.");
        return failed == 0 ? 0 : 1;
    }

    private static (IReadContext Reads, ICatalogTypeLookup Lookup) BuildScenarioReads(
        CommandContext context,
        IReadOnlyCollection<string> readCategories,
        IReadOnlyDictionary<string, JsonElement>? seedStreams)
    {
        var streams = new Dictionary<StreamId, (long Version, JsonNode State)>();
        var versions = new Dictionary<(StreamId Stream, long Version), JsonNode>();
        var categories = new HashSet<string>(readCategories, StringComparer.Ordinal);

        foreach (var (rawKey, payload) in seedStreams ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal))
        {
            var atIndex = rawKey.LastIndexOf('@');
            long? pinnedVersion = null;
            var streamKey = rawKey;
            if (atIndex > 0 && long.TryParse(rawKey[(atIndex + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVer))
            {
                pinnedVersion = parsedVer;
                streamKey = rawKey[..atIndex];
            }

            var stream = StreamId.Parse(streamKey);
            categories.Add(stream.Category);

            var (version, node) = DecodeSeededState(stream.Category, payload);
            if (pinnedVersion is not null)
            {
                versions[(stream, pinnedVersion.Value)] = node;
            }
            else
            {
                streams[stream] = (version, node);
                versions[(stream, version)] = node;
            }
        }

        return (new LocalReadContext(context, streams, versions), new LocalCatalogLookup(categories));
    }

    private static (long Version, JsonNode Node) DecodeSeededState(string category, JsonElement payload)
    {
        if (payload.ValueKind == JsonValueKind.Object)
        {
            var propNames = payload.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

            // Core / raw state wrapper: { "version": N, "state": { ... } }
            if (propNames.Contains("state")
                && propNames.All(n => n is "version" or "state")
                && payload.TryGetProperty("state", out var stateEl))
            {
                var version = payload.TryGetProperty("version", out var vEl) && vEl.TryGetInt64(out var v) ? v : 1L;
                var node = JsonNode.Parse(stateEl.GetRawText()) ?? new JsonObject();
                return (version, node);
            }

            // Partner record convenience wrapper: { "version": N, "data": { ... } } -> PartnerRecordState JSON shape
            if (propNames.Contains("data")
                && propNames.All(n => n is "version" or "schemaVersion" or "data")
                && payload.TryGetProperty("data", out var dataEl))
            {
                var version = payload.TryGetProperty("version", out var vEl) && vEl.TryGetInt64(out var v) ? v : 1L;
                var schemaVer = payload.TryGetProperty("schemaVersion", out var svEl) && svEl.TryGetInt32(out var sv) ? sv : 1;
                var wrapped = new PartnerRecordState(category, schemaVer, dataEl.Clone());
                var node = JsonSerializer.SerializeToNode(wrapped, PluginJson.Options) ?? new JsonObject();
                return (version, node);
            }
        }

        // Plain raw JSON state (e.g., core record state directly)
        var rawNode = JsonNode.Parse(payload.GetRawText()) ?? new JsonObject();
        return (1L, rawNode);
    }

    private static byte[] DerivePublicKey(byte[] privateKeyBytes)
    {
        var priv = new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(privateKeyBytes, 0);
        return priv.GeneratePublicKey().GetEncoded();
    }

    private static bool TryParseOptions(string[] args, out Dictionary<string, string?> options, out string? error)
    {
        options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        error = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Unexpected positional argument '{arg}'. Options must start with '--'.";
                return false;
            }

            var body = arg[2..];
            var eq = body.IndexOf('=');
            if (eq >= 0)
            {
                var name = body[..eq];
                var value = body[(eq + 1)..];
                if (string.IsNullOrWhiteSpace(name))
                {
                    error = $"Malformed option '{arg}'.";
                    return false;
                }

                options[name] = value;
                continue;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                error = $"Malformed option '{arg}'.";
                return false;
            }

            if (BooleanFlags.Contains(body))
            {
                options[body] = null;
                continue;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Option '--{body}' requires a value.";
                return false;
            }

            options[body] = args[++i];
        }

        return true;
    }

    private static bool TryRequire(Dictionary<string, string?> options, string name, out string value, TextWriter stderr)
    {
        if (options.TryGetValue(name, out var found) && !string.IsNullOrWhiteSpace(found))
        {
            value = found;
            return true;
        }

        value = string.Empty;
        stderr.WriteLine($"Missing required option --{name}.");
        return false;
    }

    private static int Fail(TextWriter stderr, string message)
    {
        stderr.WriteLine(message);
        return 1;
    }

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine("newday-plugin — New Day ERP Partner Plugin CLI (#127)");
        stdout.WriteLine();
        stdout.WriteLine("Commands:");
        stdout.WriteLine("  keygen  --key-id <id> --out <dir> [--force]");
        stdout.WriteLine("  pack    --manifest <file> --wasm <file> --key <priv.b64> --out <bundle.json> [--key-id <id>] [--merge-wasi]");
        stdout.WriteLine("  verify  --bundle <bundle.json> --public-key <pub.b64> --key-id <id> [--allow-wasi]");
        stdout.WriteLine($"  test    --wasm <file> --scenario <scenario.json> [--read-categories cat1,cat2] [--fuel 1..{PluginLimits.Ceiling.Fuel}]");
    }

    private sealed record PortableBundleDto(string ManifestJson, string WasmBase64, ExtensionSignature Signature);

    private sealed record ScenarioFileDto(
        IReadOnlyList<string>? ReadCategories,
        long? Fuel,
        IReadOnlyList<ScenarioCaseDto>? Cases);

    private sealed record ScenarioCaseDto(
        string? Name,
        string Function,
        JsonElement Input,
        string? CompanyId = null,
        string? ActorId = null,
        string? CommandId = null,
        string? ClockIso = null,
        Dictionary<string, JsonElement>? SeedStreams = null,
        bool? ExpectSucceeded = null,
        string? ExpectErrorCode = null,
        IReadOnlyList<string>? ExpectOutputContains = null,
        bool? ExpectReplayIdentical = null);

    private sealed class LocalReadContext(
        CommandContext context,
        Dictionary<StreamId, (long Version, JsonNode State)> streams,
        Dictionary<(StreamId Stream, long Version), JsonNode> versions) : IReadContext
    {
        public CommandContext Context { get; } = context;

        public TState? Get<TState>(StreamId stream)
            where TState : class =>
            streams.TryGetValue(stream, out var entry) ? entry.State as TState : null;

        public (TState? State, long Version) GetWithVersion<TState>(StreamId stream)
            where TState : class =>
            streams.TryGetValue(stream, out var entry) ? (entry.State as TState, entry.Version) : (null, 0);

        public TState? GetVersion<TState>(StreamId stream, long version)
            where TState : class =>
            versions.TryGetValue((stream, version), out var node) ? node as TState : null;

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> read)
            where TState : class => read(Get<TState>(stream));

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) =>
            throw new MissingProviderException(slot.Name);
    }

    private sealed class LocalCatalogLookup(HashSet<string> categories) : ICatalogTypeLookup
    {
        public Type? CommandType(string contractName) => null;

        public Type? EventType(string contractName) => null;

        public Type? StateType(string category) => categories.Contains(category) ? typeof(JsonNode) : null;

        public bool IsRecord(string category) => categories.Contains(category);

        public (SlotMode Mode, Type RequestType, Type ResultType)? SlotTypes(string slotName) => null;

        public bool HasExclusiveProvider(string slotName) => false;

        public bool HasDefaulterFieldClaim(string commandName, string field) => false;

        public SlotDescription? DescribeSlot(string name) => null;

        public PartnerRecordDefinition? PartnerRecordOf(string category) => null;

        public bool IsPartnerCommand(string commandName) => false;

        public bool IsPartnerEvent(string eventName) => false;
    }
}
