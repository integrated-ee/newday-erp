using NewDay.Kernel.Testing;
using Npgsql;

namespace NewDay.DemoData.Tests;

/// <summary>Where the damaged streams of a test lie in stream order.</summary>
public enum StreamPair
{
    /// <summary>The first and the last: V5 looks at them in different groups.</summary>
    FarApart,

    /// <summary>The first two of three close streams.</summary>
    CloseFirstTwo,

    /// <summary>The last two of the same three close streams.</summary>
    CloseLastTwo,
}

/// <summary>
/// The small run on <c>local</c> on a dev database of its own, which <see cref="VerifyStoredStateTests"/> damages and puts
/// back test by test. Needs Docker; skipped with <c>NEWDAY_SKIP_POSTGRES_TESTS=1</c>.
/// </summary>
public sealed class StoredStateRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private DevDatabase? _db;
    private TargetRun? _run;

    internal DevDatabase Db => _db ?? throw PostgresFixture.Unavailable();

    internal TargetRun Run => _run ?? throw PostgresFixture.Unavailable();

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        if (PostgresFixture.SkipRequested)
        {
            return;
        }

        _db = await DevDatabase.CreateAsync(_postgres);
        _run = await TargetRun.RunAsync(_db.SmallRun(), _db.Target(), Demo.Settings(), cancellationToken: CancellationToken.None);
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
/// #786: V5 on <c>local</c> (docs/specs/demo-data.md 7, "Replay is identical") compares the company's streams several at a
/// time and still reports the first problem in stream order (ordinal order of <c>{category}/{key}</c>), whichever read ends
/// first, also when a later stream cannot be read at all. The tests damage rows of the stream table directly, on their own
/// database: time and expense entries (<c>projects.entry</c>), whose streams follow each other in stream order. A stream that
/// is made unreadable is an entry no invoice ever billed: V8 simulates <c>project.post-wip</c>, which reads the entries of
/// invoices, and would throw on it after V5 has answered.
/// </summary>
public sealed class VerifyStoredStateTests(StoredStateRunFixture fixture) : IClassFixture<StoredStateRunFixture>
{
    private const string Category = "projects.entry";

    /// <summary>How many streams V5 reads at the same time (docs/system/components/DemoData.md).</summary>
    private const int AtATime = 8;

    /// <summary>How many streams V5 reads before it looks at the results (the same page).</summary>
    private const int Group = 64;

    /// <summary>A stored state that differs from the replayed one and still reads as an entry.</summary>
    private const string OtherState = "state = jsonb_set(state, '{description}', '\"Changed by the test\"')";

    /// <summary>A stored version that is not the number of the stream's events; the state is as replayed.</summary>
    private const string OtherVersion = "version = version + 1";

    /// <summary>A stored state that does not deserialize: an array where the entry's object is expected.</summary>
    private const string Unreadable = "state = '[]'::jsonb";

    private sealed record StoredRow(string Key, long Version, string State)
    {
        public string Stream => $"{Category}/{Key}";
    }

    /// <summary>The company's entry streams in stream order.</summary>
    private async Task<IReadOnlyList<StoredRow>> EntriesAsync()
    {
        var company = fixture.Run.AssertComplete().Company;
        var rows = (await fixture.Db.RowsAsync(
                "SELECT key, version, state::text FROM stream WHERE category = @c AND key LIKE @p AND jsonb_exists(state, 'description')",
                ("c", Category),
                ("p", $"{company:D}%")))
            .Select(r => new StoredRow((string)r[0]!, (long)r[1]!, (string)r[2]!))
            .OrderBy(r => r.Stream, StringComparer.Ordinal)
            .ToArray();
        Assert.True(rows.Length > Group, $"The small run must hold more than {Group} entry streams to damage two far apart; it has {rows.Length}.");
        return rows;
    }

    /// <summary>
    /// Two entries no invoice ever billed, the earlier first. The close pairs come from three such entries fewer than
    /// <see cref="AtATime"/> streams apart: at most one boundary between groups falls among them, so at least one of the two
    /// close pairs is read at the same time.
    /// </summary>
    private async Task<(StoredRow Earlier, StoredRow Later)> NeverInvoicedAsync(StreamPair pair)
    {
        var entries = await EntriesAsync();
        var company = fixture.Run.Company;
        var invoiced = (await fixture.Db.EventsAsync(company, "project.invoiced"))
            .SelectMany(e => e.Ids("entryIds"))
            .Select(id => $"{company:D}:{id:D}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(entries.Any(e => invoiced.Contains(e.Key)), "No entry stream matches an entry of a project.invoiced event, so the choice of entries never invoiced proves nothing.");
        var free = entries.Select((Row, Index) => (Row, Index)).Where(e => !invoiced.Contains(e.Row.Key)).ToArray();
        Assert.True(free.Length >= 3, $"Only {free.Length} of {entries.Count} entries were never invoiced; three are needed.");

        if (pair == StreamPair.FarApart)
        {
            Assert.True(free[^1].Index - free[0].Index >= Group, $"The first and last entries never invoiced are {free[^1].Index - free[0].Index} streams apart; {Group} are needed to be in different groups.");
            return (free[0].Row, free[^1].Row);
        }

        var first = Enumerable.Range(0, free.Length - 2).FirstOrDefault(i => free[i + 2].Index - free[i].Index < AtATime, -1);
        Assert.True(first >= 0, $"No three entries never invoiced lie fewer than {AtATime} streams apart.");
        return pair == StreamPair.CloseFirstTwo ? (free[first].Row, free[first + 1].Row) : (free[first + 1].Row, free[first + 2].Row);
    }

    /// <summary>Changes one row of the stream table with <paramref name="set"/> (a SET clause of this class).</summary>
    private async Task UpdateAsync(StoredRow row, string set, params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(fixture.Db.ConnectionString);
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand($"UPDATE stream SET {set} WHERE category = @category AND key = @key", connection);
        command.Parameters.AddWithValue("category", Category);
        command.Parameters.AddWithValue("key", row.Key);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        Assert.Equal(1, await command.ExecuteNonQueryAsync(CancellationToken.None));
    }

    /// <summary>Verifies with the rows damaged as given, then puts them back.</summary>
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

    private static DemoCheckResult V5(DemoVerifyReport report) => Assert.Single(report.Checks, c => c.Id == "V5");

    private static void AssertNamesTheEarlier(DemoCheckResult v5, StoredRow earlier, StoredRow later, string damage)
    {
        var findings = string.Join("\n", v5.Findings);
        Assert.False(v5.Passed, $"V5 passed although {damage}: {earlier.Stream} and {later.Stream}.");
        Assert.True(findings.Contains(earlier.Stream, StringComparison.Ordinal), $"V5 must name the earlier stream {earlier.Stream} ({damage}); the later one is {later.Stream}. It found:\n{findings}");
        Assert.False(findings.Contains(later.Stream, StringComparison.Ordinal), $"V5 reports the first problem in stream order, {earlier.Stream}, not {later.Stream} ({damage}). It found:\n{findings}");
    }

    [Fact]
    public async Task V5_passes_on_the_untouched_run()
    {
        // The control for the tests below: what V5 reports there comes from the damage alone.
        _ = await EntriesAsync();

        var v5 = V5(await VerifyDamagedAsync());

        Assert.True(v5.Passed && v5.Findings.Count == 0, "V5 on the untouched run: " + string.Join("; ", v5.Findings));
    }

    [Theory]
    [InlineData(OtherState, "their stored states differ from the replay")]
    [InlineData(OtherVersion, "their stored versions differ from the replay")]
    public async Task B2_two_streams_far_apart_differ_and_V5_names_the_earlier_one(string set, string damage)
    {
        // [SCENARIO] #786 B2: the first and the last entry stream differ from the replay, in the stored state or only in the
        // stored version.
        var entries = await EntriesAsync();

        var v5 = V5(await VerifyDamagedAsync((entries[0], set), (entries[^1], set)));

        AssertNamesTheEarlier(v5, entries[0], entries[^1], damage);
    }

    [Theory]
    [InlineData(StreamPair.FarApart)]
    [InlineData(StreamPair.CloseFirstTwo)]
    [InlineData(StreamPair.CloseLastTwo)]
    public async Task B2_a_later_stream_that_cannot_be_read_does_not_hide_the_earlier_streams_difference(StreamPair pair)
    {
        // [SCENARIO] #786 B2: the earlier stream's state differs and a later stream's state does not deserialize, far apart
        // and read at the same time. V5 reports the earlier stream's difference and does not throw.
        var (earlier, later) = await NeverInvoicedAsync(pair);
        DemoVerifyReport? report = null;

        var thrown = await Record.ExceptionAsync(async () => report = await VerifyDamagedAsync((earlier, OtherState), (later, Unreadable)));

        Assert.True(thrown is null, $"verify threw instead of reporting {earlier.Stream}, which differs, before {later.Stream}, which cannot be read: {thrown}");
        Assert.NotNull(report);
        AssertNamesTheEarlier(V5(report), earlier, later, "the earlier state differs and the later one cannot be read");
    }

    [Fact]
    public async Task B2_the_unreadable_stream_is_a_problem_of_its_own()
    {
        // The control for the test above: with only the later stream damaged, V5 does not pass (whether verify reports it or
        // throws is not specified), so that test does put an unreadable stream in V5's way.
        var (_, later) = await NeverInvoicedAsync(StreamPair.FarApart);
        DemoVerifyReport? report = null;

        var thrown = await Record.ExceptionAsync(async () => report = await VerifyDamagedAsync((later, Unreadable)));

        Assert.True(thrown is not null || (report is not null && !V5(report).Passed), $"V5 passed although the stored state of {later.Stream} is an empty array.");
    }
}
