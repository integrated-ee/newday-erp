using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.TaxFiling;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// Implementer's tests (code review of #161): the hosted filing worker submits an electronic filing of the tenant that
/// filed it (from the audit record), waits while another instance holds the subscriber's lease, and backs off after
/// failures. Needs Docker.
/// </summary>
public sealed class TaxFilingHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly November = new(2026, 11, 1);

    private sealed class CountingChannel : ITaxFilingChannel
    {
        public ConcurrentQueue<TaxFilingSubmission> Submissions { get; } = new();

        public string Code => KmdReturn.ChannelCode;

        public Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
        {
            Submissions.Enqueue(submission);
            return Task.FromResult(new TaxFilingReceipt(TaxFilingOutcome.Accepted, "R-" + Submissions.Count, []));
        }

        /// <summary>Knows no earlier submission (spec durable-filing-answer: the worker submits after asking).</summary>
        public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken) => Task.FromResult(TaxFilingLookup.Unknown);
    }

    private static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new TaxReturnsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    private static async Task<WebApplication> StartAsync(string database, ITaxFilingChannel channel)
    {
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", "--TaxFiling:PollInterval=00:00:00.200"],
            Modules());
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(channel);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>A company of a fresh tenant files KMD November through the electronic channel (a nil return).</summary>
    private static async Task<CommandContext> FileAsync(PostgresKernel kernel)
    {
        // A person signed in (a fixed time): filing runs only for a person signed in now (#813).
        var context = new CommandContext(
            new TenantId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new Actor("person-1", ActorKind.Person),
            SignedInAt: new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        Command[] commands =
        [
            new CreateCompany(Guid.NewGuid(), context.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new FileTaxReturn(Guid.NewGuid(), KmdReturn.Code, November, KmdReturn.ChannelCode),
        ];
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, string.Join("; ", result.Errors.Select(e => e.Code)));
        }

        return context;
    }

    private static async Task<TaxReturnFiling> FilingAsync(PostgresKernel kernel, CommandContext context) =>
        ((await kernel.GetStateAsync(context.Tenant, TaxReturnStreams.Period(context.Company, KmdReturn.Code, November), Ct))!.State as TaxPeriodState)!.Filings.Single();

    private static async Task<TaxReturnFiling> AcceptedAsync(PostgresKernel kernel, CommandContext context)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var filing = await FilingAsync(kernel, context);
            if (filing.Status != TaxFilingStatus.Pending)
            {
                return filing;
            }

            Assert.True(DateTimeOffset.UtcNow < until, "The filing was still pending after 30 s.");
            await Task.Delay(200, Ct);
        }
    }

    [Fact]
    public async Task The_hosted_worker_submits_the_filing_of_the_tenant_that_filed_it_and_records_the_answer()
    {
        var channel = new CountingChannel();
        await using var app = await StartAsync(await postgres.CreateDatabaseAsync(), channel);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

        var context = await FileAsync(kernel);
        var filing = await AcceptedAsync(kernel, context);

        Assert.Equal((TaxFilingStatus.Accepted, "R-1"), (filing.Status, filing.Reference));
        var submission = Assert.Single(channel.Submissions);
        Assert.Equal((context.Tenant, context.Company, 1), (submission.Tenant, submission.Company, submission.FilingNo));
        var recorded = (await kernel.GetStateAsync(context.Tenant, TaxReturnStreams.Period(context.Company, KmdReturn.Code, November), Ct))!;
        Assert.Equal(2, recorded.Version);
    }

    [Fact]
    public async Task While_another_instance_holds_the_lease_nothing_is_submitted()
    {
        var database = await postgres.CreateDatabaseAsync();
        var channel = new CountingChannel();

        // The lease is a PostgreSQL advisory lock keyed by the subscriber's name (as SubscriberLease computes it).
        var key = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes("newday.subscriber:tax-returns.filing")), 0);
        await using var source = NpgsqlDataSource.Create(database);
        var holder = await source.OpenConnectionAsync(Ct);
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_lock($1)", holder) { Parameters = { new() { Value = key } } })
        {
            await take.ExecuteScalarAsync(Ct);
        }

        await using var app = await StartAsync(database, channel);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        var context = await FileAsync(kernel);
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);

        Assert.Empty(channel.Submissions);
        Assert.Equal(TaxFilingStatus.Pending, (await FilingAsync(kernel, context)).Status);

        await using (var release = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", holder) { Parameters = { new() { Value = key } } })
        {
            await release.ExecuteScalarAsync(Ct);
        }

        await holder.DisposeAsync();
        Assert.Equal(TaxFilingStatus.Accepted, (await AcceptedAsync(kernel, context)).Status);
        Assert.Single(channel.Submissions);
    }

    [Theory]
    [InlineData(1, 200)]
    [InlineData(3, 600)]
    [InlineData(1000, 60_000)]
    public void The_worker_backs_off_longer_after_each_failure_up_to_a_minute(int failures, int milliseconds) =>
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), TaxFilingHosting.Backoff(TimeSpan.FromMilliseconds(200), failures));
}
