using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.XlCompany;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md sections 4 and 6, the pack update worker driven through
/// <see cref="PackUpdateRunner.RunAsync"/> with a fixed clock (#505): which packs it submits and how (AP40), idempotent
/// retries and concurrent runners (AP41), a typed refusal recorded once (AP42), exceptions counted to three (AP43), a newer
/// version tried again (AP44), closed periods (AP47), dependency order (AP49) and a person applying between the refusal
/// and its record (AP49a). In memory; AP45 and AP46 (PostgreSQL) are in the host tests.
/// </summary>
public sealed class PackUpdateRunnerTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static readonly CompanyId C2 = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    private static readonly CompanyId C3 = new(new Guid("00000000-0000-0000-0000-0000000000c3"));

    private static readonly CompanyId C4 = new(new Guid("00000000-0000-0000-0000-0000000000c4"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string J(object? value) => KernelJson.Canonical(value);

    private static PackUpdateRunner Runner(IKernel kernel, InMemoryKernel store, PackUpdateFailures? failures = null) =>
        new(kernel, store, store.Catalog, new FixedClock(new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.Zero)), failures ?? new PackUpdateFailures());

    private static Guid Derived(CompanyId company, string pack, int version, string what) =>
        DerivedIds.For(Tenant, "pack-additions", company.Value.ToString("D"), pack, version.ToString(System.Globalization.CultureInfo.InvariantCulture), what);

    private static CommandContext In(CompanyId company) => Xl.Person with { Company = company };

    /// <summary>Company <paramref name="company"/> of country XL on XL <paramref name="version"/> (0: no pack).</summary>
    private static void Company(InMemoryKernel kernel, ToyXlModule toy, CompanyId company, int version)
    {
        Given(kernel, In(company), NewCompany(company.Value));
        if (version > 0)
        {
            toy.Content = version;
            Given(kernel, In(company), new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
            toy.Content = toy.Installed;
        }
    }

    private static int Count<TEvent>(InMemoryKernel kernel, CompanyId? company = null)
        where TEvent : Event =>
        kernel.Log.Count(r => r.Event is TEvent && (company is null || r.Stream == FinanceStreams.SetupPack(company.Value, Xl.Code)));

    // ---- AP40 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP40_one_plan_for_the_company_that_is_behind_as_the_system_with_derived_ids_and_a_vouched_source()
    {
        var toy = new ToyXlModule();
        var kernel = new InMemoryKernel(new FinanceModule(), toy);
        Company(kernel, toy, C1, 1);
        Company(kernel, toy, C2, 2);
        Company(kernel, toy, C3, 0);
        var recording = new RecordingKernel(kernel);

        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        var (context, plan) = Assert.Single(recording.Executed);
        Assert.Equal(C1, context.Company);
        Assert.Equal(Tenant, context.Tenant);
        Assert.Equal(new Actor("country-packs", ActorKind.System), context.Actor);
        Assert.Equal(SetupPacks.UpdateActor, context.Actor);
        Assert.Null(context.OnBehalfOf);
        Assert.Equal("Country pack XL 1 → 2: automatic additions.", context.Provenance?.Reason);
        var source = Assert.Single(context.Provenance!.Sources);
        Assert.Equal(("country-pack", "XL@2"), (source.Kind, source.Id));
        Assert.True(context.Provenance.Vouched);
        Assert.True(plan.AddOnly);
        Assert.Equal(Derived(C1, Xl.Code, 2, "plan"), plan.PlanId);
        var command = Assert.IsType<ApplyCountryPackAdditions>(Assert.Single(plan.Commands));
        Assert.Equal((Derived(C1, Xl.Code, 2, "command"), Xl.Code), (command.CommandId, command.PackCode));

        // It committed for C1; C2 and C3 are untouched.
        Assert.Equal(2, Xl.Applied(kernel)!.Auto!.Version);
        Assert.Null(Xl.Applied(kernel, C2)!.Auto);
        Assert.Null(Xl.Applied(kernel, C3));
        Assert.DoesNotContain(kernel.Audit, a => a.Company != C1 && a.Actor == SetupPacks.UpdateActor);
    }

    // ---- AP41 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP41_running_again_commits_nothing_and_records_no_refusal()
    {
        var (kernel, _) = OnV1();
        await Runner(kernel, kernel).RunAsync(Tenant, Ct);
        Assert.Equal(1, Count<CountryPackAdditionsApplied>(kernel));
        var log = kernel.Log.Count;

        await Runner(kernel, kernel).RunAsync(Tenant, Ct);

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(0, Count<CountryPackAdditionsRefused>(kernel));
    }

    [Fact]
    public async Task AP41_a_resubmitted_plan_after_a_lost_answer_is_a_duplicate_and_treated_as_done()
    {
        // A second server (or a retry after a lost answer) submits the same derived plan id: the kernel returns the stored
        // result, so the worker's ids alone make the run idempotent.
        var (kernel, _) = OnV1();
        await Runner(kernel, kernel).RunAsync(Tenant, Ct);
        var recording = new RecordingKernel(kernel);
        var plan = new CommandPlan(Derived(C1, Xl.Code, 2, "plan"), [new ApplyCountryPackAdditions(Derived(C1, Xl.Code, 2, "command"), Xl.Code)]) { AddOnly = true };

        var again = await recording.ExecuteAsync(Xl.System(), plan, Ct);

        Assert.True(again.Duplicate, "The same plan id must return the stored result.");
        Assert.Equal(1, Count<CountryPackAdditionsApplied>(kernel));
    }

    [Fact]
    public async Task AP41_two_runners_at_the_same_time_commit_one_run_and_record_no_refusal()
    {
        var (kernel, _) = OnV1();

        await Task.WhenAll(
            Task.Run(() => Runner(kernel, kernel).RunAsync(Tenant, Ct), Ct),
            Task.Run(() => Runner(kernel, kernel).RunAsync(Tenant, Ct), Ct));

        Assert.Equal(1, Count<CountryPackAdditionsApplied>(kernel));
        Assert.Equal(0, Count<CountryPackAdditionsRefused>(kernel));
        Assert.Equal(1, kernel.State<AccountState>(FinanceStreams.Account(C1, "2000"))?.Version);
    }

    // ---- AP42 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP42_a_typed_refusal_is_recorded_once_with_the_step_key_and_the_version_is_not_tried_again()
    {
        var blocker = new ToySystemBlockerModule();
        var (kernel, _) = OnV1(more: blocker);
        var recording = new RecordingKernel(kernel);

        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        Assert.Equal(0, Count<CountryPackAdditionsApplied>(kernel));
        Assert.Null(kernel.State<AccountState>(FinanceStreams.Account(C1, "2000")));
        Assert.Null(kernel.State<ToyGroupState>(Xl.Group(C1, "G")));
        var refused = Assert.Single(kernel.Log, r => r.Event is CountryPackAdditionsRefused);
        Assert.Equal(
            J(new CountryPackAdditionsRefused(Xl.Code, 2, [new PackRefusalReason("toy.blocked", "no", "toy-blocked", "account:2000")])),
            J(refused.Event));
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == refused.CommandId);
        Assert.Equal((SetupPacks.UpdateActor, "countrypack.record-additions-refusal"), (audit.Actor, audit.CommandName));
        Assert.Equal(Derived(C1, Xl.Code, 2, "refused"), audit.PlanId);
        Assert.Equal(1, Xl.Applied(kernel)!.Version);
        Assert.Equal(2, Xl.Applied(kernel)!.Auto!.Version);

        recording.Executed.Clear();
        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        Assert.Empty(recording.Executed);
        Assert.Single(kernel.Log, r => r.Event is CountryPackAdditionsRefused);
    }

    [Fact]
    public async Task AP42_the_first_commands_own_refusal_carries_no_step_key()
    {
        // countrypack.too-large is the apply-additions command's own error: no step key.
        var many = new List<SetupStep>(Xl.V1Steps());
        for (var i = 0; i <= SetupPacks.MaxSteps; i++)
        {
            var no = (5000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            many.Add(Assert.Single(new SetupPackBuilder(Xl.Code, 2, Xl.Code).Account(no, "A", AccountCategory.Asset).Build().Steps) with { Kind = PackStepKind.Additive });
        }

        var toy = new ToyXlModule(versions: new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = new SetupPack(Xl.Code, 2, Xl.Code, many) });
        var (kernel, _) = OnV1(toy: toy);

        await Runner(kernel, kernel).RunAsync(Tenant, Ct);

        var reason = Assert.Single(Xl.Applied(kernel)!.Auto!.Refused);
        Assert.Equal(("countrypack.too-large", (string?)null), (reason.Code, reason.StepKey));
    }

    // ---- AP43 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP43_an_exception_is_tried_three_times_then_recorded_once_and_other_companies_go_on()
    {
        var toy = new ToyXlModule();
        var kernel = new InMemoryKernel(new FinanceModule(), toy);
        Company(kernel, toy, C1, 1);
        Company(kernel, toy, C4, 1);
        var recording = new RecordingKernel(kernel)
        {
            Throw = (context, plan) => context.Company == C1 && plan.Commands[0] is ApplyCountryPackAdditions,
        };
        var failures = new PackUpdateFailures();

        for (var tick = 1; tick <= 3; tick++)
        {
            await RunTolerantAsync(Runner(recording, kernel, failures));
            if (tick == 1)
            {
                // The other company of the tenant is updated on the first tick.
                Assert.Equal(2, Xl.Applied(kernel, C4)!.Auto!.Version);
            }

            if (tick < 3)
            {
                Assert.Null(Xl.Applied(kernel, C1)!.Auto);
            }
        }

        Assert.Equal(3, recording.Thrown);
        Assert.Equal(
            J(new PackAutoUpdate(1, 2, [], [], [new PackRefusalReason("countrypack.additions-failed", null, null, null)], false)),
            J(Xl.Applied(kernel, C1)!.Auto));

        await RunTolerantAsync(Runner(recording, kernel, failures));

        Assert.Equal(3, recording.Thrown);
        Assert.Single(kernel.Log, r => r.Event is CountryPackAdditionsRefused);
        Assert.Equal(1, Count<CountryPackAdditionsApplied>(kernel, C4));
    }

    [Fact]
    public async Task AP43_a_restart_starts_the_count_again()
    {
        var (kernel, _) = OnV1();
        var recording = new RecordingKernel(kernel) { Throw = (_, plan) => plan.Commands[0] is ApplyCountryPackAdditions };

        await RunTolerantAsync(Runner(recording, kernel, new PackUpdateFailures()));
        await RunTolerantAsync(Runner(recording, kernel, new PackUpdateFailures()));
        await RunTolerantAsync(Runner(recording, kernel, new PackUpdateFailures()));

        Assert.Equal(3, recording.Thrown);
        Assert.Null(Xl.Applied(kernel)!.Auto);
    }

    /// <summary>A failure in one company may surface from the tick (as ScheduleRunner's aggregate) or be logged only: either is allowed.</summary>
    private static async Task RunTolerantAsync(PackUpdateRunner runner)
    {
        try
        {
            await runner.RunAsync(Tenant, Ct);
        }
        catch (Exception e) when (e is not NotImplementedException)
        {
        }
    }

    // ---- AP44 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP44_a_refused_version_does_not_stop_the_next_one_which_runs_under_new_ids()
    {
        var toy = new ToyXlModule(installed: 3, versions: new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = Xl.V2(), [3] = Xl.V3() });
        var (kernel, _) = OnV1(toy: toy);
        Given(kernel, Xl.System(), new RecordCountryPackAdditionsRefusal(Guid.NewGuid(), Xl.Code, 2, [new PackRefusalReason("toy.blocked", "no", "toy-blocked", "account:2000")]));
        var recording = new RecordingKernel(kernel);

        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        var (_, plan) = Assert.Single(recording.Executed);
        Assert.Equal(Derived(C1, Xl.Code, 3, "plan"), plan.PlanId);
        var auto = Xl.Applied(kernel)!.Auto!;
        Assert.Equal((1, 3, 0), (auto.FromVersion, auto.Version, auto.Refused.Count));
        Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(C1, "3000")));
    }

    // ---- AP47 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP47_the_additions_commit_when_every_period_is_closed()
    {
        var (kernel, _) = OnV1();
        Given(kernel, Xl.Person, [.. Enumerable.Range(1, 12).Select(m => (Command)new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, m, 1)))]);

        await Runner(kernel, kernel).RunAsync(Tenant, Ct);

        Assert.Equal(1, Count<CountryPackAdditionsApplied>(kernel));
        Assert.Empty(kernel.Journal);
    }

    // ---- AP49 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP49_a_pack_is_visited_after_the_pack_it_depends_on_not_by_code_or_applied_order()
    {
        var toy = new ToyXlModule(regional: new Dictionary<int, SetupPack> { [1] = Xl.Regional(1), [2] = Xl.Regional(2) });
        var kernel = new InMemoryKernel(new FinanceModule(), toy);
        toy.Content = 1;
        toy.RegionalContent = 1;
        Given(kernel, Xl.Person, NewCompany(), new ApplyCountryPack(Guid.NewGuid(), Xl.Code), new ApplyCountryPack(Guid.NewGuid(), Xl.RegionalCode));
        toy.Content = 2;
        toy.RegionalContent = 2;
        var recording = new RecordingKernel(kernel);

        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        Assert.Equal(
            [Xl.RegionalCode, Xl.Code],
            recording.Executed.Select(e => Assert.IsType<ApplyCountryPackAdditions>(e.Plan.Commands[0]).PackCode).ToArray());
        Assert.Equal(2, Xl.Applied(kernel, pack: Xl.RegionalCode)!.Version);
    }

    // ---- AP49a ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP49a_a_person_applying_before_the_refusal_commits_makes_the_refusal_moot()
    {
        var (kernel, _) = OnV1(more: new ToySystemBlockerModule());
        var recording = new RecordingKernel(kernel)
        {
            Before = (_, plan) =>
            {
                if (plan.Commands[0] is RecordCountryPackAdditionsRefusal)
                {
                    Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
                }
            },
        };

        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        Assert.Contains(recording.Executed, e => e.Plan.Commands[0] is RecordCountryPackAdditionsRefusal);
        Assert.Equal(0, Count<CountryPackAdditionsRefused>(kernel));
        Assert.Equal(J(new AppliedSetupPackState(Xl.Code, 2)), J(Xl.Applied(kernel)));

        recording.Executed.Clear();
        await Runner(recording, kernel).RunAsync(Tenant, Ct);
        Assert.Empty(recording.Executed);
    }

    // ---- AP46 in memory: the person first --------------------------------------------------------------------------------

    [Fact]
    public async Task AP46_a_person_applying_just_before_the_workers_plan_commits_leaves_the_worker_done_and_the_full_apply_state()
    {
        var (alone, _) = OnV1();
        var aloneMark = PackFinalState.Mark.Of(alone);
        Given(alone, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));

        var (kernel, _) = OnV1();
        var mark = PackFinalState.Mark.Of(kernel);
        var auditMark = kernel.Audit.Count;
        var recording = new RecordingKernel(kernel)
        {
            Before = (_, plan) =>
            {
                if (plan.Commands[0] is ApplyCountryPackAdditions)
                {
                    Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
                }
            },
        };

        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        // The worker's plan was refused countrypack.already-applied and treated as done: no refusal recorded, no retry.
        Assert.Single(recording.Executed, e => e.Plan.Commands[0] is ApplyCountryPackAdditions);
        Assert.DoesNotContain(recording.Executed, e => e.Plan.Commands[0] is RecordCountryPackAdditionsRefusal);
        Assert.Equal(0, Count<CountryPackAdditionsRefused>(kernel));
        Assert.Equal(0, Count<CountryPackAdditionsApplied>(kernel));
        PackFinalState.AssertSame(alone, aloneMark, kernel, mark, "person first");
        Assert.Equal(2, Xl.Applied(kernel)!.Version);

        // Every step ran once, under the person's ids.
        var ids = kernel.Audit.Skip(auditMark).Select(a => a.CommandId).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        foreach (var step in Xl.V2().Steps)
        {
            Assert.DoesNotContain(SetupPacks.AutoStepCommandId(Tenant, C1, Xl.Code, 2, step.Key), ids);
        }

        recording.Executed.Clear();
        await Runner(recording, kernel).RunAsync(Tenant, Ct);
        Assert.Empty(recording.Executed);
    }

    // ---- what the worker leaves alone -------------------------------------------------------------------------------------

    [Fact]
    public async Task A_pack_no_installed_module_supplies_is_left_alone()
    {
        var (kernel, _) = OnV1();
        kernel.Seed(FinanceStreams.SetupPack(C1, "ZZ"), new CountryPackApplied("ZZ", 1, null));
        var recording = new RecordingKernel(kernel);

        await Runner(recording, kernel).RunAsync(Tenant, Ct);

        Assert.DoesNotContain(recording.Executed, e => e.Plan.Commands[0] is ApplyCountryPackAdditions { PackCode: "ZZ" });
        Assert.Single(recording.Executed);
    }

    [Fact]
    public async Task A_company_of_another_tenant_is_not_visited()
    {
        var (kernel, _) = OnV1();
        var recording = new RecordingKernel(kernel);

        await Runner(recording, kernel).RunAsync(new TenantId(new Guid("00000000-0000-0000-0000-0000000000a9")), Ct);

        Assert.Empty(recording.Executed);
        Assert.Null(Xl.Applied(kernel)!.Auto);
    }
}

/// <summary>Refuses <c>account.create</c> of 2000 with <c>toy.blocked</c> for a system actor only, so a person may still apply.</summary>
public sealed class ToySystemBlockerModule : IModule
{
    public string Name => "toy.system-blocker";

    public void Register(IModuleBuilder builder) => builder.Validate(new Blocker());

    private sealed class Blocker : ICommandValidator<CreateAccount>
    {
        public IEnumerable<TypedError> Validate(CreateAccount command, IReadContext reads)
        {
            if (command.No == "2000" && reads.Context.Actor.Kind == ActorKind.System)
            {
                yield return new TypedError("toy.blocked", "Account 2000 is blocked for the system in this test.", "no", "toy-blocked");
            }
        }
    }
}

/// <summary>A kernel that records what it is asked to execute and can throw or run something first.</summary>
public sealed class RecordingKernel(IKernel inner) : IKernel
{
    private readonly object _gate = new();

    public List<(CommandContext Context, CommandPlan Plan)> Executed { get; } = [];

    public Func<CommandContext, CommandPlan, bool>? Throw { get; init; }

    public Action<CommandContext, CommandPlan>? Before { get; init; }

    public int Thrown { get; private set; }

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            Executed.Add((context, plan));
            if (Throw?.Invoke(context, plan) == true)
            {
                Thrown++;
                throw new InvalidOperationException("Injected failure for " + context.Company.Value);
            }
        }

        Before?.Invoke(context, plan);
        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}

/// <summary>A clock fixed at one instant.</summary>
public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
