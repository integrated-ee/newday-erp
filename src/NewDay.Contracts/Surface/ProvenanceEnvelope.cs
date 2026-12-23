using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>Error codes of the provenance envelope, raised by the surfaces before a command reaches the kernel (spec provenance-and-activity-log section 1).</summary>
public static class ProvenanceErrorCodes
{
    /// <summary>The reason is longer than 1000 characters (rule <c>max-length</c>) or holds control characters (rule <c>plain-text</c>).</summary>
    [Text("en", "The reason must be plain text of at most 1000 characters.")]
    [Text("et", "Põhjus peab olema lihttekst ja kuni 1000 märki pikk.")]
    public const string InvalidReason = "provenance.invalid-reason";

    /// <summary>More than 20 sources.</summary>
    [Text("en", "Name at most 20 sources.")]
    [Text("et", "Nimeta kuni 20 allikat.")]
    public const string TooManySources = "provenance.too-many-sources";

    /// <summary>A source kind no installed module offers, or one only the server vouches for.</summary>
    [Text("en", "This kind of source cannot be named here.")]
    [Text("et", "Sellist allika liiki ei saa siin nimetada.")]
    public const string UnknownSourceKind = "provenance.unknown-source-kind";

    /// <summary>A source the caller's company does not hold (another company's is the same as a missing one).</summary>
    [Text("en", "There is no such source in this company.")]
    [Text("et", "Selles ettevõttes sellist allikat pole.")]
    public const string UnknownSource = "provenance.unknown-source";

    /// <summary>The same source is named twice.</summary>
    [Text("en", "The same source is named twice.")]
    [Text("et", "Sama allikas on nimetatud kaks korda.")]
    public const string DuplicateSource = "provenance.duplicate-source";
}

/// <summary>
/// The reserved request member <c>provenance</c> (spec docs/specs/provenance-and-activity-log.md section 1, decision 1):
/// <c>{ "reason": string, "sources": [ { "kind", "id" } ] }</c> on every command request, plan and MCP tool. Its schema
/// is generated here once from the installed record entities and the modules' source kinds, and referenced from every
/// command schema and the plan request; the gateway reads it into <see cref="CommandContext.Provenance"/> (never
/// <see cref="Provenance.Vouched"/>), so the command record never sees it.
/// </summary>
public static class ProvenanceEnvelope
{
    /// <summary>The reserved member name.</summary>
    public const string Member = "provenance";

    /// <summary>The OpenAPI component of the envelope.</summary>
    public const string SchemaName = "Provenance";

    /// <summary>The most characters of a reason, after trimming.</summary>
    public const int MaxReasonLength = ReasonRules.MaxLength;

    /// <summary>The most sources.</summary>
    public const int MaxSources = 20;

    /// <summary>The most characters of a source id.</summary>
    public const int MaxIdLength = 200;

    /// <summary>The rule of the refusal of a source id with U+0000 (code <c>contract.invalid-payload</c>, #201).</summary>
    public const string NulRule = "no-nul";

    /// <summary>What every MCP command tool's description adds: an agent always says why.</summary>
    internal const string AgentNote = " Give provenance.reason with every call: why you run the command (an agent's call without a reason is refused); name the records and inputs it is based on in provenance.sources.";

    /// <summary>What the description of a command marked <see cref="RequiresReasonAttribute"/> adds.</summary>
    internal const string RequiredNote = " A reason is required: give provenance.reason.";

    /// <summary>The source kinds a caller may name: the record entities of the installed modules and the modules' source kinds, ordinal.</summary>
    /// <param name="catalog">The installed modules.</param>
    public static IReadOnlyList<string> Kinds(ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return [.. catalog.RecordReads.Select(r => r.Entity)
            .Concat(catalog.SourceKinds.Select(k => k.Kind))
            .Where(k => !SourceKindDefinition.Vouched.Contains(k, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>The envelope's JSON Schema; <paramref name="kinds"/> is the enum of a source's kind.</summary>
    /// <param name="kinds">The source kinds a caller may name.</param>
    public static JsonObject Schema(IReadOnlyList<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var kind = new JsonObject
        {
            ["type"] = "string",
            ["description"] = "What the source is: a record entity (as in GET /records/{entity}/{id}) or an input kind such as bank-entry or file.",
        };
        if (kinds.Count > 0)
        {
            kind["enum"] = new JsonArray([.. kinds.Select(k => (JsonNode)k)]);
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["title"] = "Provenance",
            ["description"] = "Why the command is run and which records and inputs it is based on. Kept in the audit trail and the activity log; never used to decide the command. An agent always gives a reason.",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["reason"] = new JsonObject
                {
                    ["type"] = "string",
                    ["maxLength"] = MaxReasonLength,
                    ["description"] = "Why this is done, in plain text (line breaks allowed).",
                },
                ["sources"] = new JsonObject
                {
                    ["type"] = "array",
                    ["maxItems"] = MaxSources,
                    ["description"] = "The records and inputs the command is based on, in order; each must exist in the company.",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray("kind", "id"),
                        ["properties"] = new JsonObject
                        {
                            ["kind"] = kind,
                            ["id"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["minLength"] = 1,
                                ["maxLength"] = MaxIdLength,
                                ["description"] = "The source's id within its kind, e.g. a customer id or SI-1.",
                            },
                        },
                    },
                },
            },
        };
    }

    /// <summary>
    /// Takes the envelope out of a command's input: the input without <c>provenance</c> and the member's value (null when
    /// absent). The command record never sees the member.
    /// </summary>
    /// <param name="input">The command's input.</param>
    internal static (JsonElement Input, JsonElement? Provenance) Split(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(Member, out var provenance))
        {
            return (input, null);
        }

        var rest = new JsonObject();
        foreach (var property in input.EnumerateObject())
        {
            if (property.Name != Member)
            {
                rest[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return (JsonSerializer.SerializeToElement(rest), provenance);
    }

    /// <summary>
    /// Reads the envelope (shape, reason, the number, kinds and uniqueness of sources), then checks that each source exists
    /// in the caller's company. The provenance (null when absent or empty, never vouched) or the refusal.
    /// </summary>
    /// <param name="value">The member's value, or null when absent.</param>
    /// <param name="contracts">The caller's contracts (the kinds).</param>
    /// <param name="scope">
    /// The caller's company read scope; null when the plan acts on no one company the caller works in (a tenant-level
    /// command, a company it creates) or nothing can be read: sources are then refused, never taken unchecked.
    /// </param>
    /// <param name="catalog">The installed modules (record reads and source kinds).</param>
    /// <param name="demoAllowed">Whether the server takes demo data; where not, a <c>demo</c> source is refused (<c>demo.not-allowed</c>).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    internal static async Task<(Provenance? Provenance, TypedError[] Errors)> ReadAsync(
        JsonElement? value, ContractSet contracts, ReadScope? scope, ModuleCatalog catalog, bool demoAllowed, CancellationToken cancellationToken)
    {
        var (provenance, errors) = Read(value, contracts.SourceKinds, demoAllowed);
        if (errors.Length > 0 || provenance is null || provenance.Sources.Count == 0)
        {
            return (provenance, errors);
        }

        // Demo sources (docs/specs/demo-data.md 1.3) name the generator's activity, not a record: nothing to look up, and
        // allowed on tenant-level plans. The gateway has refused them already where the server takes no demo data.
        if (provenance.Sources.All(s => s.Kind == DemoSources.Kind))
        {
            return (provenance, []);
        }

        if (scope is null)
        {
            // Fail closed: a source nothing can check is never kept as if it had been.
            return (null, [new TypedError(
                ProvenanceErrorCodes.UnknownSource,
                "Sources are records and inputs of the company the command works in; this request acts on no one company of yours (or nothing can be read here), so leave provenance.sources out.",
                "provenance.sources",
                "company-sources")]);
        }

        for (var i = 0; i < provenance.Sources.Count; i++)
        {
            var source = provenance.Sources[i];
            if (source.Kind != DemoSources.Kind && !await ExistsAsync(source, scope, catalog, cancellationToken).ConfigureAwait(false))
            {
                // Another company's record reads exactly as a missing one: the message names only what the caller sent.
                return (null, [new TypedError(
                    ProvenanceErrorCodes.UnknownSource,
                    $"There is no {source.Kind} '{source.Id}' in this company; name a source the company holds.",
                    string.Create(CultureInfo.InvariantCulture, $"provenance.sources[{i}].id"),
                    "source-exists")]);
            }
        }

        return (provenance, []);
    }

    /// <summary>Reads the envelope without looking anything up: shape, reason, the number, kinds and uniqueness of sources.</summary>
    /// <param name="value">The member's value, or null when absent.</param>
    /// <param name="kinds">The source kinds a caller may name.</param>
    /// <param name="demoAllowed">
    /// Whether the server takes demo data. Where not, a <c>demo</c> source is refused with <c>demo.not-allowed</c> whatever
    /// the kinds say: the second layer behind the gateway's check of the raw body (docs/specs/demo-data.md 1.3).
    /// </param>
    internal static (Provenance? Provenance, TypedError[] Errors) Read(JsonElement? value, IReadOnlyList<string> kinds, bool demoAllowed)
    {
        if (value is not { } element || element.ValueKind == JsonValueKind.Null)
        {
            return (null, []);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return (null, [Invalid("provenance must be an object with a reason and sources.", Member)]);
        }

        string? reason = null;
        var sources = new List<(string Kind, string Id)>();
        foreach (var property in element.EnumerateObject())
        {
            switch (property.Name)
            {
                case "reason":
                    if (property.Value.ValueKind == JsonValueKind.Null)
                    {
                        break;
                    }

                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return (null, [Invalid("provenance.reason must be text.", "provenance.reason")]);
                    }

                    // White space and invisible characters alone are no reason (PV98).
                    reason = ReasonRules.Normalize(property.Value.GetString());
                    break;
                case "sources":
                    if (property.Value.ValueKind == JsonValueKind.Null)
                    {
                        break;
                    }

                    if (property.Value.ValueKind != JsonValueKind.Array)
                    {
                        return (null, [Invalid("provenance.sources must be a list of { kind, id }.", "provenance.sources")]);
                    }

                    var index = 0;
                    foreach (var item in property.Value.EnumerateArray())
                    {
                        var at = string.Create(CultureInfo.InvariantCulture, $"provenance.sources[{index}]");
                        if (ReadSource(item, at, out var source) is { } invalid)
                        {
                            return (null, [invalid]);
                        }

                        if (!demoAllowed && string.Equals(source.Kind, DemoSources.Kind, StringComparison.Ordinal))
                        {
                            return (null, [DemoSources.Refused()]);
                        }

                        sources.Add(source);
                        index++;
                    }

                    break;
                default:
                    // A caller never vouches for its sources nor labels them: only kind and id travel (PV8).
                    return (null, [Invalid($"provenance has no member '{property.Name}'; it takes reason and sources.", "provenance." + property.Name)]);
            }
        }

        if (reason is not null && ReasonRules.TextProblem(reason) is { } problem)
        {
            return (null, [new TypedError(
                ProvenanceErrorCodes.InvalidReason,
                problem.Message,
                "provenance.reason",
                problem.Rule,
                args: problem.Rule == "max-length"
                    ? new Dictionary<string, string>(StringComparer.Ordinal) { ["max"] = MaxReasonLength.ToString(CultureInfo.InvariantCulture) }
                    : null)]);
        }

        if (sources.Count > MaxSources)
        {
            return (null, [new TypedError(
                ProvenanceErrorCodes.TooManySources,
                string.Create(CultureInfo.InvariantCulture, $"{sources.Count} sources are named; name at most {MaxSources}."),
                "provenance.sources",
                "max-sources",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["max"] = MaxSources.ToString(CultureInfo.InvariantCulture) })]);
        }

        for (var i = 0; i < sources.Count; i++)
        {
            if (!kinds.Contains(sources[i].Kind, StringComparer.Ordinal))
            {
                return (null, [new TypedError(
                    ProvenanceErrorCodes.UnknownSourceKind,
                    $"'{sources[i].Kind}' is not a kind of source a caller can name; name a record entity{(kinds.Count > 0 ? " or one of: " + string.Join(", ", kinds) : "")}.",
                    string.Create(CultureInfo.InvariantCulture, $"provenance.sources[{i}].kind"),
                    "source-kind")]);
            }
        }

        for (var i = 1; i < sources.Count; i++)
        {
            if (sources.Take(i).Contains(sources[i]))
            {
                return (null, [new TypedError(
                    ProvenanceErrorCodes.DuplicateSource,
                    $"{sources[i].Kind}:{sources[i].Id} is named twice; name each source once.",
                    string.Create(CultureInfo.InvariantCulture, $"provenance.sources[{i}]"),
                    "sources-unique")]);
            }
        }

        var read = new Provenance(reason, [.. sources.Select(s => new SourceReference(s.Kind, s.Id))]);
        return read.Reason is null && read.Sources.Count == 0 ? (null, []) : (read, []);
    }

    private static TypedError? ReadSource(JsonElement item, string at, out (string Kind, string Id) source)
    {
        source = default;
        if (item.ValueKind != JsonValueKind.Object)
        {
            return Invalid("A source must be an object { kind, id }.", at);
        }

        string? kind = null;
        string? id = null;
        foreach (var member in item.EnumerateObject())
        {
            switch (member.Name)
            {
                case "kind" when member.Value.ValueKind == JsonValueKind.String:
                    kind = member.Value.GetString();
                    break;
                case "id" when member.Value.ValueKind == JsonValueKind.String:
                    id = member.Value.GetString();
                    break;
                case "kind" or "id":
                    return Invalid($"{at}.{member.Name} must be text.", $"{at}.{member.Name}");
                default:
                    return Invalid($"A source has no member '{member.Name}'; it takes kind and id.", $"{at}.{member.Name}");
            }
        }

        if (kind is null)
        {
            return new TypedError(ContractErrorCodes.InvalidPayload, $"{at}.kind is required.", $"{at}.kind", "required");
        }

        if (id is null)
        {
            return new TypedError(ContractErrorCodes.InvalidPayload, $"{at}.id is required.", $"{at}.id", "required");
        }

        if (id.Length is 0 or > MaxIdLength || string.IsNullOrWhiteSpace(id))
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"{at}.id must be 1 to {MaxIdLength} characters."), $"{at}.id");
        }

        // PostgreSQL text cannot hold U+0000 (#201): refused from the id's form, before a source is built or looked up, for
        // every kind (the demo kind is never looked up). The message never quotes the id. A label or content hash never
        // travels from a caller: they are refused above as members a source does not take (PV8).
        if (ProvenanceText.HasNul(id))
        {
            return new TypedError(ContractErrorCodes.InvalidPayload, $"{at}.id cannot hold the NUL character (U+0000).", $"{at}.id", NulRule);
        }

        source = (kind, id);
        return null;
    }

    /// <summary>True when the scope's company holds the source: a record its record type's probe locates (#745), or an input of a module's kind.</summary>
    private static async Task<bool> ExistsAsync(SourceReference source, ReadScope scope, ModuleCatalog catalog, CancellationToken cancellationToken)
    {
        if (catalog.RecordReads.FirstOrDefault(r => r.Entity == source.Kind) is { } record)
        {
            // An id in the stream key form names its company; another company's is not this company's record.
            var colon = source.Id.IndexOf(':', StringComparison.Ordinal);
            var id = source.Id;
            if (colon > 0 && Guid.TryParse(source.Id.AsSpan(0, colon), out var company))
            {
                if (company != scope.Company.Value || colon == source.Id.Length - 1)
                {
                    return false;
                }

                id = source.Id[(colon + 1)..];
            }

            // The record registry's existence probe reads the record's state row only (#745), never the full read (which may
            // ask committed reads or provider slots): a record with a state row is a source even when its read would fail.
            try
            {
                return await record.LocateAsync(scope, id, cancellationToken).ConfigureAwait(false) is not null;
            }
#pragma warning disable CA1031 // A probe that fails for its own reason cannot show that the source exists: refused. When the platform failed, nobody could look: that comes out (#1062).
            catch (Exception e) when (!PlatformFaults.Is(e))
#pragma warning restore CA1031
            {
                return false;
            }
        }

        return catalog.SourceKinds.FirstOrDefault(k => k.Kind == source.Kind) is { } kind
            && await kind.Exists(scope, source.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The multipart field of an upload that carries the caller's reason (spec provenance-and-activity-log section 7).</summary>
    public const string UploadReasonField = "reason";

    /// <summary>
    /// Reads the reason sent with a form upload (a bank statement, a file for the inbox) in the multipart text field
    /// <see cref="UploadReasonField"/>, by the rules of <c>provenance.reason</c>; an error names the field <c>reason</c>.
    /// An agent must give one: its upload is refused before anything is stored (PV97). Null and no error when there is none
    /// and the caller is not an agent.
    /// </summary>
    /// <param name="text">The field's text, or null.</param>
    /// <param name="caller">Who uploads.</param>
    public static (string? Reason, TypedError? Error) ReadUploadReason(string? text, Actor caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var (read, errors) = Read(JsonSerializer.SerializeToElement(new { reason = text }), [], demoAllowed: false);
        if (errors.Length > 0)
        {
            var error = errors[0];
            return (null, new TypedError(error.Code, error.Message, UploadReasonField, error.Rule, error.Suggestion, error.Args));
        }

        return read?.Reason is null && caller.Kind == ActorKind.Agent
            ? (null, new TypedError(
                KernelErrorCodes.ReasonRequired,
                "An agent's upload says why: send the multipart field 'reason'.",
                UploadReasonField,
                ReasonRules.AgentRule))
            : (read?.Reason, null);
    }

    private static TypedError Invalid(string message, string field) => new(ContractErrorCodes.InvalidPayload, message, field, "schema");
}
