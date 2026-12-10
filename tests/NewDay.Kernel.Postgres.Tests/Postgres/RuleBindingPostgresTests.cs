using CsCheck;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/rule-bindings.md on PostgreSQL (#549): RB50 (a binding changed between a quote's phases reruns the quote
/// on the new binding), RB51 (two first bindings race: one is version 1, the other reruns), RB40 across a restart with
/// the provider's module uninstalled, the read-side session over the PostgreSQL state store (RB61/RB64), and the
/// invariants as parity with the in-memory kernel over random sequences of bindings and quotes in two companies.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class RuleBindingPostgresTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private readonly List<PostgresKernel> _kernels = [];

    private static Guid Id() => Guid.NewGuid();

    private static CommandContext InB => Ctx with { Company = RuleToys.B };

    private static StreamId BindingOfA => RuleToys.Binding(RuleToys.A);

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private async Task<PostgresKernel> KernelAsync(string connectionString, IModule[]? modules = null, PostgresKernelOptions? options = null)
    {
        var kernel = await PostgresKernel.CreateAsync(connectionString, modules ?? RuleToys.Modules(new RuleSpy()), options, Ct);
        _kernels.Add(kernel);
        return kernel;
    }

    private static async Task GivenAsync(PostgresKernel kernel, CommandContext context, Command command)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    private static decimal Percent(ExecutionResult result)
    {
        Assert.True(result.Committed, Canon.Json(result.Errors));
        return Assert.IsType<DiscountQuoted>(Assert.Single(result.Events).Event).Percent;
    }

    private static string[] Reads(ExecutionResult result) => [.. Assert.Single(result.Steps).Reads.Select(r => $"{r}")];

    [Fact]
    public async Task RB50_a_binding_changed_before_the_quote_commits_reruns_the_quote_on_the_new_provider()
    {
        // [SCENARIO] RB50
        var connectionString = await server.CreateDatabaseAsync();
        var other = await KernelAsync(connectionString);
        var kernel = await KernelAsync(connectionString, options: new PostgresKernelOptions { Hooks = _interference.Hooks });
        await GivenAsync(other, Ctx, new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.flat-five"));
        await GivenAsync(other, Ctx, new SetLoyalty(Id(), "C1", 12m));
        var reruns = kernel.Reruns;
        var quote = new QuoteDiscount(Id(), "C1");
        _interference.Target = quote.CommandId;
        _interference.Action = async ct => Assert.True((await other.ExecuteAsync(Ctx, CommandPlan.Of(new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.loyalty")), ct)).Committed);

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(quote), Ct);

        Assert.Equal(12m, Percent(result));
        Assert.True(kernel.Reruns > reruns, "The binding read in phase 1 changed before phase 2, so the quote must rerun.");
        Assert.Contains(BindingOfA + "@2", Reads(result));
        Assert.DoesNotContain(Reads(result), r => r == BindingOfA + "@1");
        var audit = Assert.Single(await kernel.FindAuditAsync(Ctx.Tenant, [quote.CommandId], Ct));
        Assert.Contains(audit.Reads, r => r.Stream == BindingOfA && r.Version == 2);
        Assert.Equal([12m], (await kernel.ReadLogAsync(Ct)).Select(e => e.Event).OfType<DiscountQuoted>().Select(q => q.Percent));
    }

    [Fact]
    public async Task RB51_two_first_bindings_race_one_is_version_one_the_other_reruns_to_version_two()
    {
        // [SCENARIO] RB51 (different providers)
        var connectionString = await server.CreateDatabaseAsync();
        var other = await KernelAsync(connectionString);
        var kernel = await KernelAsync(connectionString, options: new PostgresKernelOptions { Hooks = _interference.Hooks });
        var mine = new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.flat-five");
        _interference.Target = mine.CommandId;
        _interference.Action = async ct => Assert.True((await other.ExecuteAsync(Ctx, CommandPlan.Of(new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.loyalty")), ct)).Committed);

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(mine), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(2L, Assert.Single(result.Records).Version);
        var versions = await kernel.ReadRecordVersionsAsync(Ctx.Tenant, BindingOfA, Ct);
        Assert.Equal([(1L, "toy.loyalty"), (2L, "toy.flat-five")], versions.Select(v => (v.Version, ((RuleBindingState)v.State).Provider)));
    }

    [Fact]
    public async Task RB51_two_equal_first_bindings_race_the_second_decides_nothing()
    {
        // [SCENARIO] RB51 (equal)
        var connectionString = await server.CreateDatabaseAsync();
        var other = await KernelAsync(connectionString);
        var kernel = await KernelAsync(connectionString, options: new PostgresKernelOptions { Hooks = _interference.Hooks });
        var mine = new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.loyalty");
        _interference.Target = mine.CommandId;
        _interference.Action = async ct => Assert.True((await other.ExecuteAsync(Ctx, CommandPlan.Of(new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.loyalty")), ct)).Committed);

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(mine), Ct);

        Assert.True(result.Succeeded, Canon.Json(result.Errors));
        Assert.Empty(result.Records);
        Assert.Equal([1L], (await kernel.ReadRecordVersionsAsync(Ctx.Tenant, BindingOfA, Ct)).Select(v => v.Version));
    }

    [Fact]
    public async Task RB40_after_a_restart_without_the_bound_providers_module_the_quote_refuses_and_built_in_heals_it()
    {
        // [SCENARIO] RB40/RB41 across a restart: the same database, the catalog rebuilt without toy.flat.
        var connectionString = await server.CreateDatabaseAsync();
        var before = await KernelAsync(connectionString);
        await GivenAsync(before, Ctx, new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.flat-five"));
        var spy = new RuleSpy();
        var after = await KernelAsync(connectionString, [new PricingToyModule(spy), new LoyaltyToyModule(spy), new RegionToyModule(spy)]);

        var refused = await after.ExecuteAsync(Ctx, CommandPlan.Of(new QuoteDiscount(Id(), "C1")), Ct);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((KernelErrorCodes.RuleProviderMissing, "toy.flat-five"), (error.Code, error.Args?["provider"]));
        Assert.False(refused.Committed);
        Assert.Equal(0m, Percent(await after.ExecuteAsync(InB, CommandPlan.Of(new QuoteDiscount(Id(), "C1")), Ct)));

        await GivenAsync(after, Ctx, new SetRuleBinding(Id(), RuleToys.DiscountSlot, RuleBindings.BuiltIn));
        Assert.Equal(0m, Percent(await after.ExecuteAsync(Ctx, CommandPlan.Of(new QuoteDiscount(Id(), "C1")), Ct)));
    }

    [Fact]
    public async Task RB61_RB64_a_read_side_session_over_the_PostgreSQL_state_store()
    {
        var kernel = await KernelAsync(await server.CreateDatabaseAsync());
        await GivenAsync(kernel, Ctx, new SetRuleBinding(Id(), RuleToys.DiscountSlot, "toy.loyalty"));
        await GivenAsync(kernel, Ctx, new SetLoyalty(Id(), "C1", 12m));
        var session = await ReadSideRules.For(kernel.Catalog, kernel, Ctx).OpenAsync([RuleToys.DiscountSlot], 0, Ct);

        decimal answer;
        while (true)
        {
            session.BeginPass(discovery: false);
            try
            {
                answer = session.Provide(RuleToys.Discount, new DiscountRequest(RuleToys.A, "C1")).Percent;
                break;
            }
            catch (StreamNotLoadedException)
            {
                await session.LoadPendingAsync(Ct);
            }
        }

        Assert.Equal(12m, answer);
        Assert.Equal([BindingOfA + "@1", RuleToys.Loyalty(RuleToys.A, "C1") + "@1"], session.Reads);
    }

    [Fact]
    public Task RB100_to_RB106_random_bindings_and_quotes_give_the_same_results_on_both_kernels()
    {
        // The invariants "in memory and on PostgreSQL": every step (events, records, errors, read set) and the final
        // binding records agree; the in-memory property tests check the model.
        var providers = new[] { RuleBindings.BuiltIn, "toy.loyalty", "toy.flat-five", "toy.plus-five", "toy.over", "acme.other" };
        var step = Gen.Select(
            Gen.Int[0, 2], Gen.Bool, Gen.OneOf("C1", "C2"), Gen.OneOf(providers), Gen.Int[0, 120],
            (kind, inB, customer, provider, value) => (InB: inB, Command: kind switch
            {
                0 => (Command)new SetRuleBinding(Guid.NewGuid(), RuleToys.DiscountSlot, provider),
                1 => new SetLoyalty(Guid.NewGuid(), customer, value),
                _ => new QuoteDiscount(Guid.NewGuid(), customer),
            }));

        return step.Array[1, 10].SampleAsync(
            async sequence =>
            {
                IModule[] Modules()
                {
                    var spy = new RuleSpy();
                    return RuleToys.Modules(spy, new RoundToyModule(spy), new LawToyModule(spy), new BadToyModule(spy));
                }

                await using var memory = await new InMemoryKernelFactory().StartAsync(Modules());
                await using var postgres = await new PostgresKernelFactory(server).StartAsync(Modules());
                foreach (var (inB, command) in sequence)
                {
                    var context = inB ? InB : Ctx;
                    var plan = CommandPlan.Of(command);
                    Assert.Equal(Steps(await memory.Kernel.SimulateAsync(context, plan, Ct)), Steps(await postgres.Kernel.SimulateAsync(context, plan, Ct)));
                    var inMemory = await memory.Kernel.ExecuteAsync(context, plan, Ct);
                    var onPostgres = await postgres.Kernel.ExecuteAsync(context, plan, Ct);
                    Assert.Equal(Steps(inMemory), Steps(onPostgres));
                    Assert.Equal(inMemory.Committed, onPostgres.Committed);
                }

                foreach (var company in new[] { RuleToys.A, RuleToys.B })
                {
                    var binding = RuleToys.Binding(company);
                    Assert.Equal(Canon.Json(await memory.StateAsync<RuleBindingState>(binding)), Canon.Json(await postgres.StateAsync<RuleBindingState>(binding)));
                }
            },
            iter: 8,
            threads: 1);
    }

    private static string Steps(ExecutionResult result) => Canon.Json(result.Steps.Select(s => new
    {
        events = s.Events,
        records = s.Records,
        errors = s.Errors,
        reads = s.Reads.Select(r => $"{r}").ToArray(),
    }));
}
