using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md AP4, AP5, AP7 and AP8 (#505): every step of every shipped pack declares an honest kind
/// (changes of existing records are Modifying, schedules Delegating, a step finishing another only after an Additive one),
/// and the synchronous reactor classes of the two pack events outside finance (whose step reactor is finance's own) are
/// exactly <see cref="SetupPacks.AdditiveFollowUps"/>, each of which reacts to both events.
/// </summary>
public sealed class PackStepKindArchitectureTests
{
    /// <summary>The packs the shipped distribution declares, with their content.</summary>
    private static readonly Dictionary<string, SetupPack> ShippedPacks = new(StringComparer.Ordinal)
    {
        [EstonianLocalizationModule.PackCode] = EstonianSetup.Pack,
        [EuLocalizationModule.PackCode] = EuLocalizationModule.Pack,
    };

    private static ModuleCatalog Catalog() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

    private static string CommandOf(SetupStep step) => ContractNameAttribute.Of(step.Create(Guid.Empty).GetType()) ?? step.Create(Guid.Empty).GetType().Name;

    [Fact]
    public void The_list_of_shipped_packs_is_complete()
    {
        Assert.Equal(ShippedPacks.Keys.Order(StringComparer.Ordinal), Catalog().CountryPacks.Select(p => p.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AP7_every_step_of_every_shipped_pack_has_a_defined_kind()
    {
        var undefined = ShippedPacks.Values
            .SelectMany(p => p.Steps.Select(s => (Pack: p.Code, Step: s)))
            .Where(x => !Enum.IsDefined(x.Step.Kind))
            .Select(x => x.Pack + ":" + x.Step.Key)
            .ToArray();

        Assert.True(undefined.Length == 0, "Steps without a defined kind: " + string.Join(", ", undefined));
    }

    [Fact]
    public void AP7_every_account_update_and_tax_rate_step_is_modifying_and_every_schedule_step_delegating()
    {
        var wrong = new List<string>();
        foreach (var pack in ShippedPacks.Values)
        {
            foreach (var step in pack.Steps)
            {
                var expected = CommandOf(step) switch
                {
                    "account.update" or "tax.set-rate" => PackStepKind.Modifying,
                    "schedule.create" => PackStepKind.Delegating,
                    _ => (PackStepKind?)null,
                };
                if (expected is { } kind && step.Kind != kind)
                {
                    wrong.Add($"{pack.Code}:{step.Key} ({CommandOf(step)}) is {step.Kind}, must be {kind}");
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Contains(ShippedPacks.Values.SelectMany(p => p.Steps), s => CommandOf(s) == "schedule.create");
        Assert.Contains(ShippedPacks.Values.SelectMany(p => p.Steps), s => CommandOf(s) == "account.update");
    }

    [Fact]
    public void AP7_a_step_completes_only_an_additive_step_and_is_itself_additive()
    {
        var wrong = new List<string>();
        foreach (var pack in ShippedPacks.Values)
        {
            var byKey = pack.Steps.ToDictionary(s => s.Key, StringComparer.Ordinal);
            foreach (var step in pack.Steps.Where(s => s.Completes is not null))
            {
                if (step.Kind != PackStepKind.Additive || !byKey.TryGetValue(step.Completes!, out var completed) || completed.Kind != PackStepKind.Additive)
                {
                    wrong.Add($"{pack.Code}:{step.Key} completes {step.Completes}");
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void AP4_AP5_the_shipped_declarations()
    {
        Assert.Equal(PackStepKind.Modifying, EstonianSetup.Pack.Steps.Single(s => s.Key == "account-update:1500:no-direct-posting").Kind);
        Assert.Equal(PackStepKind.Modifying, EstonianSetup.Pack.Steps.Single(s => s.Key == "inventory-setup-standard:GOODS").Kind);
        Assert.Equal(["account-update:1500:no-direct-posting"], EstonianSetup.Pack.Steps.Single(s => s.Key == "inventory-setup:GOODS").Requires);
        Assert.Equal(PackStepKind.Delegating, EuLocalizationModule.Pack.Steps.Single(s => s.Key == "schedule:" + EuLocalizationModule.EcbScheduleCode).Kind);
    }

    // ---- AP8 ------------------------------------------------------------------------------------------------------------

    private static IEnumerable<Type> ReactorsOf(Type @event) =>
        global::NewDay.Server.Distribution.Modules()
            .Select(m => m.GetType().Assembly)
            .Distinct()
            .SelectMany(a => a.GetTypes())
            .Where(t => !t.IsAbstract && t.GetInterfaces().Contains(typeof(ISyncReactor<>).MakeGenericType(@event)));

    [Fact]
    public void AP8_the_reactors_of_the_two_pack_events_outside_finance_are_exactly_the_additive_follow_ups()
    {
        var finance = typeof(FinanceModule).Assembly;
        var followUps = SetupPacks.AdditiveFollowUps.OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray();

        Assert.Equal(["LedgerPackSetup", "PaymentPackSetup"], followUps.Select(t => t.Name).Order(StringComparer.Ordinal).ToArray());
        foreach (var @event in new[] { typeof(CountryPackApplied), typeof(CountryPackAdditionsApplied) })
        {
            var outside = ReactorsOf(@event).Where(t => t.Assembly != finance).OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray();
            Assert.True(
                followUps.SequenceEqual(outside),
                $"The reactors of {ContractNameAttribute.Of(@event)} outside finance must be SetupPacks.AdditiveFollowUps; found {string.Join(", ", outside.Select(t => t.FullName))}");
        }
    }

    [Fact]
    public void AP8_m8_finance_reacts_to_each_pack_event_only_through_its_step_reactor()
    {
        // Review of PR #511 (m8): a second finance reactor of either event would run outside AdditiveFollowUps unchecked.
        var finance = typeof(FinanceModule).Assembly;

        foreach (var @event in new[] { typeof(CountryPackApplied), typeof(CountryPackAdditionsApplied) })
        {
            var reactor = Assert.Single(ReactorsOf(@event), t => t.Assembly == finance);
            Assert.Equal("StepReactor", reactor.Name);
        }
    }

    [Fact]
    public void AP8_reflection_sees_internal_reactors()
    {
        // The guard of the two tests above: the follow-ups are internal classes, so the scan must include non-public types.
        Assert.Contains(ReactorsOf(typeof(CountryPackApplied)), t => !t.IsPublic && t.Name == "LedgerPackSetup");
    }
}
