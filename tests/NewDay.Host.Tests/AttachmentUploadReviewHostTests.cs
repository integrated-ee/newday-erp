using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Platform;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Review of #371 (spec docs/specs/file-upload.md decision 12, FU2, FU4a): <c>GET /me/commands</c> lists the route
/// operation <c>attachment.upload</c> exactly when the caller may use it; uploads of the same new bytes at the same
/// time store them once; a malformed or DTD-carrying upload is a typed 4xx, never a 500. Needs Docker.
/// </summary>
public sealed class AttachmentUploadReviewHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly byte[] P1 = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< >>\nstream\nreview of #371\nendstream\n%%EOF\n");

    private sealed record Started(WebApplication App, HttpClient Client) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Started> StartAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-upload-review-" + Guid.NewGuid().ToString("N"))}"],
            UploadHost.Modules());
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        return new Started(app, app.GetTestClient());
    }

    private static async Task<string> SignInAsync(HttpClient client, string scopes)
    {
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        return (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
    }

    private static async Task<string[]> MyCommandsAsync(Started host, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReadPaths.MyCommands);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return [.. JsonNode.Parse(text)!["commands"]!.AsArray().Select(n => (string)n!)];
    }

    private static HttpRequestMessage Upload(string token, HttpContent content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, AttachmentUploads.Route) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return request;
    }

    private static MultipartFormDataContent FileContent(byte[] file, string name)
    {
        var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(part, "file", name);
        return content;
    }

    [Fact]
    public async Task Decision12_me_commands_lists_attachment_upload_only_when_the_caller_may_use_it()
    {
        await using var host = await StartAsync();
        var withDocuments = await SignInAsync(host.Client, "openid setup.admin documents.write inbox.write");
        var withoutDocuments = await SignInAsync(host.Client, "openid setup.admin inbox.write");

        var listed = await MyCommandsAsync(host, withDocuments);
        var notListed = await MyCommandsAsync(host, withoutDocuments);

        Assert.Contains(AttachmentUploads.Operation, listed);
        Assert.Contains("attachment.add", listed);
        Assert.Contains("files.upload", listed);
        Assert.DoesNotContain(AttachmentUploads.Operation, notListed);
        Assert.DoesNotContain("attachment.add", notListed);
        Assert.Contains("files.upload", notListed);
        Assert.Equal(listed.Order(StringComparer.Ordinal).ToArray(), listed);
    }

    [Fact]
    public async Task FU2_the_same_new_bytes_uploaded_at_the_same_time_are_stored_once_and_answered_once_as_new()
    {
        await using var host = await StartAsync();
        var token = await SignInAsync(host.Client, "openid setup.admin documents.write");

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            using var content = FileContent(P1, $"copy-{i}.pdf");
            using var request = Upload(token, content);
            using var response = await host.Client.SendAsync(request, Ct);
            return response.StatusCode;
        }));

        Assert.Equal(1, answers.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(5, answers.Count(s => s == HttpStatusCode.OK));
    }

    [Fact]
    public async Task FU4a_an_upload_with_a_dtd_that_defaults_an_xhtml_namespace_is_415()
    {
        await using var host = await StartAsync();
        var token = await SignInAsync(host.Client, "openid setup.admin documents.write");
        var xml = Encoding.UTF8.GetBytes("""<?xml version="1.0"?><!DOCTYPE doc [<!ATTLIST doc xmlns CDATA "http://www.w3.org/1999/xhtml">]><doc><script>alert(1)</script></doc>""");

        using var content = FileContent(xml, "e-invoice.xml");
        using var request = Upload(token, content);
        using var response = await host.Client.SendAsync(request, Ct);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnsupportedMediaType, text);
        Assert.Contains("attachment.type-not-allowed", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_malformed_multipart_body_is_400_not_500()
    {
        await using var host = await StartAsync();
        var token = await SignInAsync(host.Client, "openid setup.admin documents.write");
        var body = new StringContent("--b\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.pdf\"\r\n\r\n%PDF-1.7 no closing boundary", Encoding.ASCII);
        body.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=b");

        using var request = Upload(token, body);
        using var response = await host.Client.SendAsync(request, Ct);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
    }

    [Fact]
    public async Task A_boundary_over_its_limit_is_400_malformed_not_413()
    {
        await using var host = await StartAsync();
        var token = await SignInAsync(host.Client, "openid setup.admin documents.write");
        var boundary = new string('b', 71);
        var body = new StringContent($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.pdf\"\r\n\r\n%PDF-1.7\r\n--{boundary}--\r\n", Encoding.ASCII);
        body.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=" + boundary);

        using var request = Upload(token, body);
        using var response = await host.Client.SendAsync(request, Ct);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        Assert.Contains("contract.invalid-payload", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Slow_uploads_that_never_finish_hold_no_slot_so_a_fifth_upload_is_stored()
    {
        await using var host = await StartAsync();
        var token = await SignInAsync(host.Client, "openid setup.admin documents.write");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // More hanging bodies than there are slots: each sends the start of a file and then nothing more.
        var hanging = Enumerable.Range(0, MultipartUploadSlots + 2).Select(async i =>
        {
            using var request = Upload(token, new NeverEndingFile($"slow-{i}.pdf"));
            try
            {
                using var response = await host.Client.SendAsync(request, stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException)
            {
                // Cancelled at the end of the test.
            }
        }).ToArray();
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

        using var content = FileContent(P1, "fast.pdf");
        using var fast = Upload(token, content);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await host.Client.SendAsync(fast, timeout.Token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await stop.CancelAsync();
        await Task.WhenAll(hanging);
    }

    [Fact]
    public async Task Decision12_a_role_that_may_attach_but_not_upload_is_refused_by_the_route_and_not_offered_it()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: UploadHost.Modules());

        // Bookkeeping may link files but not store new bytes.
        await host.UpdateIdentityAsync(async db =>
        {
            var bookkeeping = await db.PermissionSets.SingleAsync(p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", Ct);
            bookkeeping.Commands = [.. bookkeeping.Commands, "attachment.add"];
        });
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, "openid documents.write")).RequireAccessToken();
        var started = new Started(host.App, host.Client);

        var listed = await MyCommandsAsync(started, accountant);
        using var content = FileContent(P1, "invoice.pdf");
        using var request = Upload(accountant, content);
        using var refused = await host.Client.SendAsync(request, Ct);

        Assert.Contains("attachment.add", listed);
        Assert.DoesNotContain(AttachmentUploads.Operation, listed);
        var text = await refused.Content.ReadAsStringAsync(Ct);
        Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"{(int)refused.StatusCode}: {text}");
        Assert.Contains(AccessErrorCodes.NotPermitted, text, StringComparison.Ordinal);

        // Granted the operation too, the role is offered it and the route stores the file.
        await host.UpdateIdentityAsync(async db =>
        {
            var bookkeeping = await db.PermissionSets.SingleAsync(p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", Ct);
            bookkeeping.Commands = [.. bookkeeping.Commands, AttachmentUploads.Operation];
        });
        Assert.Contains(AttachmentUploads.Operation, await MyCommandsAsync(started, accountant));
        using var again = FileContent(P1, "invoice.pdf");
        using var allowed = Upload(accountant, again);
        using var stored = await host.Client.SendAsync(allowed, Ct);
        // This host keeps the default blob folder, which other runs may have filled: stored now (201) or before (200).
        Assert.True(stored.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)stored.StatusCode}: {await stored.Content.ReadAsStringAsync(Ct)}");
    }

    private const int MultipartUploadSlots = 4;

    /// <summary>A multipart body that sends its headers and the start of a PDF, then waits until the request is cancelled.</summary>
    private sealed class NeverEndingFile : HttpContent
    {
        private readonly string _boundary = "slow-" + Guid.NewGuid().ToString("N");
        private readonly string _name;

        public NeverEndingFile(string name)
        {
            _name = name;
            Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=" + _boundary);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            var start = Encoding.ASCII.GetBytes($"--{_boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{_name}\"\r\nContent-Type: application/pdf\r\n\r\n%PDF-1.7\n");
            await stream.WriteAsync(start, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

/// <summary>Review of #371: the local blob store's put-if-absent never replaces a blob, also when two writers race.</summary>
public sealed class LocalFolderBlobStorePutIfAbsentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "newday-blobs-once-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task The_first_put_writes_and_later_ones_keep_it()
    {
        var store = new LocalFolderBlobStore(_root);
        var key = new BlobKey("t-1", "c-1/sha256/ab/abc");

        Assert.True(await store.PutIfAbsentAsync(key, new MemoryStream([1, 2, 3]), Ct));
        Assert.False(await store.PutIfAbsentAsync(key, new MemoryStream([9, 9]), Ct));

        await using var stream = await store.OpenReadAsync(key, Ct);
        using var read = new MemoryStream();
        await stream!.CopyToAsync(read, Ct);
        Assert.Equal(new byte[] { 1, 2, 3 }, read.ToArray());
    }

    [Fact]
    public async Task Racing_writers_write_once_and_leave_no_temporary_files()
    {
        var store = new LocalFolderBlobStore(_root);
        var key = new BlobKey("t-1", "c-1/sha256/cd/cde");

        var written = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => store.PutIfAbsentAsync(key, new MemoryStream(new byte[4096]), Ct), Ct)));

        Assert.Equal(1, written.Count(w => w));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp", SearchOption.AllDirectories));
    }
}
