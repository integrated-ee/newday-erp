using System.Collections.Concurrent;
using NewDay.Kernel.Testing;
using Npgsql;

namespace NewDay.DemoData.Tests;

/// <summary>Where in V5's pages a damaged stream lies.</summary>
public enum PagePlace
{
    /// <summary>The middle of the first page.</summary>
    MiddleOfTheFirstPage,

    /// <summary>The first stream of all: the first of the first page.</summary>
    FirstOfAll,

    /// <summary>The last stream of the first page.</summary>
    LastOfTheFirstPage,

    /// <summary>The first stream of the second page.</summary>
    FirstOfTheSecondPage,

    /// <summary>The last stream of all: the last of the last page.</summary>
    LastOfAll,
}

/// <summary>
/// The small run on <c>local</c> on a dev database of its own, which <see cref="VerifyReplayPagesTests"/> damages and puts
/// back test by test, and the reads of the database V5 made at the end of the run, when nothing was damaged. Needs Docker;
/// skipped with <c>NEWDAY_SKIP_POSTGRES_TESTS=1</c>.
/// </summary>
public sealed class ReplayPagesRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private readonly ConcurrentQueue<IReadOnlyList<string>> _reads = new();
    private DevDatabase? _db;
    private TargetRun? _run;

    internal DevDatabase Db => _db ?? throw PostgresFixture.Unavailable();

    internal TargetRun Run => _run ?? throw PostgresFixture.Unavailable();

    /// <summary>The reads V5 made at the end of the run, each the streams it named, in stream order of their first stream.</summary>
    internal IReadOnlyList<IReadOnlyList<string>> Reads => _run is null
        ? throw PostgresFixture.Unavailable()
        : [.. _reads.OrderBy(r => r.Count == 0 ? string.Empty : r[0], StringComparer.Ordinal)];

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        if (PostgresFixture.SkipRequested)
        {
            return;
        }

        _db = await DevDatabase.CreateAsync(_postgres);
        _run = await TargetRun.RunAsync(_db.SmallRun(), _db.Target(), Demo.Settings() with { OnReplayRead = _reads.Enqueue }, cancellationToken: CancellationToken.None);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_run?.Target is IAsyncDisposable target)
        {
            await target.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}

/// <summary>
/// #916: V5 on <c>local</c> (docs/specs/demo-data.md 7, "Replay is identical") reads the rebuilt streams 1,000 at a time,
/// one read of the database per page, in stream order (ordinal order of <c>{category}/{key}</c>), and gives the verdict
/// the comparison one stream at a time gives (#786): the first problem in stream order, a stream that cannot be read at
/// its place. The tests see V5's reads through <see cref="DemoRunSettings.OnReplayRead"/> and damage rows of the stream
/// table directly, on their own database: a stored version one higher than the stream's events, which any stream can take
/// (its state is unchanged, so no other check sees it), and a stored state that does not deserialize, which only a time
/// entry no invoice ever billed takes (V8 reads the entries of invoices; see <see cref="VerifyStoredStateTests"/>).
/// </summary>
public sealed class VerifyReplayPagesTests(ReplayPagesRunFixture fixture) : IClassFixture<ReplayPagesRunFixture>
{
    /// <summary>How many streams V5 reads at once: as many as one prefetch hint loads (ADR 0047).</summary>
    private const int Page = 1000;

    /// <summary>A stored version that is not the number of the stream's events; the state is as replayed.</summary>
    private const string OtherVersion = "version = version + 1";

    /// <summary>A stored state that does not deserialize: an array where the entry's object is expected.</summary>
    private const string Unreadable = "state = '[]'::jsonb";

    private sealed record StoredRow(string Category, string Key, long Version, string State)
    {
        public string Stream => $"{Category}/{Key}";

        /// <summary>V5's finding for this stream stored one version up, as the comparison one stream at a time words it.</summary>
        public string OneVersionUp => $"Replaying {Stream} gives version {Version}; the database serves {Version + 1}.";
    }

    /// <summary>The streams V5 compared at the end of the untouched run, in its order; at least two pages of them.</summary>
    private IReadOnlyList<string> Compared()
    {
        var streams = fixture.Reads.SelectMany(r => r).ToArray();
        Assert.True(streams.Length > Page, $"The small run must give V5 more than {Page} streams, two pages; it gave {streams.Length}.");
        return streams;
    }

    private int Index(PagePlace place) => place switch
    {
        PagePlace.MiddleOfTheFirstPage => Page / 2,
        PagePlace.FirstOfAll => 0,
        PagePlace.LastOfTheFirstPage => Page - 1,
        PagePlace.FirstOfTheSecondPage => Page,
        _ => Compared().Count - 1,
    };

    private async Task<StoredRow> RowAsync(string stream)
    {
        var slash = stream.IndexOf('/', StringComparison.Ordinal);
        var (category, key) = (stream[..slash], stream[(slash + 1)..]);
        var row = Assert.Single(await fixture.Db.RowsAsync("SELECT version, state::text FROM stream WHERE category = @c AND key = @k", ("c", category), ("k", key)));
        return new StoredRow(category, key, (long)row[0]!, (string)row[1]!);
    }

    /// <summary>The places in V5's order of the company's time entries that no invoice ever billed.</summary>
    private async Task<IReadOnlyList<int>> NeverInvoicedAsync(IReadOnlyList<string> compared)
    {
        var company = fixture.Run.AssertComplete().Company;
        var invoiced = (await fixture.Db.EventsAsync(company, "project.invoiced"))
            .SelectMany(e => e.Ids("entryIds"))
            .Select(id => $"projects.entry/{company:D}:{id:D}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(invoiced);
        var entries = (await fixture.Db.RowsAsync(
                "SELECT key FROM stream WHERE category = 'projects.entry' AND key LIKE @p AND jsonb_exists(state, 'description')",
                ("p", $"{company:D}%")))
            .Select(r => $"projects.entry/{(string)r[0]!}")
            .Where(s => !invoiced.Contains(s))
            .ToHashSet(StringComparer.Ordinal);
        return [.. compared.Select((Stream, Index) => (Stream, Index)).Where(c => entries.Contains(c.Stream)).Select(c => c.Index)];
    }

    /// <summary>Changes one row of the stream table with <paramref name="set"/> (a SET clause of this class).</summary>
    private async Task UpdateAsync(StoredRow row, string set, params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(fixture.Db.ConnectionString);
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand($"UPDATE stream SET {set} WHERE category = @category AND key = @key", connection);
        command.Parameters.AddWithValue("category", row.Category);
        command.Parameters.AddWithValue("key", row.Key);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        Assert.Equal(1, await command.ExecuteNonQueryAsync(CancellationToken.None));
    }

    /// <summary>Verifies with the rows damaged as given, then puts them back; the reads V5 made come with the report.</summary>
    private async Task<DemoVerifyReport> VerifyDamagedAsync(params (StoredRow Row, string Set)[] damage)
    {
        try
        {
            foreach (var (row, set) in damage)
            {
                await UpdateAsync(row, set);
            }

            return await DemoGenerator.VerifyAsync(fixture.Run.Options, fixture.Run.Target, Demo.Settings(), Demo.Ct);
        }
        finally
        {
            foreach (var (row, _) in damage)
            {
                await UpdateAsync(row, "state = @state::jsonb, version = @version", ("state", row.State), ("version", row.Version));
            }
        }
    }

    private static DemoCheckResult V5(DemoVerifyReport? report) => Assert.Single(Assert.IsType<DemoVerifyReport>(report).Checks, c => c.Id == "V5");

    [Fact]
    public void V5_reads_the_rebuilt_streams_1000_at_a_time_in_stream_order_and_passes_on_the_untouched_run()
    {
        // [SCENARIO] #916: every read of V5 is a page of 1,000 streams but the last, which has the rest; one after the other
        // the pages are the rebuilt streams in stream order, each once. The control for the tests below.
        var reads = fixture.Reads;
        var compared = Compared();

        Assert.All(reads.SkipLast(1), r => Assert.Equal(Page, r.Count));
        Assert.InRange(reads[^1].Count, 1, Page);
        Assert.Equal(compared.Order(StringComparer.Ordinal), compared);
        Assert.Equal(compared.Count, compared.Distinct(StringComparer.Ordinal).Count());
        var v5 = V5(fixture.Run.Report.Verification);
        Assert.True(v5.Passed && v5.Findings.Count == 0, "V5 on the untouched run: " + string.Join("; ", v5.Findings));
    }

    [Theory]
    [InlineData(PagePlace.MiddleOfTheFirstPage)]
    [InlineData(PagePlace.FirstOfAll)]
    [InlineData(PagePlace.LastOfTheFirstPage)]
    [InlineData(PagePlace.FirstOfTheSecondPage)]
    [InlineData(PagePlace.LastOfAll)]
    public async Task A_stream_stored_one_version_up_is_V5s_one_finding_wherever_it_lies_in_a_page(PagePlace place)
    {
        // [SCENARIO] #916: one stream differs from the replay, in the middle of a page or at a page's edge; V5's verdict is
        // the one the comparison one stream at a time gives: that stream, in its words.
        var row = await RowAsync(Compared()[Index(place)]);

        var v5 = V5(await VerifyDamagedAsync((row, OtherVersion)));

        Assert.False(v5.Passed, $"V5 passed although {row.Stream} ({place}) is stored one version up.");
        Assert.Equal([row.OneVersionUp], v5.Findings);
    }

    [Fact]
    public async Task Across_a_page_edge_the_earlier_stream_is_reported()
    {
        // [SCENARIO] #916: the last stream of the first page and the first of the second both differ; V5 reports the first.
        var compared = Compared();
        var last = await RowAsync(compared[Page - 1]);
        var next = await RowAsync(compared[Page]);

        var v5 = V5(await VerifyDamagedAsync((last, OtherVersion), (next, OtherVersion)));

        Assert.Equal([last.OneVersionUp], v5.Findings);
    }

    [Fact]
    public async Task A_stream_that_cannot_be_read_later_in_the_page_or_in_the_next_does_not_hide_a_difference_at_the_edge()
    {
        // [SCENARIO] #916: a page that holds a stream that cannot be read is compared one stream at a time. A difference at the
        // first stream of that page, before it, is reported, and so is one at the last stream of the page before; V5 does
        // not throw.
        var compared = Compared();
        var entries = await NeverInvoicedAsync(compared);
        var edge = Enumerable.Range(1, (compared.Count - 1) / Page).Select(p => p * Page)
            .FirstOrDefault(e => entries.Any(i => i > e && i < e + Page), -1);
        Assert.True(edge > 0, $"No page after the first holds a time entry never invoiced after its first stream; never-invoiced entries are at {string.Join(", ", entries)}.");
        var unreadable = await RowAsync(compared[entries.First(i => i > edge && i < edge + Page)]);
        var first = await RowAsync(compared[edge]);
        var before = await RowAsync(compared[edge - 1]);
        DemoVerifyReport? atTheFirst = null;
        DemoVerifyReport? atTheLastBefore = null;

        var thrownAtTheFirst = await Record.ExceptionAsync(async () => atTheFirst = await VerifyDamagedAsync((first, OtherVersion), (unreadable, Unreadable)));
        var thrownAtTheLastBefore = await Record.ExceptionAsync(async () => atTheLastBefore = await VerifyDamagedAsync((before, OtherVersion), (unreadable, Unreadable)));

        Assert.True(thrownAtTheFirst is null, $"verify threw instead of reporting {first.Stream}, which differs, before {unreadable.Stream} in the same page, which cannot be read: {thrownAtTheFirst}");
        Assert.Equal([first.OneVersionUp], V5(atTheFirst).Findings);
        Assert.True(thrownAtTheLastBefore is null, $"verify threw instead of reporting {before.Stream}, which differs, before {unreadable.Stream} in the next page, which cannot be read: {thrownAtTheLastBefore}");
        Assert.Equal([before.OneVersionUp], V5(atTheLastBefore).Findings);
    }

    [Fact]
    public async Task A_stream_that_cannot_be_read_before_a_page_edge_comes_first_as_one_by_one()
    {
        // [SCENARIO] #916: a stream that cannot be read in one page and a difference at the first stream of the next. One
        // stream at a time the comparison meets the unreadable stream first (it throws today; whether verify throws or
        // reports it is not specified, see VerifyStoredStateTests); V5 does the same and never reports the later
        // difference instead.
        var compared = Compared();
        var entries = await NeverInvoicedAsync(compared);
        var edge = Enumerable.Range(1, (compared.Count - 1) / Page).Select(p => p * Page)
            .FirstOrDefault(e => entries.Any(i => i >= e - Page && i < e), -1);
        Assert.True(edge > 0, $"No page before a page edge holds a time entry never invoiced; never-invoiced entries are at {string.Join(", ", entries)}.");
        var unreadable = await RowAsync(compared[entries.Last(i => i < edge)]);
        var next = await RowAsync(compared[edge]);
        DemoVerifyReport? report = null;

        var thrown = await Record.ExceptionAsync(async () => report = await VerifyDamagedAsync((unreadable, Unreadable), (next, OtherVersion)));

        if (thrown is null)
        {
            var v5 = V5(report);
            Assert.False(v5.Passed, $"V5 passed although {unreadable.Stream} cannot be read and {next.Stream} differs.");
            var finding = Assert.Single(v5.Findings);
            Assert.True(
                finding.Contains(unreadable.Stream, StringComparison.Ordinal) && !finding.Contains(next.Stream, StringComparison.Ordinal),
                $"V5 did not name {unreadable.Stream}, which cannot be read and comes before {next.Stream}, which differs: {finding}");
        }
    }
}
