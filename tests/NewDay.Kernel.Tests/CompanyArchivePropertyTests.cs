using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Scheduling;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ArchiveToys;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md, "Invariants (property-tested)", modelled on the feature-flag properties: random
/// plans of one to three steps (<c>toy.note</c>, <c>company.archive</c>, <c>company.unarchive</c>) with random actor
/// kinds in two companies, checked against a model of which company is archived, and the kernel's standard properties.
/// A plan decided before another plan commits and committed after it is a PostgreSQL concern (the in-memory kernel runs
/// one plan at a time): CA19 in the PostgreSQL kernel tests covers it.
/// </summary>
public sealed class CompanyArchivePropertyTests
{
    private static readonly string[] Kinds = ["person", "agent", "plugin", "system"];

    private static readonly string[] Texts = ["a", "b", "c"];

    private static readonly CompanyId[] Companies = [A, B];

    private static readonly Gen<Command> Steps = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(Texts), (id, t) => (Command)new ToyNote(id, t)),
        Gen.Guid.Select(id => (Command)new ArchiveCompany(id)),
        Gen.Guid.Select(id => (Command)new UnarchiveCompany(id)));

    /// <summary>One plan: a company, an actor kind and one to three steps.</summary>
    private sealed record Plan(int Company, string Kind, Command[] Steps);

    private static readonly Gen<Plan> Plans = Gen.Select(Gen.Int[0, 1], Gen.OneOf(Kinds), Steps.Array[1, 3], (c, k, s) => new Plan(c, k, s));

    private static InMemoryKernel NewKernel() => new(new ArchiveToyModule());

    private static bool IsArchived(InMemoryKernel kernel, CompanyId company) => kernel.State<CompanyArchiveState>(CompanyArchive.RecordOf(company))?.Archived ?? false;

    [Fact]
    public void Random_plans_of_archives_unarchives_and_notes_keep_the_kernel_invariants()
    {
        // The standard properties as a person in A: simulate equals execute, a refused plan changes nothing, one audit
        // record per committed step, replay rebuilds identical state. The person is signed in, or no unarchive could ever
        // commit (#859).
        var unarchived = 0;
        KernelProperties.Check(NewKernel, Steps, context: kernel => TestContexts.SignedIn(kernel.UtcNow), invariant: kernel =>
        {
            var last = kernel.Audit.Where(a => a.CommandName is "company.archive" or "company.unarchive").LastOrDefault();
            Assert.Equal(last?.CommandName == "company.archive", IsArchived(kernel, A));
            unarchived += kernel.RecordVersions.Count(v => v.State is CompanyArchiveState { Archived: false });
        });

        Assert.True(unarchived > 0, "An archived company must be unarchived in some runs, or the property says nothing about it.");
    }

    [Fact]
    public void A_company_is_archived_exactly_when_the_last_committed_archive_command_archived_it_and_no_note_of_a_non_system_actor_commits_while_archived() =>
        Plans.Array[1, 20].Sample(
            plans =>
            {
                var kernel = NewKernel();
                var model = new Dictionary<CompanyId, bool> { [A] = false, [B] = false };
                foreach (var plan in plans)
                {
                    var company = Companies[plan.Company];
                    var context = Of(plan.Kind, company);
                    var steps = plan.Steps.DistinctBy(c => c.CommandId).ToArray();
                    var (commits, after) = Predict(model[company], plan.Kind, steps);
                    var before = Snapshot(kernel);
                    var notedBefore = kernel.Log.Count(e => e.Event is ToyNoted && e.Stream == Notes(company));

                    var simulated = kernel.Simulate(context, CommandPlan.Of(steps));
                    Assert.Equal(before, Snapshot(kernel));
                    var executed = kernel.Execute(context, CommandPlan.Of(steps));

                    Assert.Equal(commits, simulated.Succeeded);
                    Assert.Equal(commits, executed.Succeeded);
                    Assert.Equal(simulated.Errors.Select(e => e.Code), executed.Errors.Select(e => e.Code));
                    if (commits)
                    {
                        Assert.True(executed.Committed);

                        // Only a person's unarchive turns Archived from true to false.
                        if (model[company] && !after)
                        {
                            Assert.Equal("person", plan.Kind);
                            Assert.Contains(steps, s => s is UnarchiveCompany);
                        }

                        model[company] = after;
                    }
                    else
                    {
                        Assert.All(executed.Errors, e => Assert.Contains(e.Code, new[] { CompanyArchiveErrorCodes.Archived, CompanyArchiveErrorCodes.UnarchiveNeedsPerson }));
                        Assert.Equal(before, Snapshot(kernel));
                        Assert.Equal(notedBefore, kernel.Log.Count(e => e.Event is ToyNoted && e.Stream == Notes(company)));
                    }

                    Assert.Equal(model[A], IsArchived(kernel, A));
                    Assert.Equal(model[B], IsArchived(kernel, B));
                }

                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 200,
            threads: 1);

    [Fact]
    public void Archiving_and_then_unarchiving_changes_nothing_but_the_archive_record() =>
        Plans.Array[0, 10].Sample(
            history =>
            {
                var kernel = NewKernel();
                foreach (var plan in history)
                {
                    kernel.Execute(Of(plan.Kind, Companies[plan.Company]), CommandPlan.Of(plan.Steps.DistinctBy(c => c.CommandId).ToArray()));
                }

                var wasArchived = IsArchived(kernel, A);
                if (wasArchived)
                {
                    Assert.True(kernel.Execute(PersonIn(A), CommandPlan.Of(new UnarchiveCompany(Guid.NewGuid()))).Committed);
                }

                var before = StreamsBut(kernel, CompanyArchive.Category);
                var log = kernel.Log.Count;
                var journal = kernel.Journal.Count;

                Assert.True(kernel.Execute(PersonIn(A), CommandPlan.Of(new ArchiveCompany(Guid.NewGuid()))).Committed);
                Assert.True(kernel.Execute(PersonIn(A), CommandPlan.Of(new UnarchiveCompany(Guid.NewGuid()))).Committed);

                Assert.Equal(before, StreamsBut(kernel, CompanyArchive.Category));
                Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
                Assert.False(IsArchived(kernel, A));
            },
            iter: 100,
            threads: 1);

    [Fact]
    public void Archiving_company_A_never_changes_what_a_command_in_company_B_decides() =>
        Gen.Select(Plans.Array[1, 15], Gen.Bool.Array[1, 15], (plans, inA) => (plans, inA)).Sample(
            input =>
            {
                // The same plans in B, once with archives and unarchives of A between them and once without.
                var withA = NewKernel();
                var withoutA = NewKernel();
                var decisionsWith = new List<string>();
                var decisionsWithout = new List<string>();
                for (var i = 0; i < input.plans.Length; i++)
                {
                    if (input.inA[i % input.inA.Length])
                    {
                        Command toggle = i % 2 == 0 ? new ArchiveCompany(Guid.NewGuid()) : new UnarchiveCompany(Guid.NewGuid());
                        withA.Execute(PersonIn(A), CommandPlan.Of(toggle));
                    }

                    var plan = input.plans[i];
                    var steps = plan.Steps.DistinctBy(c => c.CommandId).ToArray();
                    decisionsWith.Add(Describe(withA.Execute(Of(plan.Kind, B), CommandPlan.Of(steps))));
                    decisionsWithout.Add(Describe(withoutA.Execute(Of(plan.Kind, B), CommandPlan.Of(steps))));
                }

                Assert.Equal(decisionsWithout, decisionsWith);
                Assert.Equal(StreamsBut(withoutA, CompanyArchive.Category), StreamsBut(withA, CompanyArchive.Category));
            },
            iter: 100,
            threads: 1);

    /// <summary>
    /// The scheduler never runs, on its own, an occurrence due at or before the company's latest unarchive, and records
    /// nothing for a company while it is archived (spec section 4).
    /// </summary>
    [Fact]
    public void The_scheduler_never_runs_an_occurrence_due_at_or_before_the_latest_unarchive() =>
        Gen.Select(Gen.Int[0, 2], Gen.Int[1, 900]).Array[1, 25].Sample(
            moves =>
            {
                var kit = new SchedulingKit().WithStandardSchedule();
                var at = SchedulingKit.Monday10;
                var archived = false;
                DateTimeOffset? lastUnarchive = null;
                foreach (var (kind, minutes) in moves)
                {
                    at = at.AddMinutes(minutes);
                    kit.Clock.Now = at;
                    var runsBefore = kit.Runs().Count;
                    switch (kind)
                    {
                        case 0:
                            kit.Given(new ArchiveCompany(Guid.NewGuid()));
                            archived = true;
                            break;
                        case 1:
                            kit.GivenAs(TestContexts.SignedIn(at), new UnarchiveCompany(Guid.NewGuid()));
                            if (archived)
                            {
                                lastUnarchive = at;
                            }

                            archived = false;
                            break;
                        default:
                            kit.TickAt(at);
                            var recorded = kit.Runs().Skip(runsBefore).ToArray();
                            if (archived)
                            {
                                Assert.Empty(recorded);
                            }

                            Assert.All(recorded, r => Assert.True(
                                lastUnarchive is null || r.Occurrence > lastUnarchive,
                                $"Occurrence {r.Occurrence:O} ({r.Outcome}) was due at or before the unarchive at {lastUnarchive:O}."));
                            break;
                    }
                }
            },
            iter: 100,
            threads: 1);

    /// <summary>What the plan does on the model: whether it commits, and whether the company is archived after it.</summary>
    private static (bool Commits, bool After) Predict(bool archived, string kind, IReadOnlyList<Command> steps)
    {
        var state = archived;
        foreach (var step in steps)
        {
            switch (step)
            {
                case ToyNote when state && kind != "system":
                    return (false, archived);
                case ArchiveCompany:
                    state = true;
                    break;
                case UnarchiveCompany when kind != "person":
                    return (false, archived);
                case UnarchiveCompany:
                    state = false;
                    break;
            }
        }

        return (true, state);
    }

    private static string Snapshot(InMemoryKernel kernel) =>
        KernelJson.Canonical(new
        {
            log = kernel.Log.Count,
            audit = kernel.Audit.Count,
            versions = kernel.RecordVersions.Count,
            streams = kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => $"{s.Key}@{s.Value.Version}").ToArray(),
        });

    private static string StreamsBut(InMemoryKernel kernel, string category) =>
        KernelJson.Canonical(kernel.Streams()
            .Where(s => s.Key.Category != category)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => new { stream = s.Key.ToString(), version = s.Value.Version, state = s.Value.State })
            .ToArray());

    private static string Describe(ExecutionResult result) =>
        KernelJson.Canonical(new { result.Committed, errors = result.Errors.Select(e => e.Code).ToArray(), events = result.Events.Select(e => e.Event).ToArray() });
}
