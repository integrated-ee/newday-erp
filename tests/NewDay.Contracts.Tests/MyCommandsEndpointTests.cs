using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/ui-permissions.md U65 (#244): <c>GET /me/commands</c> on the toy module answers the commands the
/// command access policy accepts from the caller, in ordinal order, and is generated into OpenAPI with the other reads.
/// The list is the policy's answer, not a second rule: a policy that refuses a command the scopes would cover must
/// leave it out.
/// </summary>
public sealed class MyCommandsEndpointTests
{
    private static async Task<JsonObject> GetListAsync(HttpClient client)
    {
        using var response = await client.GetAsync(ReadPaths.MyCommands, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {ReadPaths.MyCommands} must answer 200; got {(int)response.StatusCode}: {text}");
        return Obj(JsonNode.Parse(text));
    }

    [Fact]
    public async Task U65_lists_exactly_the_commands_the_policy_allows_in_ordinal_order()
    {
        // toy.open-account sorts after toy.deposit; toy.issue-invoice (between them) is refused by the policy.
        await using var app = await StartAsync(ToyKernel(), s =>
        {
            s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
            s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["toy.open-account", "toy.deposit"]));
        });
        using var client = app.GetTestClient();

        var body = await GetListAsync(client);

        Assert.Equal(new[] { "toy.deposit", "toy.open-account" }, Strings(body["commands"]));
    }

    [Fact]
    public async Task U65_a_different_policy_gives_a_different_list()
    {
        // Guards against a list built from the contracts alone (or from scopes) instead of the policy.
        await using var app = await StartAsync(ToyKernel(), s =>
        {
            s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
            s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["toy.issue-invoice"]));
        });
        using var client = app.GetTestClient();

        var body = await GetListAsync(client);

        Assert.Equal(new[] { "toy.issue-invoice" }, Strings(body["commands"]));
        Assert.Equal(new[] { "commands" }, Keys(body));
    }

    [Fact]
    public async Task U65_without_a_policy_in_Testing_every_toy_command_is_listed()
    {
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        using var client = app.GetTestClient();

        var body = await GetListAsync(client);

        Assert.Equal(new[] { "toy.deposit", "toy.issue-invoice", "toy.open-account" }, Strings(body["commands"]));
    }

    [Fact]
    public async Task U64_nobody_signed_in_is_401()
    {
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ICallerContext>(FakeCallerContext.Anonymous()));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(ReadPaths.MyCommands, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task U65_the_read_writes_nothing_and_runs_no_command()
    {
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        using var client = app.GetTestClient();

        _ = await GetListAsync(client);

        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public void U65_OpenAPI_documents_GET_me_commands_with_its_response()
    {
        var openApi = ToyContracts().ToOpenApi();
        var paths = Obj(openApi["paths"]);

        Assert.True(paths.ContainsKey(ReadPaths.MyCommands), "GET /me/commands must be described in OpenAPI.");
        var get = Obj(Obj(paths[ReadPaths.MyCommands])["get"]);
        Assert.Equal("list_my_commands", Str(get["operationId"]));
        var responses = Obj(get["responses"]);
        Assert.True(responses.ContainsKey("401"), "Not signed in must be documented.");
        var schema = Obj(Obj(Obj(Obj(responses["200"])["content"])["application/json"])["schema"]);
        Assert.Equal("#/components/schemas/" + nameof(MyCommandsResponse), Str(schema["$ref"]));

        var component = Obj(Obj(Obj(openApi["components"])["schemas"])[nameof(MyCommandsResponse)]);
        var commands = Obj(Obj(component["properties"])["commands"]);
        Assert.Contains("array", Types(commands["type"]));
        Assert.Contains("string", Types(Obj(commands["items"])["type"]));
    }
}
