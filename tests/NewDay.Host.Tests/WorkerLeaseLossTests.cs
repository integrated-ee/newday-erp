using NewDay.Modules.Documents;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL1 to WL8, on the real host with
/// PostgreSQL (needs Docker; each test its own database). A worker whose lease connection is cut stops: no outside call and no
/// batch until it holds the lease again. Every server of a test has fakes of its own, so what it did is counted there. A wait for
/// something that must happen ends when it has happened; a wait for something that must not happen only gives a wrong worker its
/// chance, so a slow machine cannot make a right one fail. The e-invoicing worker's own rows are ES29l to ES29l3.
/// </summary>
public sealed partial class WorkerLeaseLossTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>What a worker gets to do wrong: 25 rounds and more of every worker here.</summary>
    private static readonly TimeSpan Chance = TimeSpan.FromSeconds(5);

    public static TheoryData<string> EveryWorker() => [.. Workers.Names];

    /// <summary>The workers whose step is a call to somebody outside, which cannot be taken back.</summary>
    public static TheoryData<string> Callers() => [Workers.Render, Workers.Email, Workers.TaxFiling];

    [Theory]
    [MemberData(nameof(EveryWorker))]
    public async Task WL1_a_worker_whose_lease_was_cut_does_nothing_until_it_holds_the_lease_again(string worker)
    {
        // [SCENARIO] WL1: this test takes the lease, as another server would, and only then is there new work.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await world.SeedAsync(server);
        await world.AddAsync(worker);
        await world.UntilDoneAsync(worker);

        await using (await world.TakeOverAsync(worker))
        {
            var before = server.Fakes.Count(worker);
            await world.AddAsync(worker);
            await world.AddAsync(worker);
            await Task.Delay(Chance, Ct);
            Assert.True(
                server.Fakes.Count(worker) == before,
                $"{worker} went on without its lease: {server.Fakes.Count(worker) - before} steps while another held it.");
        }

        await world.UntilDoneAsync(worker);
        await world.AssertOnceAsync(worker);
    }

    [Theory]
    [MemberData(nameof(Callers))]
    public async Task WL2_a_call_under_way_when_the_lease_is_lost_is_recorded_and_no_further_call_is_made(string worker)
    {
        // [SCENARIO] WL2: the fake holds the first of two calls open while the lease is cut and taken, then lets it answer.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await world.SeedAsync(server);
        var before = server.Fakes.Count(worker);
        var answer = server.Fakes.Hold(worker);
        await world.AddAsync(worker);
        await world.AddAsync(worker);
        await UntilAsync(() => Task.FromResult(server.Fakes.Count(worker) == before + 1), $"{worker}'s first call under way");

        await using (await world.TakeOverAsync(worker))
        {
            answer.SetResult();
            await UntilAsync(() => world.IsDoneAsync(worker, unit: 0), $"the answer {worker} was waiting for recorded");
            await Task.Delay(Chance, Ct);
            Assert.True(server.Fakes.Count(worker) == before + 1, $"{worker} made {server.Fakes.Count(worker) - before - 1} more calls without its lease.");
        }

        await world.UntilDoneAsync(worker);
        await world.AssertOnceAsync(worker);
        Assert.Equal(before + 2, server.Fakes.Count(worker));
    }

    [Theory]
    [MemberData(nameof(EveryWorker))]
    public async Task WL3_when_another_server_takes_over_the_first_does_not_go_on(string worker)
    {
        // [SCENARIO] WL3: the lease is cut until server b has it; a may be quicker once or twice, and that is no fault.
        await using var world = await World.CreateAsync(postgres);
        var a = await world.StartAsync("a");
        await world.SeedAsync(a);
        await world.AddAsync(worker);
        await world.UntilDoneAsync(worker);
        var b = await world.StartAsync("b");
        await UntilAsync(
            async () =>
            {
                var holder = await world.HolderAsync(worker);
                if (holder?.Server == "a")
                {
                    await world.CutAsync(worker);
                }

                return holder?.Server == "b";
            },
            $"server b holding {worker}'s lease");

        var (byA, byB) = (a.Fakes.Count(worker), b.Fakes.Count(worker));
        for (var i = 0; i < 4; i++)
        {
            await world.AddAsync(worker);
        }

        await world.UntilDoneAsync(worker);
        await Task.Delay(Chance, Ct); // a server that is behind would do it all again now

        Assert.True(a.Fakes.Count(worker) == byA, $"{worker} went on in server a, which had lost its lease: {a.Fakes.Count(worker) - byA} steps.");
        Assert.True(b.Fakes.Count(worker) > byB, $"{worker} did nothing in server b, which holds the lease.");
        await world.AssertOnceAsync(worker);
    }

    [Fact]
    public async Task WL4_a_server_that_is_alone_gets_every_lease_back_by_itself_and_does_the_work_that_comes_then()
    {
        // [SCENARIO] WL4: a failover cuts every lease at once, while there is nothing to do. No event, no person and no restart helps.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await world.SeedAsync(server);
        await world.AddAsync();
        await world.UntilDoneAsync();
        var before = await world.HoldersAsync();
        Assert.Equal(Workers.WithLease, before.Keys.Order(StringComparer.Ordinal));

        foreach (var worker in Workers.WithLease)
        {
            await world.CutAsync(worker);
        }

        string[] missing = [];
        await UntilAsync(
            async () =>
            {
                var now = await world.HoldersAsync();
                missing = [.. Workers.WithLease.Where(w => !now.TryGetValue(w, out var holder) || holder.Session == before[w].Session)];
                return missing.Length == 0;
            },
            () => "every lease held again; still without: " + string.Join(", ", missing));

        await world.AddAsync();
        await world.UntilDoneAsync();
        await world.AssertOnceAsync();
    }

    [Fact]
    public async Task WL5_a_healthy_worker_keeps_its_lease_while_it_has_nothing_to_do_and_after()
    {
        // [SCENARIO] WL5: one session holds each lease all the time; giving it up and taking it again would show another one.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await world.SeedAsync(server);
        await world.AddAsync();
        await world.UntilDoneAsync();
        var before = await world.HoldersAsync();
        for (var i = 0; i < 25; i++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
            Assert.Equal(before.OrderBy(h => h.Key, StringComparer.Ordinal), (await world.HoldersAsync()).OrderBy(h => h.Key, StringComparer.Ordinal));
        }

        await world.AddAsync();
        await world.UntilDoneAsync();
        Assert.Equal(before.OrderBy(h => h.Key, StringComparer.Ordinal), (await world.HoldersAsync()).OrderBy(h => h.Key, StringComparer.Ordinal));
        await world.AssertOnceAsync();
    }

    [Fact]
    public async Task WL6_the_mail_sweep_sends_nothing_without_the_lease()
    {
        // [SCENARIO] WL6: the mail server put the message off, so only the sweep sends it; it becomes due while another holds the lease.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        await world.SeedAsync(server);
        server.Fakes.DeferMail = true;
        await world.AddAsync(Workers.Email);
        await UntilAsync(() => Task.FromResult(server.Fakes.Count(Workers.Email) >= 1), "the first try");

        await using (await world.TakeOverAsync(Workers.Email))
        {
            await Task.Delay(TimeSpan.FromSeconds(1), Ct); // the first try's outcome
            server.Fakes.DeferMail = false;
            var before = server.Fakes.Count(Workers.Email);
            world.Clock.Now += EmailRetries.MaxBackoff + TimeSpan.FromMinutes(1);
            await Task.Delay(Chance, Ct);
            Assert.Equal(before, server.Fakes.Count(Workers.Email));
        }

        await world.UntilDoneAsync(Workers.Email);
        Assert.Equal(1, server.Fakes.Accepted);
    }

    [Fact]
    public async Task WL7_the_costing_cycle_pass_settles_nothing_without_the_lease()
    {
        // [SCENARIO] WL7: the pass runs every 200 ms and settles one cycle each time.
        await using var world = await World.CreateAsync(postgres);
        var server = await world.StartAsync("a");
        server.Fakes.CyclePlans = true;
        await world.SeedAsync(server);
        await world.AddAsync(Workers.Costing);
        await UntilAsync(() => Task.FromResult(server.Fakes.Count(Fakes.Cycle) >= 2), "two passes");

        int passes;
        await using (await world.TakeOverAsync(Workers.Costing))
        {
            var before = server.Fakes.Count(Fakes.Cycle);
            await Task.Delay(Chance, Ct);
            passes = server.Fakes.Count(Fakes.Cycle);
            Assert.True(passes <= before + 1, $"The pass settled {passes - before} times without the lease; only the one under way may end."); // 25 for one that goes on
        }

        await UntilAsync(() => Task.FromResult(server.Fakes.Count(Fakes.Cycle) > passes), "the pass going on under a new lease");
    }

    [Fact]
    public async Task WL8_these_are_all_the_workers_that_hold_a_lease()
    {
        // [SCENARIO] WL8: every session lock a running server with every module holds. A worker that is new here needs a row in
        // the spec and a unit of work in Workers, and then WL1 to WL5 are about it too.
        await using var world = await World.CreateAsync(postgres);
        await world.StartAsync("a");
        await UntilAsync(async () => (await world.HoldersAsync()).Count == Workers.WithLease.Length, "every known worker holding its lease");
        await Task.Delay(TimeSpan.FromSeconds(2), Ct); // for one that is not known

        var known = Workers.WithLease.Select(SubscriberLease.KeyOf).Order();
        Assert.Equal(known, (await world.SessionLocksAsync()).Order());
    }

    private static Task UntilAsync(Func<Task<bool>> condition, string what) => UntilAsync(condition, () => what);

    /// <summary>Waits for something that must happen. The limit is only for a test that fails.</summary>
    private static async Task UntilAsync(Func<Task<bool>> condition, Func<string> what)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(90);
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"Not within 90 s: {what()}.");
            await Task.Delay(100, Ct);
        }
    }
}
