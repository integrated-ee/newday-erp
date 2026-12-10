using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// The services invariants (spec "Invariants") over random sequences of recording, approving, rejecting, reversing,
/// billing, crediting, WIP postings and moves of the project posting setup to other WIP accounts on WEB-1, with retries
/// (a pool of commands with fixed ids that recur). On top of
/// what <see cref="KernelProperties.Check"/> proves for every sequence (balanced entries, simulate equals execute, a
/// refused plan changes nothing, replay rebuilds identical state, one audit record per committed step):
/// never billed twice, the position equals the entries, and the WIP account equals the posted WIP.
/// </summary>
public sealed class ProjectPropertyTests
{
    /// <summary>A small pool of entry ids, so commands keep hitting the same entries.</summary>
    private static readonly Guid[] EntryPool = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-4000-8000-0000000f{i:D4}"))];

    private static readonly Guid[] Resources = [R1, R2];

    private static readonly string[] Tasks = [Analysis, Dev, Pm];

    private static readonly decimal[] HoursPool = [0.25m, 0.33m, 1m, 2.5m, 6.5m, 8m];

    private static readonly decimal[] AmountPool = [0.01m, 18.40m, 99.99m];

    private static readonly DateOnly[] Days = [Nov2, Nov3, Nov4, Nov5, new DateOnly(2026, 11, 6)];

    private static readonly DateOnly[] UpTos = [Nov3, Nov30];

    private static readonly DateOnly[] PostingDates = [Nov30, Dec2];

    private static readonly DateOnly[] AsOfs = [Nov3, Nov30, Dec2];

    /// <summary>The WIP accounts the posting setup may name: 1250 from <see cref="WipSetup"/> and two more.</summary>
    private static readonly string[] WipAccounts = [WipAccount, "1260", "1270"];

    /// <summary>The WIP revenue accounts the posting setup may name: 3050 from <see cref="WipSetup"/> and two more.</summary>
    private static readonly string[] RevenueAccounts = [WipRevenueAccount, "3060", "3070"];

    private static readonly Gen<Command> RecordTimeGen =
        Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(Resources), Gen.OneOf(Tasks), Gen.OneOf(Days), Gen.OneOf(HoursPool), (id, entry, resource, task, day, hours) =>
            (Command)new RecordProjectTime(id, entry, Web1, task, resource, day, hours, "Work"));

    private static readonly Gen<Command> RecordExpenseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(Days), Gen.OneOf(AmountPool), Gen.Bool, (id, entry, day, amount, marked) =>
            (Command)new RecordProjectExpense(id, entry, Web1, Analysis, day, "Expense", amount, marked ? amount + 1.00m : null));

    private static readonly Gen<Command> ApproveGen =
        Gen.Select(Gen.Guid, Gen.OneOf(EntryPool).Array[1, 3], (id, entries) => (Command)new ApproveProjectEntries(id, [.. entries.Distinct()]));

    private static readonly Gen<Command> RejectGen = Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), (id, entry) => (Command)new RejectProjectEntry(id, entry));

    private static readonly Gen<Command> ReverseGen = Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), (id, entry) => (Command)new ReverseProjectEntry(id, entry));

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(UpTos), Gen.OneOf(PostingDates), Gen.OneOf(EntryPool).Array[0, 2], (id, upTo, posting, entries) =>
            (Command)new InvoiceProjectTimeAndExpenses(id, Web1, posting, upTo, entries.Length == 0 ? null : [.. entries.Distinct()]));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 3], (id, no) => (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), new DateOnly(2026, 12, 5)));

    private static readonly Gen<Command> WipGen = Gen.Select(Gen.Guid, Gen.OneOf(AsOfs), (id, asOf) => (Command)new PostProjectWip(id, Web1, asOf));

    /// <summary>
    /// Moves the posting setup to other WIP accounts (one or both of the pair, back to an earlier pair, or to the pair
    /// it already names). WIP already posted stays where it is until the next WIP posting moves it.
    /// </summary>
    private static readonly Gen<Command> MoveSetupGen =
        Gen.Select(Gen.Guid, Gen.OneOf(WipAccounts), Gen.OneOf(RevenueAccounts), (id, wip, revenue) => (Command)new SetProjectPostingSetup(id, wip, revenue));

    /// <summary>Commands with fixed ids: when one comes up again it is a retry of the same command.</summary>
    private static readonly Command[] RetryPool =
    [
        new RecordProjectTime(new Guid("00000000-0000-4000-8000-00000000a001"), EntryPool[0], Web1, Analysis, R1, Nov2, 6.5m, "Work"),
        new ApproveProjectEntries(new Guid("00000000-0000-4000-8000-00000000a002"), [EntryPool[0]]),
        new InvoiceProjectTimeAndExpenses(new Guid("00000000-0000-4000-8000-00000000a003"), Web1, Nov30, Nov30),
        new PostSalesCreditMemo(new Guid("00000000-0000-4000-8000-00000000a004"), "SI-1", new DateOnly(2026, 12, 5)),
        new PostProjectWip(new Guid("00000000-0000-4000-8000-00000000a005"), Web1, Nov30),
        new SetProjectPostingSetup(new Guid("00000000-0000-4000-8000-00000000a006"), "1260", "3060"),
    ];

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (4, RecordTimeGen),
        (2, RecordExpenseGen),
        (4, ApproveGen),
        (1, RejectGen),
        (1, ReverseGen),
        (3, InvoiceGen),
        (1, CreditGen),
        (2, WipGen),
        (2, MoveSetupGen),
        (2, Gen.OneOf(RetryPool)));

    private static InMemoryKernel NewProjectKernel() => NewKernel(
    [
        NewWeb1(),
        .. WipSetup(),
        new CreateAccount(Id(), "1260", "Projektide lõpetamata tööd", AccountCategory.Asset),
        new CreateAccount(Id(), "1270", "Lõpetamata tööd (teine)", AccountCategory.Asset),
        new CreateAccount(Id(), "3060", "Projektide lõpetamata tööde muutus", AccountCategory.Income),
        new CreateAccount(Id(), "3070", "Lõpetamata tööde muutus (teine)", AccountCategory.Income),
    ]);

    [Fact]
    public void Random_months_never_bill_an_entry_twice_and_keep_the_position_and_WIP_right() =>
        KernelProperties.Check(NewProjectKernel, Commands, Invariants, iterations: 80, maxLength: 20);

    [Fact]
    public void Retrying_any_committed_project_command_returns_its_stored_result_and_changes_nothing() =>
        // [INVARIANT] Idempotent retries: whatever ran before, retrying a committed command (same id, new plan) returns
        // its stored numbers and entries and writes nothing; the "already" checks never refuse it.
        Commands.Array[1, 15].Sample(
            commands =>
            {
                var kernel = NewProjectKernel();
                foreach (var command in commands.DistinctBy(c => c.CommandId))
                {
                    var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    if (!first.Committed || first.Duplicate)
                    {
                        continue;
                    }

                    var before = Snapshot(kernel);
                    var retry = kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [command]));

                    Assert.True(retry.Committed && retry.Succeeded && retry.Duplicate, $"The retry of {ContractNameAttribute.Of(command.GetType())} must return the stored result, but got {Json(retry.Errors)}");
                    Assert.Equal(Json(first.Numbers), Json(retry.Numbers));
                    Assert.Equal(Json(first.JournalEntries), Json(retry.JournalEntries));
                    Assert.Equal(before, Snapshot(kernel));
                }

                Invariants(kernel);
            },
            iter: 40,
            threads: 1);

    private static void Invariants(InMemoryKernel kernel)
    {
        var entries = States<ProjectEntryState>(kernel, ProjectStreams.EntryCategory);
        var ledger = ProjectLedger(kernel);
        var open = (ledger?.Invoices ?? []).Where(i => i.CreditMemoNo is null).ToArray();

        // Never billed twice: replaying the log, an entry is in at most one invoice that has not been credited.
        var billedBy = new Dictionary<Guid, List<string>>();
        foreach (var recorded in kernel.Log)
        {
            switch (recorded.Event)
            {
                case ProjectInvoiced invoiced:
                    foreach (var entry in invoiced.EntryIds)
                    {
                        (billedBy.TryGetValue(entry, out var list) ? list : billedBy[entry] = []).Add(invoiced.InvoiceNo);
                    }

                    break;
                case ProjectInvoiceCredited credited:
                    foreach (var entry in credited.EntryIds)
                    {
                        Assert.True(billedBy[entry].Remove(credited.InvoiceNo), $"Entry {entry} was credited on {credited.InvoiceNo}, which did not bill it.");
                    }

                    break;
            }
        }

        foreach (var (entry, invoices) in billedBy)
        {
            Assert.True(invoices.Count <= 1, $"Entry {entry} is billed by {string.Join(", ", invoices)} at once.");
        }

        foreach (var entry in entries)
        {
            var expected = billedBy.TryGetValue(entry.EntryId, out var list) ? list.SingleOrDefault() : null;
            Assert.Equal(expected, entry.InvoiceNo);
            if (entry.InvoiceNo is not null)
            {
                Assert.Equal((ProjectEntryStatus.Approved, true), (entry.Status, entry.Billable));
            }
        }

        // Each open project invoice's net is exactly the value of the entries it billed, and the sales invoice agrees.
        foreach (var invoice in open)
        {
            Assert.Equal(invoice.Net, entries.Where(e => e.InvoiceNo == invoice.InvoiceNo).Sum(e => e.Value));
            var sales = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, invoice.InvoiceNo));
            Assert.Equal(invoice.Net, sales?.Invoice.Net);
            Assert.Null(sales?.CreditMemoNo);
        }

        // The position equals the entries.
        var approved = entries.Where(e => e.Status == ProjectEntryStatus.Approved).ToArray();
        var unbilled = approved.Where(e => e.Billable && e.InvoiceNo is null).ToArray();
        var expectedPosition = new ProjectPosition(
            Web1,
            entries.Where(e => e.Status == ProjectEntryStatus.Submitted && e.Kind == ProjectEntryKind.Time).Sum(e => e.Quantity),
            approved.Where(e => e.Kind == ProjectEntryKind.Time).Sum(e => e.Quantity),
            approved.Sum(e => e.Cost),
            unbilled.Where(e => e.Kind == ProjectEntryKind.Time).Sum(e => e.Quantity),
            unbilled.Sum(e => e.Value),
            open.Sum(i => i.Net),
            ledger?.PostedWip ?? 0m);
        if (entries.Length > 0 || ledger is not null)
        {
            Assert.Equal(Json(expectedPosition), Json(Position(kernel)));
        }

        // The project's balance summed over every WIP account it ever used is the posted WIP, and all of it sits on the
        // WIP account of its last posting (the setup may have moved since; the next posting moves it).
        var party = ProjectStreams.Party(Web1);
        var postedWip = ledger?.PostedWip ?? 0m;
        Assert.Equal(postedWip, WipAccounts.Sum(a => Balance(kernel, a, party)));
        var held = kernel.State<ProjectWipAccountsState>(ProjectStreams.WipAccounts(Company, Web1));
        Assert.All(WipAccounts, a => Assert.Equal(a == held?.WipAccount ? postedWip : 0m, Balance(kernel, a, party)));
        Assert.Equal(-WipAccounts.Sum(a => Balance(kernel, a)), RevenueAccounts.Sum(a => Balance(kernel, a)));

        // WIP as of a date after everything is the unbilled value, all on the current setup's WIP account (wherever the
        // earlier postings put it), and posting it again writes nothing.
        var setup = kernel.State<ProjectPostingSetupState>(ProjectStreams.Setup(Company)) ?? throw new Xunit.Sdk.XunitException("The posting setup is gone.");
        var asOf = new DateOnly(2026, 12, 31);
        var posted = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PostProjectWip(Guid.NewGuid(), Web1, asOf)));
        Assert.True(posted.Committed, $"WIP as of 31 Dec must post, but got {Json(posted.Errors)}");
        var wip = unbilled.Sum(e => e.Value);
        Assert.Equal(wip, ProjectLedger(kernel)?.PostedWip ?? 0m);
        Assert.All(WipAccounts, a => Assert.Equal(a == setup.WipAccount ? wip : 0m, Balance(kernel, a, party)));
        Assert.Equal(-WipAccounts.Sum(a => Balance(kernel, a)), RevenueAccounts.Sum(a => Balance(kernel, a)));
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PostProjectWip(Guid.NewGuid(), Web1, asOf)));
        Assert.True(again.Committed && again.Events.Count == 0 && again.JournalEntries.Count == 0, "Posting WIP again for the same date must write nothing.");
    }

    private static TState[] States<TState>(InMemoryKernel kernel, string category)
        where TState : class =>
        [.. kernel.Streams().Where(s => s.Key.Category == category).Select(s => Assert.IsType<TState>(s.Value.State))];
}
