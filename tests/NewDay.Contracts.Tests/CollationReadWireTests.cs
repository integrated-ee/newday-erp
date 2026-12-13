using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Review finding m1 on PR #736 (docs/specs/list-usability-2.md section 7, #327): a company collation provider that fails
/// on the read side is a bug (providers are pure). The read is refused with the typed 503 <c>read.not-available</c> and an
/// error is logged, rather than answered in the invariant order, whose cursors would skip or repeat rows of a list the
/// company's indexes order otherwise.
/// </summary>
public sealed class CollationReadWireTests
{
    /// <summary>A company.collation provider that throws once <see cref="Fail"/> is set (after the seed is committed).</summary>
    private sealed class ThrowingCollationModule : IModule
    {
        public bool Fail { get; set; }

        public string Name => "throwingcollation";

        public void Register(IModuleBuilder builder) => builder.Provide(TextCollations.Company, new Thrower(this));

        private sealed class Thrower(ThrowingCollationModule owner) : IChainedProvider<CompanyCollationRequest, TextCollation>
        {
            public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads) =>
                owner.Fail ? throw new InvalidOperationException("The collation provider failed (test).") : previous;
        }
    }

    [Fact]
    public async Task m1_a_failing_collation_provider_refuses_the_read_with_the_typed_503_and_logs_an_error()
    {
        var thrower = new ThrowingCollationModule();
        IModule[] modules = [.. global::NewDay.Server.Distribution.Modules(), thrower];
        var kernel = new InMemoryKernel(modules);
        var seed = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
        var result = kernel.Execute(seed, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));

        var logs = new CapturingLoggerProvider();
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Logging.AddProvider(logs);
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();

        thrower.Fail = true;
        using var response = await client.GetAsync("/queries/" + global::NewDay.Modules.Finance.FinanceReadNames.AccountList, TestContext.Current.CancellationToken);
        var body = Obj(JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("read.not-available", Str(Obj(Arr(body["errors"]).Single())["code"]));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("collation", StringComparison.OrdinalIgnoreCase));
    }
}
