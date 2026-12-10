using CsCheck;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>What the inbound list shows per status, and what the folded states say (docs/specs/list-usability-2.md LV43-LV45).</summary>
internal static class InboundStatusLists
{
    public static readonly string[] Statuses = ["received", "needs-attention", "unreadable", "converted", "discarded", "duplicate"];

    public static string Option(InboundEInvoiceStatus status) => status switch
    {
        InboundEInvoiceStatus.Received => "received",
        InboundEInvoiceStatus.NeedsAttention => "needs-attention",
        InboundEInvoiceStatus.Unreadable => "unreadable",
        InboundEInvoiceStatus.Converted => "converted",
        InboundEInvoiceStatus.Discarded => "discarded",
        InboundEInvoiceStatus.Duplicate => "duplicate",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    /// <summary>Every inbound e-invoice of the company and its status, from the folded states.</summary>
    public static Dictionary<Guid, string> FoldedStatuses(InMemoryKernel kernel) =>
        kernel.Streams()
            .Where(s => s.Key.Category == EInvoicingStreams.InboundCategory && s.Value.State is InboundEInvoiceState)
            .Select(s => (InboundEInvoiceState)s.Value.State!)
            .ToDictionary(s => s.InboundId, s => Option(s.Status));

    /// <summary>
    /// The list with no status and under each status, by <paramref name="read"/> (ids in list order). Each status list must
    /// be exactly the folded states with that status, in the order of the whole list; the whole list every e-invoice once.
    /// </summary>
    public static void AssertListsFollowTheStates(Dictionary<Guid, string> folded, Func<string?, Guid[]> read, string when)
    {
        var all = read(null);
        Assert.True(
            all.Order().SequenceEqual(folded.Keys.Order()),
            $"{when}: the list has [{string.Join(", ", all)}], the states [{string.Join(", ", folded.Keys)}]");
        foreach (var status in Statuses)
        {
            var expected = all.Where(id => folded[id] == status).ToArray();
            var got = read(status);
            Assert.True(
                expected.SequenceEqual(got),
                $"{when}: status={status} lists [{string.Join(", ", got)}]; the states say [{string.Join(", ", expected)}]");
        }
    }
}

/// <summary>
/// docs/specs/list-usability-2.md LV43 and LV44 (re-review m2 of #364): the inbound list's read model follows every status
/// change of an inbound e-invoice (discard, reopen, accept a duplicate, convert), so each status list is exactly the
/// e-invoices with that status, after every step and for any sequence (property).
/// </summary>
public sealed class ListUsabilityInboundTransitionTests
{
    private static readonly Guid Holder = new("00000000-0000-4000-8000-000000364f01");
    private static readonly Guid Dup = new("00000000-0000-4000-8000-000000364f02");
    private static readonly Guid Unread = new("00000000-0000-4000-8000-000000364f03");
    private static readonly Guid Flagged = new("00000000-0000-4000-8000-000000364f04");

    private static RecordDuplicateEInvoice RecordDuplicate(EInvoice invoice, Guid inboundId, string messageId)
    {
        var receive = Receive(invoice, inboundId, VendorV, messageId: messageId);
        return new RecordDuplicateEInvoice(
            Id(), receive.InboundId, receive.Channel, receive.MessageId, receive.ContentSha256, receive.Length, receive.Format!, receive.Invoice!, receive.ParseProblems, receive.PdfSha256, receive.VendorId);
    }

    private static Guid[] Read(InMemoryKernel kernel, string? status) =>
        InboundListReads.All(kernel, InboundListReads.Request(1, status: status));

    private static void Check(InMemoryKernel kernel, string when) =>
        InboundStatusLists.AssertListsFollowTheStates(InboundStatusLists.FoldedStatuses(kernel), status => Read(kernel, status), when);

    [Fact]
    public void LV43_each_status_change_moves_the_e_invoice_between_the_status_lists()
    {
        // [SCENARIO] LV43: A-1001 received (the holder), an unreadable file, C-5 with a problem (needs attention), the
        // corrected A-1001 recorded as a duplicate; then discard the holder, reopen it, discard it again, accept the
        // duplicate, and convert it into a purchase invoice. After every step each status list is the states' status.
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock, SetUp());
        void Step(string when, Command command, string id, string status, Guid inbound)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            RunOk(kernel, command);
            Assert.Equal(status, InboundStatusLists.FoldedStatuses(kernel)[inbound]);
            Check(kernel, when + " (" + id + ")");
        }

        Step("received", Receive(D1(), Holder, VendorV, messageId: "m-1"), "A-1001", "received", Holder);
        Step("unreadable", Receive(null, Unread, messageId: "m-2"), "garbage", "unreadable", Unread);
        Step("needs attention", Receive(D1("C-5"), Flagged, VendorV, messageId: "m-3", problems: [new EInvoiceProblem(EInvoiceErrors.SenderNotAuthenticated, "Not authenticated.")]), "C-5", "needs-attention", Flagged);
        Step("duplicate", RecordDuplicate(D1() with { Lines = [D1().Lines[0] with { ItemName = "Paper A4" }, D1().Lines[1]] }, Dup, "m-4"), "A-1001 again", "duplicate", Dup);
        Step("discard", new DiscardInboundEInvoice(Id(), Holder, "Replaced by the corrected invoice"), "A-1001", "discarded", Holder);
        Step("reopen", new ReopenInboundEInvoice(Id(), Holder, "Look again"), "A-1001", "received", Holder);
        Step("discard again", new DiscardInboundEInvoice(Id(), Holder, "Replaced after all"), "A-1001", "discarded", Holder);
        Step("accept duplicate", new AcceptDuplicateEInvoice(Id(), Dup, "Corrected invoice"), "A-1001 again", "received", Dup);
        Step("convert", BookD1(Dup), "A-1001 again", "converted", Dup);
        Step("discard flagged", new DiscardInboundEInvoice(Id(), Flagged, "Not ours"), "C-5", "discarded", Flagged);
        Step("reopen flagged", new ReopenInboundEInvoice(Id(), Flagged, "Ours after all"), "C-5", "needs-attention", Flagged);

        Assert.Equal([Dup], Read(kernel, "converted"));
        Assert.Equal([Holder], Read(kernel, "discarded"));
        Assert.Empty(Read(kernel, "duplicate"));
        Assert.Empty(Read(kernel, "received"));
    }

    // ---- LV44: property ----------------------------------------------------------------------------------------------

    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 5).Select(i => new Guid($"00000000-0000-4000-8000-0000003640{i:D2}"))];
    private static readonly string[] Numbers = ["A-1", "A-2"];

    private static string Message(string prefix, int k) => prefix + "-" + k.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly Gen<Command> Commands = Gen.OneOf(
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 1], (k, n) => (Command)Receive(D1(Numbers[n]), Ids[k], VendorV, messageId: Message("m", k))),
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 1], (k, n) => (Command)Receive(D1(Numbers[n]), Ids[k], VendorV, messageId: Message("p", k), problems: [new EInvoiceProblem(EInvoiceErrors.SenderNotAuthenticated, "Not authenticated.")])),
        Gen.Int[0, 4].Select(k => (Command)Receive(null, Ids[k], messageId: Message("u", k))),
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 1], (k, n) => (Command)RecordDuplicate(D1(Numbers[n]) with { Lines = [D1().Lines[0] with { ItemName = "Copy " + Message("d", k) }, D1().Lines[1]] }, Ids[k], Message("d", k))),
        Gen.Int[0, 4].Select(k => (Command)new DiscardInboundEInvoice(Id(), Ids[k], "Not needed")),
        Gen.Int[0, 4].Select(k => (Command)new ReopenInboundEInvoice(Id(), Ids[k], "Needed")),
        Gen.Int[0, 4].Select(k => (Command)new AcceptDuplicateEInvoice(Id(), Ids[k], "The right one")),
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 1], (k, n) => (Command)BookD1(Ids[k], number: Numbers[n])));

    [Fact]
    public void LV44_for_any_sequence_each_status_list_is_exactly_the_e_invoices_with_that_status_and_the_replay_lists_the_same()
    {
        // [INVARIANT] LV44: the read model's status equals the folded state's status after any sequence of receives,
        // duplicates, unreadable files, discards, reopens, accepted duplicates and conversions; the replay reads the same.
        KernelProperties.Check(
            () => NewKernel(null, SetUp()),
            Commands,
            kernel =>
            {
                var folded = InboundStatusLists.FoldedStatuses(kernel);
                InboundStatusLists.AssertListsFollowTheStates(folded, status => Read(kernel, status), "live");
                var replay = kernel.Replay();
                InboundStatusLists.AssertListsFollowTheStates(folded, status => Read(replay, status), "replay");
            },
            iterations: 100,
            maxLength: 14);
    }
}

/// <summary>
/// docs/specs/list-usability-2.md LV45 (re-review m2 of #364) on PostgreSQL: a database whose inbound order read model is
/// still at version 2 is rebuilt to version 3 from the event log on the next catch-up, and the list then pages exactly as
/// before, whole and under each status, in both directions (K10-style). Needs Docker.
/// </summary>
public sealed class ListUsabilityInboundRebuildPostgresTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private static async Task<string[]> PagesAsync(PostgresKernel pg, string? status, string? sort, int limit)
    {
        var query = Assert.Single(pg.Catalog.Queries, q => q.Name == EInvoicingReadNames.InboundList);
        var scope = new ReadScope(Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));
        var request = InboundListReads.Request(limit, sort: sort, status: status);
        var rows = new List<string>();
        for (var guard = 0; guard < 1000; guard++)
        {
            var page = await query.Read(scope, request, Ct);
            rows.AddRange(page.Rows.Cast<InboundEInvoiceListRow>().Select(r => r.Id + "/" + r.Status));
            if (page.Next is null)
            {
                return [.. rows];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("e-invoice.inbound-list did not end.");
    }

    private static async Task<string> EverythingAsync(PostgresKernel pg)
    {
        var parts = new List<string>();
        string?[] statuses = [null, .. InboundStatusLists.Statuses];
        foreach (var status in statuses)
        {
            foreach (var sort in new string?[] { null, "receivedAt" })
            {
                parts.Add($"{status}|{sort}: " + string.Join(", ", await PagesAsync(pg, status, sort, 2)));
            }
        }

        return string.Join("\n", parts);
    }

    [Fact]
    public async Task LV45_a_version_2_inbound_read_model_is_rebuilt_to_version_3_and_pages_as_before()
    {
        var clock = new TestClock(Start);
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        async Task GivenAsync(Command command)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            var result = await pg.ExecuteAsync(Person with { SignedInAt = clock.Now }, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        foreach (var command in Basics(SetUp()))
        {
            await GivenAsync(command);
        }

        var holder = Guid.NewGuid();
        await GivenAsync(Receive(D1("A-1001"), holder, VendorV, messageId: "m-1"));
        await GivenAsync(Receive(D1("A-1002"), Guid.NewGuid(), VendorV, messageId: "m-2"));
        await GivenAsync(Receive(null, Guid.NewGuid(), messageId: "m-3"));
        await GivenAsync(new DiscardInboundEInvoice(Id(), holder, "Replaced"));
        await GivenAsync(Receive(D1("A-1003"), Guid.NewGuid(), VendorV, messageId: "m-4"));
        await pg.ReadModels.CatchUpAsync(Ct);
        var before = await EverythingAsync(pg);
        Assert.Contains("discarded", before, StringComparison.Ordinal);

        // The database as a version 2 deployment left it: the model at version 2, its rows partly gone.
        await using (var data = NpgsqlDataSource.Create(database))
        {
            await using var version = data.CreateCommand("UPDATE read_model SET version = 2 WHERE name = $1");
            version.Parameters.AddWithValue(EInvoicingReadNames.InboundOrderModel);
            Assert.Equal(1, await version.ExecuteNonQueryAsync(Ct));
            await using var rows = data.CreateCommand("DELETE FROM read_model_row WHERE model = $1 AND ctid IN (SELECT ctid FROM read_model_row WHERE model = $1 LIMIT 3)");
            rows.Parameters.AddWithValue(EInvoicingReadNames.InboundOrderModel);
            Assert.Equal(3, await rows.ExecuteNonQueryAsync(Ct));
        }

        await using var upgraded = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        await upgraded.ReadModels.CatchUpAsync(Ct);

        Assert.Equal(3, (await upgraded.ReadModels.StatusAsync(EInvoicingReadNames.InboundOrderModel, Ct)).Version);
        Assert.Equal(before, await EverythingAsync(upgraded));
    }
}
