using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/mcp-parity.md decision 5, decision 9 and MP36 (#578 increment 3) on the shipped host in Testing on
/// TestServer, no database: the three upload routes are declared, mapped with <c>MapContract</c> and named by their tool;
/// the bank route has the attachment route's request-size limit (50 MiB and the multipart framing); <c>/mcp</c> alone has
/// a 16 MiB limit; none of the three is on the allow-list any more. No Docker.
/// </summary>
public sealed class McpUploadRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<WebApplication> StartShippedAsync()
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [.. global::NewDay.Server.Distribution.Modules()]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static bool SamePath(string? a, string b) =>
        string.Equals((a ?? "").TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static RouteEndpoint Route(RouteEndpoint[] routes, string method, string path) =>
        Assert.Single(routes, r => SamePath(r.RoutePattern.RawText, path)
            && (r.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(method, StringComparer.OrdinalIgnoreCase) ?? false));

    /// <summary>Decision 5's table: route, tool, field, REST limit, form, query, and the operation or command.</summary>
    public static TheoryData<string, string, long, string?, string?, string?, string?> Uploads() => new()
    {
        { "/bank/statements", "upload_bank_statement", BankServer.MaxStatementBytes, nameof(UploadReasonForm), nameof(StatementUploadQuery), null, "bank-statement.import" },
        { "/files", "upload_inbox_file", InboxLimits.MaxBytes, nameof(UploadReasonForm), null, InboxServer.UploadOperation, null },
        { "/attachments/content", "upload_attachment_content", AttachmentUploads.MaxBytes, null, null, AttachmentUploads.Operation, null },
    };

    [Theory]
    [MemberData(nameof(Uploads))]
    public async Task Decision_5_each_upload_route_is_mapped_with_MapContract_from_its_declaration_and_named_by_its_tool(
        string path, string tool, long maxBytes, string? form, string? query, string? operation, string? command)
    {
        await using var app = await StartShippedAsync();
        var route = Route(McpParityTests.RoutesOf(app), "POST", path);

        var contract = route.Metadata.GetMetadata<EndpointContract>();
        Assert.True(contract is not null, $"POST {path} must carry its declaration.");
        Assert.Equal((tool, "POST", true, false), (contract.OperationId, contract.Method, contract.AgentWritable, contract.AgentReadable));
        Assert.Equal((operation, command), (contract.Operation, contract.Command));
        Assert.True(contract.Upload is not null, $"POST {path} takes a multipart file.");
        Assert.Equal(("file", maxBytes), (contract.Upload.Field, contract.Upload.MaxBytes));
        Assert.Equal(form, contract.Upload.Form?.Name);
        Assert.Equal(query, contract.Query?.Name);
        Assert.Null(contract.Request);
        Assert.True(route.Metadata.GetMetadata<ContractRouteMarker>() is not null, $"POST {path} must be mapped with MapContract (GR30).");
        Assert.Equal(tool, route.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName);
        Assert.DoesNotContain(McpParity.AllowList, e => e.Method == "POST" && SamePath(e.Path, path));
    }

    [Fact]
    public async Task Decision_5_the_declarations_the_modules_publish_are_the_ones_the_routes_carry()
    {
        await using var app = await StartShippedAsync();
        var routes = McpParityTests.RoutesOf(app);

        foreach (var declared in new[] { BankRoutes.UploadStatement, InboxRoutes.UploadFile, DocumentRoutes.AttachmentContentUpload })
        {
            var carried = Route(routes, declared.Method, declared.Path).Metadata.GetMetadata<EndpointContract>();
            Assert.True(carried is not null && McpParity.SameEndpoint(declared, carried), $"{declared.Method} {declared.Path} must carry {declared.OperationId}'s declaration.");
            Assert.Equal(declared.Upload, carried.Upload);
        }

        // POST /files is renamed: no route is still called upload_file.
        Assert.DoesNotContain(routes, r => r.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "upload_file");
    }

    [Fact]
    public async Task Decision_5_the_bank_route_has_the_request_size_limit_of_its_50_MiB_like_the_attachment_route()
    {
        // MultipartUpload.RequestLimit(BankServer.MaxStatementBytes): the same file limit as attachments (both 50 MiB), so
        // the same request limit. Without it Kestrel's default (about 28.6 MiB) refused larger statements.
        Assert.Equal(AttachmentUploads.MaxBytes, BankServer.MaxStatementBytes);
        await using var app = await StartShippedAsync();
        var routes = McpParityTests.RoutesOf(app);

        var bank = Route(routes, "POST", "/bank/statements").Metadata.GetMetadata<IRequestSizeLimitMetadata>();
        var attachments = Route(routes, "POST", "/attachments/content").Metadata.GetMetadata<IRequestSizeLimitMetadata>();

        Assert.True(bank is not null, "POST /bank/statements must carry its request size limit.");
        Assert.True(attachments is not null, "POST /attachments/content keeps its request size limit.");
        Assert.Equal(attachments.MaxRequestBodySize, bank.MaxRequestBodySize);
        Assert.True(bank.MaxRequestBodySize > BankServer.MaxStatementBytes, "The limit leaves room for the multipart framing.");
    }

    [Fact]
    public async Task MP36_only_the_MCP_endpoint_has_the_16_MiB_request_limit()
    {
        await using var app = await StartShippedAsync();
        var routes = McpParityTests.RoutesOf(app);

        var mcp = Route(routes, "POST", ContractEndpoints.McpPath).Metadata.GetMetadata<IRequestSizeLimitMetadata>();

        Assert.Equal(McpLargeRequestGate.RequestLimitBytes, mcp?.MaxRequestBodySize);
        Assert.Equal(16L * 1024 * 1024, McpLargeRequestGate.RequestLimitBytes);
        var others = routes.Where(r => !SamePath(r.RoutePattern.RawText, ContractEndpoints.McpPath)
            && r.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize == McpLargeRequestGate.RequestLimitBytes);
        Assert.Empty(others.Select(r => r.RoutePattern.RawText));

        // The command routes keep the server's default.
        Assert.Null(Route(routes, "POST", "/commands/{name}").Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);
    }
}
