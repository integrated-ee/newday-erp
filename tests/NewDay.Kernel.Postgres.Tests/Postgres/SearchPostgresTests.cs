using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/global-search.md (#122) section 5, what only a database can show: the search indexes are built and rebuilt
/// from the stored states when the kernel starts (GS53, GS54), and commits at once do not conflict (GS55).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SearchPostgresTests(PostgresServer server)
{
    private const string PartIndex = "search.toy-part";

    private static readonly string[] Searches = ["puit", "p-1", "p-10", "uks", "mari", "100"];

    private static SearchPartInput Part(string code, string name, string? owner = null) => new(Guid.NewGuid(), code, name, owner);

    private static readonly SaveSearchParts Givens =
        new(Guid.NewGuid(), [Part("P-1", "Puit plank", "Mari Maasikas"), Part("P-10", "Tamme uks"), Part("P-100", "Puit plank")]);

    /// <summary>Version 2's card: the name is the title and the code is no term any more.</summary>
    private static SearchCard? SecondCard(StreamId stream, SearchPart part) => new(part.Name, part.Code, [new(part.Name, SearchTermKind.Name)]);

    private static Task<PostgresKernel> OpenAsync(string database, IModule module) => PostgresKernel.CreateAsync(database, [module], cancellationToken: Ct);

    private static async Task<object?> ScalarAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task CommitAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
    }

    private static async Task<string[]> AnswersAsync(SearchBooks books)
    {
        var answers = new List<string>();
        foreach (var q in Searches)
        {
            answers.Add($"{q} -> {await books.FindAsync(q)}");
        }

        return [.. answers];
    }

    private static Task<string[]> InMemoryAnswersAsync(IModule module, params Command[] commands)
    {
        var memory = new InMemoryKernel(module);
        foreach (var command in commands)
        {
            Assert.True(memory.Execute(Ctx, CommandPlan.Of(command)).Committed);
        }

        return AnswersAsync(SearchBooks.Of(memory));
    }

    [Fact]
    public async Task GS53_a_source_at_another_version_is_rebuilt_from_the_stored_states_before_the_first_read()
    {
        // [SCENARIO] GS53: built with version 1 of the card, started with version 2 (another card): p-1, a code, finds
        // nothing any more and the title is the name; the definition version is LayoutVersion x 1000 + version.
        var database = await server.CreateDatabaseAsync();
        await using (var first = await OpenAsync(database, new SearchToyModule()))
        {
            await CommitAsync(first, Givens);
            Assert.Equal("toy-part: P-1 (exact), P-10 (prefix), P-100 (prefix)", await SearchBooks.Of(first).FindAsync("p-1"));
            Assert.Equal(1001, await ScalarAsync(database, $"SELECT version FROM list_index WHERE name = '{PartIndex}'"));
        }

        var changed = new SearchToyModule(version: 2, card: SecondCard);
        await using var second = await OpenAsync(database, changed);

        Assert.Equal("", await SearchBooks.Of(second).FindAsync("p-1"));
        Assert.Equal("toy-part: Tamme uks (word)", await SearchBooks.Of(second).FindAsync("uks"));
        Assert.Equal(await InMemoryAnswersAsync(changed, Givens), await AnswersAsync(SearchBooks.Of(second)));
        Assert.Equal(1002, await ScalarAsync(database, $"SELECT version FROM list_index WHERE name = '{PartIndex}'"));
    }

    [Fact]
    public async Task GS53_an_index_written_with_another_layout_version_is_rebuilt()
    {
        // [SCENARIO] GS53: LayoutVersion is a constant, so the database is made to look like one written by layout 2: its
        // recorded version is 2001 and its entries have other keys. The start rebuilds it by the installed layout.
        var database = await server.CreateDatabaseAsync();
        string[] before;
        await using (var first = await OpenAsync(database, new SearchToyModule()))
        {
            await CommitAsync(first, Givens);
            before = await AnswersAsync(SearchBooks.Of(first));
        }

        await ScalarAsync(database, $"UPDATE list_index SET version = 2001 WHERE name = '{PartIndex}'; UPDATE list_index_entry SET sort_key = 'ZZ' || sort_key WHERE index_name = '{PartIndex}'");
        await using var again = await OpenAsync(database, new SearchToyModule());

        Assert.Equal(before, await AnswersAsync(SearchBooks.Of(again)));
        Assert.Contains("toy-part: P-1 (exact)", before[1], StringComparison.Ordinal);
        Assert.Equal(0L, await ScalarAsync(database, $"SELECT count(*) FROM list_index_entry WHERE index_name = '{PartIndex}' AND sort_key LIKE 'ZZ%'"));
        Assert.Equal(1001, await ScalarAsync(database, $"SELECT version FROM list_index WHERE name = '{PartIndex}'"));
    }

    [Fact]
    public async Task GS54_a_database_of_a_version_before_search_is_indexed_when_the_kernel_starts()
    {
        // [SCENARIO] GS54 on the toy parts: saved while no source existed; the first search after the upgrade finds all.
        var database = await server.CreateDatabaseAsync();
        await using (var before = await OpenAsync(database, new SearchToyModule(withSearch: false)))
        {
            await CommitAsync(before, Givens);
            Assert.Equal(0L, await ScalarAsync(database, "SELECT count(*) FROM list_index_entry WHERE index_name LIKE 'search.%'"));
        }

        await using var after = await OpenAsync(database, new SearchToyModule());

        Assert.Equal(await InMemoryAnswersAsync(new SearchToyModule(), Givens), await AnswersAsync(SearchBooks.Of(after)));
        Assert.Equal("toy-part: P-1 (prefix)", await SearchBooks.Of(after).FindAsync("mari"));
    }

    /// <summary>Every line the kernel logs: level, message, structured values and exception.</summary>
    private sealed class CapturedLog : ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Text)> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(' ', pairs.Select(p => $"{p.Key}={p.Value}")) : "";
            Lines.Enqueue((logLevel, $"{formatter(state, exception)} {values} {exception}"));
        }
    }

    [Fact]
    public async Task GS57_a_state_with_a_faulty_card_is_left_out_at_the_start_logged_without_its_text_and_the_start_goes_on()
    {
        // [SCENARIO] GS57, second half. The parts are saved while there is no search; the new version's source returns the
        // owner's name as a personal term and does not declare it. P-1 has an owner, P-10 and P-100 have none.
        var database = await server.CreateDatabaseAsync();
        await using (var before = await OpenAsync(database, new SearchToyModule(withSearch: false)))
        {
            await CommitAsync(before, Givens);
        }

        var log = new CapturedLog();
        await using var after = await PostgresKernel.CreateAsync(
            database, [new SearchToyModule(personalTerms: false)], new PostgresKernelOptions { Logger = log }, Ct);
        var books = SearchBooks.Of(after);

        Assert.Equal("toy-part: P-10 (prefix), P-100 (prefix)", await books.FindAsync("p-1"));
        Assert.Empty(await books.EntriesOfAsync(SearchToyModule.PartEntity, SearchToyModule.Part(Ctx.Company, "P-1")));
        Assert.NotNull(await after.StateAsync<SearchPart>(SearchToyModule.Part(Ctx.Company, "P-1"), Ct));

        var (_, error) = Assert.Single(log.Lines, l => l.Level >= LogLevel.Error);
        Assert.Contains(PartIndex, error, StringComparison.Ordinal);
        Assert.Contains(SearchToyModule.Part(Ctx.Company, "P-1").ToString(), error, StringComparison.Ordinal);
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("maasikas", StringComparison.OrdinalIgnoreCase) || l.Text.Contains("mari", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GS55_two_commits_at_once_with_the_same_keys_are_both_found()
    {
        // [SCENARIO] GS55 on the toy parts: the same name and owner, so both write the same keys at the same time.
        await using var kernel = await OpenAsync(await server.CreateDatabaseAsync(), new SearchToyModule());

        await Task.WhenAll(Enumerable.Range(1, 8).Select(n =>
            CommitAsync(kernel, new SaveSearchParts(Guid.NewGuid(), [Part($"P-{n}", "Puit plank", "Mari Maasikas")]))));

        Assert.Equal(
            "toy-part: " + string.Join(", ", Enumerable.Range(1, 8).Select(n => $"P-{n} (prefix)")),
            await SearchBooks.Of(kernel).FindAsync("puit", limit: 20));
        Assert.Equal(8, Assert.Single((await SearchBooks.Of(kernel).SearchAsync("maas", limit: 20)).Groups).Hits.Count);
    }
}
