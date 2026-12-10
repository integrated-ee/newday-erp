using System.Text.Json.Nodes;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PartyLedgerModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Audit #191 on PostgreSQL: the audit table's guards, and parity with the in-memory kernel for entry
/// queries and explain, so explanations do not depend on which kernel a tenant runs on.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class HistoryParityTests(PostgresServer server)
{
    private const string RestrictViolation = "23001";

    private static Guid Id() => Guid.NewGuid();

    private static FixedTime Time => new(HistoryScenarios.Clock);

    private static async Task ExecAsync(NpgsqlDataSource dataSource, string sql)
    {
        await using var command = dataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(NpgsqlDataSource dataSource)
    {
        await using var command = dataSource.CreateCommand("SELECT count(*) FROM audit_record");
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Removes every "sequence" member: sequences differ between kernels by design.</summary>
    private static string WithoutSequences(object? value)
    {
        var node = JsonNode.Parse(Canon.Json(value));
        Strip(node);
        return node?.ToJsonString() ?? "null";

        static void Strip(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    obj.Remove("sequence");
                    foreach (var (_, child) in obj)
                    {
                        Strip(child);
                    }

                    break;
                case JsonArray array:
                    foreach (var child in array)
                    {
                        Strip(child);
                    }

                    break;
            }
        }
    }

    // ---- 2. the audit table ----------------------------------------------------------------------

    [Fact]
    public async Task Audit_records_cannot_be_updated_deleted_truncated_or_inserted_twice_for_one_command()
    {
        // [SCENARIO] #191: an audit trail that can be edited proves nothing. The table refuses UPDATE,
        // DELETE and TRUNCATE with 23001 like the other append-only tables, and a second record for the
        // same command id fails (one record per command, enforced by the database).
        var connectionString = await server.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct))
        {
            await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m));
        }

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var rows = await CountAsync(dataSource);
        Assert.Equal(2, rows);

        var columns = new List<string>();
        await using (var query = dataSource.CreateCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = ANY (current_schemas(false)) AND table_name = 'audit_record' " +
            "AND is_identity = 'NO' AND is_generated = 'NEVER' AND coalesce(column_default, '') NOT LIKE 'nextval%' ORDER BY ordinal_position"))
        await using (var reader = await query.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                columns.Add('"' + reader.GetString(0) + '"');
            }
        }

        Assert.NotEmpty(columns);
        var last = columns[^1];
        string[] refused =
        [
            $"UPDATE audit_record SET {last} = {last}",
            "DELETE FROM audit_record",
            "TRUNCATE audit_record CASCADE",
        ];
        foreach (var sql in refused)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(dataSource, sql));
            Assert.True(error.SqlState == RestrictViolation, $"'{sql}' must fail with 23001, but failed with {error.SqlState}: {error.MessageText}");
        }

        var list = string.Join(", ", columns);
        await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(dataSource, $"INSERT INTO audit_record ({list}) SELECT {list} FROM audit_record LIMIT 1"));
        Assert.Equal(rows, await CountAsync(dataSource));
    }

    // ---- 4. entry query parity -------------------------------------------------------------------

    [Fact]
    public async Task The_same_postings_give_the_same_totals_and_entries_on_both_kernels()
    {
        // [SCENARIO] #191 parity: every query of the entry-query scenario gives the same totals and the
        // same entries (ignoring sequences, which on PostgreSQL are journal entry ids) on both kernels.
        await using var memory = await new InMemoryKernelFactory(Time).StartAsync(new PartyLedgerModule());
        await using var postgres = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = Time }).StartAsync(new PartyLedgerModule());
        var other = OtherCompany();
        Guid[] ids = [Id(), Id(), Id(), Id(), Id()];
        await HistoryScenarios.PostSalesAsync(memory, other, ids);
        await HistoryScenarios.PostSalesAsync(postgres, other, ids);

        async Task<(EntryTotals Totals, string Entries, string FirstPage)> AskAsync(IKernelUnderTest kernel, int index, CompanyId company)
        {
            var s3 = (await kernel.PostedEntriesAsync()).Single(p => p.Entry.DocumentNo == "S3").Sequence;
            var query = HistoryScenarios.Queries(s3)[index];
            var totals = await kernel.History.SummarizeEntriesAsync(Ctx.Tenant, company, query, Ct);
            var entries = await kernel.History.FindEntriesAsync(Ctx.Tenant, company, query, 100, null, Ct);
            var page = await kernel.History.FindEntriesAsync(Ctx.Tenant, company, query, 2, null, Ct);
            return (totals, WithoutSequences(entries), WithoutSequences(page));
        }

        foreach (var company in new[] { Ctx.Company, other.Company })
        {
            for (var i = 0; i < HistoryScenarios.Queries(0).Count; i++)
            {
                var inMemory = await AskAsync(memory, i, company);
                var onPostgres = await AskAsync(postgres, i, company);
                Assert.True(inMemory.Totals == onPostgres.Totals, $"Query {i}: totals {inMemory.Totals} in memory but {onPostgres.Totals} on PostgreSQL.");
                Assert.Equal(inMemory.Entries, onPostgres.Entries);
                Assert.Equal(inMemory.FirstPage, onPostgres.FirstPage);
            }
        }
    }

    // ---- 5/6. explain ----------------------------------------------------------------------------

    [Fact]
    public async Task Explaining_a_customers_receivables_balance_gives_the_same_explanation_on_both_kernels()
    {
        // [SCENARIO] #191 smoke test: ExplainService runs over any IKernelHistory, so on PostgreSQL it
        // must explain customer C's receivables (130 from S1 and S3, the other company's S4 and the
        // ledger X lines left out) exactly as on the in-memory kernel, actor, time and events included.
        await using var memory = await new InMemoryKernelFactory(Time).StartAsync(new PartyLedgerModule());
        await using var postgres = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = Time }).StartAsync(new PartyLedgerModule());
        var other = OtherCompany();
        Guid[] ids = [Id(), Id(), Id(), Id(), Id()];
        await HistoryScenarios.PostSalesAsync(memory, other, ids);
        await HistoryScenarios.PostSalesAsync(postgres, other, ids);
        var request = new ExplainRequest(new BalanceTarget("1200", Customer("C")), IncludeFreeText: true);

        var inMemory = await new ExplainService(memory.Catalog, memory.History).ExplainAsync(Ctx, request, Ct);
        var onPostgres = await new ExplainService(postgres.Catalog, postgres.History).ExplainAsync(Ctx, request, Ct);

        Assert.NotNull(onPostgres);
        Assert.Equal(130m, onPostgres.Amount);
        Assert.Equal(2, onPostgres.EntryCount);
        Assert.Equal(WithoutSequences(inMemory), WithoutSequences(onPostgres));
    }

    // ---- chart of accounts reads (ADR 0013) -------------------------------------------------------

    /// <summary>
    /// The account scenario: 1200 has two lines in E1, one in E2 (plus a ledger X line that never counts) and one in E3,
    /// posted in 2027 (after any as-of date asked); E4 does not touch 1200; another company posts to 1200 too.
    /// </summary>
    private static async Task PostAccountLinesAsync(IKernelUnderTest kernel, CommandContext other)
    {
        await kernel.GivenAsync(
            new NameLedgerAccount(Id(), "1200", "Receivables"),
            new PostLedgerLines(Id(), "E1", new DateOnly(2026, 11, 1), [new("1200", 10m), new("1200", 5m), new("3000", -15m)]),
            new PostLedgerLines(Id(), "E2", new DateOnly(2026, 11, 2), [new("1200", 7m), new("3000", -7m), new("1200", 999m, "X"), new("9999", -999m, "X")]),
            new NameLedgerAccount(Id(), "1200", "Trade receivables"),
            new PostLedgerLines(Id(), "E3", new DateOnly(2027, 6, 1), [new("1200", 3m), new("3000", -3m)]),
            new PostLedgerLines(Id(), "E4", new DateOnly(2026, 11, 3), [new("3000", 1m), new("1000", -1m)]));
        await kernel.GivenAsync(other, new PostLedgerLines(Id(), "O1", new DateOnly(2026, 11, 1), [new("1200", 100m), new("3000", -100m)]));
    }

    [Fact]
    public async Task Account_balances_are_the_same_grouped_sums_on_both_kernels_primary_ledger_as_of_a_date_and_per_company()
    {
        await using var memory = await new InMemoryKernelFactory(Time).StartAsync(new LedgerLinesModule());
        await using var postgres = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = Time }).StartAsync(new LedgerLinesModule());
        var other = OtherCompany();
        await PostAccountLinesAsync(memory, other);
        await PostAccountLinesAsync(postgres, other);
        string[] accounts = ["1200", "3000", "1000", "9999", "5555"];

        foreach (var kernel in new[] { memory, postgres })
        {
            var all = await kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, accounts, null, Ct);
            var asOf = await kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, accounts, new DateOnly(2026, 12, 31), Ct);
            var otherCompany = await kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, other.Company, accounts, null, Ct);

            Assert.Equal([("1000", -1m), ("1200", 25m), ("3000", -24m)], all.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value)).ToArray());
            Assert.Equal([("1000", -1m), ("1200", 22m), ("3000", -21m)], asOf.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value)).ToArray());
            Assert.Equal([("1200", 100m), ("3000", -100m)], otherCompany.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value)).ToArray());
            Assert.Empty(await kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [], null, Ct));
        }
    }

    [Fact]
    public async Task Newest_first_entries_and_account_lines_page_the_same_on_both_kernels_including_a_cursor_inside_an_entry()
    {
        await using var memory = await new InMemoryKernelFactory(Time).StartAsync(new LedgerLinesModule());
        await using var postgres = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = Time }).StartAsync(new LedgerLinesModule());
        await PostAccountLinesAsync(memory, OtherCompany());
        await PostAccountLinesAsync(postgres, OtherCompany());
        var query = new EntryQuery(Account: "1200");

        foreach (var kernel in new[] { memory, postgres })
        {
            var history = kernel.History;
            var first = await history.FindEntriesNewestFirstAsync(Ctx.Tenant, Ctx.Company, query, 1, null, Ct);
            var next = await history.FindEntriesNewestFirstAsync(Ctx.Tenant, Ctx.Company, query, 2, first[^1].Sequence, Ct);
            var rest = await history.FindEntriesNewestFirstAsync(Ctx.Tenant, Ctx.Company, query, 2, next[^1].Sequence, Ct);
            Assert.Equal(["E3"], first.Select(e => e.Entry.DocumentNo).ToArray());
            Assert.Equal(["E2", "E1"], next.Select(e => e.Entry.DocumentNo).ToArray());
            Assert.Empty(rest);
            Assert.True(first[0].Sequence > next[0].Sequence && next[0].Sequence > next[1].Sequence);

            var explain = new ExplainService(kernel.Catalog, history);
            var page1 = await explain.AccountLinesAsync(Ctx, "1200", 2, null, Ct);
            var page2 = await explain.AccountLinesAsync(Ctx, "1200", 2, new AccountLineCursor(page1[^1].Sequence, page1[^1].Index), Ct);
            var e1 = page2[0];
            var midEntry = await explain.AccountLinesAsync(Ctx, "1200", 2, new AccountLineCursor(e1.Sequence, e1.Index), Ct);
            Assert.Equal([("E3", 0, 3m), ("E2", 0, 7m)], page1.Select(l => (l.DocumentNo, l.Index, l.Amount)).ToArray());
            Assert.Equal([("E1", 0, 10m), ("E1", 1, 5m)], page2.Select(l => (l.DocumentNo, l.Index, l.Amount)).ToArray());
            Assert.Equal([("E1", 1, 5m)], midEntry.Select(l => (l.DocumentNo, l.Index, l.Amount)).ToArray());
            Assert.Equal(new DateOnly(2027, 6, 1), page1[0].PostingDate);
        }
    }

    [Fact]
    public async Task Explained_lines_name_accounts_as_of_posting_the_same_on_both_kernels_from_one_batched_stream_read()
    {
        await using var memory = await new InMemoryKernelFactory(Time).StartAsync(new LedgerLinesModule());
        await using var postgres = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = Time }).StartAsync(new LedgerLinesModule());
        await PostAccountLinesAsync(memory, OtherCompany());
        await PostAccountLinesAsync(postgres, OtherCompany());
        StreamId[] streams = [LedgerLinesModule.AccountStream(Ctx.Company, "1200"), LedgerLinesModule.AccountStream(Ctx.Company, "3000")];

        foreach (var kernel in new[] { memory, postgres })
        {
            var batch = await kernel.History.ReadStreamsAsync(Ctx.Tenant, streams, Ct);
            Assert.Equal(["Receivables", "Trade receivables"], batch.Select(e => ((LedgerAccountNamed)e.Event).Name).ToArray());
            Assert.True(batch[0].Position < batch[1].Position);

            var explained = await new ExplainService(kernel.Catalog, kernel.History).ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget("1200")), Ct);
            Assert.NotNull(explained);
            Assert.Equal(
                [("E1", "Receivables"), ("E1", "Receivables"), ("E2", "Receivables"), ("E3", "Trade receivables")],
                explained.Entries.SelectMany(e => e.Lines.Select(l => (e.DocumentNo, l.AccountName))).ToArray());
        }
    }
}
