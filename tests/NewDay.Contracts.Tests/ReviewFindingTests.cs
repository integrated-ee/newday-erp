using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

// Added by the implementer for the code-reviewer's findings on the first implementation.

/// <summary>An address used twice in one command, so the schema exporter writes a $ref for the second use.</summary>
public sealed record Address(
    [Label("en", "Street")] string Street,
    [Scale(2)] decimal Distance);

[ContractName("refs.ship")]
public sealed record Ship(
    Guid CommandId,
    [Label("en", "Billing address")] Address Billing,
    [Label("en", "Shipping address")] Address Shipping) : Command(CommandId);

[ContractName("refs.return")]
public sealed record Return(
    Guid CommandId,
    Address? Pickup,
    Address Destination) : Command(CommandId);

[ContractName("refs.shipped")]
public sealed record Shipped(Address Billing, Address Shipping) : Event;

public sealed class RefModule : IModule
{
    public string Name => "refs";

    public void Register(IModuleBuilder builder) =>
        builder.Event<Shipped>()
            .Projection<Address>("refs.address", (state, _) => state)
            .Handle<Ship>((c, _) => Decision.Emit(StreamId.For("refs.address", c.CommandId), new Shipped(c.Billing, c.Shipping)))
            .Handle<Return>((_, _) => Decision.None);
}

/// <summary>Review major 1: member names match exactly, as the schema names them.</summary>
public sealed class ExactMemberNameTests
{
    [Fact]
    public void A_member_in_another_case_is_refused_even_when_it_would_hide_a_scale_violation()
    {
        var input = new JsonObject { ["commandId"] = Guid.NewGuid(), ["accountNo"] = "A1", ["AMOUNT"] = 12.345m };

        var result = CommandReader.Read(ToyContracts().FindCommand("toy.deposit")!, JsonSerializer.SerializeToElement(input));

        Assert.Null(result.Command);
        Assert.Equal(ContractErrorCodes.InvalidPayload, Assert.Single(result.Errors).Code);
    }

    [Theory]
    [InlineData("1e-30")]
    [InlineData("1.0000000000000000000000000000001")]
    [InlineData("0.001")]
    [InlineData("1234.5e-3")]
    public void Decimals_are_counted_on_the_token_not_on_a_rounded_decimal(string amount)
    {
        var json = $$"""{"commandId":"{{Guid.NewGuid()}}","accountNo":"A1","amount":{{amount}}}""";

        var result = CommandReader.Read(ToyContracts().FindCommand("toy.deposit")!, JsonElement.Parse(json));

        var error = Assert.Single(result.Errors);
        Assert.Equal("amount", error.Field);
        Assert.Equal("scale", error.Rule);
    }

    [Theory]
    [InlineData("1.5e1")]
    [InlineData("100e-2")]
    [InlineData("12.3400")]
    [InlineData("-7")]
    public void Tokens_within_the_scale_are_read(string amount)
    {
        var json = $$"""{"commandId":"{{Guid.NewGuid()}}","accountNo":"A1","amount":{{amount}}}""";

        Assert.True(CommandReader.Read(ToyContracts().FindCommand("toy.deposit")!, JsonElement.Parse(json)).Succeeded);
    }
}

/// <summary>Review major 2: a record type used twice must not leave a $ref behind in any output.</summary>
public sealed class RepeatedTypeTests
{
    private static readonly ContractSet Contracts = ContractSet.Generate(ModuleCatalog.Build([new RefModule()]));

    [Fact]
    public void The_second_use_of_a_type_has_the_full_shape_and_its_own_label_in_every_schema()
    {
        var command = Contracts.FindCommand("refs.ship")!;
        foreach (var schema in new[] { command.Schema(), command.ToolInputSchema() })
        {
            Assert.DoesNotContain("$ref", schema.ToJsonString(), StringComparison.Ordinal);
            var shipping = Obj(Obj(schema["properties"])["shipping"]);
            Assert.Equal("Shipping address", Str(shipping["title"]));
            Assert.Equal(["distance", "street"], Keys(shipping["properties"]));
        }

        Assert.Equal(2, Num(Obj(Obj(Obj(Obj(command.Schema()["properties"])["shipping"])["properties"])["distance"])["x-scale"]));
    }

    [Fact]
    public void Form_fields_and_the_scale_check_cover_the_second_use()
    {
        var command = Contracts.FindCommand("refs.ship")!;
        Assert.Contains(command.Fields, f => f.Path == "shipping.distance" && f.Scale == 2);

        var input = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["billing"] = new JsonObject { ["street"] = "A", ["distance"] = 1.5m },
            ["shipping"] = new JsonObject { ["street"] = "B", ["distance"] = 1.555m },
        };
        var error = Assert.Single(CommandReader.Read(command, JsonSerializer.SerializeToElement(input)).Errors);
        Assert.Equal("shipping.distance", error.Field);
    }

    [Fact]
    public void A_type_used_nullable_then_required_keeps_each_use_s_own_nullability()
    {
        var properties = Obj(Contracts.FindCommand("refs.return")!.Schema()["properties"]);

        Assert.Contains("null", Types(Obj(properties["pickup"])["type"]));
        Assert.DoesNotContain("null", Types(Obj(properties["destination"])["type"]));
    }

    [Fact]
    public void Every_ref_in_the_openapi_documents_points_into_components()
    {
        foreach (var document in new[] { Contracts.ToOpenApi(), ToyContracts().ToOpenApi() })
        {
            var refs = Refs(document).ToArray();
            Assert.NotEmpty(refs);
            Assert.All(refs, r => Assert.StartsWith("#/components/schemas/", r, StringComparison.Ordinal));
            var schemas = Obj(Obj(document["components"])["schemas"]);
            Assert.All(refs, r => Assert.True(schemas.ContainsKey(r["#/components/schemas/".Length..]), r));
        }
    }

    private static IEnumerable<string> Refs(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => p.Key == "$ref" ? [p.Value!.GetValue<string>()] : Refs(p.Value)),
        JsonArray a => a.SelectMany(Refs),
        _ => [],
    };
}

/// <summary>Review major 3 and minor 3: the stand-ins fail closed outside development; only JSON bodies run commands.</summary>
public sealed class FailClosedTests
{
    [Fact]
    public async Task Outside_development_a_real_caller_without_a_policy_is_refused_and_nothing_runs()
    {
        var spy = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(spy, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()), environment: "Production");
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 10m));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(["auth.no-access-policy"], ErrorCodes(await BodyAsync(response)));
        Assert.Empty(spy.Calls);
    }

    [Fact]
    public async Task A_body_that_is_not_declared_as_json_is_refused_with_415()
    {
        var kernel = ToyKernel();
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        using var content = new StringContent(Payloads.Deposit(Guid.NewGuid(), "A-1", 10m).ToJsonString(), Encoding.UTF8, "text/plain");

        using var response = await client.PostAsync("/commands/toy.deposit", content, Ct);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal([ContractErrorCodes.UnsupportedMediaType], ErrorCodes(await BodyAsync(response)));
        Assert.DoesNotContain(kernel.Log, e => e.Event is Deposited);
    }
}

/// <summary>Review major 5: the tenant overlay decides what can be called, not only what is listed.</summary>
public sealed class OverlayAppliesToCallsTests
{
    [Fact]
    public async Task A_command_the_overlay_leaves_out_cannot_be_called()
    {
        var replacement = ContractSet.Generate(ModuleCatalog.Build([new VersionModule<RenameV2>()]));
        var kernel = ToyKernel();
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ITenantContractOverlay>(new ReplacingOverlay(replacement)));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 10m));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(kernel.Log, e => e.Event is Deposited);
    }

    [Fact]
    public void A_tenant_schema_replaces_one_command_and_versions_the_set()
    {
        var contracts = ToyContracts();
        var tenant = contracts.WithCommandSchemas("t7", c => c.Name == "toy.deposit"
            ? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["extra"] = new JsonObject { ["type"] = "string", ["x-labels"] = new JsonObject { ["en"] = "Extra" } } } }
            : null);

        Assert.Equal(contracts.Version + "+t7", tenant.Version);
        Assert.Equal(["extra"], Keys(tenant.FindCommand("toy.deposit")!.ToolInputSchema()["properties"]));
        Assert.Equal(contracts.FindCommand("toy.issue-invoice")!.Schema().ToJsonString(), tenant.FindCommand("toy.issue-invoice")!.Schema().ToJsonString());
    }
}
