using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/provenance-and-activity-log.md PV111 (#1062) through REST: what is read about the company before its sources are looked
/// up can fail too. The caller is then told that nothing can be read now, as by any read, and not to leave its sources out.
/// </summary>
public sealed class SourceScopeFaultTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("database")]
    [InlineData("timeout")]
    [InlineData("bug")]
    public async Task PV111_a_company_that_cannot_be_read_does_not_make_its_sources_unknown(string kind)
    {
        // [SCENARIO] PV111: the same command is accepted when the company can be read again.
        var failing = new FailingCollationModule();
        IModule[] modules = [.. global::NewDay.Server.Distribution.Modules(), failing];
        var kernel = new InMemoryKernel(modules);
        var seed = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
        var seeded = kernel.Execute(seed, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
        Assert.True(seeded.Committed && seeded.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(seeded.Errors));

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        var customer = Guid.NewGuid();
        using (var created = await PostAsync(client, "/commands/customer.create", Customer(customer, null)))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        }

        failing.Failure = kind switch
        {
            "database" => new DatabaseAwayException(),
            "timeout" => new TimeoutException("the database did not answer in time"),
            _ => new InvalidOperationException("a bug"),
        };
        foreach (var path in new[] { "/commands/customer.create", "/commands/customer.create/simulate" })
        {
            using var refused = await PostAsync(client, path, Customer(Guid.NewGuid(), customer));
            var body = await refused.Content.ReadAsStringAsync(Ct);

            Assert.True(refused.StatusCode == HttpStatusCode.ServiceUnavailable, $"{(int)refused.StatusCode} {body}");
            Assert.Equal("read.not-available", Str(Obj(Arr(Obj(JsonNode.Parse(body))["errors"]).Single())["code"]));
        }

        failing.Failure = null;
        using var accepted = await PostAsync(client, "/commands/customer.create", Customer(Guid.NewGuid(), customer));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    private static JsonObject Customer(Guid id, Guid? source)
    {
        var body = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = id,
            ["name"] = "Saare Kala OÜ",
            ["postingGroup"] = "DOMESTIC",
            ["vatTreatment"] = "domestic",
        };
        if (source is { } cited)
        {
            body["provenance"] = new JsonObject
            {
                ["reason"] = "Same group as the other one",
                ["sources"] = new JsonArray(new JsonObject { ["kind"] = "customer", ["id"] = cited.ToString("D") }),
            };
        }

        return body;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, JsonObject body)
    {
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return await client.PostAsync(path, content, Ct);
    }

    private sealed class DatabaseAwayException() : DbException("the connection is gone");

    /// <summary>A company.collation provider that fails while <see cref="Failure"/> is set.</summary>
    private sealed class FailingCollationModule : IModule
    {
        public Exception? Failure { get; set; }

        public string Name => "failingcollation";

        public void Register(IModuleBuilder builder) => builder.Provide(TextCollations.Company, new Provider(this));

        private sealed class Provider(FailingCollationModule owner) : IChainedProvider<CompanyCollationRequest, TextCollation>
        {
            public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads) =>
                owner.Failure is { } failure ? throw failure : previous;
        }
    }
}
