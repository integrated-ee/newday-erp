using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Whether the server takes demo data (docs/specs/demo-data.md 1.3). The host registers one; the gateway reads it before
/// any other check of a request that carries a <see cref="DemoSources.Kind"/> source. Without one, demo data is refused.
/// </summary>
public interface IDemoDataGate
{
    /// <summary>True when requests with a demo source may run here.</summary>
    bool Allowed { get; }
}

/// <summary>
/// The <c>demo</c> provenance source kind of the demo data generator (docs/specs/demo-data.md 1.3, 1.6): id
/// <c>{scenario}@{version}/{activity}</c> with an optional <c>?manifest&amp;…</c> query, at most
/// <see cref="ProvenanceEnvelope.MaxIdLength"/> characters; exempt from the existence check and allowed on tenant-level plans.
/// </summary>
public static class DemoSources
{
    /// <summary>The source kind.</summary>
    public const string Kind = "demo";

    /// <summary>The refusal of a demo source on a server that takes no demo data (HTTP 403).</summary>
    [Text("en", "This server does not take demo data.")]
    [Text("et", "See server demoandmeid vastu ei võta.")]
    public const string NotAllowed = "demo.not-allowed";

    /// <summary>The refusal, or null when the request carries no demo source or the server takes demo data.</summary>
    /// <param name="services">The request's services (the <see cref="IDemoDataGate"/>).</param>
    /// <param name="body">The request body (a command's input or a plan request), or null.</param>
    internal static TypedError? Refusal(IServiceProvider services, JsonElement? body)
    {
        if (!Carries(body) || Allowed(services))
        {
            return null;
        }

        return Refused();
    }

    /// <summary>Whether the server takes demo data: its <see cref="IDemoDataGate"/> says so; without one, never.</summary>
    /// <param name="services">The request's services.</param>
    internal static bool Allowed(IServiceProvider services) =>
        (services.GetService(typeof(IDemoDataGate)) as IDemoDataGate)?.Allowed == true;

    /// <summary>The refusal of a demo source (HTTP 403).</summary>
    internal static TypedError Refused() => new(
        NotAllowed,
        "This server does not take demo data; run the demo data generator against a development or test server.",
        "provenance.sources",
        "demo-data-allowed");

    /// <summary>
    /// True when the body names a source of the demo kind anywhere a reader could find it: every <c>provenance</c> member
    /// of the body, every <c>sources</c> member of each, every <c>kind</c> member of each source (whatever else is wrong
    /// with them). Duplicate members are all looked at, so no reader can see a demo source the gate missed.
    /// </summary>
    private static bool Carries(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } request)
        {
            return false;
        }

        foreach (var envelope in Named(request, ProvenanceEnvelope.Member))
        {
            foreach (var sources in Named(envelope, "sources"))
            {
                if (sources.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var source in sources.EnumerateArray())
                {
                    foreach (var kind in Named(source, "kind"))
                    {
                        if (kind.ValueKind == JsonValueKind.String && kind.ValueEquals(Kind))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    /// <summary>Every member of <paramref name="element"/> with the name, duplicates included; none when it is not an object.</summary>
    private static IEnumerable<JsonElement> Named(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.NameEquals(name))
            {
                yield return property.Value;
            }
        }
    }
}
