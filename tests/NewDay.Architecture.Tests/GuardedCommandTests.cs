using System.Collections;
using System.Reflection;
using System.Text.Json;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/slice-2/identity.md, I61: which commands are guarded is said in one place (<see cref="ScopeCatalog.IsGuarded"/>),
/// from the scope catalogue, and every shipped type that stores or shows a command is known to <see cref="CarriedCommands"/>. A new
/// command about access, a new type that carries commands and a new view of an approval or a schedule each fail a test here until
/// somebody says what holds for them.
/// </summary>
public sealed class GuardedCommandTests
{
    private const string Guarded = "identity.assign-role";

    private const string Ordinary = "currency.set-exchange-rate";

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    /// <summary>The families of commands about access and personal data (spec identity I61).</summary>
    private static readonly string[] Families = ["identity.", "person-data."];

    /// <summary>
    /// The tenant's own commands that are not about who may do what or about a person's data: companies, features, release rings
    /// and extensions. Their history is read by every member.
    /// </summary>
    private static readonly string[] OpenTenantCommands =
        ["company.create", "extensions.install", "extensions.uninstall", "feature.disable", "feature.enable", "release-ring.set"];

    private static readonly string[] StepTypes = [nameof(ProposedStep), nameof(ScheduledStep), nameof(ScheduleStepView)];

    /// <summary>One value of every type that carries commands, carrying <paramref name="command"/>.</summary>
    private static object[] Shown(string command)
    {
        ScheduledStep[] steps = [new(command, JsonElement.Parse("{}"))];
        ProposedStep[] proposed = [new(command, JsonElement.Parse("{}"))];
        var mornings = new Recurrence("0 6 * * *", "Europe/Berlin");
        var approval = Approval(proposed);
        return
        [
            approval,
            new RequestApproval(Guid.NewGuid(), approval.ApprovalId, approval.PlanId, proposed, approval.RequestedBy, OnBehalfOf: null, CorrelationId: null, Provenance: null, approval.Decision),
            new ApprovalRequested(approval.ApprovalId, approval.PlanId, proposed, approval.RequestedBy, OnBehalfOf: null, CorrelationId: null, Provenance: null, approval.Decision),
            new ScheduleState("s", "S", steps, mornings, Enabled: true, new Actor("p", ActorKind.Person), RunAsOnBehalfOf: null),
            new CreateSchedule(Guid.NewGuid(), "s", "S", steps, mornings),
            new UpdateSchedule(Guid.NewGuid(), "s", "S", steps, mornings),
            new ScheduleView("s", "S", [new ScheduleStepView(command, "{}")], "0 6 * * *", "Europe/Berlin", Enabled: true, "p", RunAsOnBehalfOf: null, LastRunAt: null, LastOutcome: null, LastErrors: null),
        ];
    }

    [Fact]
    public void I61_the_guarded_commands_are_those_about_access_and_personal_data()
    {
        // [SCENARIO] I61: internal commands too (nobody sends them, but an approval or a history may name them).
        var commands = Catalog.Value.Commands.Values.Concat(Catalog.Value.KernelCommands.Values).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var expected = commands
            .Where(c => Families.Any(f => c.StartsWith(f, StringComparison.Ordinal)) || ScopeCatalog.Default.ScopeFor(c) == NewDayScopes.IdentityAdmin)
            .ToArray();

        Assert.Equal(expected, commands.Where(ScopeCatalog.Default.IsGuarded));
        Assert.False(ScopeCatalog.Default.IsGuarded(Ordinary));
        foreach (var family in Families)
        {
            Assert.Contains(expected, c => c.StartsWith(family, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void I61_a_command_of_the_tenant_is_guarded_or_said_here_to_be_open()
    {
        // [SCENARIO] I61: who may do what is the tenant's, so a new command about access shows up here, whatever its family is called.
        var open = Catalog.Value.Commands.Values.Concat(Catalog.Value.KernelCommands.Values)
            .Distinct(StringComparer.Ordinal)
            .Where(c => ScopeCatalog.Default.IsTenantLevel(c) && !ScopeCatalog.Default.IsGuarded(c))
            .Order(StringComparer.Ordinal);

        Assert.Equal(OpenTenantCommands, open);
    }

    [Fact]
    public void I61_every_shipped_record_of_those_families_is_guarded_with_them()
    {
        // [SCENARIO] I61: the same answer decides who reads the history of a record of the family.
        var c = Catalog.Value;
        var categories = c.Records.Keys.Concat(c.Projections.Keys).Concat(c.SyncProjections.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        var guarded = categories.Where(ScopeCatalog.Default.IsGuarded).ToArray();

        Assert.Equal(categories.Where(n => Families.Any(f => n.StartsWith(f, StringComparison.Ordinal))), guarded);
        Assert.Contains("identity.invitation", guarded);
        Assert.Contains(guarded, n => n.StartsWith("person-data.", StringComparison.Ordinal));
    }

    [Fact]
    public void I61_what_a_shown_type_carries_is_read_from_every_type_that_can_carry_a_command()
    {
        // [SCENARIO] I61: a type that comes to hold stored commands must be read by CarriedCommands. Every other command and event is
        // taken to hold none, so this list must be whole.
        var found = Types().Where(HoldsStep).OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
        var known = Shown(Guarded).Select(s => s.GetType()).OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();

        Assert.Equal(known, found);
        foreach (var command in new[] { Guarded, Ordinary })
        {
            // A step is read by itself too, and a command counts itself beside what it holds.
            foreach (var shown in Shown(command).Append(new ProposedStep(command, JsonElement.Parse("{}"))))
            {
                var carried = CarriedCommands.Of(shown);
                Assert.True(carried is not null, $"{shown.GetType().Name} is not read.");
                Assert.Contains(command, carried);
                Assert.Equal(command == Guarded, carried.Any(ScopeCatalog.Default.IsGuarded));
            }
        }
    }

    [Fact]
    public void I61_approvals_and_schedules_are_the_only_records_that_carry_commands()
    {
        // [SCENARIO] I61: the record categories the rule asks about are the ones whose state holds stored commands.
        var c = Catalog.Value;
        var carrying = c.Records.Concat(c.Projections).Concat(c.SyncProjections)
            .Where(r => Reachable(r.Value).Any(HoldsStep))
            .Select(r => r.Key)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal([Approvals.Category, Schedules.Category], carrying);
        Assert.All(carrying, category => Assert.True(CarriedCommands.AreIn(category)));
        Assert.False(CarriedCommands.AreIn(Schedules.RunCategory));
    }

    [Fact]
    public void I61_every_read_of_an_approval_or_a_schedule_is_judged_by_what_it_shows()
    {
        // [SCENARIO] I61: the record route asks about the view it is about to answer with.
        var views = Catalog.Value.RecordReads.Where(r => CarriedCommands.AreIn(r.Category)).Select(r => r.ViewType).Distinct().ToArray();

        Assert.NotEmpty(views);
        Assert.All(views, view => Assert.Contains(Shown(Ordinary), s => s.GetType() == view));

        // No other read shows a stored command: a query row, another record's view, or a route's own answer.
        var others = Catalog.Value.Queries.Concat(Catalog.Value.KernelQueries).Select(q => q.RowType)
            .Concat(Catalog.Value.RecordReads.Where(r => !CarriedCommands.AreIn(r.Category)).Select(r => r.ViewType))
            .Concat(Catalog.Value.Endpoints.Select(e => e.Contract.Response).OfType<Type>())
            .Distinct();
        Assert.Empty(others.Where(t => Reachable(t).Any(HoldsStep)).Select(t => t.FullName));
    }

    [Fact]
    public void ADR0005_an_approval_is_the_only_state_that_keeps_a_commands_provenance()
    {
        // [SCENARIO] ADR 0005 decision 2: the reason and the source labels are given only when free text is asked for. History takes
        // them out of an approval; another state that keeps them needs the same.
        var c = Catalog.Value;
        var keeping = c.Records.Values.Concat(c.Projections.Values).Concat(c.SyncProjections.Values)
            .Distinct()
            .Where(t => Reachable(t).Contains(typeof(Provenance)))
            .Select(t => t.Name);

        Assert.Equal([nameof(ApprovalState)], keeping);
    }

    [Fact]
    public void I61_a_partner_module_can_add_no_guarded_command()
    {
        // [SCENARIO] I61: the families are the platform's. A partner's command has its own family and is an ordinary command.
        var labels = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Quality", ["et"] = "Kvaliteet" };
        var scopes = ScopeCatalog.Default.WithScopes([new ScopeDefinition("acme.quality.write", "Quality", ["acme.quality.*"], labels)]);

        Assert.False(scopes.IsGuarded("acme.quality.create-inspection"));
        Assert.True(scopes.IsGuarded(Guarded));
        foreach (var family in Families)
        {
            Assert.Throws<ArgumentException>(() => ScopeCatalog.Default.WithScopes([new ScopeDefinition("acme.quality.write", "Quality", [family + "something"], labels)]));
        }
    }

    // ==== helpers =============================================================================================================

    private static ApprovalState Approval(IReadOnlyList<ProposedStep> steps) => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        steps,
        new Actor("p", ActorKind.Person),
        OnBehalfOf: null,
        CorrelationId: null,
        Provenance: null,
        new PolicyDecision(AutonomyLevel.ApprovalRequired, Rule: null, PolicyVersion: null, ConsequenceClass: false, ApprovalId: null, NoticeId: null),
        ApprovalStatus.Pending,
        DecidedBy: null,
        Reason: null,
        Note: null);

    /// <summary>Every shipped type a caller sends, the kernel stores or a read answers with, and the types inside them.</summary>
    private static IEnumerable<Type> Types()
    {
        var c = Catalog.Value;
        return c.Commands.Keys
            .Concat(c.KernelCommands.Keys)
            .Concat(c.Events.Keys)
            .Concat(c.KernelEvents.Keys)
            .Concat(c.Records.Values)
            .Concat(c.Projections.Values)
            .Concat(c.SyncProjections.Values)
            .Concat(c.Queries.Concat(c.KernelQueries).Select(q => q.RowType))
            .Concat(c.RecordReads.Select(r => r.ViewType))
            .Concat(c.Endpoints.Select(e => e.Contract.Response).OfType<Type>())
            .SelectMany(Reachable)
            .Distinct();
    }

    /// <summary>True for a type with a member that holds stored commands: a list of steps, or a command kept as JSON.</summary>
    private static bool HoldsStep(Type type) =>
        !StepTypes.Contains(type.Name)
        && Properties(type).Any(p => Inside(p.PropertyType).Any(t => StepTypes.Contains(t.Name)) || StoresCommand(type, p));

    private static bool StoresCommand(Type type, PropertyInfo property) =>
        property.IsDefined(typeof(PersonalDataCommandAttribute), inherit: false)
        || type.GetConstructors().SelectMany(c => c.GetParameters()).Any(p => p.Name == property.Name && p.IsDefined(typeof(PersonalDataCommandAttribute), inherit: false));

    /// <summary>The type itself and every product type its members hold, at any depth.</summary>
    private static HashSet<Type> Reachable(Type type)
    {
        var seen = new HashSet<Type>();
        var open = new Stack<Type>(Inside(type));
        while (open.TryPop(out var next))
        {
            if (seen.Add(next))
            {
                foreach (var inner in Properties(next).SelectMany(p => Inside(p.PropertyType)))
                {
                    open.Push(inner);
                }
            }
        }

        return seen;
    }

    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract");

    /// <summary>The product types in a member's type: unwraps nullables, arrays, lists, dictionaries and other generic types.</summary>
    private static IEnumerable<Type> Inside(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying.IsArray)
        {
            return Inside(underlying.GetElementType()!);
        }

        var arguments = underlying.IsGenericType ? underlying.GetGenericArguments().SelectMany(Inside) : [];
        return underlying.Namespace?.StartsWith("NewDay.", StringComparison.Ordinal) == true && !underlying.IsEnum && !typeof(IEnumerable).IsAssignableFrom(underlying)
            ? arguments.Append(underlying)
            : arguments;
    }
}
