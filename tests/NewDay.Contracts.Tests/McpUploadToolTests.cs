using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/mcp-parity.md decision 5 and MP104 (#578 increment 3) on toy upload routes, no Docker: an agent-writable
/// <c>EndpointContract</c> with an <c>Upload</c> is an MCP tool whose input is the form's and the query's members plus
/// <c>fileName</c> and <c>content</c> (standard base64); a call builds the multipart request a REST client would send and
/// the route's own handler answers it. Bad arguments are refused <c>contract.invalid-payload</c> (rules <c>base64</c>,
/// <c>file-name</c>) before the route runs, but only after the route's operation or command is checked (MP22, MP33).
/// </summary>
public sealed class McpUploadToolServingTests
{
    private const string Upload = ToyUploadEndpoints.UploadTool;

    private const string Statements = ToyUploadEndpoints.StatementsTool;

    private static async Task<WebApplication> StartUploadsAsync(ToyUploadRoutesModule routes, ICommandAccessPolicy policy)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new ToyModule(), routes]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(ToyKernel());
        builder.Services.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
        builder.Services.AddSingleton(policy);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>The REST request MP104 compares with: the file part as <c>application/octet-stream</c>, each given field as a text part.</summary>
    private static async Task<JsonNode> RestUploadAsync(HttpClient client, string path, byte[] file, string fileName, string? reason, string? label, bool? simulate)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(part, "file", fileName);
        if (reason is not null)
        {
            content.Add(new StringContent(reason), "reason");
        }

        if (label is not null)
        {
            content.Add(new StringContent(label), "label");
        }

        var url = path + (simulate is { } value ? "?simulate=" + (value ? "true" : "false") : "");
        using var response = await client.PostAsync(url, content, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST {url} must answer 200; got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static JsonObject Arguments(byte[] file, string fileName, string? reason = null, string? label = null, bool? simulate = null)
    {
        var arguments = new JsonObject { ["fileName"] = fileName, ["content"] = Convert.ToBase64String(file) };
        if (reason is not null)
        {
            arguments["reason"] = reason;
        }

        if (label is not null)
        {
            arguments["label"] = label;
        }

        if (simulate is { } value)
        {
            arguments["simulate"] = value;
        }

        return arguments;
    }

    private static JsonObject SingleError(ModelContextProtocol.Protocol.CallToolResult result, string what)
    {
        Assert.True(result.IsError == true, $"{what} must be an error result; got {McpTestClient.Text(result)}");
        return Obj(Assert.Single(Arr(McpTestClient.Structured(result)["errors"])));
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // ---- MP104: the tool's request is the REST request ----------------------------------------------------------------------

    private const string TextAlphabet = "abcdefghijklmnopqrstuvwxyzABCXYZ0123456789 -_.,:;()õäöüÕÄÖÜšž€\n";

    private const string NameAlphabet = "abcdefghijklmnopqrstuvwxyzXYZ0123456789 -_.()õäöüÕ€";

    private static string RandomText(Random random, string alphabet, int min, int max)
    {
        var length = random.Next(min, max + 1);
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = alphabet[random.Next(alphabet.Length)];
        }

        return new string(chars);
    }

    /// <summary>
    /// The cases: every length around base64's padding (1–5 bytes), the 64 KiB edge, and random lengths up to 64 KiB;
    /// random file names (non-ASCII among them, one of 255 characters); a reason, a label and simulate each present or not,
    /// in every combination over the run.
    /// </summary>
    private static IEnumerable<(byte[] File, string FileName, string? Reason, string? Label, bool? Simulate)> Cases()
    {
        var random = new Random(578_104);
        int[] lengths = [1, 2, 3, 4, 5, 64, 65, 1000, 65_535, 65_536, .. Enumerable.Range(0, 14).Select(_ => random.Next(1, 65_537))];
        for (var i = 0; i < lengths.Length; i++)
        {
            var file = new byte[lengths[i]];
            random.NextBytes(file);
            var fileName = i switch
            {
                0 => "S1.xml",
                1 => new string('a', 251) + ".pdf",
                _ => RandomText(random, NameAlphabet, 1, 60).Trim() is { Length: > 0 } name ? name : "x",
            };
            var reason = (i & 1) == 0 ? RandomText(random, TextAlphabet, 1, 80) : null;
            var label = (i & 2) == 0 ? RandomText(random, TextAlphabet, 1, 40) : null;
            bool? simulate = (i % 3) switch { 0 => null, 1 => true, _ => false };
            yield return (file, fileName, reason, label, simulate);
        }
    }

    [Fact]
    public async Task MP104_for_random_files_and_form_values_the_tool_sends_the_route_exactly_what_a_REST_request_sends()
    {
        // [PROPERTY] MP104: the same multipart file bytes, file name and form fields as a REST request built from the same
        // values, and equal answers. The handler echoes what it read, so the answers are the requests.
        var routes = new ToyUploadRoutesModule();
        await using var app = await StartUploadsAsync(routes, CommandRulePolicy.PermitAll());
        using var client = app.GetTestClient();
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var count = 0;

        foreach (var (file, fileName, reason, label, simulate) in Cases())
        {
            var what = $"case {count} ({file.Length} bytes, name '{fileName}', reason {reason is not null}, label {label is not null}, simulate {simulate?.ToString() ?? "none"})";
            var rest = await RestUploadAsync(client, ToyUploadEndpoints.UploadPath, file, fileName, reason, label, simulate);

            var result = await mcp.CallAsync(Upload, Arguments(file, fileName, reason, label, simulate));

            Assert.False(result.IsError == true, $"{what}: the tool must answer; got {McpTestClient.Text(result)}");
            var tool = McpTestClient.Structured(result);
            Assert.True(JsonNode.DeepEquals(rest, tool), $"{what}: the tool's request must be the REST request.{Environment.NewLine}REST: {rest.ToJsonString()}{Environment.NewLine}MCP:  {tool.ToJsonString()}");

            // Equal, and right: the bytes, the name and the fields are the caller's, not equally lost on both sides.
            Assert.Equal(Sha(file), Str(tool["sha256"]));
            Assert.Equal((decimal)file.Length, Num(tool["length"]));
            Assert.Equal(fileName, Str(tool["fileName"]));
            Assert.Equal("application/octet-stream", Str(tool["partContentType"]));
            Assert.Equal(["file"], Strings(tool["fileFields"]));
            string[] fields = [.. new[] { ("label", label), ("reason", reason) }.Where(f => f.Item2 is not null).Select(f => f.Item1)];
            Assert.Equal(fields, Strings(tool["formFields"]));
            Assert.Equal(reason, (string?)tool["reason"]);
            Assert.Equal(label, (string?)tool["label"]);
            Assert.Equal(simulate switch { null => null, true => "true", false => "false" }, (string?)tool["simulate"]);
            count++;
        }

        Assert.Equal(Enumerable.Repeat(Upload, 2 * count), routes.Runs);
    }

    [Fact]
    public async Task Decision_5_an_upload_without_a_form_sends_the_file_alone()
    {
        // Like the attachment upload: the route reads only the file; the tool's input is fileName and content.
        var routes = new ToyUploadRoutesModule();
        await using var app = await StartUploadsAsync(routes, CommandRulePolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var file = Encoding.ASCII.GetBytes("%PDF-1.7\nstatement\n%%EOF\n");

        var result = await mcp.CallAsync(Statements, Arguments(file, "leping 1.pdf"));

        Assert.False(result.IsError == true, McpTestClient.Text(result));
        var echo = McpTestClient.Structured(result);
        Assert.Equal((Sha(file), "leping 1.pdf"), (Str(echo["sha256"]), Str(echo["fileName"])));
        Assert.Empty(Strings(echo["formFields"]));
        Assert.Null((string?)echo["simulate"]);
        Assert.Equal([Statements], routes.Runs);
    }

    // ---- Refusals before the route runs ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("@@notbase64")]
    [InlineData("QUI")]
    [InlineData("QUJD=")]
    [InlineData("-_8A")]
    public async Task MP32_content_that_is_not_standard_padded_base64_is_refused_base64_and_the_route_does_not_run(string content)
    {
        // RFC 4648 §4 with padding: "QUI" is "AB" without its "=", "QUJD=" has a stray "=", "-_" is the URL-safe alphabet.
        var routes = new ToyUploadRoutesModule();
        await using var app = await StartUploadsAsync(routes, CommandRulePolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(Upload, new JsonObject { ["fileName"] = "S1.xml", ["content"] = content, ["reason"] = "November statement" });

        var error = SingleError(result, $"content '{content}'");
        Assert.Equal((ContractErrorCodes.InvalidPayload, "content", "base64"), (Str(error["code"]), Str(error["field"]), Str(error["rule"])));
        Assert.Equal("The file content is not valid base64.", Str(error["message"]));
        Assert.Empty(routes.Runs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(256)]
    public async Task MP32_a_file_name_that_is_empty_or_over_255_characters_is_refused_file_name_and_the_route_does_not_run(int length)
    {
        var routes = new ToyUploadRoutesModule();
        await using var app = await StartUploadsAsync(routes, CommandRulePolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(Upload, Arguments([1, 2, 3], new string('a', length), reason: "November statement"));

        var error = SingleError(result, $"a file name of {length} characters");
        Assert.Equal((ContractErrorCodes.InvalidPayload, "fileName", "file-name"), (Str(error["code"]), Str(error["field"]), Str(error["rule"])));
        Assert.Equal("Give a file name of 1 to 255 characters.", Str(error["message"]));
        Assert.Empty(routes.Runs);
    }

    [Fact]
    public async Task A_file_name_of_one_and_of_255_characters_reaches_the_route()
    {
        var routes = new ToyUploadRoutesModule();
        await using var app = await StartUploadsAsync(routes, CommandRulePolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        foreach (var name in new[] { "a", new string('b', 255) })
        {
            var result = await mcp.CallAsync(Upload, Arguments([1, 2, 3], name));

            Assert.False(result.IsError == true, $"A name of {name.Length} characters is valid; got {McpTestClient.Text(result)}");
            Assert.Equal(name, Str(McpTestClient.Structured(result)["fileName"]));
        }

        Assert.Equal([Upload, Upload], routes.Runs);
    }

    [Theory]
    [InlineData("fileName")]
    [InlineData("content")]
    public async Task Without_the_file_name_or_the_content_the_call_is_refused_invalid_payload_naming_it(string missing)
    {
        var routes = new ToyUploadRoutesModule();
        await using var app = await StartUploadsAsync(routes, CommandRulePolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var arguments = Arguments([1, 2, 3], "S1.xml");
        arguments.Remove(missing);

        var result = await mcp.CallAsync(Upload, arguments);

        Assert.True(result.IsError == true, $"A call without {missing} must be refused; got {McpTestClient.Text(result)}");
        var errors = Arr(McpTestClient.Structured(result)["errors"]).Select(Obj).ToArray();
        Assert.Contains(errors, e => Str(e["code"]) == ContractErrorCodes.InvalidPayload && Str(e["field"]) == missing);
        Assert.Empty(routes.Runs);
    }

    [Fact]
    public async Task An_unknown_argument_is_refused_before_the_file_is_checked_or_decoded()
    {
        // Review of #578 increment 3, m10: the argument names are checked first, so a call with an unknown argument and
        // content that is not base64 is refused for the unknown argument, never for the content.
        var routes = new ToyUploadRoutesModule();
        await using var app = await StartUploadsAsync(routes, CommandRulePolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(Upload, new JsonObject { ["fileName"] = "S1.xml", ["content"] = "@@notbase64", ["extra"] = 1 });

        var error = SingleError(result, "a call with an unknown argument");
        Assert.Equal((ContractErrorCodes.InvalidPayload, "extra", "unknown-argument"), (Str(error["code"]), Str(error["field"]), Str(error["rule"])));
        Assert.Empty(routes.Runs);
    }

    // ---- MP22, MP33: authorization first, then the arguments ----------------------------------------------------------------

    [Fact]
    public async Task MP33_a_caller_refused_the_upload_operation_gets_the_operations_refusal_not_invalid_payload_and_nothing_runs()
    {
        // GR32 for uploads: a refused agent learns nothing about its arguments, not even that the content is not base64.
        var routes = new ToyUploadRoutesModule();
        var policy = CommandRulePolicy.NothingForAgents();
        await using var app = await StartUploadsAsync(routes, policy);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(Upload, new JsonObject { ["fileName"] = "", ["content"] = "@@notbase64", ["extra"] = 1 });

        Assert.True(result.IsError == true, "A refused upload is an error result.");
        var codes = ErrorCodes(McpTestClient.Structured(result));
        Assert.Equal([CommandRulePolicy.OperationCode], codes);
        Assert.Empty(routes.Runs);
        Assert.Equal([("agent-7", ActorKind.Agent, ToyUploadEndpoints.Operation)], policy.CheckedOperations);
    }

    [Fact]
    public async Task MP22_a_caller_refused_the_command_of_a_command_authorized_upload_gets_the_command_policys_refusal_and_nothing_runs()
    {
        var routes = new ToyUploadRoutesModule();
        var policy = CommandRulePolicy.AgentCommands();
        await using var app = await StartUploadsAsync(routes, policy);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(Statements, new JsonObject { ["fileName"] = "", ["content"] = "@@notbase64" });

        Assert.True(result.IsError == true, "A refused upload is an error result.");
        var error = Obj(Assert.Single(Arr(McpTestClient.Structured(result)["errors"])));
        var expected = CommandRulePolicy.Refusal(ToyUploadEndpoints.Command);
        Assert.Equal((expected.Code, expected.Rule), (Str(error["code"]), Str(error["rule"])));
        Assert.Empty(routes.Runs);
        Assert.Equal([("agent-7", ActorKind.Agent, ToyUploadEndpoints.Command)], policy.Checked);
    }

    [Fact]
    public async Task Over_REST_the_upload_route_is_checked_by_its_operation_before_the_handler()
    {
        var routes = new ToyUploadRoutesModule();
        var policy = new CommandRulePolicy((_, _) => true, (_, _) => false);
        await using var app = await StartUploadsAsync(routes, policy);
        using var client = app.GetTestClient();
        using var content = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "S1.xml" } };

        using var response = await client.PostAsync(ToyUploadEndpoints.UploadPath, content, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(CommandRulePolicy.OperationCode, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(routes.Runs);
    }

    // ---- tools/list ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Decision_4_the_upload_tools_are_listed_by_their_operation_or_command_and_are_not_read_only()
    {
        await using (var app = await StartUploadsAsync(new ToyUploadRoutesModule(), CommandRulePolicy.PermitAll()))
        await using (var mcp = await McpTestClient.ConnectAsync(app))
        {
            var tools = await mcp.ListToolsAsync();

            Assert.Equal(
                ["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", Upload, Statements, "list_companies", "get_queue", "query", "get_record", "lookup", "get_principal", "get_history", "search", "get_approval", "describe_read"],
                tools.Select(t => t.Name).ToArray());
            Assert.All(tools.Where(t => t.Name is Upload or Statements), t => Assert.False(t.Annotations?.ReadOnlyHint ?? true, $"{t.Name} changes state: not read-only."));
        }

        // No command for agents: the command-authorized upload goes, the operation-authorized one stays.
        await using (var app = await StartUploadsAsync(new ToyUploadRoutesModule(), CommandRulePolicy.AgentCommands()))
        await using (var mcp = await McpTestClient.ConnectAsync(app))
        {
            Assert.Equal(["simulate", "explain", "execute_plan", Upload, "list_companies", "get_queue", "query", "get_record", "lookup", "get_principal", "get_history", "search", "get_approval", "describe_read"], (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray());
        }

        // Every command but no operation for agents: the other way round.
        var noOperations = new CommandRulePolicy((_, _) => true, (caller, _) => caller.Context.Actor.Kind != ActorKind.Agent);
        await using (var app = await StartUploadsAsync(new ToyUploadRoutesModule(), noOperations))
        await using (var mcp = await McpTestClient.ConnectAsync(app))
        {
            Assert.Equal(
                ["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", Statements, "list_companies", "get_queue", "query", "get_record", "lookup", "get_principal", "get_history", "search", "get_approval", "describe_read"],
                (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray());
        }
    }
}

/// <summary>
/// docs/specs/mcp-parity.md decisions 5, 8 and 12, MP3 and MP102 (#578 increment 3), no host: the generated upload tools
/// and their OpenAPI operations, on the toy upload routes and on the shipped catalog.
/// </summary>
public sealed class McpUploadToolGenerationTests
{
    private static ContractSet Toy() =>
        ContractSet.Generate(ModuleCatalog.Build([new ToyModule(), new ToyUploadRoutesModule()]));

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static JsonObject Tool(JsonNode mcp, string name) =>
        Arr(mcp["tools"]).Select(Obj).SingleOrDefault(t => Str(t["name"]) == name)
        ?? throw new InvalidOperationException($"No MCP tool {name}.");

    private static bool? Hint(JsonObject tool, string hint) => tool["annotations"]?[hint]?.GetValue<bool>();

    private static JsonObject Property(JsonObject input, string name) => Obj(Obj(input["properties"])[name]);

    /// <summary>The input every upload tool shares: fileName 1–255, content base64 at most 13 981 016 characters, both required.</summary>
    private static void AssertFileArguments(JsonObject tool)
    {
        var name = Str(tool["name"]);
        var input = Obj(tool["inputSchema"]);
        Assert.Equal(["object"], Types(input["type"]));
        Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, $"{name} must refuse unknown arguments.");
        Assert.Equal(["content", "fileName"], Strings(input["required"]).Order(StringComparer.Ordinal).ToArray());

        var fileName = Property(input, "fileName");
        Assert.Equal(["string"], Types(fileName["type"]));
        Assert.Equal((1m, 255m), (Num(fileName["minLength"]), Num(fileName["maxLength"])));

        var content = Property(input, "content");
        Assert.Equal(["string"], Types(content["type"]));
        Assert.Equal(13_981_016m, Num(content["maxLength"]));
        Assert.Equal(4 * ((global::NewDay.Contracts.McpUploads.MaxFileBytes + 2) / 3), (long)Num(content["maxLength"]));

        Assert.Matches(ProviderSchema.ToolName(), name);
        ProviderSchema.AssertSafe(input, name);
        Assert.False(Hint(tool, "readOnlyHint") ?? true, $"{name} changes state: not read-only.");
        Assert.False(Hint(tool, "destructiveHint") ?? true, $"{name} destroys nothing.");
        Assert.False(Obj(input["properties"]).ContainsKey("provenance"), $"{name} takes its reason as a form member, not the provenance envelope (decision 5).");

        // The upload description note (Labels): standard base64, at most 10 MiB, larger files through REST.
        var description = Str(tool["description"]);
        Assert.Contains("base64", description, StringComparison.Ordinal);
        Assert.Contains("10 MiB", description, StringComparison.Ordinal);
        Assert.Contains("REST", description, StringComparison.Ordinal);
    }

    // ---- Toy ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Decision_5_the_toy_upload_tool_takes_the_form_and_query_members_plus_fileName_and_content()
    {
        var tool = Tool(Toy().ToMcpTools(), ToyUploadEndpoints.UploadTool);
        var input = Obj(tool["inputSchema"]);

        Assert.Equal(["content", "fileName", "label", "reason", "simulate"], Keys(input["properties"]));
        Assert.Contains("boolean", Types(Property(input, "simulate")["type"]));
        Assert.Contains("string", Types(Property(input, "reason")["type"]));
        Assert.Contains("string", Types(Property(input, "label")["type"]));
        AssertFileArguments(tool);
    }

    [Fact]
    public void Decision_5_an_upload_without_form_or_query_takes_fileName_and_content_only()
    {
        var tool = Tool(Toy().ToMcpTools(), ToyUploadEndpoints.StatementsTool);

        Assert.Equal(["content", "fileName"], Keys(Obj(tool["inputSchema"])["properties"]));
        AssertFileArguments(tool);
    }

    [Fact]
    public void Decision_5_the_toy_upload_is_a_multipart_operation_in_OpenAPI_with_the_file_field_and_the_form_members()
    {
        var openApi = Toy().ToOpenApi();

        var operation = Obj(openApi["paths"]?[ToyUploadEndpoints.UploadPath]?["post"]);
        Assert.Equal(ToyUploadEndpoints.UploadTool, Str(operation["operationId"]));
        Assert.Equal(ToyUploadEndpoints.Operation, Str(operation["x-operation"]));
        var schema = MultipartSchema(openApi, operation);
        Assert.Equal(["file", "label", "reason"], Keys(schema["properties"]));
        Assert.Contains("file", Strings(schema["required"]));
        Assert.DoesNotContain("reason", Strings(schema["required"]));
        Assert.Contains(Arr(operation["parameters"]).Select(Obj), p => Str(p["name"]) == "simulate" && Str(p["in"]) == "query");

        var statements = Obj(openApi["paths"]?[ToyUploadEndpoints.StatementsPath]?["post"]);
        Assert.Equal(ToyUploadEndpoints.Command, Str(statements["x-command"]));
        Assert.Equal(["file"], Keys(MultipartSchema(openApi, statements)["properties"]));
    }

    /// <summary>The multipart/form-data schema of an operation (resolved when it is a reference), its file field a binary string, and no JSON body.</summary>
    internal static JsonObject MultipartSchema(JsonObject openApi, JsonObject operation)
    {
        var content = Obj(operation["requestBody"]?["content"]);
        Assert.Equal(["multipart/form-data"], content.Select(c => c.Key).ToArray());
        var schema = Obj(content["multipart/form-data"]?["schema"]);
        if (schema["$ref"] is JsonValue reference)
        {
            schema = Obj(openApi["components"]?["schemas"]?[reference.GetValue<string>().Split('/')[^1]]);
        }

        var file = Obj(Obj(schema["properties"])["file"]);
        Assert.Equal(["string"], Types(file["type"]));
        Assert.Equal("binary", Str(file["format"]));
        return schema;
    }

    // ---- Shipped: MP3 and the two other upload tools -----------------------------------------------------------------------

    [Fact]
    public void MP3_upload_bank_statement_takes_fileName_content_reason_and_simulate_and_is_idempotent_not_read_only()
    {
        var tool = Tool(Shipped().ToMcpTools(), "upload_bank_statement");
        var input = Obj(tool["inputSchema"]);

        Assert.Equal(["content", "fileName", "reason", "simulate"], Keys(input["properties"]));
        Assert.Contains("boolean", Types(Property(input, "simulate")["type"]));
        Assert.Contains("string", Types(Property(input, "reason")["type"]));
        AssertFileArguments(tool);
        Assert.True(Hint(tool, "idempotentHint"), "A file already imported is a duplicate: the upload is idempotent.");
        Assert.Equal("Upload a bank statement", Str(tool["title"]));
        Assert.Contains("reason", Str(tool["description"]), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decision_5_upload_inbox_file_takes_fileName_content_and_reason()
    {
        var tool = Tool(Shipped().ToMcpTools(), "upload_inbox_file");

        Assert.Equal(["content", "fileName", "reason"], Keys(Obj(tool["inputSchema"])["properties"]));
        AssertFileArguments(tool);
        Assert.Equal("Upload a file to the inbox", Str(tool["title"]));
        Assert.Contains("reason", Str(tool["description"]), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MP34_upload_attachment_content_takes_fileName_and_content_and_no_other_field()
    {
        var tool = Tool(Shipped().ToMcpTools(), "upload_attachment_content");

        Assert.Equal(["content", "fileName"], Keys(Obj(tool["inputSchema"])["properties"]));
        AssertFileArguments(tool);
        Assert.Equal("Upload an attachment's content", Str(tool["title"]));
    }

    [Fact]
    public void Decision_5_the_upload_routes_are_multipart_operations_in_the_shipped_OpenAPI_with_their_authorization_and_answers()
    {
        var openApi = Shipped().ToOpenApi();

        var bank = Obj(openApi["paths"]?["/bank/statements"]?["post"]);
        Assert.Equal("upload_bank_statement", Str(bank["operationId"]));
        Assert.Equal("bank-statement.import", Str(bank["x-command"]));
        Assert.Equal(["file", "reason"], Keys(MultipartSchema(openApi, bank)["properties"]));
        Assert.Contains(Arr(bank["parameters"]).Select(Obj), p => Str(p["name"]) == "simulate" && Str(p["in"]) == "query");
        Assert.Equal("#/components/schemas/StatementUploadResponse", Str(bank["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]));

        var inbox = Obj(openApi["paths"]?["/files"]?["post"]);
        Assert.Equal("upload_inbox_file", Str(inbox["operationId"]));
        Assert.Equal("files.upload", Str(inbox["x-operation"]));
        Assert.Equal(["file", "reason"], Keys(MultipartSchema(openApi, inbox)["properties"]));
        Assert.Equal("#/components/schemas/FileUploadResponse", Str(inbox["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]));

        var attachment = Obj(openApi["paths"]?["/attachments/content"]?["post"]);
        Assert.Equal("upload_attachment_content", Str(attachment["operationId"]));
        Assert.Equal("attachment.upload", Str(attachment["x-operation"]));
        Assert.Equal(["file"], Keys(MultipartSchema(openApi, attachment)["properties"]));
        Assert.Equal("#/components/schemas/UploadedContent", Str(attachment["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]));
        var uploaded = Obj(openApi["components"]?["schemas"]?["UploadedContent"]);
        Assert.Equal(["duplicate", "fileName", "length", "mediaType", "sha256"], Keys(uploaded["properties"]));
    }

    [Fact]
    public void MP102_the_three_upload_tools_are_provider_safe_and_their_names_unique()
    {
        var tools = Arr(Shipped().ToMcpTools()["tools"]).Select(Obj).ToArray();
        var names = tools.Select(t => Str(t["name"])).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        foreach (var name in new[] { "upload_bank_statement", "upload_inbox_file", "upload_attachment_content" })
        {
            Assert.Single(names, n => n == name);
            ProviderSchema.AssertSafe(Obj(tools.Single(t => Str(t["name"]) == name)["inputSchema"]), name);
        }

        Assert.DoesNotContain("upload_file", names);
    }
}
