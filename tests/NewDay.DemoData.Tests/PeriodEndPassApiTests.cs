using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using NewDay.Kernel;
using NewDay.Modules.Manufacturing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD123 and DD124 over <c>api</c> (docs/specs/demo-data.md 2.5 the <c>api</c> wait, DME35; #602): the test hosts keep the
/// server's period-end pass off (<see cref="ApiHost.PeriodEndPassOff"/>), and the wait ignores
/// <c>production.variance-unsettled</c> of a released order only when its period is the month of the last working day on or
/// before the stage day. Each test has its own host and database. Needs Docker.
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class PeriodEndPassApiTests(DemoPostgres postgres, ManufacturingRunFixture memory) : IClassFixture<DemoPostgres>
{
    private static readonly DateOnly October1 = new(2026, 10, 1);
    private static readonly DateOnly October30 = new(2026, 10, 30);
    private static readonly DateOnly November1 = new(2026, 11, 1);
    private static readonly DateOnly November2 = new(2026, 11, 2);

    private static DemoOptions ApiRun() => Manufacturing.SmallRun() with { Target = DemoTargetKind.Api, Url = new Uri("http://localhost/") };

    [Fact]
    public async Task DD123_over_api_with_the_server_pass_off_the_wait_after_1_October_counts_September_of_the_released_order_and_times_out()
    {
        // [SCENARIO] DD123: Thu 1 Oct is a working day, so September is not the month of the last working day on or before the
        // stage day; the order is released with a September variance unsettled, and nothing on the server settles it.
        Assert.True(Demo.IsWorkingDay(October1));
        var module = PeriodEndOrderModule.September();
        await using var api = await ApiHost.StartAsync(postgres);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);
        var settings = PeriodEndOrderModule.Configure(module)(Demo.Settings(environment: await api.TokensAsync()));
        var watch = Stopwatch.StartNew();

        var run = await TargetRun.RunAsync(PeriodEndOrderModule.Options(ApiRun()), target, settings, module.Observe);

        watch.Stop();
        var order = Assert.IsType<string>(module.OrderNo);
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.True(error.Code == "demo.costing-timeout", "Expected demo.costing-timeout, got " + Demo.Canonical(error));
        var pending = error.Args!["pending"];
        Assert.Contains(order, pending, StringComparison.Ordinal);
        Assert.Contains("production.variance-unsettled", pending, StringComparison.Ordinal);
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(120), $"The wait gave up after {watch.Elapsed}.");

        // The wait after Wed 30 Sep (September is that day's month) let the run on; it stopped at 1 Oct's stock stage.
        Assert.Contains(run.Plans, p => p.Module == PeriodEndOrderModule.Name && p.BusinessDate == PeriodEndOrderModule.September30);
        Assert.Contains(run.Plans, p => p.BusinessDate == October1 && p.Lane == Trading.StockLane);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate > October1);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate == October1 && s.Plan.Stage is DemoStage.Bank or DemoStage.Close);

        // The server's pass is off (DME35): nothing settled September of the order.
        var settled = await api.History.FindActivityAsync(new TenantId(NewDay.Host.Identity.DevTenant.TenantId), run.Report.Company, new ActivityQuery { CommandName = "production.settle-variances" }, 500, cancellationToken: Demo.Ct);
        Assert.DoesNotContain(settled.Entries, a => a.Audit.Command is SettleProductionVariances s && s.OrderNo == order);
    }

    [Fact]
    public async Task DD124_over_api_the_wait_after_the_empty_stock_stage_of_Sunday_1_November_ignores_October_of_an_order_output_on_Friday_30_October()
    {
        // [SCENARIO] DD124. Sat 31 Oct and Sun 1 Nov are not working days, so the last working day on or before 1 Nov is Fri
        // 30 Oct and October stays exempt for an order output then and closed by M1 on Mon 2 Nov.
        Assert.True(Demo.IsWorkingDay(October30));
        Assert.False(Demo.IsWorkingDay(new DateOnly(2026, 10, 31)));
        Assert.False(Demo.IsWorkingDay(November1));
        Assert.True(Demo.IsWorkingDay(November2));

        var baseline = memory.Run.AssertComplete();
        var candidates = ProductionBook.Of(baseline.Kernel.Log).Orders.Values
            .Where(o => o.ClosedOn == November2 && o.Live.Any(p => p.Kind == "output" && p.Date == October30))
            .Select(o => o.No)
            .ToArray();

        PeriodEndOrderModule? module = null;
        DemoFingerprints expected;
        if (candidates.Length > 0)
        {
            expected = baseline.Report.Fingerprints!;
        }
        else
        {
            // The plain run has no such order: DD121's add-on with its order output on Fri 30 Oct and closed on Mon 2 Nov.
            var memoryModule = PeriodEndOrderModule.October();
            var onMemory = (await Demo.RunAsync(
                PeriodEndOrderModule.Options(Manufacturing.SmallRun()), intercept: memoryModule.Observe,
                configure: PeriodEndOrderModule.Configure(memoryModule))).AssertComplete();
            var track = ProductionBook.Of(onMemory.Kernel.Log).Orders[Assert.IsType<string>(memoryModule.OrderNo)];
            Assert.Equal(November2, track.ClosedOn);
            Assert.Contains(track.Live, p => p.Kind == "output" && p.Date == October30);
            expected = onMemory.Report.Fingerprints!;
            module = PeriodEndOrderModule.October();
        }

        await using var api = await ApiHost.StartAsync(postgres);
        var recorder = new BodyRecorder(api.Host.App.GetTestServer().CreateHandler());
        using var proxy = new Proxy(recorder);
        using var target = ApiHost.Target(proxy);
        var settings = Demo.Settings(environment: await api.TokensAsync());
        var options = ApiRun();
        DemoPlanInterceptor? intercept = null;
        if (module is not null)
        {
            settings = PeriodEndOrderModule.Configure(module)(settings);
            options = PeriodEndOrderModule.Options(options);
            intercept = module.Observe;
        }

        var run = (await TargetRun.RunAsync(options, target, settings, intercept)).AssertComplete();

        // The order the wait had to ignore exists on the server's run too.
        if (module is not null)
        {
            Assert.NotNull(module.OrderNo);
        }

        // The wait after Sun 1 Nov's empty stock stage ran (it simulates November's close), before any plan of Mon 2 Nov.
        var november2Plans = run.Plans.Where(p => p.BusinessDate == November2).Select(p => p.Plan.PlanId).ToHashSet();
        Assert.NotEmpty(november2Plans);
        Assert.DoesNotContain(run.Plans, p => p.BusinessDate == November1 && p.Lane == Trading.StockLane);
        var requests = recorder.Requests;
        var firstOfNovember2 = requests.First(r => r.PlanId is { } id && november2Plans.Contains(id)).Index;
        Assert.Contains(requests, r => r.Index < firstOfNovember2 && r.Method == "POST" && r.Path.Contains("simulate", StringComparison.Ordinal)
            && r.Body is not null && r.Body.Contains("period.close", StringComparison.Ordinal) && r.Body.Contains("2026-11-01", StringComparison.Ordinal));

        // Fingerprints equal memory's (DD113).
        Assert.Equal(expected.Plan, run.Report.Fingerprints?.Plan);
        Assert.Equal(expected.Ledger, run.Report.Fingerprints?.Ledger);

        // October of the order is settled on the server (by the close path of Mon 2 Nov: the server's pass is off).
        var order = module?.OrderNo ?? candidates[0];
        var settled = await api.History.FindActivityAsync(new TenantId(NewDay.Host.Identity.DevTenant.TenantId), run.Report.Company, new ActivityQuery { CommandName = "production.settle-variances" }, 500, cancellationToken: Demo.Ct);
        Assert.Contains(settled.Entries, a => a.Audit.Command is SettleProductionVariances s && s.OrderNo == order && s.Period == new DateOnly(2026, 10, 1));
    }

    /// <summary>One request the server saw, with its body (the plan id of a <c>POST /plans</c> read from it).</summary>
    private sealed record RecordedRequest(int Index, string Method, string Path, string? Body, Guid? PlanId);

    /// <summary>A handler in front of the TestServer that records every request with its body, in order; put it inside a <see cref="Proxy"/>.</summary>
    private sealed class BodyRecorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly Lock _gate = new();
        private readonly List<RecordedRequest> _requests = [];

        public IReadOnlyList<RecordedRequest> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = null;
            Guid? planId = null;
            if (request.Content is not null)
            {
                body = await request.Content.ReadAsStringAsync(cancellationToken);
                var mediaType = request.Content.Headers.ContentType?.MediaType ?? "application/json";
                request.Content = new StringContent(body, Encoding.UTF8, mediaType);
                if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/plans")
                {
                    try
                    {
                        planId = JsonNode.Parse(body)?["planId"]?.GetValue<Guid>();
                    }
                    catch (System.Text.Json.JsonException)
                    {
                    }
                }
            }

            lock (_gate)
            {
                _requests.Add(new RecordedRequest(_requests.Count, request.Method.Method, request.RequestUri!.AbsolutePath, body, planId));
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
