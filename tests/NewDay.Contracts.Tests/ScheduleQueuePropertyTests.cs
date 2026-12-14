using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.ScheduleQueueWorld;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec currencies §8.5 X90 (#740) as a CsCheck property: for random sequences of recorded occurrences (every outcome),
/// approvals approved and rejected (on time and late), pauses, resumes and updates, the queue has a
/// <c>schedule:{code}</c> item exactly while the schedule's refusal is open (decision 5), created at the streak's first
/// refused occurrence (decision 6), with the first error's suggestion or <c>schedule.update</c> as its command. The records
/// are written as the scheduler writes them (<c>schedule.record-run</c> as the system actor <c>scheduler</c>), so every
/// outcome and every late resolution can be reached; the runner's own path is covered by the kernel tests.
/// </summary>
public sealed class ScheduleQueuePropertyTests
{
    private const string Code = "prop";

    private static readonly Recurrence Hourly = new("0 * * * *", "UTC");

    /// <summary>The refusals a step may record: no suggestion, a suggestion, a suggestion and args.</summary>
    private static readonly TypedError[] Refusals =
    [
        FeedUnavailable,
        CustomerBlocked,
        new(PeriodErrorCodes.Closed, "The period is closed.", "date", "period-open", new SuggestedCommand("period.reopen", "Reopen it."), new Dictionary<string, string> { ["from"] = "2026-11-01", ["to"] = "2026-11-30", ["date"] = "2026-11-02" }),
    ];

    private static ScheduleRunError Rejected =>
        ScheduleRunError.Of(new TypedError(ApprovalErrorCodes.Rejected, "This plan was rejected (suspicious).", args: new Dictionary<string, string> { ["reason"] = "suspicious" }));

    /// <summary>One step: 0 refused, 1 skipped, 2 succeeded, 3 missed, 4 awaiting approval, 5 reject the newest awaiting, 6 approve it, 7 pause or resume, 8 update.</summary>
    public sealed record Step(int Kind, int Refusal);

    private static readonly Gen<Step> Steps = Gen.Select(Gen.Int[0, 8], Gen.Int[0, Refusals.Length - 1], (kind, refusal) => new Step(kind, refusal));

    /// <summary>
    /// The run state as decision 6 folds it, with the rule of §8.9: every record but a late-resolved one stamps; a refusal
    /// continues the streak only under the stamp of the streak's first refusal; a Missed record keeps the streak under that
    /// stamp and ends it under another.
    /// </summary>
    private sealed class Model
    {
        public ScheduleRunOutcome? Last { get; private set; }

        public ScheduleRunError? First { get; private set; }

        public long? Stamp { get; private set; }

        public DateTimeOffset? Since { get; private set; }

        private long? _streakStamp;

        public void Record(ScheduleRunOutcome outcome, IReadOnlyList<ScheduleRunError> errors, DateTimeOffset occurrence, long stamp)
        {
            switch (outcome)
            {
                case ScheduleRunOutcome.Refused when errors[0].Code == ApprovalErrorCodes.Rejected:
                    Since = null;
                    break;
                case ScheduleRunOutcome.Refused:
                    if (Since is null || _streakStamp != stamp)
                    {
                        Since = occurrence;
                        _streakStamp = stamp;
                    }

                    break;
                case ScheduleRunOutcome.Missed:
                    if (_streakStamp != stamp)
                    {
                        Since = null;
                    }

                    break;
                default:
                    Since = null;
                    break;
            }

            if (Since is null)
            {
                _streakStamp = null;
            }

            Last = outcome;
            First = errors.Count > 0 ? errors[0] : null;
            Stamp = stamp;
        }
    }

    [Fact]
    public void X90_a_schedule_has_exactly_one_item_while_its_refusal_is_open_and_none_otherwise()
    {
        Steps.Array[1, 20].Sample(
            steps =>
            {
                var world = Empty();
                world.Given(As(P), new CreateSchedule(Guid.NewGuid(), Code, "Prop 1", [RateStep()], Hourly));
                var model = new Model();
                var version = 1L;
                var enabled = true;
                var name = "Prop 1";
                var occurrence = Nov(10, 10);
                var latest = (DateTimeOffset?)null;
                var awaiting = new List<DateTimeOffset>();

                void Record(ScheduleRunOutcome outcome, DateTimeOffset at, IReadOnlyList<ScheduleRunError> errors, Guid? plan)
                {
                    world.Clock.Now = at.AddSeconds(30);
                    var record = new RecordScheduleRun(Guid.NewGuid(), Code, at, outcome, plan, errors, 1, outcome == ScheduleRunOutcome.Missed ? at : null);
                    var result = world.Run(Scheduler(), record);
                    Assert.True(result.Committed, $"The scheduler's record {outcome} at {at:O} must commit: {KernelJson.Canonical(result.Errors)}");
                    if (latest is { } newest && at < newest)
                    {
                        return; // late-resolved: changes neither the streak nor the stamp
                    }

                    latest = at;
                    model.Record(outcome, errors, at, version);
                }

                foreach (var step in steps)
                {
                    var plan = (DateTimeOffset at) => (Guid?)Schedules.PlanId(Tenant, A, Code, at);
                    switch (step.Kind)
                    {
                        case <= 4 when enabled:
                            occurrence = occurrence.AddHours(1);
                            var (outcome, errors) = step.Kind switch
                            {
                                0 => (ScheduleRunOutcome.Refused, new[] { ScheduleRunError.Of(Refusals[step.Refusal]) }),
                                1 => (ScheduleRunOutcome.Skipped, [ScheduleRunError.Of(Refusals[step.Refusal])]),
                                2 => (ScheduleRunOutcome.Succeeded, []),
                                3 => (ScheduleRunOutcome.Missed, []),
                                _ => (ScheduleRunOutcome.AwaitingApproval, Array.Empty<ScheduleRunError>()),
                            };
                            Record(outcome, occurrence, errors, outcome == ScheduleRunOutcome.Missed ? null : plan(occurrence));
                            if (outcome == ScheduleRunOutcome.AwaitingApproval)
                            {
                                awaiting.Add(occurrence);
                            }

                            break;
                        case 5 or 6 when enabled && awaiting.Count > 0:
                            var resolved = awaiting[^1];
                            awaiting.RemoveAt(awaiting.Count - 1);
                            if (step.Kind == 5)
                            {
                                Record(ScheduleRunOutcome.Refused, resolved, [Rejected], plan(resolved));
                            }
                            else
                            {
                                Record(ScheduleRunOutcome.Succeeded, resolved, [], plan(resolved));
                            }

                            break;
                        case 7:
                            world.Given(As(P), enabled ? new PauseSchedule(Guid.NewGuid(), Code) : new ResumeSchedule(Guid.NewGuid(), Code));
                            enabled = !enabled;
                            version++;
                            break;
                        case 8:
                            name = "Prop " + (version + 1);
                            world.Given(As(P), new UpdateSchedule(Guid.NewGuid(), Code, name, [RateStep()], Hourly));
                            version++;
                            break;
                    }

                    Assert.Equal(version, world.Kernel.Load(Schedules.Record(A, Code)).Version);
                    var items = world.Items().Where(i => i.Id.StartsWith("schedule:", StringComparison.Ordinal)).ToArray();
                    var open = enabled
                        && model.Last == ScheduleRunOutcome.Refused
                        && model.First?.Code != ApprovalErrorCodes.Rejected
                        && model.Stamp == version;
                    if (!open)
                    {
                        Assert.Empty(items);
                        continue;
                    }

                    var item = Assert.Single(items);
                    var first = model.First!;
                    Assert.Equal(
                        ($"schedule:{Code}", $"Schedule {name} did not run: {Texts.Fill(first.Code, first.Args)}", first.SuggestedCommand ?? "schedule.update", new QueueActor("system", "Scheduler"), "waiting"),
                        (item.Id, item.Title, item.Command, item.Actor, item.Status));
                    Assert.Equal(model.Since, item.CreatedAt);
                }
            },
            iter: 25,
            threads: 1,
            print: s => JsonSerializer.Serialize(s));
    }
}
