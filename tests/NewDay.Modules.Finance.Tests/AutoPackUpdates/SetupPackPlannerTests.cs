using NewDay.Kernel;
using static NewDay.Modules.Finance.Tests.XlCompany;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md section 2, the planner (AP10–AP14, #505): one pure planner for both paths; each step
/// whose <c>Exists</c> is false, in pack order, marked Auto or Held by the four rules. In memory.
/// </summary>
public sealed class SetupPackPlannerTests
{
    // ---- AP10 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP10_on_C1_the_additive_steps_are_auto_and_the_rest_and_what_requires_them_is_held_in_pack_order()
    {
        var (kernel, _) = OnV1();

        var plan = await PlanAsync(kernel, Xl.V2());

        Assert.Equal(
            new (string, bool)[]
            {
                ("account:2000", true),
                (Xl.AccountUpdateKey, false), // Modifying (rule 1)
                (Xl.SetupKey, false), // Additive but requires a held step (rule 3)
                (Xl.GroupKey, true),
                (Xl.GroupDefaultKey, true), // completes group:G, which is missing and Auto (rule 2)
                (Xl.RateKey, false), // Modifying (rule 1)
                (Xl.ScheduleKey, false), // Delegating (rule 1)
            },
            plan);
    }

    [Fact]
    public async Task AP10_a_step_that_exists_is_not_in_the_plan_whatever_its_kind()
    {
        // The v1 steps exist on C1: none is planned, although they are in the pack.
        var (kernel, _) = OnV1();

        var keys = (await PlanAsync(kernel, Xl.V2())).Select(p => p.Key).ToArray();

        Assert.DoesNotContain("account:1000", keys);
        Assert.DoesNotContain("series:INV", keys);
        Assert.DoesNotContain("category:STD", keys);
    }

    [Fact]
    public async Task AP10_held_propagates_through_requires_transitively()
    {
        // setup:Y requires setup:X, which requires the held update: Y is held too, although only X names the update.
        var (kernel, _) = OnV1();
        var y = new SetupStep("setup:Y", PackStepKind.Additive, id => new CreateToySetup(id, "Y", "1000"), (_, _) => false) { Requires = [Xl.SetupKey] };

        var plan = await PlanAsync(kernel, Xl.V2With(y));

        Assert.Equal(("setup:Y", false), plan[^1]);
    }

    // ---- AP11 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP11_when_the_tenant_renamed_1000_the_update_is_moot_and_setup_X_is_never_held()
    {
        var (kernel, _) = OnV1(XlTenantChanges.None with { Rename1000 = true });

        var plan = await PlanAsync(kernel, Xl.V2());

        Assert.DoesNotContain(plan, p => p.Key == Xl.AccountUpdateKey);
        // Setup X's own guard skips it for a renamed 1000: absent, not held.
        Assert.DoesNotContain(plan, p => p.Key == Xl.SetupKey);
        Assert.Equal(["account:2000", Xl.GroupKey, Xl.GroupDefaultKey], plan.Where(p => p.Auto).Select(p => p.Key).ToArray());
        Assert.Equal([Xl.RateKey, Xl.ScheduleKey], plan.Where(p => !p.Auto).Select(p => p.Key).ToArray());
    }

    [Fact]
    public async Task AP11_when_the_tenant_turned_off_direct_posting_on_1000_the_update_is_moot_and_setup_X_is_auto()
    {
        var (kernel, _) = OnV1(XlTenantChanges.None with { NoDirect1000 = true });

        var plan = await PlanAsync(kernel, Xl.V2());

        Assert.DoesNotContain(plan, p => p.Key == Xl.AccountUpdateKey);
        Assert.Contains((Xl.SetupKey, true), plan);
    }

    // ---- AP12 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP12_a_default_on_a_group_made_by_hand_would_change_an_existing_record_and_is_held()
    {
        var (kernel, _) = OnV1(XlTenantChanges.None with { GroupByHand = true });

        var plan = await PlanAsync(kernel, Xl.V2());

        Assert.DoesNotContain(plan, p => p.Key == Xl.GroupKey);
        Assert.Contains((Xl.GroupDefaultKey, false), plan);
    }

    [Fact]
    public async Task AP12_a_default_whose_group_step_is_itself_held_is_held()
    {
        // Group G declared Modifying (held): its default may not run without it.
        var (kernel, _) = OnV1();
        var steps = Xl.V2().Steps.Select(s => s.Key == Xl.GroupKey ? s with { Kind = PackStepKind.Modifying } : s).ToArray();

        var plan = await PlanAsync(kernel, new SetupPack(Xl.Code, 2, Xl.Code, steps));

        Assert.Contains((Xl.GroupKey, false), plan);
        Assert.Contains((Xl.GroupDefaultKey, false), plan);
    }

    // ---- AP13 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP13_a_company_at_v2_has_an_empty_plan()
    {
        var (kernel, _) = OnV1();
        Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
        Assert.Equal(2, Xl.Applied(kernel)?.Version);

        Assert.Empty(await PlanAsync(kernel, Xl.V2()));
    }

    // ---- AP14 -------------------------------------------------------------------------------------------------------------

    public static TheoryData<string> States() => new(XlTenantChanges.All().Select(c => c.ToString()));

    private static XlTenantChanges Parse(string text) => XlTenantChanges.All().Single(c => c.ToString() == text);

    [Theory]
    [MemberData(nameof(States))]
    public async Task AP14_property_the_plan_is_the_same_twice_and_follows_the_rules_for_any_company_state(string state)
    {
        var (kernel, _) = OnV1(Parse(state));

        foreach (var pack in new[] { Xl.V2(), Xl.V2(withSchedule: false), Xl.V3() })
        {
            var first = await PlanAsync(kernel, pack);
            var second = await PlanAsync(kernel, pack);
            Assert.Equal(first, second);

            // Pack order, and only steps of the pack.
            var order = pack.Steps.Select(s => s.Key).ToList();
            Assert.Equal(first.OrderBy(p => order.IndexOf(p.Key)).ToArray(), first);

            // The rules, checked from the declarations: a non-additive step is never auto; an auto step never requires a
            // held one; a completing step is auto only together with the step it completes.
            var byKey = pack.Steps.ToDictionary(s => s.Key);
            var auto = first.Where(p => p.Auto).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            var held = first.Where(p => !p.Auto).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in auto)
            {
                var step = byKey[key];
                Assert.Equal(PackStepKind.Additive, step.Kind);
                Assert.DoesNotContain(step.Requires, held.Contains);
                if (step.Completes is { } completed)
                {
                    Assert.Contains(completed, auto);
                }
            }
        }
    }
}
