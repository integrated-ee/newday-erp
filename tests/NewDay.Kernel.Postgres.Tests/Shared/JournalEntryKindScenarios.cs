using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 "The entry says what kind it is" (#277, ADR 0044) on both kernels: the kernel stores
/// each entry's <see cref="JournalEntry.Kind"/> and returns it exactly as posted on every read (the command result, the
/// journal, explain), simulate shows the kind commit stores and writes nothing, a reversal keeps it, and an entry without
/// a kind reads back null. The kernel gives the kind no meaning: entries of one command with different kinds, the same
/// kind or none stay apart. Expected values are the kinds the test itself posted through <see cref="KindTestModule"/>.
/// </summary>
public abstract class JournalEntryKindScenarios(IKernelFactory factory)
{
    private static readonly string Kind64 = "test." + new string('k', 59);

    private static readonly KindEntryInput[] Mixed =
    [
        new("K-1", "payments.payment", 117.80m),
        new("K-2", null, 50.00m),
        new("K-3", "payments.exchange-difference", 3.72m),
        new("K-4", "payments.exchange-difference", 3.72m),
        new("K-5", Kind64, 1.00m),
    ];

    private Task<IKernelUnderTest> StartAsync() => factory.StartAsync(new KindTestModule());

    private static PostKindEntries Post(params KindEntryInput[] entries) => new(Guid.NewGuid(), entries);

    private static ExplainService Explainer(IKernelUnderTest kernel) => new(kernel.Catalog, kernel.History);

    private static (string? DocumentNo, string? Kind)[] Kinds(IEnumerable<JournalEntry> entries) =>
        [.. entries.Select(e => (e.DocumentNo, e.Kind))];

    private static (string? DocumentNo, string? Kind)[] Expected(IEnumerable<KindEntryInput> inputs) =>
        [.. inputs.Select(i => ((string?)i.DocumentNo, i.Kind))];

    [Fact]
    public async Task Y73_each_entry_of_a_command_is_stored_with_its_own_kind_and_read_back_exactly()
    {
        // [SCENARIO] Y73 at the kernel: "The kinds read back exactly as posted" (PostgreSQL and the in-memory kernel). Two
        // entries share a kind, one has none and one has the longest allowed kind, so a kernel that keeps one kind per
        // command, drops long kinds or writes "" for none fails.
        await using var kernel = await StartAsync();
        var command = Post(Mixed);

        var result = await kernel.ExecuteAsync(command);

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal(Expected(Mixed), Kinds(result.JournalEntries));
        var posted = await kernel.PostedEntriesAsync();
        Assert.Equal(Expected(Mixed), Kinds(posted.Where(p => p.CommandId == command.CommandId).Select(p => p.Entry)));
        Assert.Equal(Expected(Mixed), Kinds((await kernel.JournalAsync()).Where(r => r.CommandId == command.CommandId).Select(r => r.Entry)));
        Assert.Null(Assert.Single(posted, p => p.Entry.DocumentNo == "K-2").Entry.Kind);

        // The kind is a mark beside the entry; the lines and texts read back as before.
        var k1 = Assert.Single(posted, p => p.Entry.DocumentNo == "K-1").Entry;
        Assert.Equal(
            [(KindTestModule.Bank, 117.80m, (PartyRef?)null, "K-1"), (KindTestModule.Receivables, -117.80m, KindTestModule.K, "K-1")],
            k1.Lines.Select(l => (l.Account, l.Amount.Amount, l.Party, l.Description)).ToArray());
        Assert.Equal(("Kind K-1", KindTestModule.Nov20), (k1.Description, k1.PostingDate));
    }

    [Fact]
    public async Task Y73_kinds_of_separate_commands_do_not_leak_into_each_other()
    {
        // A later command's entry without a kind is not given the kind of the entry before it.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Post(new KindEntryInput("A-1", "payments.payment", 10m)));
        await kernel.GivenAsync(Post(new KindEntryInput("A-2", null, 10m)));
        await kernel.GivenAsync(Post(new KindEntryInput("A-3", "payments.write-off", 10m)));

        Assert.Equal(
            [("A-1", "payments.payment"), ("A-2", null), ("A-3", "payments.write-off")],
            Kinds((await kernel.PostedEntriesAsync()).Select(p => p.Entry)));
    }

    [Fact]
    public async Task Y73_an_entry_built_with_the_builders_kind_is_stored_with_it()
    {
        await using var kernel = await StartAsync();

        await kernel.GivenAsync(Post(new KindEntryInput("B-1", "payments.payment", 5m, Built: true), new KindEntryInput("B-2", null, 5m, Built: true)));

        Assert.Equal([("B-1", "payments.payment"), ("B-2", null)], Kinds((await kernel.PostedEntriesAsync()).Select(p => p.Entry)));
    }

    [Fact]
    public async Task Y76_a_reversing_entry_is_stored_with_the_kind_of_the_entry_it_reverses()
    {
        // [SCENARIO] Decision 1 / Y76 at the kernel: Reverse keeps the kind, and the kernel stores the reversal's kind.
        await using var kernel = await StartAsync();
        var command = Post(new KindEntryInput("R-1", "payments.payment", 20m, Reverse: true), new KindEntryInput("R-2", null, 20m, Reverse: true));

        await kernel.GivenAsync(command);

        var posted = (await kernel.PostedEntriesAsync()).Where(p => p.CommandId == command.CommandId).ToArray();
        Assert.Equal([("R-1", "payments.payment"), ("R-2", null)], Kinds(posted.Select(p => p.Entry)));
        Assert.Equal([-20m, 20m], posted[0].Entry.Lines.Select(l => l.Amount.Amount).ToArray());
        Assert.Equal(KindTestModule.Nov20.AddDays(1), posted[0].Entry.PostingDate);
    }

    [Fact]
    public async Task Y77_simulate_shows_the_kinds_commit_stores_and_writes_nothing()
    {
        // [SCENARIO] Y77 at the kernel / decision 1 "Simulate": the kind is on the entry while it is decided, so the
        // simulation shows the kinds the execution returns and the kernel stores, and the simulation stores nothing.
        await using var kernel = await StartAsync();
        var command = Post(Mixed);

        var simulated = await kernel.SimulateAsync(command);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Equal(Expected(Mixed), Kinds(simulated.JournalEntries));
        Assert.Empty(await kernel.PostedEntriesAsync());

        var executed = await kernel.ExecuteAsync(command);

        Assert.Equal(Kinds(simulated.JournalEntries), Kinds(executed.JournalEntries));
        Assert.Equal(Kinds(executed.JournalEntries), Kinds((await kernel.PostedEntriesAsync()).Select(p => p.Entry)));

        // A retry with the same command id is a duplicate and posts no further entry.
        var retry = await kernel.ExecuteAsync(command);
        Assert.True(retry.Duplicate);
        Assert.Equal(Mixed.Length, (await kernel.PostedEntriesAsync()).Count);
    }

    [Fact]
    public async Task Y78_explain_carries_each_entrys_kind_for_entry_document_and_line_targets()
    {
        // [SCENARIO] Decision 1 / 6: ExplainedEntry carries the kind (the kernel explain of the wire's
        // ExplainedEntryOutcome), read from the stored entry, on every kind of target.
        await using var kernel = await StartAsync();
        var command = Post(Mixed);
        await kernel.GivenAsync(command);
        var posted = (await kernel.PostedEntriesAsync()).Where(p => p.CommandId == command.CommandId).ToArray();
        var explainer = Explainer(kernel);

        foreach (var entry in posted)
        {
            var byEntry = Assert.Single((await explainer.ExplainAsync(Ctx, new ExplainRequest(new EntryTarget(entry.Sequence)), Ct))!.Entries);
            var byLine = Assert.Single((await explainer.ExplainAsync(Ctx, new ExplainRequest(new JournalLineTarget(entry.Sequence, 1)), Ct))!.Entries);
            var byDocument = Assert.Single((await explainer.ExplainAsync(Ctx, new ExplainRequest(new DocumentTarget(entry.Entry.DocumentNo!)), Ct))!.Entries);

            Assert.Equal(entry.Entry.Kind, byEntry.Kind);
            Assert.Equal(entry.Entry.Kind, byLine.Kind);
            Assert.Equal(entry.Entry.Kind, byDocument.Kind);
        }

        Assert.Equal(Expected(Mixed), posted.Select(p => (p.Entry.DocumentNo, p.Entry.Kind)).ToArray());
    }
}

public sealed class InMemoryJournalEntryKindScenarios() : JournalEntryKindScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresJournalEntryKindScenarios(PostgresServer server) : JournalEntryKindScenarios(new PostgresKernelFactory(server));
