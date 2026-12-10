using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.ModuleHooks;

/// <summary>A hosted module that declares one endpoint contract and maps it from that contract.</summary>
public sealed class ContractRouteModule(EndpointContract contract) : IHostedModule
{
    public string Name => "toy.contract-route";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Endpoint(contract);
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
    }

    public void MapRoutes(IEndpointRouteBuilder routes) =>
        routes.MapContract(contract, () => Results.Text("mapped")).AllowAnonymous();
}

/// <summary>
/// docs/specs/platform-hooks-invites.md Q38 (review of #285): a route is mapped from its declared contract, so its
/// method and path follow the declaration and the endpoint carries the contract. No Docker.
/// </summary>
public sealed class EndpointContractRouteTests
{
    private const string Path = "/toy/contract-route";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EndpointContract Declared(string method) =>
        new(method, Path, "toy_contract_route", "Toy route", "A toy route mapped from its contract.", null, null, "Mapped.", [], []);

    private static async Task<WebApplication> StartAsync(EndpointContract contract)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new FinanceModule(), new ContractRouteModule(contract)]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Path);
        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Theory]
    [InlineData("PUT", "POST")]
    [InlineData("PATCH", "PUT")]
    public async Task Q38_the_route_follows_the_declared_method_and_carries_the_contract(string declared, string other)
    {
        var contract = Declared(declared);
        await using var app = await StartAsync(contract);
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, await SendAsync(client, declared));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await SendAsync(client, other));

        IEndpointRouteBuilder routes = app;
        var endpoint = Assert.Single(
            routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>(),
            e => "/" + (e.RoutePattern.RawText ?? "").TrimStart('/') == Path);
        Assert.Equal([declared], endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []);
        Assert.Same(contract, endpoint.Metadata.GetMetadata<EndpointContract>());
    }
}
