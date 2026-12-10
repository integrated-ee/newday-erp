using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace NewDay.Host;

/// <summary>
/// Whether this server takes demo data (docs/specs/demo-data.md 1.3): one rule shared by the demo company seed,
/// <c>GET /system/modules</c> (<c>demoDataAllowed</c>) and the gateway, which refuses every request with a <c>demo</c>
/// source where it is false (<c>demo.not-allowed</c>).
/// </summary>
public static class DemoData
{
    /// <summary>Configuration key that keeps the dev tenant out of Development and Testing (default true there).</summary>
    public const string SeedDevTenantKey = "Identity:SeedDevTenant";

    /// <summary>Configuration key that lets a Staging server take demo data (default false).</summary>
    public const string SeedDemoDataKey = "Seed:DemoData";

    /// <summary>
    /// Development and Testing unless <c>Identity:SeedDevTenant</c> is false; Staging only with <c>Seed:DemoData=true</c>;
    /// never elsewhere.
    /// </summary>
    /// <param name="environment">The host environment.</param>
    /// <param name="configuration">The configuration.</param>
    public static bool Allowed(IHostEnvironment environment, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);
        return environment.IsDevelopment() || environment.IsEnvironment("Testing")
            ? configuration.GetValue<bool?>(SeedDevTenantKey) ?? true
            : environment.IsStaging() && configuration.GetValue<bool?>(SeedDemoDataKey) == true;
    }
}

/// <summary>
/// The answer of <see cref="DemoData.Allowed"/> for this host, registered as a singleton by
/// <see cref="NewDayHost.CreateBuilder"/>. The demo company seed, <c>GET /system/modules</c> and the gateway read this
/// one service, so a test may replace it to get a host that refuses demo data.
/// </summary>
/// <param name="Allowed">Whether the host takes demo data.</param>
public sealed record DemoDataAllowance(bool Allowed) : NewDay.Contracts.IDemoDataGate;
