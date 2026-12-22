using NewDay.Kernel;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.ScheduleQueueWorld;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec currencies §8.4 X81–X87 and X92's queue half (#740), at the source: <see cref="ScheduleQueueSource"/> over the
/// in-memory kernel with every shipped module (no Docker). One item <c>schedule:{code}</c> per schedule whose latest
/// occurrence was refused (not by a rejected approval), while it is enabled and not saved since; titled from the
/// catalogue, never from a stored message; created at the streak's first refusal; command the first error's suggestion or
/// <c>schedule.update</c>; actor (system, Scheduler); status waiting. The REST and MCP answers are in
/// <see cref="ScheduleQueueWireTests"/>.
/// </summary>
public sealed class ScheduleQueueSourceTests
{
    private const string FeedText = "The exchange rate source could not be read. Try again later.";
    private const string BlockedText = "The customer is blocked.";

    private static QueueItemResponse Item(string code, string name, string text, string command, DateTimeOffset createdAt) =>
        new($"schedule:{code}", $"Schedule {name} did not run: {text}", command, new QueueActor("system", "Scheduler"), createdAt, "waiting");

    private static QueueItemResponse EcbItem(DateTimeOffset createdAt, string name = EcbName) => Item(Ecb, name, FeedText, "schedule.update", createdAt);

    private static QueueItemResponse BillItem(DateTimeOffset createdAt) => Item(Bill, BillName, BlockedText, "customer.update", createdAt);

    private static string KernelText(ScheduleQueueWorld world) =>
        KernelJson.Canonical(world.Kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray())
        + "|" + world.Kernel.Log.Count + "|" + world.Kernel.Audit.Count;

    private static long RecordVersion(ScheduleQueueWorld world, string code) => world.Kernel.Load(Schedules.Record(A, code)).Version;

    // ==== X81 ===================================================================================================================

    [Fact]
    public void X81_a_refused_occurrence_is_one_item_titled_from_the_catalogue()
    {
        var world = Build();
        Assert.Empty(world.Items());

        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));

        Assert.Equal([EcbItem(Nov(10, 16))], world.Items());
    }

    [Fact]
    public void X81_the_title_never_holds_the_stored_or_the_inputs_message()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable);

        world.TickAt(Nov(10, 16, 0, 30));

        var item = Assert.Single(world.Items());
        Assert.DoesNotContain("503", item.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("ECB could not", item.Title, StringComparison.Ordinal);
    }

    // ==== X82 ===================================================================================================================

    [Fact]
    public void X82a_a_second_refusal_keeps_one_item_created_at_the_streaks_first_refusal()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));

        world.TickAt(Nov(10, 17, 0, 30));

        Assert.Equal(2, world.Runs(Ecb).Count(r => r.Outcome == ScheduleRunOutcome.Refused));
        Assert.Equal([EcbItem(Nov(10, 16))], world.Items());
    }

    [Fact]
    public void X82b_a_succeeded_occurrence_closes_the_item_with_no_other_command()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));
        Assert.Single(world.Items());

        // Nobody acts: only the scheduler's next tick.
        world.Input.Pass(Ecb);
        world.TickAt(Nov(10, 17, 0, 30));

        Assert.Equal(ScheduleRunOutcome.Succeeded, world.Runs(Ecb)[^1].Outcome);
        Assert.Empty(world.Items());
    }

    // ==== X83 ===================================================================================================================

    [Fact]
    public void X83a_a_skipped_occurrence_has_no_item()
    {
        var world = Build();
        world.Input.Skip(Ecb, FeedUnavailable);

        world.TickAt(Nov(10, 16, 0, 30));

        Assert.Equal(ScheduleRunOutcome.Skipped, Assert.Single(world.Runs(Ecb)).Outcome);
        Assert.Empty(world.Items());
    }

    [Fact]
    public void X83b_a_skipped_occurrence_after_a_refusal_closes_the_item()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));
        Assert.Single(world.Items());

        world.Input.Skip(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 17, 0, 30));

        Assert.Empty(world.Items());
    }

    [Fact]
    public void X83c_X83d_an_occurrence_awaiting_approval_closes_the_item_and_its_rejection_opens_none()
    {
        // The schedule is saved by agent G for P under a rule that sends G's rate changes to approval.
        var world = Empty();
        world.Given(As(P, signedInAt: Saved), new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("rates", ActorKind.Agent, "currency.set-exchange-rate", AutonomyLevel.ApprovalRequired)]));
        world.Given(As(ReaderCallerContext.G) with { OnBehalfOf = P }, EcbSchedule());
        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));
        Assert.Equal([EcbItem(Nov(10, 16))], world.Items());

        // (c) The next occurrence awaits approval: the approval is the queue item then.
        world.Input.Pass(Ecb);
        world.TickAt(Nov(10, 17, 0, 30));
        Assert.Equal(ScheduleRunOutcome.AwaitingApproval, world.Runs(Ecb)[^1].Outcome);
        Assert.Empty(world.Items());

        // (d) It is rejected and recorded Refused (approval.rejected) as the latest: a person decided, no item.
        var approval = Approvals.Id(Tenant, A, Schedules.PlanId(Tenant, A, Ecb, Nov(10, 17)));
        world.Given(As(Ben, signedInAt: Nov(10, 17, 1)), new RejectApproval(Guid.NewGuid(), approval, RejectionReason.Suspicious));
        world.TickAt(Nov(10, 17, 5));
        var last = world.Runs(Ecb)[^1];
        Assert.Equal((ScheduleRunOutcome.Refused, ApprovalErrorCodes.Rejected), (last.Outcome, last.Errors[0].Code));
        Assert.Empty(world.Items());
    }

    [Fact]
    public void X83e_missed_then_refused_in_one_tick_is_one_item_created_at_the_refused_occurrence()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable);

        world.TickAt(Nov(10, 18, 0, 30)); // the worker was down at 16:00 and 17:00

        Assert.Equal([ScheduleRunOutcome.Missed, ScheduleRunOutcome.Refused], world.Runs(Ecb).Select(r => r.Outcome));
        Assert.Equal([EcbItem(Nov(10, 18))], world.Items());
    }

    // ==== X84 ===================================================================================================================

    [Fact]
    public void X84_a_pause_closes_the_item_a_second_pause_saves_nothing_and_after_the_resume_only_a_new_refusal_opens_one()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));
        Assert.Single(world.Items());

        world.Clock.Now = Nov(11, 10);
        world.Given(As(P), new PauseSchedule(Guid.NewGuid(), Ecb));
        Assert.Empty(world.Items());
        Assert.Equal(2L, RecordVersion(world, Ecb));

        world.Given(As(P), new PauseSchedule(Guid.NewGuid(), Ecb));
        Assert.Equal(2L, RecordVersion(world, Ecb));
        Assert.Empty(world.Items());

        world.Clock.Now = Nov(12, 10);
        world.Given(As(P), new ResumeSchedule(Guid.NewGuid(), Ecb));
        Assert.Equal(3L, RecordVersion(world, Ecb));
        Assert.Empty(world.Items());

        world.TickAt(Nov(12, 16, 0, 30));
        Assert.Equal([EcbItem(Nov(12, 16))], world.Items());
    }

    [Fact]
    public void X84_an_update_closes_the_item_and_the_next_refusal_opens_one_with_the_new_name()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable);
        world.TickAt(Nov(10, 16, 0, 30));

        world.Clock.Now = Nov(10, 16, 10);
        world.Given(As(P), new UpdateSchedule(Guid.NewGuid(), Ecb, "ECB rates", [RateStep()], new Recurrence("0 17-22 * * 1-5", "Europe/Berlin")));
        Assert.Equal(2L, RecordVersion(world, Ecb));
        Assert.Empty(world.Items());

        world.TickAt(Nov(10, 17, 0, 30));
        Assert.Equal([EcbItem(Nov(10, 17), "ECB rates")], world.Items());
    }

    // ==== X85 ===================================================================================================================

    [Fact]
    public void X85_two_schedules_give_two_items_other_companies_are_not_listed_and_a_success_closes_only_its_own()
    {
        var world = Build();
        world.Given(As(P, B), EcbSchedule());
        world.Input.Refuse(Ecb, FeedUnavailable).Refuse(Bill, CustomerBlocked);
        world.TickAt(Nov(10, 16, 0, 30));
        world.TickAt(Nov(11, 4, 0, 30));

        Assert.Equal([BillItem(Nov(11, 4)), EcbItem(Nov(10, 16))], world.Items());
        Assert.Equal([EcbItem(Nov(10, 16))], world.Items(B));

        world.Input.Pass(Bill);
        world.TickAt(Nov(12, 4, 0, 30));

        Assert.Equal(ScheduleRunOutcome.Succeeded, world.Runs(Bill)[^1].Outcome);
        Assert.Equal([EcbItem(Nov(10, 16))], world.Items());
    }

    [Fact]
    public void X85_the_bill_items_title_and_command_come_from_the_code_and_its_suggestion_never_from_the_message()
    {
        var world = Build();
        world.Input.Refuse(Bill, CustomerBlocked);

        world.TickAt(Nov(11, 4, 0, 30));

        var item = Assert.Single(world.Items());
        Assert.Equal(BillItem(Nov(11, 4)), item);
        Assert.DoesNotContain(MariMaasikas, item.Title, StringComparison.Ordinal);
    }

    // ==== X86 ===================================================================================================================

    [Fact]
    public void X86_an_old_record_without_a_stamp_is_an_item_while_enabled_titled_from_the_catalogue()
    {
        var world = Build();
        world.Kernel.Seed(Schedules.Runs(A, Bill), OldBillRefusal());

        var item = Assert.Single(world.Items());

        Assert.Equal(BillItem(Nov(11, 4)), item);
        Assert.DoesNotContain(MariMaasikas, item.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void X86_an_update_leaves_the_old_records_item_until_the_next_occurrence_decides()
    {
        // Orchestrator correction (14 Dec 2026): an unstamped record cannot tell a later save from an earlier one,
        // so an update keeps its item (decisions 5 and 8 known limit); the next occurrence or a pause decides.
        var world = Build();
        world.Kernel.Seed(Schedules.Runs(A, Bill), OldBillRefusal());

        world.Given(As(P), new UpdateSchedule(Guid.NewGuid(), Bill, BillName, [RateStep()], new Recurrence("0 6 * * *", "Europe/Tallinn")));

        Assert.Equal([BillItem(Nov(11, 4))], world.Items());
    }

    [Fact]
    public void X86_a_pause_closes_the_old_records_item()
    {
        var world = Build();
        world.Kernel.Seed(Schedules.Runs(A, Bill), OldBillRefusal());

        world.Given(As(P), new PauseSchedule(Guid.NewGuid(), Bill));

        Assert.Empty(world.Items());
    }

    [Fact]
    public void X86_an_old_error_whose_code_has_no_text_is_titled_with_the_code_and_commands_its_old_suggestion()
    {
        var world = Build();
        world.Kernel.Seed(Schedules.Runs(A, Bill), OldBillRefusal("toy.retired-code"));

        Assert.Equal([Item(Bill, BillName, "toy.retired-code", "customer.update", Nov(11, 4))], world.Items());
    }

    // ==== X87 ===================================================================================================================

    [Fact]
    public void X87_an_archived_company_keeps_its_items_records_nothing_and_after_unarchiving_the_next_occurrence_decides()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable).Refuse(Bill, CustomerBlocked);
        world.TickAt(Nov(10, 16, 0, 30));
        world.TickAt(Nov(11, 4, 0, 30));
        var items = world.Items();
        Assert.Equal([BillItem(Nov(11, 4)), EcbItem(Nov(10, 16))], items);

        world.Clock.Now = Nov(11, 10);
        world.Given(As(P), new ArchiveCompany(Guid.NewGuid()));
        var recorded = world.Kernel.Log.Count(e => e.Event is ScheduleRunRecorded);
        world.TickAt(Nov(12, 4, 0, 30));
        world.TickAt(Nov(12, 16, 0, 30));
        world.TickAt(Nov(13, 4, 0, 30));
        world.TickAt(Nov(13, 16, 0, 30));

        Assert.Equal(recorded, world.Kernel.Log.Count(e => e.Event is ScheduleRunRecorded));
        Assert.Equal(items, world.Items());
        var update = world.Run(As(P), new UpdateCustomer(Guid.NewGuid(), Guid.NewGuid(), Name: "Mari"));
        Assert.Contains(update.Errors, e => e.Code == CompanyArchiveErrorCodes.Archived);

        world.Clock.Now = Nov(14, 10);
        world.Given(As(P, signedInAt: world.Clock.Now), new UnarchiveCompany(Guid.NewGuid()));
        world.Input.Pass(Bill);
        world.TickAt(Nov(15, 4, 0, 30));

        Assert.Equal(ScheduleRunOutcome.Succeeded, world.Runs(Bill)[^1].Outcome);
        Assert.Equal([EcbItem(Nov(10, 16))], world.Items());
    }

    // ==== X88: waits for #747 ===================================================================================================

    [Fact(Skip = "Waits for #747 (contract billing refusals, contracts §9): X88 needs the contract-billing schedule and its queue items.")]
    public void X88_contract_items_and_the_schedule_item_are_separate_signals()
    {
        // Givens: contracts §9 and the daily contract-billing schedule (arguments {}, named "Contract billing").
        // (a) C50: only contract-billing:CT-8; the occurrence is Succeeded; no schedule: item.
        // (b) C58 with 12 contracts: only schedule:contract-billing, title "Schedule Contract billing did not run: The customer
        //     is blocked.", command customer.update; no contract item.
        // (c) C50, then C67's closed November for the 2 Nov run: both contract-billing:CT-8 and schedule:contract-billing (the
        //     period.closed text filled from its args, command the error's suggestion). Neither hides the other.
        // (d) C58's variant with 9 contracts run 1 Nov (9 contract items); 3 more contracts CT-E10..CT-E12 for E due from 2 Nov,
        //     so the 2 Nov run checks 12, all refused (systemic): the 9 contract items stay and schedule:contract-billing opens
        //     (ten items); after E is unblocked the next occurrence bills all 12, Succeeded, so the schedule item closes and the
        //     9 contract items close as in C69.
        Assert.Fail("Write X88 when #747 merges.");
    }

    // ==== X92: the queue writes nothing ====================================================================================================

    [Fact]
    public void X92_reading_the_queue_changes_no_stream_row_or_index()
    {
        var world = Build();
        world.Input.Refuse(Ecb, FeedUnavailable).Refuse(Bill, CustomerBlocked);
        world.TickAt(Nov(10, 16, 0, 30));
        world.Kernel.Seed(Schedules.Runs(A, "never-saved"), OldBillRefusal() with { Code = "never-saved" });
        var before = KernelText(world);

        world.Items();
        world.Items(B);

        Assert.Equal(before, KernelText(world));
    }

    [Fact]
    public void A_refused_run_of_a_schedule_that_has_no_record_is_no_item()
    {
        // The source reads each listed schedule's record; a run stream without a schedule (data given without a command)
        // has no enabled schedule, so no item.
        var world = Build();
        world.Kernel.Seed(Schedules.Runs(A, "never-saved"), OldBillRefusal() with { Code = "never-saved" });

        Assert.Empty(world.Items());
    }
}
