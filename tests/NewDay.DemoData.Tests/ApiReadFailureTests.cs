using System.Net;
using NewDay.Kernel;
using Microsoft.AspNetCore.TestHost;

namespace NewDay.DemoData.Tests;

/// <summary>
/// Review of PR #510, minor 5: the <c>api</c> target's reads failing. The preflight reads <c>GET /companies</c> (spec 1.3,
/// DD6) and, for an existing company, its <c>company.create</c> audit row through <c>activity.list</c> (2.6); the ledger
/// fingerprint is read through the G/L detail route (2.5). A failed read ends the run with a typed <c>demo.*</c> error:
/// never an exception, never "no companies" or "manifest none", and never the fingerprint of an empty ledger.
/// Each test has its own host and database. Needs Docker.
/// </summary>
public sealed class ApiReadFailureTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_failed_companies_read_is_a_typed_demo_error_and_no_plan_is_sent(HttpStatusCode status)
    {
        await using var api = await ApiHost.StartAsync(postgres);
        var failing = new FailingRoute(api.Host.App.GetTestServer().CreateHandler(), r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath == "/companies", status);
        using var proxy = new Proxy(failing);
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        Assert.True(failing.Hits > 0, "The run never read GET /companies.");
        AssertTypedDemoError(run);
        Assert.Empty(proxy.Plans);
        Assert.Null(run.Report.Fingerprints);
    }

    [Fact]
    public async Task A_forbidden_activity_read_on_an_existing_company_is_a_typed_demo_error_not_manifest_none()
    {
        await using var api = await ApiHost.StartAsync(postgres);
        var tokens = await api.TokensAsync();

        // The first run creates the company with its manifest and stops after that plan.
        using (var first = api.Proxy())
        using (var target = ApiHost.Target(first))
        {
            var started = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: tokens), TodayTests.CancelAfterFirstPlan(out var cancel), cancel.Token);
            Assert.Contains(first.Plans, r => r.Committed == true);
            Assert.NotEqual(DemoRunStatus.Complete, started.Report.Status);
        }

        // The rerun finds the company, and its read of the manifest is refused 403.
        var failing = new FailingRoute(api.Host.App.GetTestServer().CreateHandler(), r => r.RequestUri!.AbsolutePath.Contains("activity.list", StringComparison.Ordinal), HttpStatusCode.Forbidden);
        using var proxy = new Proxy(failing);
        using var rerunTarget = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), rerunTarget, Demo.Settings(environment: tokens));

        Assert.True(failing.Hits > 0, "The rerun never read activity.list.");
        var error = AssertTypedDemoError(run);
        Assert.False(
            error.Code == "demo.options-changed" && Demo.Canonical(error).Contains("none", StringComparison.Ordinal),
            "A refused read of the manifest is reported as a company without a manifest: " + Demo.Canonical(error));
        Assert.Empty(proxy.Plans);
    }

    [Fact]
    public async Task A_failed_GL_detail_read_is_an_error_not_an_empty_ledger_fingerprint()
    {
        await using var api = await ApiHost.StartAsync(postgres);
        var failing = new FailingRoute(api.Host.App.GetTestServer().CreateHandler(), r => r.RequestUri!.AbsolutePath.StartsWith("/reports/gl-detail", StringComparison.Ordinal), HttpStatusCode.InternalServerError);
        using var proxy = new Proxy(failing);
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        Assert.True(failing.Hits > 0, "The run never read the G/L detail route.");
        Assert.NotEmpty(proxy.Plans);
        Assert.NotEqual(DemoRunStatus.Complete, run.Report.Status);
        AssertTypedDemoError(run);
    }

    private static TypedError AssertTypedDemoError(TargetRun run)
    {
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.True(error.Code.StartsWith("demo.", StringComparison.Ordinal), "Expected a demo.* error, got " + Demo.Canonical(error));
        Assert.False(string.IsNullOrWhiteSpace(error.Message), "The error has no message.");
        return error;
    }
}
