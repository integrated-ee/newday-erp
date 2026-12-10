using System.Diagnostics;
using Spike.Harness;
using Spike.Model;

namespace Spike.Tests;

public class PostingTests
{
    private static readonly SeedData Seed = SeedData.Create();

    // Property: every generated document posts a balanced entry, at any exchange rate.
    [Fact]
    public void Generated_documents_always_post_balanced_entries()
    {
        var rnd = new Random(1);
        for (var i = 0; i < 5_000; i++)
        {
            var ctx = new WriterContext(new Random(i), 0, Seed) { Sequence = i };
            var rate = Math.Round(0.01m + (decimal)rnd.NextDouble() * 20m, 6);
            var lines = Workloads.Mixed(ctx) switch
            {
                PostSalesInvoice c => Posting.SalesInvoice(c, rate),
                PostPurchaseInvoice c => Posting.PurchaseInvoice(c, rate),
                PostPayment c => Posting.Payment(c, rate),
                _ => [],
            };
            Assert.Equal(0m, lines.Sum(l => l.Amount));
            Assert.All(lines, l => Assert.Equal(Posting.Round(l.Amount), l.Amount));
        }
    }

    [Fact]
    public void Sales_invoice_credits_revenue_and_vat_and_debits_receivables()
    {
        var cmd = new PostSalesInvoice(Guid.NewGuid(), Guid.NewGuid(), "SI", new DateOnly(2026, 10, 31), "EUR",
            [new InvoiceLine(Accounts.Revenue, 2, 50m, 0.24m, Dimensions.None)]);
        var lines = Posting.SalesInvoice(cmd, 1m);
        Assert.Equal(-100m, lines.Single(l => l.Account == Accounts.Revenue).Amount);
        Assert.Equal(-24m, lines.Single(l => l.Account == Accounts.VatPayable).Amount);
        Assert.Equal(124m, lines.Single(l => l.Account == Accounts.Receivables).Amount);
    }

    [Fact]
    public void Shipment_moves_value_from_inventory_to_cogs()
    {
        var lines = Posting.Shipment(new PostShipment(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 3, default), 10.123456m);
        Assert.Equal(30.37m, lines.Single(l => l.Account == Accounts.Cogs).Amount);
        Assert.Equal(-30.37m, lines.Single(l => l.Account == Accounts.Inventory).Amount);
    }

    [Fact]
    public void Cost_adjustment_revalues_each_row_and_posts_the_difference()
    {
        var (values, lines) = Posting.CostAdjustment([(10m, 100m), (3m, 31m)], 10.5m);
        Assert.Equal([105m, 31.5m], values);
        Assert.Equal(5.5m, lines.Single(l => l.Account == Accounts.Inventory).Amount);
        Assert.Equal(0m, lines.Sum(l => l.Amount));
    }

    [Fact]
    public void Cost_adjustment_at_an_unchanged_value_posts_nothing()
    {
        var (_, lines) = Posting.CostAdjustment([(10m, 100m)], 10m);
        Assert.Empty(lines);
    }

    [Fact]
    public void Cost_adjustment_command_carries_its_posting_date_and_a_changed_cost()
    {
        var seed = SeedData.Create();
        var cmds = Enumerable.Range(0, 30).Select(i => (RunCostAdjustment)Workloads.CostAdjustment(new WriterContext(new Random(i), 0, seed) { Sequence = i })).ToList();
        Assert.All(cmds, c => Assert.Equal(seed.PostingDate, c.PostingDate));
        Assert.All(cmds, c => Assert.Contains(seed.HotItems, i => i.Id == c.ItemId));
        Assert.Contains(cmds, c => c.NewUnitCost != seed.Items.Single(i => i.Id == c.ItemId).UnitCost);
    }
}

public class HarnessTests
{
    [Fact]
    public void Percentile_uses_nearest_rank()
    {
        double[] a = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        Assert.Equal(5, Percentiles.Of(a, 50));
        Assert.Equal(10, Percentiles.Of(a, 95));
        Assert.Equal(1, Percentiles.Of(a, 0));
        Assert.True(double.IsNaN(Percentiles.Of([], 50)));
    }

    [Fact]
    public void Seed_mix_is_stable_across_processes()
    {
        // Hard-coded: HashCode.Combine would give a different value in every process.
        Assert.Equal(619_018_255, Seeds.For(42, 0, 0));
        Assert.NotEqual(Seeds.For(42, 0, 0), Seeds.For(42, 0, 1));
        Assert.NotEqual(Seeds.For(42, 0, 1), Seeds.For(42, 1, 0));
    }

    [Fact]
    public void Fault_injector_hits_the_requested_rate_and_uses_every_kind()
    {
        var f = new RandomFaultInjector(0.05, 0.01, seed: 3);
        var ids = Enumerable.Range(0, 100_000).Select(i => new Guid(i, 0, 0, new byte[8])).ToList();
        var pre = ids.Select(id => f.Decide(FaultPoint.AfterNumberDrawn, id)).Where(k => k is not null).ToList();
        var atCommit = ids.Select(id => f.Decide(FaultPoint.AtCommit, id)).Where(k => k is not null).ToList();
        Assert.InRange(pre.Count, 4_700, 5_300);
        Assert.Equal(3, pre.Distinct().Count());
        Assert.DoesNotContain(FaultKind.CommitReplyLost, pre);
        Assert.InRange(atCommit.Count, 850, 1_150);
        Assert.All(atCommit, k => Assert.Equal(FaultKind.CommitReplyLost, k));
        Assert.Equal(pre.Count + atCommit.Count, f.Injected);
    }

    [Fact]
    public void Fault_decisions_depend_on_the_command_not_on_call_order()
    {
        var ids = Enumerable.Range(0, 2_000).Select(i => new Guid(i, 1, 2, new byte[8])).ToList();
        var a = new RandomFaultInjector(0.05, seed: 9);
        var b = new RandomFaultInjector(0.05, seed: 9);
        var forward = ids.Select(id => a.Decide(FaultPoint.AfterNumberDrawn, id)).ToList();
        var backward = Enumerable.Reverse(ids).Select(id => b.Decide(FaultPoint.AfterNumberDrawn, id)).Reverse().ToList();
        Assert.Equal(forward, backward);
        // A path's internal retry within the same attempt gets the same decision...
        Assert.Equal(forward, ids.Select(id => a.Decide(FaultPoint.AfterNumberDrawn, id)).ToList());
        // ...while a resubmit (next harness attempt) gets an independent one, so it is not doomed to fail the same way.
        var faulted = ids.Where((_, i) => forward[i] is not null).ToList();
        foreach (var id in faulted) a.StartAttempt(id, 1);
        Assert.Contains(faulted, id => a.Decide(FaultPoint.AfterNumberDrawn, id) is null);
    }

    [Fact]
    public void Fault_injector_without_the_proxy_injects_no_network_faults()
    {
        var f = new RandomFaultInjector(0.5, 0.5, seed: 1, network: false);
        var ids = Enumerable.Range(0, 1_000).Select(i => new Guid(i, 0, 0, new byte[8])).ToList();
        var kinds = ids.SelectMany(id => new[] { f.Decide(FaultPoint.AfterNumberDrawn, id), f.Decide(FaultPoint.AtCommit, id) }).Where(k => k is not null).ToList();
        Assert.NotEmpty(kinds);
        Assert.DoesNotContain(FaultKind.ConnectionDrop, kinds);
        Assert.DoesNotContain(FaultKind.CommitReplyLost, kinds);
    }

    [Fact]
    public void Steady_mix_matches_the_spike_plan()
    {
        var seed = SeedData.Create();
        var counts = Enumerable.Range(0, 20_000)
            .Select(i => Workloads.Mixed(new WriterContext(new Random(i), 0, seed)).Kind)
            .GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count() / 20_000.0);
        Assert.InRange(counts["sales.post-invoice"], 0.58, 0.62);
        Assert.InRange(counts["purchase.post-invoice"], 0.23, 0.27);
        Assert.InRange(counts["payment.post"], 0.09, 0.11);
        Assert.InRange(counts["party.update"], 0.04, 0.06);
    }

    [Fact]
    public void Steady_workload_plans_exactly_50_commands_per_second_for_10_minutes()
    {
        var spec = Workloads.Get("steady");
        Assert.Equal(50, spec.Streams.Sum(s => s.Writers * (s.RatePerWriter ?? 0)));
        Assert.Equal(30_000, spec.Streams.Sum(s => s.Planned));
        Assert.Equal(3_000, Workloads.Get("steady", TimeSpan.FromSeconds(60)).Streams.Sum(s => s.Planned));
    }

    [Fact]
    public void Paced_writers_are_staggered_evenly_across_one_period()
    {
        var stream = Workloads.Get("steady").Streams[0];   // 10 writers × 5/s: one send every 20 ms overall
        var offsets = Enumerable.Range(0, stream.Writers).Select(w => stream.Offset(w).TotalMilliseconds).ToList();
        Assert.Equal(Enumerable.Range(0, 10).Select(w => w * 20.0), offsets, (a, b) => Math.Abs(a - b) < 1e-9);
    }

    [Fact]
    public void Hot_workload_stocks_about_three_quarters_of_its_demand()
    {
        var spec = Workloads.Get("hot", TimeSpan.FromSeconds(10));
        Assert.Equal(750m, spec.HotItemOpeningQuantity);
        Assert.Contains("stock.insufficient", spec.ExpectedErrors);
    }

    [Fact]
    public void Burst_workload_posts_2000_invoices_while_shipments_and_cost_adjustment_contend()
    {
        var spec = Workloads.Get("burst");
        var invoices = spec.Streams.Single(s => s.Primary);
        Assert.Equal(2_000, invoices.Writers * invoices.CommandsPerWriter);
        Assert.Contains(spec.Streams, s => !s.Primary && s.Name == "shipments");
        Assert.Contains(spec.Streams, s => !s.Primary && s.Name == "cost-adjustment");
        Assert.Contains(spec.Streams, s => !s.Primary && s.Name == "rate-import");
    }

    [Fact]
    public void Throughput_divides_the_last_partial_bucket_by_its_real_length()
    {
        var m = new RunMetrics();
        var record = new CommandRecord(new UpdatePartyName(Guid.NewGuid(), Guid.NewGuid(), "x"), "s", 0, 0, [CommandOutcome.Ok(0)]);
        for (var second = 0; second < 7; second++) m.RecordCommand(record, 1, 1, second + 0.5);
        Assert.Equal([(0, 1.0), (5, 1.0)], m.Throughput(5, elapsedSeconds: 7.0));
    }
}

[CollectionDefinition("timing", DisableParallelization = true)]
public sealed class TimingTestsDefinition;

[Collection("timing")]
[Trait("Category", "Timing")]
public class PacerTests
{
    [Fact]
    public async Task Pacer_wakes_within_a_few_milliseconds_of_the_target()
    {
        Pacer.UseHighResolutionTimer();
        var clock = Stopwatch.StartNew();
        var late = new List<double>();
        for (var i = 1; i <= 40; i++)
        {
            var target = TimeSpan.FromMilliseconds(i * 7.3);
            await Pacer.WaitUntilAsync(clock, target, CancellationToken.None);
            late.Add((clock.Elapsed - target).TotalMilliseconds);
        }
        late.Sort();
        // Runs alone (its own non-parallel collection) so other tests' load does not count.
        Assert.True(Percentiles.Of([.. late], 95) < 5, $"p95 lateness {Percentiles.Of([.. late], 95):0.00} ms");
    }
}
