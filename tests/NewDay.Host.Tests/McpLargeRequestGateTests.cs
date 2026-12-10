using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Platform;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpUploadKit;

namespace NewDay.Host.Tests;

/// <summary>
/// The tests that hold the process-wide upload slots and the host's large-request gate: they run alone, after the
/// parallel tests, so no other upload shares their slots.
/// </summary>
[CollectionDefinition(nameof(UploadSlotsGroup), DisableParallelization = true)]
public sealed class UploadSlotsGroup;

/// <summary>
/// docs/specs/mcp-parity.md decision 5, MP35, MP37, MP38 and MP39 (#578 increment 3) on the real host with identity on
/// TestServer and PostgreSQL (needs Docker): <c>McpLargeRequestGate</c> admits a <c>/mcp</c> request with a body over
/// 1 MiB (a Content-Length over 1 MiB, or a body without one once more than 1 MiB of it is read) only with one of its 2 slots, at most 1 per caller (the principal), and answers
/// 503 <c>upload.busy</c> with <c>Retry-After: 10</c> otherwise; small requests pass; it runs after authentication; while it
/// holds a slot the request's minimum body data rate is 64 KiB/s after 5 s; its slots are never the routes' upload slots.
/// Requests are held in progress by bodies the test sends piece by piece (<see cref="HeldMcpBody"/>), never by timing.
/// G is the admin's MCP agent, P the admin on the web app (a person on MCP), A the accountant's MCP agent: three callers.
/// </summary>
[Collection(nameof(UploadSlotsGroup))]
public sealed class McpLargeRequestGateTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string UploadInboxFile = "upload_inbox_file";

    private const int TwoMiB = 2 * 1024 * 1024;

    private sealed record World(IdentityTestHost Host, string G, string P, string A) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> StartAsync(string? blobRoot = null, Action<IServiceCollection>? services = null)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: UploadHost.Modules(),
            settings: ["Storage:BlobRoot=" + (blobRoot ?? NewBlobRoot())],
            services: services);
        try
        {
            await GivenAsync(KernelOf(host), Demo, EstonianDemoCompany.Plan(Demo, 2026));
            var g = (await host.SignInMcpAsync(DevTenant.Admin, "openid inbox.write")).RequireAccessToken();
            var p = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin inbox.write")).RequireAccessToken();
            var a = (await host.SignInMcpAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
            return new World(host, g, p, a);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static string NewBlobRoot() => Path.Combine(Path.GetTempPath(), "newday-mcp-gate-" + Guid.NewGuid().ToString("N"));

    /// <summary>A <c>tools/call</c> of <c>upload_inbox_file</c> with a PDF of <paramref name="bytes"/> bytes, unique by <paramref name="marker"/>.</summary>
    private static HttpContent Upload(int bytes, string marker) =>
        McpWire.Json(McpWire.ToolCall(2, UploadInboxFile, new JsonObject
        {
            ["fileName"] = marker + ".pdf",
            ["content"] = Convert.ToBase64String(Pdf(bytes, marker)),
            ["reason"] = "Supplier invoice for the inbox",
        }));

    /// <summary>The tool result of an admitted upload; fails unless it is a successful upload.</summary>
    private static async Task<JsonObject> UploadedAsync(HttpResponseMessage response, string what)
    {
        var result = await McpWire.ToolResultAsync(response, what);
        Assert.True(result["isError"]?.GetValue<bool>() != true, $"{what}: the upload must run; got {result.ToJsonString()}");
        var answer = Obj(result["structuredContent"]);
        Assert.True(Guid.TryParse(Str(answer["itemId"]), out _), $"{what}: the answer names the item; got {answer.ToJsonString()}");
        return answer;
    }

    /// <summary>A <c>tools/list</c> padded to 2 MiB with a declared Content-Length: large, sent whole.</summary>
    private static HttpContent LargeToolsList() => new HeldMcpBody(TwoMiB, McpWire.ToolsList, declareLength: true, hold: false);

    private static async Task AssertToolsListedAsync(HttpResponseMessage response, string what)
    {
        var message = await McpWire.MessageAsync(response, what);
        Assert.Contains(Arr(message["result"]?["tools"]).Select(Obj), t => Str(t["name"]) == UploadInboxFile);
    }

    // ---- MP35: two in all ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MP35_with_two_large_requests_of_other_callers_in_progress_a_large_upload_is_503_upload_busy_and_a_small_request_passes()
    {
        // [SCENARIO] MP35
        await using var world = await StartAsync();
        await using var byP = await McpWire.HoldAsync(world.Client, world.P);
        await using var byA = await McpWire.HoldAsync(world.Client, world.A);

        using (var busy = await McpWire.SendAsync(world.Client, world.G, Upload(TwoMiB, "MP35-1")))
        {
            await McpWire.AssertBusyAsync(busy, "G's 2 MiB upload with both slots taken");
        }

        using (var small = await McpWire.SendAsync(world.Client, world.G, McpWire.Json(McpWire.ToolsList)))
        {
            await AssertToolsListedAsync(small, "G's small tools/list with both slots taken");
        }

        // A body without a Content-Length takes a slot only once more than 1 MiB of it is read (spec amendment of 9 Dec
        // 2026): a small one runs even with both slots taken.
        using (var unknown = await McpWire.SendAsync(world.Client, world.G, McpWire.JsonWithoutLength(McpWire.ToolsList)))
        {
            await AssertToolsListedAsync(unknown, "G's small tools/list without a Content-Length with both slots taken");
        }

        // The held requests were admitted: they answer once their bodies arrive, and free their slots.
        using (var p = await byP.FinishAsync())
        {
            await AssertToolsListedAsync(p, "P's held request");
        }

        using (var a = await byA.FinishAsync())
        {
            // A (the accountant's agent, customer.write) may not upload to the inbox: only that a tools/list came back.
            var message = await McpWire.MessageAsync(a, "A's held request");
            Assert.True(message["result"]?["tools"] is JsonArray, $"A's held request must answer tools/list; got {message.ToJsonString()}");
        }

        using var admitted = await McpWire.SendAsync(world.Client, world.G, Upload(TwoMiB, "MP35-2"));
        await UploadedAsync(admitted, "G's 2 MiB upload once the slots are free");
        using var unknownNow = await McpWire.SendAsync(world.Client, world.G, McpWire.JsonWithoutLength(McpWire.ToolsList));
        await AssertToolsListedAsync(unknownNow, "G's tools/list without a Content-Length once the slots are free");
    }

    // ---- MP37: one per caller ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MP37_with_one_large_request_of_G_in_progress_G_gets_503_and_another_caller_runs()
    {
        // [SCENARIO] MP37: one slot of two is free, but not for G.
        await using var world = await StartAsync();
        await using var held = await McpWire.HoldAsync(world.Client, world.G);

        using (var second = await McpWire.SendAsync(world.Client, world.G, Upload(TwoMiB, "MP37-G")))
        {
            await McpWire.AssertBusyAsync(second, "G's second large request");
        }

        using (var other = await McpWire.SendAsync(world.Client, world.P, Upload(TwoMiB, "MP37-P")))
        {
            var answer = await UploadedAsync(other, "P's large request while G holds one");
            Assert.False((bool?)answer["duplicate"], "P's file is new.");
        }

        using var done = await held.FinishAsync();
        await AssertToolsListedAsync(done, "G's held request");
    }

    // ---- MP38: the body data rate, and anonymous bodies ----------------------------------------------------------------------

    [Fact]
    public async Task MP38_a_request_holding_a_slot_gets_a_minimum_body_rate_of_64_KiB_per_second_after_5_seconds_and_a_small_one_does_not()
    {
        // [SCENARIO] MP38, the rate as the gate sets it. TestServer has no data-rate feature of its own, so a stand-in
        // records what the gate sets; Kestrel enforces it (McpLargeRequestKestrelTests shows it end to end).
        var recorder = new RateFeatureRecorder();
        await using var world = await StartAsync(services: s => s.AddSingleton<IStartupFilter>(recorder));
        const long twelveMiB = 12L * 1024 * 1024;

        await using (var held = await McpWire.HoldAsync(world.Client, world.G, bodyBytes: twelveMiB))
        {
            var feature = Assert.Single(recorder.Features, f => f.ContentLength == twelveMiB);
            Assert.True(feature.MinDataRate is not null, "A request holding a gate slot must get a minimum body data rate.");
            Assert.Equal(64d * 1024, feature.MinDataRate.BytesPerSecond);
            Assert.Equal(TimeSpan.FromSeconds(5), feature.MinDataRate.GracePeriod);

            using var small = await McpWire.SendAsync(world.Client, world.G, McpWire.Json(McpWire.ToolsList));
            await AssertToolsListedAsync(small, "a small request");
            var smallFeature = Assert.Single(recorder.Features, f => f.ContentLength == Encoding.UTF8.GetByteCount(McpWire.ToolsList));
            Assert.Null(smallFeature.MinDataRate);

            using var finished = await held.FinishAsync();
            await AssertToolsListedAsync(finished, "the held request");
        }
    }

    [Fact]
    public async Task MP38_a_large_request_that_ends_mid_body_frees_its_slot()
    {
        // [SCENARIO] MP38: Kestrel ends a request that is too slow; the gate's slot must come back. Here the client goes
        // away mid-body, which ends the request on the server the same way.
        await using var world = await StartAsync();
        await using var held = await McpWire.HoldAsync(world.Client, world.G, bodyBytes: 12L * 1024 * 1024);

        await held.AbortAsync();

        // The same caller may hold one large request: once the ended one has let go, G's next is admitted.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (true)
        {
            using var next = await McpWire.SendAsync(world.Client, world.G, Upload(TwoMiB, "MP38-" + Guid.NewGuid().ToString("N")[..8]));
            if (next.StatusCode != HttpStatusCode.ServiceUnavailable)
            {
                await UploadedAsync(next, "G's large request after its ended one");
                break;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "The ended request's gate slot was not freed within 15 s.");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task MP38_an_anonymous_large_body_is_refused_401_before_it_is_read_and_takes_no_slot()
    {
        // [SCENARIO] MP38, the anonymous client.
        await using var world = await StartAsync();
        var body = new HeldMcpBody(12L * 1024 * 1024, McpWire.ToolsList, declareLength: true, hold: false);

        using (var anonymous = await McpWire.SendAsync(world.Client, token: null, body))
        {
            var sent = body.Sent;
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.True(sent < 1024 * 1024, $"The body must not be read before the 401; {sent} bytes were taken.");
        }

        // Both slots are free: two callers' large requests are admitted at once.
        await using var byG = await McpWire.HoldAsync(world.Client, world.G);
        await using var byP = await McpWire.HoldAsync(world.Client, world.P);
        using var g = await byG.FinishAsync();
        using var p = await byP.FinishAsync();
        await AssertToolsListedAsync(g, "G's held request");
        await AssertToolsListedAsync(p, "P's held request");
    }

    [Fact]
    public async Task MP38_where_the_server_cannot_set_the_rate_a_trickled_body_is_ended_by_the_gate_and_its_slot_freed()
    {
        // Review of #578 increment 3, M1: Kestrel's HTTP/2 and HTTP/3 refuse a per-request rate (NotSupportedException).
        // The gate then ends a body not read in full by 5 s plus its length at 64 KiB/s itself, and frees the slot.
        await using var world = await StartAsync(services: s => s.AddSingleton<IStartupFilter>(new UnsupportedRateFeature()));
        const long length = (1024 + 128) * 1024;
        var started = DateTimeOffset.UtcNow;
        await using var held = await McpWire.HoldAsync(world.Client, world.G, bodyBytes: length);

        using (var busy = await McpWire.SendAsync(world.Client, world.G, LargeToolsList()))
        {
            await McpWire.AssertBusyAsync(busy, "G's second large request while the trickled one holds G's slot");
        }

        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            using var next = await McpWire.SendAsync(world.Client, world.G, LargeToolsList());
            if (next.StatusCode != HttpStatusCode.ServiceUnavailable)
            {
                await AssertToolsListedAsync(next, "G's large request after the trickled one was ended");
                break;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "The trickled request was not ended within 60 s.");
            await Task.Delay(250, Ct);
        }

        // 5 s of grace plus 1.125 MiB at 64 KiB/s is 23 s; the slot came back with the end, not before.
        Assert.True(DateTimeOffset.UtcNow - started >= TimeSpan.FromSeconds(20), "The trickled request was ended before its deadline.");
        await Assert.ThrowsAnyAsync<Exception>(held.FinishAsync);
    }

    [Fact]
    public async Task An_authenticated_large_request_whose_caller_does_not_resolve_is_refused_401_before_its_body_is_read_and_takes_no_slot()
    {
        // Review of #578 increment 3, M2: the handler would refuse such a caller, so the gate refuses it with no slot taken.
        await using var world = await StartAsync(services: UnresolvedOnHeader.Install);
        var body = new HeldMcpBody(12L * 1024 * 1024, McpWire.ToolsList, declareLength: true, hold: false);
        using var request = McpWire.Post(world.G, body);
        request.Headers.Add(UnresolvedOnHeader.Header, "1");

        using (var refused = await world.Client.SendAsync(request, Ct))
        {
            var sent = body.Sent;
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.True(sent < 1024 * 1024, $"The body must not be read before the 401; {sent} bytes were taken.");
        }

        // Both slots are free: two callers' large requests are admitted at once.
        await using var byG = await McpWire.HoldAsync(world.Client, world.G);
        await using var byP = await McpWire.HoldAsync(world.Client, world.P);
        using var g = await byG.FinishAsync();
        using var p = await byP.FinishAsync();
        await AssertToolsListedAsync(g, "G's held request");
        await AssertToolsListedAsync(p, "P's held request");
    }

    // ---- Bodies of unknown length (orchestrator ruling, #633 gate) ----------------------------------------------------------

    [Fact]
    public async Task With_both_slots_held_by_other_callers_many_parallel_small_calls_of_one_caller_all_run_with_or_without_a_Content_Length()
    {
        // A small request never takes a slot, so it is never upload.busy, however many large requests run; a body of unknown
        // length counts only once it grows past 1 MiB.
        await using var world = await StartAsync();
        await using var byP = await McpWire.HoldAsync(world.Client, world.P);
        await using var byA = await McpWire.HoldAsync(world.Client, world.A);

        var calls = Enumerable.Range(0, 20)
            .Select(async i =>
            {
                using var response = await McpWire.SendAsync(
                    world.Client, world.G, i % 2 == 0 ? McpWire.JsonWithoutLength(McpWire.ToolsList) : McpWire.Json(McpWire.ToolsList));
                await AssertToolsListedAsync(response, $"G's small call {i} ({(i % 2 == 0 ? "no Content-Length" : "Content-Length")}) with both slots held");
            })
            .ToArray();
        await Task.WhenAll(calls);

        using var p = await byP.FinishAsync();
        await AssertToolsListedAsync(p, "P's held request");
    }

    [Fact]
    public async Task A_body_of_unknown_length_that_grows_past_1_MiB_is_503_upload_busy_with_no_slot_free_and_admitted_with_one()
    {
        await using var world = await StartAsync();
        await using (var byP = await McpWire.HoldAsync(world.Client, world.P))
        await using (var byA = await McpWire.HoldAsync(world.Client, world.A))
        {
            using (var busy = await McpWire.SendAsync(world.Client, world.G, new HeldMcpBody(TwoMiB, McpWire.ToolsList, declareLength: false, hold: false)))
            {
                await McpWire.AssertBusyAsync(busy, "G's 2 MiB body of unknown length with both slots taken");
            }

            using var p = await byP.FinishAsync();
            await AssertToolsListedAsync(p, "P's held request");
        }

        // One slot is free (A's request has ended too): the same body is admitted and runs.
        using var admitted = await McpWire.SendAsync(world.Client, world.G, new HeldMcpBody(TwoMiB, McpWire.ToolsList, declareLength: false, hold: false));
        await AssertToolsListedAsync(admitted, "G's 2 MiB body of unknown length with a slot free");
    }

    // ---- MP39: the gate's slots are not the routes' -------------------------------------------------------------------------

    [Fact]
    public async Task MP39_with_every_route_upload_slot_held_the_gate_admits_the_upload_the_route_answers_upload_busy_and_the_gate_slot_is_released()
    {
        // [SCENARIO] MP39: four REST uploads hold the routes' slots (MultipartUpload.MaxConcurrent, 4) while they store.
        // The route waits for a slot (MultipartUpload.SlotWait, 30 s) and answers upload.busy; nothing deadlocks.
        const int routeSlots = 4;
        var blobRoot = NewBlobRoot();
        var store = new HoldingBlobStore(new LocalFolderBlobStore(blobRoot), routeSlots);
        await using var world = await StartAsync(blobRoot, s => s.AddSingleton<IBlobStore>(store));
        store.Holding = true;
        var rest = Enumerable.Range(0, routeSlots)
            .Select(i => RestUploadAsync(world.Client, "/files", world.P, Pdf(4096, "MP39-rest-" + i), $"rest-{i}.pdf"))
            .ToArray();
        try
        {
            await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);

            using var busy = await McpWire.SendAsync(world.Client, world.G, Upload(TwoMiB, "MP39-G1"));

            // Admitted by the gate (an HTTP 200 JSON-RPC answer, not the gate's 503), refused by the route as over REST.
            var result = await McpWire.ToolResultAsync(busy, "G's upload with every route slot held");
            Assert.True(result["isError"]?.GetValue<bool>(), $"The route must refuse; got {result.ToJsonString()}");
            Assert.Equal("upload.busy", Str(Obj(Assert.Single(Arr(result["structuredContent"]?["errors"])))["code"]));
        }
        finally
        {
            store.Holding = false;
            store.Release.TrySetResult();
        }

        foreach (var upload in rest)
        {
            using var response = await upload;
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        // The gate slot was released with the refusal: the same caller's large upload is admitted and runs.
        using var again = await McpWire.SendAsync(world.Client, world.G, Upload(TwoMiB, "MP39-G2"));
        await UploadedAsync(again, "G's upload once the route slots are free");
    }
}

/// <summary>
/// Installs a stand-in for Kestrel's <see cref="IHttpMinRequestBodyDataRateFeature"/> on every <c>/mcp</c> request (the
/// test server has none) and keeps each, so a test can read what the gate set.
/// </summary>
internal sealed class RateFeatureRecorder : IStartupFilter
{
    public ConcurrentQueue<RecordingRateFeature> Features { get; } = new();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            if (context.Request.Path.StartsWithSegments(ContractEndpoints.McpPath, StringComparison.OrdinalIgnoreCase))
            {
                var feature = new RecordingRateFeature(context.Request.ContentLength);
                context.Features.Set<IHttpMinRequestBodyDataRateFeature>(feature);
                Features.Enqueue(feature);
            }

            await nextMiddleware(context);
        });
        next(app);
    };
}

/// <summary>
/// Installs on every <c>/mcp</c> request a data-rate feature that refuses a per-request rate, as Kestrel's does over HTTP/2
/// and HTTP/3 (review of #578 increment 3, M1).
/// </summary>
internal sealed class UnsupportedRateFeature : IStartupFilter, IHttpMinRequestBodyDataRateFeature
{
    public MinDataRate? MinDataRate
    {
        get => null;
        set => throw new NotSupportedException("This protocol has no per-request minimum data rate.");
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            if (context.Request.Path.StartsWithSegments(ContractEndpoints.McpPath, StringComparison.OrdinalIgnoreCase))
            {
                context.Features.Set<IHttpMinRequestBodyDataRateFeature>(this);
            }

            await nextMiddleware(context);
        });
        next(app);
    };
}

/// <summary>
/// The host's caller context, except that a request carrying <see cref="Header"/> resolves no caller though its token is
/// valid (review of #578 increment 3, M2).
/// </summary>
internal sealed class UnresolvedOnHeader(ICallerContext inner) : ICallerContext
{
    public const string Header = "X-Test-Unresolved-Caller";

    public static void Install(IServiceCollection services)
    {
        var host = services.Last(d => d.ServiceType == typeof(ICallerContext));
        services.AddSingleton<ICallerContext>(provider => new UnresolvedOnHeader(
            host.ImplementationFactory is { } factory ? (ICallerContext)factory(provider)
            : host.ImplementationInstance is ICallerContext instance ? instance
            : (ICallerContext)ActivatorUtilities.CreateInstance(provider, host.ImplementationType!)));
    }

    public ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken) =>
        http.Request.Headers.ContainsKey(Header) ? ValueTask.FromResult<Caller?>(null) : inner.ResolveAsync(http, surface, cancellationToken);
}

/// <summary>A data-rate feature that only remembers what was set.</summary>
/// <param name="contentLength">The request's Content-Length, to tell requests apart.</param>
internal sealed class RecordingRateFeature(long? contentLength) : IHttpMinRequestBodyDataRateFeature
{
    public long? ContentLength => contentLength;

    public MinDataRate? MinDataRate { get; set; }
}

/// <summary>
/// docs/specs/mcp-parity.md MP36, MP38 and MP32's REST part (#578 increment 3) on Kestrel, whose request limits and body
/// data rates the test server does not have (needs Docker): <c>/mcp</c> refuses a body over 16 MiB with 413 before any
/// tool runs while other routes keep their limits; a large <c>/mcp</c> body sent at 1 KiB/s is ended after the grace and
/// its gate slot freed; the bank statement upload takes 40 MiB and refuses 50 MiB + 1 byte <c>bank-file.unreadable</c>.
/// Callers are people with web tokens; the client reaches Kestrel as http://localhost/ (<see cref="LoopbackAsLocalhost"/>).
/// </summary>
[Collection(nameof(UploadSlotsGroup))]
public sealed class McpLargeRequestKestrelTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string LhvIban = "EE367700771000000001";

    private sealed record Started(WebApplication App, HttpClient Client, string P, string Q) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    /// <summary>The shipped modules on Kestrel at a free loopback port; the demo company with LHV; P the admin, Q the accountant.</summary>
    private async Task<Started> StartAsync()
    {
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                "--urls=http://127.0.0.1:0",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
                "--Storage:BlobRoot=" + Path.Combine(Path.GetTempPath(), "newday-mcp-kestrel-" + Guid.NewGuid().ToString("N")),
            ],
            [.. global::NewDay.Server.Distribution.Modules()]);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = new HttpClient(new LoopbackAsLocalhost(new Uri(app.Urls.First())))
        {
            BaseAddress = new Uri("http://localhost/"),
            Timeout = TimeSpan.FromMinutes(5),
        };
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"));
            var p = await SignInAsync(client, DevTenant.Admin, "openid setup.admin payment.post inbox.write");
            var q = await SignInAsync(client, DevTenant.Accountant, "openid customer.write");
            return new Started(app, client, p, q);
        }
        catch
        {
            client.Dispose();
            await app.DisposeAsync();
            throw;
        }
    }

    private static async Task<string> SignInAsync(HttpClient client, string user, string scopes)
    {
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(client), request, user, consent: null);
        return (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
    }

    [Fact]
    public async Task MP36_an_MCP_body_over_16_MiB_is_refused_413_before_any_tool_runs_and_REST_uploads_keep_their_limits()
    {
        // [SCENARIO] MP36. The body is an upload_inbox_file call whose file is 12 MiB: without the transport limit the
        // tool would run and refuse it mcp-file-size, so a 413 shows the transport refused it first.
        await using var host = await StartAsync();
        var file = Pdf(12 * 1024 * 1024 + 3000, "MP36");
        var json = McpWire.ToolCall(3, "upload_inbox_file", new JsonObject { ["fileName"] = "big.pdf", ["content"] = Convert.ToBase64String(file) });
        Assert.True(Encoding.UTF8.GetByteCount(json) > McpLargeRequestGate.RequestLimitBytes, "Precondition: the body is over 16 MiB.");

        // Expect: 100-continue: the server answers before the body is sent, so the client reads the 413 instead of
        // finding the connection closed under a body it is still writing.
        using (var request = McpWire.Post(host.P, McpWire.Json(json)))
        using (var refused = await SendExpectingContinueAsync(host.Client, request))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, refused.StatusCode);
        }

        var items = Arr(await OkAsync(host, "/queries/inbox.items", host.P));
        Assert.Empty(items);

        // The limit is /mcp's only: a 20 MiB file still goes to the inbox over REST (its limit is 25 MiB).
        using var rest = await RestUploadAsync(host.Client, "/files", host.P, Pdf(20 * 1024 * 1024, "MP36-rest"), "big.pdf");
        Assert.Equal(HttpStatusCode.Created, rest.StatusCode);
    }

    [Fact]
    public async Task MP38_a_large_MCP_body_sent_at_1_KiB_per_second_is_ended_after_the_grace_and_its_slot_is_free_again()
    {
        // [SCENARIO] MP38 end to end: 1 KiB/s is above Kestrel's default minimum (240 B/s) and far below the gate's 64 KiB/s.
        await using var host = await StartAsync();
        var slow = new TricklingBody(12L * 1024 * 1024, bytesPerSecond: 1024);

        var ended = await SendTrickleAsync(host, slow).WaitAsync(TimeSpan.FromSeconds(40), Ct);

        Assert.True(ended, "Kestrel must end the slow request (408 or a closed connection) after the 5 s grace.");
        Assert.True(slow.Sent < 1024 * 1024, $"The request must end long before its body is sent; {slow.Sent} bytes were.");

        // P's slot is free again: P's next large request is admitted (one per caller).
        var padded = new string(' ', 2 * 1024 * 1024) + McpWire.ToolsList;
        using var next = await McpWire.SendAsync(host.Client, host.P, McpWire.Json(padded));
        var message = await McpWire.MessageAsync(next, "P's next large request");
        Assert.NotNull(message["result"]?["tools"]);
    }

    private static async Task<HttpResponseMessage> SendExpectingContinueAsync(HttpClient client, HttpRequestMessage request)
    {
        request.Headers.ExpectContinue = true;
        return await client.SendAsync(request, Ct);
    }

    /// <summary>True when the server ended the trickling request (408 or a broken connection); false if it answered otherwise.</summary>
    private static async Task<bool> SendTrickleAsync(Started host, TricklingBody body)
    {
        try
        {
            using var response = await McpWire.SendAsync(host.Client, host.P, body);
            return response.StatusCode == HttpStatusCode.RequestTimeout;
        }
        catch (HttpRequestException)
        {
            return true;
        }
        catch (IOException)
        {
            return true;
        }
    }

    [Fact]
    public async Task MP32_over_REST_a_40_MiB_statement_is_read_and_one_of_50_MiB_and_1_byte_is_refused_bank_file_unreadable()
    {
        // [SCENARIO] MP32's REST part: the bank route's own 50 MiB limit holds, not Kestrel's default of about 28.6 MiB.
        await using var host = await StartAsync();
        var statement = McpUploadToolHostTests.S1File("LHV-2026-11-578-K");

        using (var large = await RestUploadAsync(host.Client, "/bank/statements?simulate=true", host.P, PaddedXml(statement, 40L * 1024 * 1024), "S1.xml", "application/xml"))
        {
            var body = await BodyAsync(large, HttpStatusCode.OK, "a 40 MiB statement");
            Assert.Single(Arr(body["statements"]));
        }

        using var tooLarge = await RestUploadAsync(host.Client, "/bank/statements", host.P, PaddedXml(statement, BankServer.MaxStatementBytes + 1), "S1.xml", "application/xml");
        var text = await tooLarge.Content.ReadAsStringAsync(Ct);
        Assert.Contains(BankFileErrors.Unreadable, text, StringComparison.Ordinal);
    }

    private static async Task<JsonNode> OkAsync(Started host, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        return await OkBodyAsync(response, path);
    }
}

/// <summary>A JSON body of <c>totalBytes</c> (spaces, then a <c>tools/list</c>) sent at about <c>bytesPerSecond</c>.</summary>
internal sealed class TricklingBody : HttpContent
{
    private readonly long _total;

    private readonly int _bytesPerSecond;

    private long _sent;

    public TricklingBody(long totalBytes, int bytesPerSecond)
    {
        _total = totalBytes;
        _bytesPerSecond = bytesPerSecond;
        Headers.ContentType = new MediaTypeHeaderValue("application/json");
    }

    public long Sent => Interlocked.Read(ref _sent);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        var json = Encoding.UTF8.GetBytes(McpWire.ToolsList);
        var piece = new byte[_bytesPerSecond / 4];
        piece.AsSpan().Fill((byte)' ');
        var padding = _total - json.Length;
        long written = 0;
        while (written < padding)
        {
            var n = (int)Math.Min(piece.Length, padding - written);
            await stream.WriteAsync(piece.AsMemory(0, n), ReadSurface.Ct);
            await stream.FlushAsync(ReadSurface.Ct);
            written += n;
            Interlocked.Add(ref _sent, n);
            await Task.Delay(250, ReadSurface.Ct);
        }

        await stream.WriteAsync(json, ReadSurface.Ct);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _total;
        return true;
    }
}

/// <summary>
/// Sends requests for <c>http://localhost/</c> to the Kestrel test server's real loopback address, keeping the
/// <c>Host: localhost</c> header, so the server and the shared sign-in helpers see the same address as on the test
/// server (the issuer, the redirects and the MCP resource are <c>http://localhost/...</c>).
/// </summary>
internal sealed class LoopbackAsLocalhost(Uri listening) : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri && string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort)
        {
            request.RequestUri = new UriBuilder(uri) { Host = listening.Host, Port = listening.Port }.Uri;
            request.Headers.Host = "localhost";
        }

        return base.SendAsync(request, cancellationToken);
    }
}
