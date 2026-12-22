using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace NewDay.ServiceDefaults;

/// <summary>
/// Shared service setup, as in the .NET Aspire service-defaults template: OpenTelemetry logs, metrics
/// and traces exported over OTLP when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set (the Aspire
/// dashboard locally; any OTLP collector in the cloud), and health endpoints.
/// </summary>
public static class ServiceDefaultsExtensions
{
    /// <summary>The readiness endpoint: every health check must pass.</summary>
    public const string HealthPath = "/health";

    /// <summary>The liveness endpoint: only checks tagged <see cref="LiveTag"/>.</summary>
    public const string AlivePath = "/alive";

    /// <summary>The process's one ASP.NET Core activity source: an instance registration, so no service provider disposes it.</summary>
    private static readonly ActivitySource AspNetCoreActivitySource = new("Microsoft.AspNetCore");

    /// <summary>Tag for liveness checks.</summary>
    public const string LiveTag = "live";

    /// <summary>Adds OpenTelemetry and the default health checks.</summary>
    /// <typeparam name="TBuilder">The host builder type.</typeparam>
    /// <param name="builder">The builder.</param>
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        var telemetry = builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .WithTracing(tracing => tracing
                .AddSource(builder.Environment.ApplicationName)
                .AddAspNetCoreInstrumentation(o =>
                {
                    o.Filter = context =>
                        !context.Request.Path.StartsWithSegments(HealthPath, StringComparison.Ordinal)
                        && !context.Request.Path.StartsWithSegments(AlivePath, StringComparison.Ordinal);

                    // The search text of a read never reaches a trace (docs/specs/global-search.md GS46): once for the tags
                    // of the request, once for any set until the response.
                    o.EnrichWithHttpRequest = (activity, _) => SearchTextRedaction.Redact(activity);
                    o.EnrichWithHttpResponse = (activity, _) => SearchTextRedaction.Redact(activity);
                })
                .AddHttpClientInstrumentation());

        // ASP.NET Core registers its "Microsoft.AspNetCore" ActivitySource with a factory, so each host's service provider
        // creates one and disposes it when the host stops. In dotnet/runtime (release/10.0) ActivitySource.Dispose sets
        // _listeners = null before it removes the source from s_activeSources. A concurrent
        // ActivitySource.AddActivityListener (the tracer provider calls it when a host starts) can still find the source
        // in s_activeSources, and AddListener then calls _listeners.AddIfNotExist on null: a NullReferenceException when
        // one host starts while another in the same process stops (parallel test hosts, #502). One source per process
        // that no host owns closes the race; a single host is unchanged, its source lived as long as the process anyway.
        // Remove this once dotnet/runtime removes the source from s_activeSources before clearing _listeners (or guards
        // AddListener against null), and check the removal with HostActivitySourceTests.
        builder.Services.AddSingleton(AspNetCoreActivitySource);

        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            telemetry.UseOtlpExporter();
        }

        builder.Services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), [LiveTag]);
        return builder;
    }

    /// <summary>Maps <see cref="HealthPath"/> and <see cref="AlivePath"/>.</summary>
    /// <param name="app">The application.</param>
    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapHealthChecks(HealthPath);
        app.MapHealthChecks(AlivePath, new HealthCheckOptions { Predicate = r => r.Tags.Contains(LiveTag) });
        return app;
    }
}
