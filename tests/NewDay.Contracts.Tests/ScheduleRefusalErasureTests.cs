using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.ScheduleQueueWorld;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec currencies §8.5 X80 (#741, decision 13) on the in-memory kernel with every shipped module and a key store: M is a
/// natural-person customer with a zero balance, never billed; <c>bill-ct-m</c>'s run stream ends with X78's old refusal,
/// whose message names M in plaintext. The erasure of M is accepted and shreds M's keys; the old event, run state and run
/// row still hold the name (they are beyond the reach of erasure, a known limit); the export run before the erasure lists
/// none of them; the next occurrence's stored errors hold none of M's sealed texts. The audit record and the
/// <c>command_log</c> row of the old record exist only on PostgreSQL: see
/// <c>tests/NewDay.Host.Tests/ScheduleRefusalHostTests.cs</c>.
/// </summary>
public sealed class ScheduleRefusalErasureTests
{
    private const string Customer = "customer";

    private static readonly Guid M = new("00000000-0000-4000-8000-0000000740a1");

    private static CancellationToken Ct => ToyHost.Ct;

    /// <summary>The DPO: a person with <c>identity.admin</c>, signed in just now.</summary>
    private static CommandContext Dpo(ScheduleQueueWorld world) =>
        As(new Actor("dpo-1", ActorKind.Person), signedInAt: world.Clock.Now) with { Scopes = ["identity.admin"] };

    private static (ScheduleQueueWorld World, InMemoryPersonalDataKeyStore Keys) X78WithM()
    {
        var keys = new InMemoryPersonalDataKeyStore();
        var world = Build(keys);
        world.Given(
            As(P),
            new DefineNumberSeries(Guid.NewGuid(), SalesNumberSeries.Customer, "C", 4),
            new CreateCustomerPostingGroup(Guid.NewGuid(), "DOMESTIC", "Domestic customers"),
            new CreateCustomer(Guid.NewGuid(), M, MariMaasikas, "DOMESTIC", VatTreatment: PartyVatTreatment.Domestic));
        world.Kernel.Seed(Schedules.Runs(A, Bill), OldBillRefusal());
        return (world, keys);
    }

    private static ReadScope Scope(ScheduleQueueWorld world) => new(Tenant, A, world.Kernel, world.Kernel, world.Kernel.Explainer());

    private static async Task<ScheduleRunRow[]> RunRowsAsync(ScheduleQueueWorld world)
    {
        var query = Assert.Single(world.Catalog.Queries, q => q.Name == ScheduleReadNames.RunList);
        var page = await query.Read(Scope(world), new QueryRequest(new Dictionary<string, string> { ["schedule"] = Bill }, null, 100), Ct);
        return [.. page.Rows.Cast<ScheduleRunRow>()];
    }

    private static async Task<ScheduleView> ViewAsync(ScheduleQueueWorld world)
    {
        var record = Assert.Single(world.Catalog.RecordReads, r => r.Entity == ScheduleReadNames.Schedule);
        return Assert.IsType<ScheduleView>((await record.Read(Scope(world), Bill, Ct))?.Values);
    }

    private static string OldRunText(ScheduleQueueWorld world) =>
        KernelJson.Serialize(world.Kernel.Log.Single(e => e.Stream == Schedules.Runs(A, Bill) && e.Event is ScheduleRunRecorded { Outcome: ScheduleRunOutcome.Refused } r && r.Occurrence == Nov(11, 4)).Event);

    [Fact]
    public async Task X80_the_export_before_the_erasure_lists_none_of_the_old_records_places()
    {
        var (world, _) = X78WithM();

        var export = await world.Kernel.ExportPersonalDataAsync(Tenant, [new PersonalDataSubject(Customer, M)], cancellationToken: Ct);

        // The export does reach M (the customer record) ...
        Assert.Contains(export.Items, i => i.Value == MariMaasikas);
        // ... but none of the old refusal's places: the event, its audit record and command, the run state, the run row.
        Assert.DoesNotContain(export.Items, i => i.Value.Contains("blocked", StringComparison.Ordinal));
        Assert.DoesNotContain(export.Items, i =>
            i.Contract.StartsWith("schedule", StringComparison.Ordinal)
            || i.Location.Contains(Schedules.RunCategory, StringComparison.Ordinal)
            || i.Location.Contains("schedule.run-row", StringComparison.Ordinal)
            || i.Location.Contains(Bill, StringComparison.Ordinal));
    }

    [Fact]
    public async Task X80_the_erasure_is_accepted_shreds_Ms_keys_and_the_old_records_still_hold_the_name_for_P()
    {
        var (world, keys) = X78WithM();
        world.Clock.Now = Nov(11, 10);

        var erased = world.Run(Dpo(world), new ErasePersonalData(Guid.NewGuid(), [new PersonalDataSubjectRef(Customer, M)]));

        Assert.True(erased.Committed && erased.Succeeded, "person-data.erase of M must be accepted: " + KernelJson.Canonical(erased.Errors));
        var subject = new PersonalDataSubject(Customer, M);
        Assert.Equal(PersonalDataKeyStatus.Erased, await keys.StatusAsync(Tenant, subject, PersonalDataKeyKind.Master, Ct));
        Assert.Equal(PersonalDataKeyStatus.Erased, await keys.StatusAsync(Tenant, subject, PersonalDataKeyKind.Document, Ct));

        // The old event, the run state and the run row still hold the plaintext (decision 13, a known limit) ...
        Assert.Contains(MariMaasikas, OldRunText(world), StringComparison.Ordinal);
        var state = world.Kernel.State<ScheduleRunState>(Schedules.Runs(A, Bill));
        Assert.Contains(MariMaasikas, Assert.Single(state!.LastErrors).Message, StringComparison.Ordinal);
        Assert.Contains(MariMaasikas, Assert.Single(await RunRowsAsync(world)).Errors, StringComparison.Ordinal);

        // ... and P still reads it in lastErrors.
        Assert.Contains(MariMaasikas, (await ViewAsync(world)).LastErrors, StringComparison.Ordinal);

        // The export after the erasure finds nothing of M.
        var export = await world.Kernel.ExportPersonalDataAsync(Tenant, [subject], cancellationToken: Ct);
        Assert.DoesNotContain(export.Items, i => i.Value.Contains(MariMaasikas, StringComparison.Ordinal));
    }

    [Fact]
    public async Task X80_the_next_occurrence_after_the_erasure_is_refused_and_its_stored_errors_hold_none_of_Ms_texts()
    {
        var (world, _) = X78WithM();
        world.Clock.Now = Nov(11, 10);
        var erased = world.Run(Dpo(world), new ErasePersonalData(Guid.NewGuid(), [new PersonalDataSubjectRef(Customer, M)]));
        Assert.True(erased.Committed, KernelJson.Canonical(erased.Errors));
        world.Input.Refuse(Bill, CustomerBlocked);

        world.TickAt(Nov(12, 4, 0, 30));

        var next = world.Runs(Bill)[^1];
        Assert.Equal((Nov(12, 4), ScheduleRunOutcome.Refused), (next.Occurrence, next.Outcome));
        Assert.Equal([ScheduleRunError.Of(CustomerBlocked)], next.Errors);
        var texts = new[]
        {
            KernelJson.Serialize(next),
            KernelJson.Serialize(world.Kernel.Audit.Last(a => a.Command is RecordScheduleRun).Command),
            KernelJson.Serialize(world.Kernel.State<ScheduleRunState>(Schedules.Runs(A, Bill))),
            KernelJson.Serialize((await RunRowsAsync(world)).Single(r => r.Occurrence == Nov(12, 4))),
        };
        foreach (var text in texts)
        {
            Assert.DoesNotContain(MariMaasikas, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerBlocked.Message, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerBlocked.Suggestion!.Reason, text, StringComparison.Ordinal);
        }
    }
}
