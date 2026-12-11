using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>
/// Mounts a verified, signed WebAssembly extension package into <see cref="ModuleCatalog"/> as an ordinary
/// <see cref="IModule"/> (spec <c>docs/specs/wasm-plugin-host.md</c>, design rule 6).
/// Every hook runs through <see cref="WasmPluginHost"/> on a fresh instance per call, with host reads recorded into
/// the command's <see cref="IReadContext"/>.
/// </summary>
public sealed partial class WasmPluginModule : IModule, IDisposable
{
    private readonly VerifiedExtensionPackage _package;
    private readonly WasmPluginHost _host;
    private ICatalogTypeLookup? _catalog;

    /// <summary>Verifies <paramref name="bundle"/> against <paramref name="trustStore"/> and compiles the Wasm host.</summary>
    /// <param name="bundle">The signed extension package bundle.</param>
    /// <param name="trustStore">Trusted publisher signing keys.</param>
    /// <param name="limitsOverride">Optional host-enforced limits override (for testing tight fuel/memory/timeout bounds).</param>
    /// <param name="allowWasi">False in Release 1; true only for deterministic-WASI-shimmed packages (#179).</param>
    /// <exception cref="InvalidOperationException">Verification failed.</exception>
    public WasmPluginModule(
        ExtensionPackageBundle bundle,
        ExtensionTrustStore trustStore,
        PluginLimits? limitsOverride = null,
        bool allowWasi = false)
    {
        var verification = ExtensionPackageVerifier.Verify(bundle, trustStore, allowWasi);
        if (!verification.Succeeded || verification.Package is null)
        {
            var summary = string.Join("; ", verification.Errors.Select(e => $"{e.Code}: {e.Message}"));
            throw new InvalidOperationException($"Extension package verification failed: {summary}");
        }

        _package = verification.Package;
        var limits = limitsOverride ?? PluginLimits.Clamp(_package.Manifest.Limits);
        var readCategories = (_package.Manifest.Permissions?.ReadCategories ?? [])
            .Concat((_package.Manifest.Records ?? []).Select(r => r.Category))
            .Distinct(StringComparer.Ordinal);
        _host = new WasmPluginHost(
            _package.Manifest.Id,
            _package.WasmBytes,
            readCategories,
            limits,
            allowWasi);
    }

    /// <inheritdoc />
    public string Name => _package.Manifest.Id;

    /// <summary>The verified manifest of this plugin.</summary>
    public ExtensionPackageManifest Manifest => _package.Manifest;

    /// <summary>The underlying compiled host (for direct inspection or diagnostics).</summary>
    public WasmPluginHost Host => _host;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(new ModuleAbout(
            _package.Manifest.Version,
            _package.Manifest.Title,
            _package.Manifest.Description ?? _package.Manifest.Title));

        builder.OnCatalogBuilt(lookup => _catalog = lookup);
        RegisterPartnerObjects(builder);

        foreach (var hook in _package.Manifest.Hooks)
        {
            switch (hook.Kind)
            {
                case ExtensionHookKind.Validator:
                    builder.ValidateByName(hook.Target, (cmd, reads) => RunValidator(hook, cmd, reads), hook.ValidatorMode);
                    break;

                case ExtensionHookKind.Defaulter:
                    builder.DefaultByName(hook.Target, (cmd, reads) => RunDefaulter(hook, cmd, reads), hook.Fields);
                    break;

                case ExtensionHookKind.Contributor:
                    builder.ContributeByName(hook.Target, (cmd, decision, reads) => RunContributor(hook, cmd, decision, reads));
                    break;

                case ExtensionHookKind.Provider:
                    builder.ProvideByName(hook.Target, hook.SlotMode, (req, prev, reads) => RunProvider(hook, req, prev, reads));
                    break;

                case ExtensionHookKind.RuleProvider:
                    var definition = new RuleProviderDefinition(
                        hook.ProviderName!,
                        hook.Title ?? _package.Manifest.Title,
                        hook.Description ?? _package.Manifest.Description ?? _package.Manifest.Title);
                    builder.RuleByName(hook.Target, definition, (req, prev, reads) => RunProvider(hook, req, prev, reads));
                    break;

                case ExtensionHookKind.SyncReactor:
                    builder.ReactByName(hook.Target, (ev, reads) => RunSyncReactor(hook, ev, reads));
                    break;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _host.Dispose();

    private List<TypedError> RunValidator(ExtensionHookDeclaration hook, Command command, IReadContext reads)
    {
        var payload = command is PartnerCommand pc ? pc.Payload : PluginJson.SerializeToElement(command);
        var input = PluginJson.Serialize(new ValidatorInput(hook.Target, payload));
        var call = _host.Call(hook.Function, input, reads, _catalog, determinism: WasmCallDeterminism.FromCommand(reads.Context, command));
        if (!call.Succeeded)
        {
            return [call.Error!];
        }

        try
        {
            var result = JsonSerializer.Deserialize<ValidationResponseDto>(call.Output!, PluginJson.Options);
            if (result is null || result.Errors is null || result.Valid != (result.Errors.Count == 0))
            {
                return [InvalidOutput(hook.Function, "Validation output must have consistent 'valid' and 'errors' fields.")];
            }

            var errors = new List<TypedError>(result.Errors.Count);
            foreach (var item in result.Errors)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.Code) || string.IsNullOrWhiteSpace(item.Message))
                {
                    return [InvalidOutput(hook.Function, "Every validation error requires non-empty 'code' and 'message'.")];
                }

                errors.Add(ToTypedError(item));
            }

            return errors;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            return [InvalidOutput(hook.Function, ex.Message)];
        }
    }

    private Command RunDefaulter(ExtensionHookDeclaration hook, Command command, IReadContext reads)
    {
        var inputElement = command is PartnerCommand partnerIn
            ? NumbersAsStrings(partnerIn.Payload)
            : PluginJson.SerializeToElement(command);
        var input = PluginJson.Serialize(new DefaulterInput(hook.Target, inputElement));
        var call = _host.Call(hook.Function, input, reads, _catalog, determinism: WasmCallDeterminism.FromCommand(reads.Context, command));
        if (!call.Succeeded)
        {
            throw new HookRefusedException(call.Error!);
        }

        try
        {
            var node = JsonNode.Parse(call.Output!);
            if (node is not JsonObject outputObj)
            {
                throw new HookRefusedException(InvalidOutput(hook.Function, "Defaulter output must be a JSON object."));
            }

            // Accept either { "command": { ... } } or { "patch": { ... } } or the command object directly.
            JsonObject merged;
            if (outputObj["patch"] is JsonObject patch)
            {
                var baseJson = command is PartnerCommand pc ? pc.Payload.GetRawText() : PluginJson.Serialize(command);
                var baseNode = JsonNode.Parse(baseJson)!.AsObject();
                foreach (var (k, v) in patch)
                {
                    baseNode[k] = v?.DeepClone();
                }

                merged = baseNode;
            }
            else if (outputObj["command"] is JsonObject explicitCommand)
            {
                merged = explicitCommand;
            }
            else
            {
                merged = outputObj;
            }

            if (command is PartnerCommand partnerCmd)
            {
                if (merged["commandId"] is JsonValue idVal
                    && idVal.TryGetValue<string>(out var idText)
                    && Guid.TryParse(idText, out var parsedId)
                    && parsedId != partnerCmd.CommandId)
                {
                    throw new HookRefusedException(InvalidOutput(hook.Function, "Defaulter attempted to change CommandId."));
                }

                merged["commandId"] = partnerCmd.CommandId.ToString("D");
                using var doc = JsonDocument.Parse(merged.ToJsonString());
                return new PartnerCommand(partnerCmd.CommandId, partnerCmd.ContractName, doc.RootElement.Clone());
            }

            var updated = merged.Deserialize(command.GetType(), PluginJson.Options) as Command;
            if (updated is null || updated.GetType() != command.GetType())
            {
                throw new HookRefusedException(InvalidOutput(hook.Function, "Defaulter did not return a valid command of the target type."));
            }

            if (updated.CommandId != command.CommandId)
            {
                throw new HookRefusedException(InvalidOutput(hook.Function, "Defaulter attempted to change CommandId."));
            }

            return updated;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            throw new HookRefusedException(InvalidOutput(hook.Function, ex.Message));
        }
    }

    private Contribution RunContributor(ExtensionHookDeclaration hook, Command command, Decision decision, IReadContext reads)
    {
        var eventsDto = decision.Events
            .Select(e => new DecisionEventDto(
                e.Stream,
                e.Event is PartnerEvent pe ? pe.EventType : ContractNameAttribute.Of(e.Event.GetType()) ?? e.Event.GetType().Name,
                e.Event is PartnerEvent pe2 ? NumbersAsStrings(pe2.Payload) : PluginJson.SerializeToElement(e.Event)))
            .ToArray();
        var cmdPayload = command is PartnerCommand pc ? NumbersAsStrings(pc.Payload) : PluginJson.SerializeToElement(command);
        var input = PluginJson.Serialize(new ContributorInput(hook.Target, cmdPayload, eventsDto));
        var call = _host.Call(hook.Function, input, reads, _catalog, determinism: WasmCallDeterminism.FromCommand(reads.Context, command));
        if (!call.Succeeded)
        {
            return new Contribution([], [], [call.Error!]);
        }

        try
        {
            var response = JsonSerializer.Deserialize<ContributionResponseDto>(call.Output!, PluginJson.Options);
            if (response is null)
            {
                return new Contribution([], [], [InvalidOutput(hook.Function, "Contributor output was null.")]);
            }

            var errors = new List<TypedError>();
            foreach (var err in response.Errors ?? [])
            {
                if (err is null || string.IsNullOrWhiteSpace(err.Code) || string.IsNullOrWhiteSpace(err.Message))
                {
                    return new Contribution([], [], [InvalidOutput(hook.Function, "Every contributor error requires non-empty 'code' and 'message'.")]);
                }

                errors.Add(ToTypedError(err));
            }

            if (errors.Count > 0)
            {
                return new Contribution([], [], errors);
            }

            var companyPrefix = $"{reads.Context.Company.Value:D}:";
            var emitted = new List<EmittedEvent>();
            foreach (var ev in response.Events ?? [])
            {
                if (ev is null
                    || string.IsNullOrWhiteSpace(ev.EventType)
                    || string.IsNullOrWhiteSpace(ev.Stream.Category)
                    || string.IsNullOrWhiteSpace(ev.Stream.Key)
                    || ev.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                {
                    return new Contribution([], [], [InvalidOutput(hook.Function, "Every contributed event requires a valid 'stream', 'eventType' and non-null 'payload'.")]);
                }

                if (_catalog?.IsPartnerEvent(ev.EventType) == true)
                {
                    if (!ev.Stream.Key.StartsWith(companyPrefix, StringComparison.Ordinal) || ev.Stream.Key.Length <= companyPrefix.Length)
                    {
                        return new Contribution([], [], [new TypedError(
                            KernelErrorCodes.ReservedStream,
                            $"Partner event stream key '{ev.Stream.Key}' must belong to the active company '{companyPrefix}'.",
                            rule: "partner-company-isolation")]);
                    }

                    emitted.Add(new EmittedEvent(ev.Stream, new PartnerEvent(ev.EventType, 1, ev.Payload.Clone())));
                    continue;
                }

                var evClrType = _catalog?.EventType(ev.EventType);
                if (evClrType is null)
                {
                    return new Contribution([], [], [InvalidOutput(hook.Function, $"Contributed event type '{ev.EventType}' is not registered.")]);
                }

                var parsed = ev.Payload.Deserialize(evClrType, PluginJson.Options) as Event
                    ?? throw new JsonException($"Event payload for '{ev.EventType}' deserialized to null.");
                emitted.Add(new EmittedEvent(ev.Stream, parsed));
            }

            return new Contribution(emitted, [], []);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            return new Contribution([], [], [InvalidOutput(hook.Function, ex.Message)]);
        }
    }

    private object RunProvider(ExtensionHookDeclaration hook, object request, object? previous, IReadContext reads)
    {
        var slotInfo = _catalog?.SlotTypes(hook.Target)
            ?? throw new HookRefusedException(InvalidOutput(hook.Function, $"Slot '{hook.Target}' is not registered."));
        var input = PluginJson.Serialize(new ProviderInput(
            hook.Target,
            PluginJson.SerializeToElement(request),
            previous is null ? null : PluginJson.SerializeToElement(previous)));
        var call = _host.Call(hook.Function, input, reads, _catalog, determinism: WasmCallDeterminism.FromHookContext(reads.Context, hook.Target, request));
        if (!call.Succeeded)
        {
            throw new HookRefusedException(call.Error!);
        }

        try
        {
            var node = JsonNode.Parse(call.Output!);
            JsonNode? resultNode = node is JsonObject obj && obj.ContainsKey("result") ? obj["result"] : node;
            if (resultNode is null)
            {
                throw new HookRefusedException(InvalidOutput(hook.Function, "Provider returned null result."));
            }

            var parsed = resultNode.Deserialize(slotInfo.ResultType, PluginJson.Options);
            return parsed ?? throw new HookRefusedException(InvalidOutput(hook.Function, $"Provider result could not deserialize as {slotInfo.ResultType.Name}."));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            throw new HookRefusedException(InvalidOutput(hook.Function, ex.Message));
        }
    }

    private List<Command> RunSyncReactor(ExtensionHookDeclaration hook, Event @event, IReadContext reads)
    {
        var eventPayload = @event is PartnerEvent pe ? NumbersAsStrings(pe.Payload) : PluginJson.SerializeToElement(@event);
        var input = PluginJson.Serialize(new ReactorInput(hook.Target, eventPayload));
        var call = _host.Call(hook.Function, input, reads, _catalog, determinism: WasmCallDeterminism.FromHookContext(reads.Context, hook.Target, @event));
        if (!call.Succeeded)
        {
            throw new HookRefusedException(call.Error!);
        }

        try
        {
            var response = JsonSerializer.Deserialize<ReactorResponseDto>(call.Output!, PluginJson.Options);
            if (response is null)
            {
                throw new HookRefusedException(InvalidOutput(hook.Function, "Sync reactor output was null."));
            }

            var commands = new List<Command>();
            foreach (var item in response.Commands ?? [])
            {
                if (item is null
                    || string.IsNullOrWhiteSpace(item.Command)
                    || item.Input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                {
                    throw new HookRefusedException(InvalidOutput(hook.Function, "Every sync reactor follow-up requires a 'command' name and non-null 'input'."));
                }

                if (_catalog?.IsPartnerCommand(item.Command) == true)
                {
                    if (item.Input.ValueKind != JsonValueKind.Object
                        || !item.Input.TryGetProperty("commandId", out var idEl)
                        || idEl.ValueKind != JsonValueKind.String
                        || !Guid.TryParse(idEl.GetString(), out var cmdId)
                        || cmdId == Guid.Empty)
                    {
                        throw new HookRefusedException(InvalidOutput(hook.Function, $"Follow-up partner command '{item.Command}' requires a valid non-empty UUID 'commandId'."));
                    }

                    commands.Add(new PartnerCommand(cmdId, item.Command, item.Input.Clone()));
                    continue;
                }

                var cmdType = _catalog?.CommandType(item.Command)
                    ?? throw new HookRefusedException(InvalidOutput(hook.Function, $"Follow-up command '{item.Command}' is not registered."));
                var parsed = item.Input.Deserialize(cmdType, PluginJson.Options) as Command
                    ?? throw new HookRefusedException(InvalidOutput(hook.Function, $"Follow-up command '{item.Command}' input was null."));
                commands.Add(parsed);
            }

            return commands;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            throw new HookRefusedException(InvalidOutput(hook.Function, ex.Message));
        }
    }

    private TypedError InvalidOutput(string function, string detail) =>
        new(
            PluginErrorCodes.InvalidOutput,
            $"Plugin '{_package.Manifest.Id}' ({function}) returned invalid output: {detail}",
            rule: "plugin-output-valid",
            args: ErrorArgs.Of(("plugin", _package.Manifest.Id), ("function", function)));

    private static TypedError ToTypedError(PluginTypedErrorDto dto)
    {
        Dictionary<string, string>? cleanArgs = null;
        if (dto.Args is { Count: > 0 })
        {
            foreach (var (k, v) in dto.Args)
            {
                if (!string.IsNullOrWhiteSpace(k) && v is not null)
                {
                    cleanArgs ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    cleanArgs[k] = v;
                }
            }
        }

        return new(
            dto.Code,
            dto.Message,
            dto.Field,
            dto.Rule,
            string.IsNullOrWhiteSpace(dto.Suggestion) ? null : new SuggestedCommand(dto.Suggestion, dto.SuggestionReason ?? "Resolve the validation error."),
            cleanArgs);
    }

    private sealed record ValidatorInput(string Command, JsonElement Input);

    private sealed record DefaulterInput(string Command, JsonElement Input);

    private sealed record DecisionEventDto(StreamId Stream, string EventType, JsonElement Payload);

    private sealed record ContributorInput(string Command, JsonElement Input, IReadOnlyList<DecisionEventDto> Events);

    private sealed record ProviderInput(string Slot, JsonElement Request, JsonElement? Previous);

    private sealed record ReactorInput(string EventType, JsonElement Event);

    private sealed record PluginTypedErrorDto(
        string Code,
        string Message,
        string? Field = null,
        string? Rule = null,
        string? Suggestion = null,
        string? SuggestionReason = null,
        Dictionary<string, string>? Args = null);

    private sealed record ValidationResponseDto(bool Valid, IReadOnlyList<PluginTypedErrorDto>? Errors);

    private sealed record ContributedEventDto(StreamId Stream, string EventType, JsonElement Payload);

    private sealed record ContributionResponseDto(IReadOnlyList<ContributedEventDto>? Events, IReadOnlyList<PluginTypedErrorDto>? Errors);

    private sealed record FollowUpCommandDto(string Command, JsonElement Input);

    private sealed record ReactorResponseDto(IReadOnlyList<FollowUpCommandDto>? Commands);
}
