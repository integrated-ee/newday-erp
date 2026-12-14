using System.Text.Json;
using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec currencies §8.5 X89 and X91 (#741) on the in-memory kernel, as CsCheck properties: nothing the scheduler stores
/// from now on holds a message, a suggestion reason or a person's text, and each record's errors are
/// <see cref="ScheduleRunError.Of"/> of the refusal's errors in order (X89); old records are read as they are, replay
/// rebuilds identical states and index entries, and the stored error of an old error equals <see cref="StoredError.Of"/>
/// of the typed error it was written from (X91). X89 runs with and without an approval rule, so the approval.rejected path
/// (a rejection with a note naming a person) is covered too. The PostgreSQL half of X91 (the bytes of old rows, the
/// rebuild) is in tests/NewDay.Host.Tests/ScheduleRefusalHostTests.cs.
/// </summary>
public sealed class ScheduleRefusalPropertyTests
{
    private static readonly Recurrence Hourly = new("0 * * * *", "UTC");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What the input answers for one occurrence.</summary>
    /// <param name="Kind">0 refuse, 1 skip, 2 pass (succeeds).</param>
    /// <param name="Errors">The refusal's errors (kind 0) or the skip reason (kind 1, the first).</param>
    public sealed record Answer(int Kind, TypedError[] Errors);

    /// <summary>A person's name: a sentinel no code, field, rule, date or JSON member contains.</summary>
    private static readonly Gen<string> Names = Gen.Char['a', 'z'].Array[5, 9].Select(c => "⟦" + char.ToUpperInvariant(c[0]) + new string(c, 1, c.Length - 1) + "⟧");

    private static readonly string[] CodeList = ["toy.feed-unavailable", "toy.customer-blocked", "toy.nothing-to-do", "kernel.rule-result-invalid"];

    private static readonly Gen<string> Codes = Gen.Int[0, CodeList.Length - 1].Select(i => CodeList[i]);

    /// <summary>An error whose message and suggestion reason name a person; args hold codes, dates and numbers only.</summary>
    private static readonly Gen<TypedError> Errors =
        Gen.Select(Codes, Names, Gen.Int[0, 3], Gen.Bool, Gen.Bool, Gen.Int[0, 99_999], (code, name, shape, suggest, withArgs, number) => new TypedError(
            code,
            $"Refused for {name}: answer {number}.",
            shape >= 1 ? "steps[0].arguments.source" : null,
            shape >= 2 ? "source-available" : null,
            suggest ? new SuggestedCommand("toy.open-account", $"Open the account of {name}.") : null,
            withArgs ? new Dictionary<string, string> { ["date"] = "2026-11-10", ["max"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture) } : null));

    private static readonly Gen<Answer> Answers =
        Gen.Select(Gen.Int[0, 2], Errors.Array[1, 3], (kind, errors) => new Answer(kind, kind == 1 ? [errors[0]] : errors));

    private static (SchedulingKit Kit, ScriptedDepositInput Input) HourlyKit(bool underApproval = false)
    {
        var input = new ScriptedDepositInput();
        var kit = new SchedulingKit(inputs: [input]).Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"));
        if (!underApproval)
        {
            kit.Given(NewSchedule(recurrence: Hourly));
            return (kit, input);
        }

        // The schedule is saved by an agent under a rule that sends its deposits to approval, so a passing occurrence
        // awaits approval; the property rejects it with a note naming a person (the approval.rejected path).
        kit.GivenAs(TestContexts.Default with { SignedInAt = kit.Clock.Now }, new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired)]))
            .GivenAs(TestContexts.AgentForUser with { Actor = new Actor("agent-1", ActorKind.Agent) }, NewSchedule(recurrence: Hourly));
        return (kit, input);
    }

    /// <summary>The rejection's note: free text naming the person, which must never reach the run record.</summary>
    private static string Note(Answer answer) => $"Rejected: {NamesIn(answer.Errors[0]).First()} asked for it.";

    private static void Script(ScriptedDepositInput input, Answer answer)
    {
        switch (answer.Kind)
        {
            case 0:
                input.Refuse(answer.Errors);
                break;
            case 1:
                input.Skip(answer.Errors[0]);
                break;
            default:
                input.Pass();
                break;
        }
    }

    private static async Task<string[]> StoredTextsAsync(SchedulingKit kit)
    {
        var texts = new List<string>();
        texts.AddRange(kit.Kernel.Log.Where(e => e.Event is ScheduleRunRecorded).Select(e => KernelJson.Serialize(e.Event)));
        texts.AddRange(kit.Kernel.Audit.Where(a => a.Command is RecordScheduleRun).Select(a => KernelJson.Serialize(a.Command)));
        texts.Add(KernelJson.Serialize(kit.Kernel.State<ScheduleRunState>(Schedules.Runs(Company, Code))));
        var query = Assert.Single(kit.Catalog.Queries, q => q.Name == ScheduleReadNames.RunList);
        var page = await query.Read(new ReadScope(Tenant, Company, kit.Kernel, kit.Kernel, kit.Kernel.Explainer()), new QueryRequest(new Dictionary<string, string>(), null, 500), Ct);
        texts.AddRange(page.Rows.Select(KernelJson.Serialize));
        var index = await kit.Kernel.ListIndexAsync(Tenant, new ListIndexRead(ScheduleReadNames.OpenRefusals, ListKeys.Company(Company), 500), Ct);
        texts.AddRange(index.Select(r => r.SortKey + "|" + KernelJson.Serialize(r.Row.State)));
        return [.. texts];
    }

    [Fact]
    public void X89_nothing_the_scheduler_stores_holds_a_message_a_reason_or_a_persons_text()
    {
        Gen.Select(Gen.Bool, Answers.Array[1, 8]).Sample(
            (underApproval, answers) =>
            {
                var (kit, input) = HourlyKit(underApproval);
                var expected = new List<(DateTimeOffset Occurrence, ScheduleRunOutcome Outcome, ScheduleRunError[]? Errors)>();
                var notes = new List<string>();
                for (var i = 0; i < answers.Length; i++)
                {
                    Script(input, answers[i]);
                    var occurrence = Monday10.AddHours(i + 1);
                    kit.TickAt(occurrence.AddSeconds(30));
                    if (underApproval && answers[i].Kind == 2)
                    {
                        // Awaiting approval; a person rejects it with a note naming someone; the next tick records Refused.
                        var note = Note(answers[i]);
                        notes.Add(note);
                        kit.Clock.Now = occurrence.AddMinutes(1);
                        var approval = Approvals.Id(Tenant, Company, Schedules.PlanId(Tenant, Company, Code, occurrence));
                        var rejected = kit.Kernel.Execute(
                            TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = kit.Clock.Now },
                            CommandPlan.Of(new RejectApproval(Guid.NewGuid(), approval, RejectionReason.Suspicious, note)));
                        Assert.True(rejected.Committed, KernelJson.Canonical(rejected.Errors));
                        kit.TickAt(occurrence.AddMinutes(5));
                        expected.Add((occurrence, ScheduleRunOutcome.AwaitingApproval, []));
                        expected.Add((occurrence, ScheduleRunOutcome.Refused, null));
                        continue;
                    }

                    expected.Add((
                        occurrence,
                        answers[i].Kind switch { 0 => ScheduleRunOutcome.Refused, 1 => ScheduleRunOutcome.Skipped, _ => ScheduleRunOutcome.Succeeded },
                        answers[i].Kind == 2 ? [] : [.. answers[i].Errors.Select(ScheduleRunError.Of)]));
                }

                var runs = kit.Runs();
                Assert.Equal(expected.Select(e => (e.Occurrence, e.Outcome)), runs.Select(r => (r.Occurrence, r.Outcome)));
                for (var i = 0; i < runs.Count; i++)
                {
                    if (expected[i].Errors is { } errors)
                    {
                        Assert.Equal(errors, runs[i].Errors);
                    }
                    else
                    {
                        // approval.rejected: the code and the reason arg only, as a code (X77).
                        var error = Assert.Single(runs[i].Errors);
                        Assert.Equal(ApprovalErrorCodes.Rejected, error.Code);
                        Assert.Equal(new Dictionary<string, string> { ["reason"] = "suspicious" }, error.Args);
                        Assert.Equal((null, null), (error.Message, error.Suggestion));
                    }

                    Assert.Equal(1L, runs[i].ScheduleVersion);
                }

                var secrets = answers.SelectMany(a => a.Errors).SelectMany(e => new[] { e.Message, e.Suggestion?.Reason }).OfType<string>()
                    .Concat(answers.SelectMany(a => a.Errors).SelectMany(NamesIn))
                    .Concat(notes)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                foreach (var text in StoredTextsAsync(kit).GetAwaiter().GetResult())
                {
                    Assert.DoesNotContain("\"message\"", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("\"suggestion\"", text, StringComparison.Ordinal);
                    foreach (var secret in secrets)
                    {
                        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
                    }
                }
            },
            iter: 40,
            threads: 1,
            print: t => JsonSerializer.Serialize(new { t.Item1, Answers = t.Item2.Select(x => new { x.Kind, Errors = x.Errors.Select(e => e.Code) }) }));
    }

    /// <summary>The sentinel names in an error's texts.</summary>
    private static IEnumerable<string> NamesIn(TypedError error) =>
        System.Text.RegularExpressions.Regex.Matches(error.Message + " " + error.Suggestion?.Reason, "⟦[^⟧]*⟧").Select(m => m.Value);

    [Fact]
    public void X91_the_stored_error_of_an_old_error_equals_StoredError_Of_the_typed_error_it_was_written_from()
    {
        Errors.Sample(
            error =>
            {
                // The old record held the whole typed error as the kernel wrote it.
                var old = JsonSerializer.Deserialize<ScheduleRunError>(KernelJson.Serialize(error), KernelJson.Options)!;

                Assert.Equal(StoredError.Of(error), old.Stored);
                Assert.Equal(StoredError.Of(error), ScheduleRunError.Of(error).Stored);
                Assert.Equal((error.Message, error.Suggestion), (old.Message, old.Suggestion));
                Assert.Equal(old, JsonSerializer.Deserialize<ScheduleRunError>(KernelJson.Serialize(old), KernelJson.Options));
            },
            iter: 200,
            threads: 1);
    }

    [Fact]
    public void X91_old_records_mixed_with_new_ones_replay_into_identical_states_and_index_entries()
    {
        // Each step either seeds an old-shape refusal (a whole typed error, no stamp) or lets the scheduler record one
        // occurrence with the input's answer. Replay must rebuild identical states and the same open-refusals entries.
        Gen.Select(Gen.Bool, Answers, (old, answer) => (Old: old, Answer: answer)).Array[1, 8].Sample(
            steps =>
            {
                var (kit, input) = HourlyKit();
                var oldErrors = new List<TypedError>();
                for (var i = 0; i < steps.Length; i++)
                {
                    var occurrence = Monday10.AddHours(i + 1);
                    if (steps[i].Old)
                    {
                        var errors = steps[i].Answer.Errors;
                        oldErrors.AddRange(errors);
                        kit.Clock.Now = occurrence.AddSeconds(30);
                        kit.Kernel.Seed(
                            Schedules.Runs(Company, Code),
                            new ScheduleRunRecorded(Code, occurrence, ScheduleRunOutcome.Refused, Schedules.PlanId(Tenant, Company, Code, occurrence), [.. errors.Select(e => new ScheduleRunError(e.Code, e.Field, e.Rule, e.Args, null, e.Message, e.Suggestion))]));
                    }
                    else
                    {
                        Script(input, steps[i].Answer);
                        kit.TickAt(occurrence.AddSeconds(30));
                    }
                }

                ReplayAssert.RebuildsIdenticalState(kit.Kernel);
                Assert.Equal(IndexText(kit.Kernel), IndexText(kit.Kernel.Replay()));

                var stored = kit.Runs().SelectMany(r => r.Errors).Where(e => e.Message is not null).ToArray();
                Assert.Equal(oldErrors.Select(StoredError.Of), stored.Select(e => e.Stored));
            },
            iter: 30,
            threads: 1,
            print: s => JsonSerializer.Serialize(s.Select(x => new { x.Old, x.Answer.Kind })));
    }

    private static string IndexText(InMemoryKernel kernel)
    {
        var rows = kernel.ListIndexAsync(Tenant, new ListIndexRead(ScheduleReadNames.OpenRefusals, ListKeys.Company(Company), 500), Ct).GetAwaiter().GetResult();
        return string.Join("\n", rows.Select(r => $"{r.SortKey}|{r.Row.Stream}|{r.Row.Version}"));
    }
}
