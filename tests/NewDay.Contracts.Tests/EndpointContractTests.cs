using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>The request body of the toy endpoint (spec Q29).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Text">The greeting.</param>
/// <param name="AnswerBy">When an answer is due; optional.</param>
public sealed record ToyGreetingRequest(Guid CommandId, string Text, DateOnly? AnswerBy);

/// <summary>The answer of the toy endpoint (spec Q29).</summary>
/// <param name="GreetingId">The greeting.</param>
/// <param name="Answer">The answer.</param>
/// <param name="AnsweredOn">When it was answered.</param>
public sealed record ToyGreetingAnswer(Guid GreetingId, string Answer, DateOnly AnsweredOn);

/// <summary>A module that declares the given endpoint contracts and nothing else.</summary>
public sealed class DeclaringModule(string name, params EndpointContract[] endpoints) : IModule
{
    public string Name => name;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var endpoint in endpoints)
        {
            builder.Endpoint(endpoint);
        }
    }
}

/// <summary>
/// docs/specs/platform-hooks-invites.md Q27–Q31 (#285): HTTP endpoints outside the generic surface are declared by their
/// module as data and generated into the OpenAPI from their C# records, like every other contract (design rule 5); the
/// invite link endpoint is one of them. No Docker.
/// </summary>
public sealed class EndpointContractTests
{
    private const string LinkPath = "/api/identity/invitations/{invitationId}/link";
    private const string ToyPath = "/toy/greetings/{greetingId}/answer";

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static EndpointContract ToyEndpoint(
        string method = "POST",
        string path = ToyPath,
        string operationId = "answer_greeting",
        IReadOnlyList<EndpointParameter>? parameters = null) =>
        new(
            method,
            path,
            operationId,
            "Answer a greeting",
            "Answers a toy greeting.",
            typeof(ToyGreetingRequest),
            typeof(ToyGreetingAnswer),
            "The answer.",
            parameters ?? [new EndpointParameter("greetingId", typeof(Guid), "The greeting.")],
            [new EndpointRefusal(403, "Not allowed (toy.not-allowed)."), new EndpointRefusal(422, "Refused (toy.refused).")]);

    private static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new InvalidOperationException($"{what} must be a JSON object; got {node?.ToJsonString() ?? "nothing"}");

    private static string? Ref(JsonNode? content) => content?["application/json"]?["schema"]?["$ref"]?.GetValue<string>();

    private static string[] Types(JsonNode? schema) => schema?["type"] switch
    {
        JsonArray many => [.. many.Select(t => t!.GetValue<string>())],
        JsonValue one => [one.GetValue<string>()],
        _ => [],
    };

    private static string CamelCase(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    /// <summary>The record's members as the wire names them, in declaration order.</summary>
    private static string[] WireMembers(Type record) =>
        [.. record.GetConstructors().Single().GetParameters().Select(p => CamelCase(p.Name!))];

    private static void AssertRecordSchema(JsonObject schemas, Type record)
    {
        var schema = Obj(schemas[record.Name], $"components.schemas.{record.Name}");
        var properties = Obj(schema["properties"], $"{record.Name}.properties");
        Assert.Equal(WireMembers(record), properties.Select(p => p.Key).ToArray());
        Assert.Equal(WireMembers(record).Order(StringComparer.Ordinal), ((JsonArray)schema["required"]!).Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.False(schema["additionalProperties"]?.GetValue<bool>() ?? true, $"{record.Name} must not allow additional properties");
    }

    // ---- Q27: the link endpoint is in the generated OpenAPI ----------------------------------------------------------------

    [Fact]
    public void Q27_the_link_endpoint_is_in_the_generated_OpenAPI_with_its_records_and_refusals()
    {
        var openApi = Shipped().ToOpenApi();

        var path = Obj(openApi["paths"]?[LinkPath], "paths." + LinkPath);
        Assert.Equal(["post"], path.Select(p => p.Key).ToArray());
        var post = Obj(path["post"], "post");
        Assert.Equal("create_invitation_link", post["operationId"]?.GetValue<string>());
        Assert.Equal(["identity"], ((JsonArray)post["tags"]!).Select(t => t!.GetValue<string>()).ToArray());
        Assert.False(string.IsNullOrWhiteSpace(post["summary"]?.GetValue<string>()), "The operation needs a summary");

        var parameter = Assert.Single((JsonArray)post["parameters"]!);
        Assert.Equal(("invitationId", "path", true), (parameter!["name"]?.GetValue<string>(), parameter["in"]?.GetValue<string>(), parameter["required"]?.GetValue<bool>()));
        Assert.Equal(("string", "uuid"), (parameter["schema"]?["type"]?.GetValue<string>(), parameter["schema"]?["format"]?.GetValue<string>()));

        Assert.True(post["requestBody"]?["required"]?.GetValue<bool>(), "The body is required");
        Assert.Equal("#/components/schemas/" + nameof(InvitationLinkRequest), Ref(post["requestBody"]?["content"]));

        var responses = Obj(post["responses"], "responses");
        Assert.Equal(["200", "400", "401", "403", "409", "422", "503"], responses.Select(r => r.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("#/components/schemas/" + nameof(InvitationLink), Ref(responses["200"]?["content"]));
        foreach (var status in new[] { "400", "401", "403", "409", "422", "503" })
        {
            Assert.Equal("#/components/schemas/ErrorResponse", Ref(responses[status]?["content"]));
            Assert.False(string.IsNullOrWhiteSpace(responses[status]?["description"]?.GetValue<string>()), $"Refusal {status} needs a description");
        }

        // The 403 names both client refusals, so a client knows what each means.
        var forbidden = responses["403"]!["description"]!.GetValue<string>();
        Assert.Contains(IdentityErrors.LinkNeedsPerson, forbidden, StringComparison.Ordinal);
        Assert.Contains(IdentityErrors.LinkNeedsWebApp, forbidden, StringComparison.Ordinal);
    }

    [Fact]
    public void Q27_the_checked_in_OpenAPI_has_the_link_endpoint()
    {
        var file = Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.OpenApi);
        var checkedIn = JsonNode.Parse(File.ReadAllText(file))!;

        Assert.Equal("create_invitation_link", checkedIn["paths"]?[LinkPath]?["post"]?["operationId"]?.GetValue<string>());
        Assert.NotNull(checkedIn["components"]?["schemas"]?[nameof(InvitationLink)]);
        Assert.NotNull(checkedIn["components"]?["schemas"]?[nameof(InvitationLinkRequest)]);
    }

    // ---- Q28: the schemas come from the C# records ----------------------------------------------------------------------

    [Fact]
    public void Q28_the_request_and_answer_schemas_are_generated_from_the_records()
    {
        var schemas = Obj(Shipped().ToOpenApi()["components"]?["schemas"], "components.schemas");

        AssertRecordSchema(schemas, typeof(InvitationLinkRequest));
        AssertRecordSchema(schemas, typeof(InvitationLink));

        var request = schemas[nameof(InvitationLinkRequest)]!["properties"]!;
        Assert.Equal(["commandId"], ((JsonObject)request).Select(p => p.Key).ToArray());
        Assert.Equal(("string", "uuid"), (request["commandId"]?["type"]?.GetValue<string>(), request["commandId"]?["format"]?.GetValue<string>()));

        var answer = schemas[nameof(InvitationLink)]!["properties"]!;
        Assert.Equal(["invitationId", "link", "expiresOn"], ((JsonObject)answer).Select(p => p.Key).ToArray());
        Assert.Equal("uuid", answer["invitationId"]?["format"]?.GetValue<string>());
        Assert.Equal(["string"], Types(answer["link"]));
        Assert.Equal(("string", "date"), (answer["expiresOn"]?["type"]?.GetValue<string>(), answer["expiresOn"]?["format"]?.GetValue<string>()));
    }

    // ---- Q29: any module can declare one; generated, and in the fingerprint ---------------------------------------------

    [Fact]
    public void Q29_a_module_declared_endpoint_is_generated_from_its_records_and_changes_the_fingerprint()
    {
        var with = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.endpoint", ToyEndpoint())]));
        var without = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.endpoint")]));
        var openApi = with.ToOpenApi();

        var post = Obj(openApi["paths"]?[ToyPath]?["post"], "paths." + ToyPath + ".post");
        Assert.Equal("answer_greeting", post["operationId"]?.GetValue<string>());
        Assert.Equal(["toy.endpoint"], ((JsonArray)post["tags"]!).Select(t => t!.GetValue<string>()).ToArray());
        Assert.Equal("Answer a greeting", post["summary"]?.GetValue<string>());
        Assert.Equal("Answers a toy greeting.", post["description"]?.GetValue<string>());
        var parameter = Assert.Single((JsonArray)post["parameters"]!);
        Assert.Equal(("greetingId", "path", true, "uuid"), (parameter!["name"]?.GetValue<string>(), parameter["in"]?.GetValue<string>(), parameter["required"]?.GetValue<bool>(), parameter["schema"]?["format"]?.GetValue<string>()));
        Assert.Equal("#/components/schemas/" + nameof(ToyGreetingRequest), Ref(post["requestBody"]?["content"]));
        var responses = Obj(post["responses"], "responses");
        Assert.Equal(["200", "403", "422"], responses.Select(r => r.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("The answer.", responses["200"]?["description"]?.GetValue<string>());
        Assert.Equal("#/components/schemas/" + nameof(ToyGreetingAnswer), Ref(responses["200"]?["content"]));
        Assert.Equal("Refused (toy.refused).", responses["422"]?["description"]?.GetValue<string>());
        Assert.Equal("#/components/schemas/ErrorResponse", Ref(responses["403"]?["content"]));

        var schemas = Obj(openApi["components"]?["schemas"], "components.schemas");
        AssertRecordSchema(schemas, typeof(ToyGreetingRequest));
        AssertRecordSchema(schemas, typeof(ToyGreetingAnswer));
        var answerBy = schemas[nameof(ToyGreetingRequest)]!["properties"]!["answerBy"];
        Assert.Contains("null", Types(answerBy));
        Assert.Equal("date", answerBy?["format"]?.GetValue<string>());
        Assert.Equal(["string"], Types(schemas[nameof(ToyGreetingAnswer)]!["properties"]!["answeredOn"]));

        Assert.Null(without.ToOpenApi()["paths"]?[ToyPath]);
        Assert.NotEqual(without.Version, with.Version);
        Assert.NotEqual(without.ToOpenApi()["info"]?["version"]?.GetValue<string>(), openApi["info"]?["version"]?.GetValue<string>());
    }

    [Fact]
    public void Q29_the_catalog_lists_declared_endpoints_with_their_module_in_registration_order()
    {
        var second = ToyEndpoint(method: "GET", path: "/toy/greetings/{greetingId}", operationId: "get_greeting");
        var catalog = ModuleCatalog.Build([new DeclaringModule("toy.a", ToyEndpoint()), new DeclaringModule("toy.b", second)]);

        Assert.Equal(
            [("toy.a", "POST", ToyPath), ("toy.b", "GET", "/toy/greetings/{greetingId}")],
            catalog.Endpoints.Select(e => (e.Module, e.Contract.Method, e.Contract.Path)).ToArray());
    }

    // ---- Q30: inconsistent declarations are catalog problems ---------------------------------------------------------------

    private static ModuleCatalogException Refused(params IModule[] modules) =>
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(modules));

    [Fact]
    public void Q30_a_path_parameter_without_a_declaration_is_refused()
    {
        var error = Refused(new DeclaringModule("toy.a", ToyEndpoint(parameters: [])));

        Assert.Contains(error.Problems, p => p.Contains("toy.a", StringComparison.Ordinal) && p.Contains("greetingId", StringComparison.Ordinal));
    }

    [Fact]
    public void Q30_a_declared_parameter_that_is_not_in_the_path_is_refused()
    {
        var error = Refused(new DeclaringModule("toy.a", ToyEndpoint(parameters:
            [new EndpointParameter("greetingId", typeof(Guid), "The greeting."), new EndpointParameter("languageCode", typeof(string), "Not in the path.")])));

        Assert.Contains(error.Problems, p => p.Contains("toy.a", StringComparison.Ordinal) && p.Contains("languageCode", StringComparison.Ordinal));
    }

    [Fact]
    public void Q30_the_same_method_and_path_from_two_modules_is_refused_naming_both()
    {
        var error = Refused(
            new DeclaringModule("toy.a", ToyEndpoint(operationId: "answer_a")),
            new DeclaringModule("toy.b", ToyEndpoint(operationId: "answer_b")));

        Assert.Contains(error.Problems, p => p.Contains(ToyPath, StringComparison.Ordinal) && p.Contains("toy.a", StringComparison.Ordinal) && p.Contains("toy.b", StringComparison.Ordinal));
    }

    [Fact]
    public void Q30_the_same_path_with_another_method_is_allowed_but_the_same_operation_id_is_refused()
    {
        var allowed = ModuleCatalog.Build([new DeclaringModule("toy.a", ToyEndpoint(), ToyEndpoint(method: "DELETE", operationId: "forget_answer"))]);
        Assert.Equal(2, allowed.Endpoints.Count);

        var error = Refused(
            new DeclaringModule("toy.a", ToyEndpoint()),
            new DeclaringModule("toy.b", ToyEndpoint(path: "/toy/other/{greetingId}")));

        Assert.Contains(error.Problems, p => p.Contains("answer_greeting", StringComparison.Ordinal) && p.Contains("toy.a", StringComparison.Ordinal) && p.Contains("toy.b", StringComparison.Ordinal));
    }

    [Fact]
    public void Q30_an_unknown_method_or_a_relative_path_is_refused()
    {
        var method = Refused(new DeclaringModule("toy.a", ToyEndpoint(method: "FETCH")));
        Assert.Contains(method.Problems, p => p.Contains("toy.a", StringComparison.Ordinal) && p.Contains("FETCH", StringComparison.Ordinal));

        var path = Refused(new DeclaringModule("toy.a", ToyEndpoint(path: "toy/x", parameters: [])));
        Assert.Contains(path.Problems, p => p.Contains("toy.a", StringComparison.Ordinal) && p.Contains("toy/x", StringComparison.Ordinal));
    }

    // ---- Q31: not an MCP tool, not UI metadata ------------------------------------------------------------------------------

    [Fact]
    public void Q31_the_link_endpoint_is_no_MCP_tool_and_no_UI_metadata()
    {
        var shipped = Shipped();
        Assert.NotNull(shipped.ToOpenApi()["paths"]?[LinkPath]);

        var tools = shipped.ToMcpTools().ToJsonString();
        var ui = shipped.ToUiMetadata().ToJsonString();
        foreach (var text in new[] { tools, ui })
        {
            Assert.DoesNotContain("create_invitation_link", text, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(InvitationLinkRequest), text, StringComparison.Ordinal);
            Assert.DoesNotContain("/invitations/{invitationId}/link", text, StringComparison.Ordinal);
        }
    }

    // ---- Q36: the declared answers (the host tests check them against the endpoint) ------------------------------------

    [Fact]
    public void Q36_the_link_endpoint_declares_its_401_400_and_503_answers_with_typed_errors()
    {
        var responses = Obj(Shipped().ToOpenApi()["paths"]?[LinkPath]?["post"]?["responses"], "responses");

        Assert.Equal("#/components/schemas/ErrorResponse", Ref(responses["401"]?["content"]));
        Assert.Contains(AccessErrorCodes.Unauthenticated, responses["401"]?["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        Assert.Contains("invitationId", responses["400"]?["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        var unavailable = Obj(responses["503"], "responses.503");
        Assert.Equal("#/components/schemas/ErrorResponse", Ref(unavailable["content"]));
        Assert.Contains(ContractErrorCodes.KernelUnavailable, unavailable["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
    }

    // ---- Q37: collisions with the generic surface, command tools and other declarations --------------------------------

    private static ContractGenerationException GenerationRefused(params IModule[] modules) =>
        Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build(modules)).ToOpenApi());

    private static string AllProblems(ContractGenerationException error) => error.Message + "\n" + string.Join("\n", error.Problems);

    [Fact]
    public void Q37_a_path_that_is_a_generic_path_with_other_parameter_names_is_refused()
    {
        var error = GenerationRefused(new DeclaringModule("toy.endpoint", ToyEndpoint(
            method: "GET",
            path: "/records/{a}/{b}",
            operationId: "toy_record",
            parameters: [new EndpointParameter("a", typeof(string), "A."), new EndpointParameter("b", typeof(string), "B.")])));

        var text = AllProblems(error);
        Assert.Contains("/records/{a}/{b}", text, StringComparison.Ordinal);
        Assert.Contains("/records/{entity}/{id}", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("toy_deposit")]
    [InlineData("toy_deposit_simulate")]
    [InlineData("get_principal")]
    public void Q37_an_operation_id_of_a_command_tool_or_a_generic_operation_is_refused(string operationId)
    {
        var error = GenerationRefused(new Toy.ToyModule(), new DeclaringModule("toy.endpoint", ToyEndpoint(operationId: operationId)));

        Assert.Contains(operationId, AllProblems(error), StringComparison.Ordinal);
    }

    [Fact]
    public void Q37_two_declared_paths_that_differ_only_in_parameter_names_are_one_route()
    {
        var error = Refused(
            new DeclaringModule("toy.a", ToyEndpoint(method: "GET", path: "/toy/{a}", operationId: "toy_a", parameters: [new EndpointParameter("a", typeof(Guid), "A.")])),
            new DeclaringModule("toy.b", ToyEndpoint(method: "GET", path: "/toy/{b}", operationId: "toy_b", parameters: [new EndpointParameter("b", typeof(Guid), "B.")])));

        Assert.Contains(error.Problems, p => (p.Contains("/toy/{a}", StringComparison.Ordinal) || p.Contains("/toy/{b}", StringComparison.Ordinal))
            && p.Contains("toy.a", StringComparison.Ordinal) && p.Contains("toy.b", StringComparison.Ordinal));
    }
}
