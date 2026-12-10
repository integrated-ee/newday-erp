using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// docs/specs/bank-web.md on the PostgreSQL kernel (needs Docker): posting to accounts and reversing give the same events,
/// journal and numbers as in memory; an entry is cleared at most once when a posting races a payment or another posting
/// (the loser is rerun on the new state and refused); and no list index row of the bank holds a counterparty (BW55).
/// </summary>
public sealed class BankPostToAccountPostgresTests(BankPostgres postgres) : IClassFixture<BankPostgres>
{
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 40).Select(i => new Guid($"9b7e0000-0000-4000-8000-{i + 100:D12}"))];

    /// <summary>Company, pack, LHV, C, V, SI-1, SI-2, PM-1, S1, S9; then the postings of the scenarios and a reversal.</summary>
    private static Command[] Script(bool withPostings)
    {
        Command[] seed =
        [
            new Finance.CreateCompany(Ids[0], Company.Value, CompanyName, "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
            new Finance.ApplyCountryPack(Ids[1], Localization.EE.EstonianLocalizationModule.PackCode),
            new CreateBankAccount(Ids[2], Lhv, LhvName, LhvIban, BankGl, null, LhvBic),
            new Sales.CreateCustomer(Ids[3], CustomerC, CustomerName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            new Purchasing.CreateVendor(Ids[4], VendorV, VendorName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            new Sales.PostSalesInvoice(Ids[5], CustomerC, Nov5, [Line(3m, 100.00m), Line(1m, 50.00m, "Travel")]),
            new Sales.PostSalesInvoice(Ids[6], CustomerC, Nov5, [Line(1m, 100.00m)]),
            new Payments.RecordMadePayment(Ids[7], VendorV, Nov20, BankGl, 1000.00m),
            S1(Ids[8]),
            S9() with { CommandId = Ids[9] },
        ];
        if (!withPostings)
        {
            return seed;
        }

        return
        [
            .. seed,
            new PostBankEntryToAccount(Ids[10], E4, [To(FinancialCosts)]),
            new PostBankEntryToAccount(Ids[11], EM1, [To(OperatingExpenses, null, "Lõuna kliendiga", Standard)]),
            new PostBankEntryToAccount(Ids[12], EM2, [To(EmployeePayables, -1350.00m, "Palk november"), To(OperatingExpenses, -150.00m, "Kulude hüvitis")]),
            new PostBankEntryToAccount(Ids[13], EM5, [To(OperatingExpenses, null, null, ReverseCharge)]),
            new ReverseBankEntryPosting(Ids[14], EM1, Dec1),
            new PostBankEntryToAccount(Ids[15], EM1, [To(OperatingExpenses)]),
            new RejectBankEntryProposal(Ids[16], E2, "not this one"),
        ];
    }

    private static async Task<string> PlayAsync(IKernel kernel, Command[] script)
    {
        var outcomes = new List<object>();
        foreach (var command in script)
        {
            var result = await kernel.ExecuteAsync(P, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{command.GetType().Name}: {Json(result.Errors)}");
            outcomes.Add(new { events = result.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray(), result.JournalEntries, result.Numbers });
        }

        return Json(outcomes);
    }

    [Fact]
    public async Task Postings_reversals_and_rejections_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory, Script(withPostings: true));
        var onPostgres = await PlayAsync(pg, Script(withPostings: true));

        Assert.Equal(inMemory, onPostgres);
        Assert.Contains("bank.entry-posted-to-account", inMemory, StringComparison.Ordinal);
        foreach (var entry in new[] { E2, E4, EM1, EM2, EM5 })
        {
            var row = await pg.GetStateAsync(Tenant, BankStreams.Entry(Company, entry), Ct);
            Assert.Equal(Json(memory.State<BankEntryState>(BankStreams.Entry(Company, entry))), Json(row?.State));
        }

        Assert.Equal(5L, await pg.LastSequenceAsync(Company, BankNumberSeries.Posting, Ct));
    }

    private async Task<PostgresKernel> SeededAsync(FixedClock clock)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        await PlayAsync(pg, Script(withPostings: false));
        return pg;
    }

    private static async Task<ExecutionResult[]> RaceAsync(PostgresKernel kernel, Command first, Command second)
    {
        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer(Command command) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return kernel.ExecuteAsync(P, CommandPlan.Of(command), Ct);
            },
            Ct);
        return await Task.WhenAll(Racer(first), Racer(second));
    }

    [Fact]
    public async Task A_posting_racing_a_payment_for_the_same_entry_clears_it_once()
    {
        // [INVARIANT] bank-web "An entry is cleared at most once", under concurrency.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var pg = await SeededAsync(clock);
        var payment = new Payments.RecordReceivedPayment(Id(), CustomerC, Nov10, BankGl, 434.00m, Reference: "13", BankEntryId: E1);
        var posting = Post(E1, To(FinancialIncome));

        var results = await RaceAsync(pg, payment, posting);

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == BankErrors.EntryNotOpen);
        var state = (BankEntryState?)(await pg.GetStateAsync(Tenant, BankStreams.Entry(Company, E1), Ct))?.State;
        Assert.NotNull(state);
        Assert.True(state.PaymentNo is null ^ state.PostingNo is null, "Exactly one of the payment and the posting cleared the entry.");
    }

    [Fact]
    public async Task Two_postings_racing_for_the_same_entry_post_it_once_and_draw_one_number()
    {
        // [INVARIANT] bank-web "An entry is cleared at most once"; a refused command draws no number.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var pg = await SeededAsync(clock);

        var results = await RaceAsync(pg, Post(E4, To(FinancialCosts)), Post(E4, To(OperatingExpenses)));

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == BankErrors.EntryNotOpen);
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, BankNumberSeries.Posting, Ct));
    }

    [Fact]
    public async Task BW55_no_list_index_row_of_the_bank_holds_a_counterparty_name_or_iban()
    {
        // [SCENARIO] BW55 on PostgreSQL: the list_index_entry rows of the bank's categories.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var database = await postgres.CreateDatabaseAsync();
        await using (var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock }, Ct))
        {
            await PlayAsync(pg, Script(withPostings: true));
        }

        var keys = new List<string>();
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("SELECT partition, sort_key FROM list_index_entry WHERE category LIKE 'bank.%'", connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                keys.Add(reader.GetString(0));
                keys.Add(reader.GetString(1));
            }
        }

        Assert.True(keys.Count >= 2 * 9, $"The bank's entries are listed (9 entries, got {keys.Count / 2} index rows).");
        foreach (var text in new[] { EmployeeName, "Bolt Food", "Antares Cloud Inc", CustomerName, VendorName, EmployeeIban, PayerIban, IbanA })
        {
            var upper = text.ToUpperInvariant();
            for (var i = 0; i + 4 <= upper.Length; i++)
            {
                var piece = upper.Substring(i, 4);
                if (piece.Any(char.IsLetter))
                {
                    Assert.DoesNotContain(keys, k => k.Contains(piece, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }
}
