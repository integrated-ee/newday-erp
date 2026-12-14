using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentEntryKindTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 "The entry says what kind it is" (#277, ADR 0044) on the PostgreSQL kernel (needs
/// Docker): Y73's entries read back with their kinds from the database, by the kernel that wrote them and by a fresh
/// kernel on the same database, as the in-memory kernel has them; and Y76/Y75 for a payment whose stored entry has no
/// kind (as committed before this change): explain still finds its facts by shape, and payment.reverse builds its
/// reversal from the event, with kind payments.payment. Each fixture is its own database and company.
/// </summary>
public sealed class PaymentEntryKindPostgresTests(PaymentsPostgres postgres) : IClassFixture<PaymentsPostgres>
{
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 12).Select(i => new Guid($"27700000-0000-4000-8000-{i:D12}"))];

    private static Command[] Company0() =>
    [
        NewCompany(Ids[0]),
        ApplyPack(Ids[1]),
        NewCustomer(commandId: Ids[2]),
    ];

    /// <summary>Runs the commands on a fresh PostgreSQL database and a fresh in-memory kernel; each must commit on both.</summary>
    private async Task<(string Db, PostgresKernel Pg, InMemoryKernel Memory)> BothAsync(params Command[] commands)
    {
        var db = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(db, AllModules(), null, Ct);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        foreach (var command in commands)
        {
            var onPg = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(onPg.Committed && onPg.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} on PostgreSQL: {Json(onPg.Errors)}");
            var inMemory = memory.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(inMemory.Committed && inMemory.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} in memory: {Json(inMemory.Errors)}");
        }

        return (db, pg, memory);
    }

    /// <summary>(command id, document no, kind, lines) of every stored entry, in journal order.</summary>
    private static (Guid CommandId, string? DocumentNo, string? Kind, string Lines)[] Stored(IEnumerable<(Guid CommandId, JournalEntry Entry)> entries) =>
        [.. entries.Select(e => (e.CommandId, e.Entry.DocumentNo, e.Entry.Kind, string.Join(";", e.Entry.Lines.Select(l => FormattableString.Invariant($"{l.Account} {l.Amount.Amount} {l.Party}")))))];

    private static async Task<(Guid CommandId, string? DocumentNo, string? Kind, string Lines)[]> ReadBackAsync(string db, PostgresKernel pg, InMemoryKernel memory)
    {
        var byWriter = Stored((await pg.ReadJournalAsync(Ct)).Select(e => (e.CommandId, e.Entry)));
        await using var fresh = await PostgresKernel.CreateAsync(db, AllModules(), null, Ct);
        var byFresh = Stored((await fresh.ReadJournalAsync(Ct)).Select(e => (e.CommandId, e.Entry)));
        var inMemory = Stored(memory.Journal.Select(e => (e.CommandId, e.Entry)));

        Assert.Equal(inMemory, byWriter);
        Assert.Equal(inMemory, byFresh);
        return byWriter;
    }

    [Fact]
    public async Task Y73_Y50s_payment_and_exchange_entries_read_back_from_postgres_with_their_kinds()
    {
        // [SCENARIO] Y73 (PostgreSQL and the in-memory kernel): Y50 committed. payments.payment on the payment entry PR-1,
        // payments.exchange-difference on its exchange entry; SI-1's entry has no kind; the kinds read back exactly.
        var receive = Receive(124.00m, postingDate: Nov20, currency: Usd, commandId: Ids[8], applications: [Apply("SI-1")]);
        var (db, pg, memory) = await BothAsync([.. Company0(), new CreateCurrency(Ids[3], Usd, "US dollar", 2), new SetExchangeRate(Ids[4], Usd, Nov1, 0.92m), new SetExchangeRate(Ids[5], Usd, Nov20, 0.95m), new Sales.PostSalesInvoice(Ids[6], CustomerC, Nov5, [Line(1m, 100.00m)], Currency: Usd), receive]);
        await using var _ = pg;

        var stored = await ReadBackAsync(db, pg, memory);

        Assert.Null(Assert.Single(stored, e => e.DocumentNo == "SI-1").Kind);
        var pr1 = stored.Where(e => e.CommandId == receive.CommandId).ToArray();
        Assert.Equal(2, pr1.Length);
        Assert.Equal(PaymentKind, Assert.Single(pr1, e => e.Lines.Contains("1200 -117.80", StringComparison.Ordinal)).Kind);
        Assert.Equal(ExchangeKind, Assert.Single(pr1, e => e.Lines.Contains("1200 3.72", StringComparison.Ordinal)).Kind);
    }

    [Fact]
    public async Task Y73_WO2s_write_off_entry_reads_back_from_postgres_as_a_write_off()
    {
        // [SCENARIO] Y73: WO2 committed in its own company: payments.write-off on the write-off entry.
        var writeOff = WriteOff("SI-1", Nov12, commandId: Ids[9]);
        var (db, pg, memory) = await BothAsync([.. Company0(), WriteOffSetup() with { CommandId = Ids[3] }, V1Invoice(commandId: Ids[6]), Receive(433.98m, commandId: Ids[8], applications: [Apply("SI-1")]), writeOff]);
        await using var _ = pg;

        var stored = await ReadBackAsync(db, pg, memory);

        Assert.Equal(WriteOffKind, Assert.Single(stored, e => e.CommandId == writeOff.CommandId).Kind);
        Assert.Equal(PaymentKind, Assert.Single(stored, e => e.CommandId == Ids[8]).Kind);
    }

    [Fact]
    public async Task Y73_Y47s_reversing_entry_reads_back_from_postgres_as_a_payment()
    {
        // [SCENARIO] Y73: Y10's PR-1 reversed (Y47) in its own company: payments.payment on the reversing entry.
        var reverse = new ReversePayment(Ids[9], "PR-1", Nov11);
        var (db, pg, memory) = await BothAsync([.. Company0(), V1Invoice(commandId: Ids[6]), Receive(434.00m, commandId: Ids[8]), reverse]);
        await using var _ = pg;

        var stored = await ReadBackAsync(db, pg, memory);

        Assert.Equal(PaymentKind, Assert.Single(stored, e => e.CommandId == reverse.CommandId).Kind);
        Assert.Equal(PaymentKind, Assert.Single(stored, e => e.CommandId == Ids[8]).Kind);
        Assert.Null(Assert.Single(stored, e => e.DocumentNo == "SI-1").Kind);
    }

    [Fact]
    public async Task Y76_a_payment_whose_stored_entry_has_no_kind_is_explained_by_its_shape_and_reversed_with_kind_payments_payment()
    {
        // [SCENARIO] Y76: "payment.reverse builds its entry from the event and reads no stored entry, so a payment whose
        // entry has no kind (Y75) is reversed with kind payments.payment." PR-1's stored entry is set back to kind NULL (as
        // committed before this change; triggers off, as the YE94 tamper does). Explain still gives it E9's facts by
        // shape (Y75); its reversal has kind payments.payment and each line cites PR-1 (E11).
        var (db, pg, _) = await BothAsync([.. Company0(), Receive(434.00m, commandId: Ids[8])]);
        await using var __ = pg;
        await using (var connection = new NpgsqlConnection(db))
        {
            await connection.OpenAsync(Ct);
            await using var tamper = new NpgsqlCommand("""
                SET session_replication_role = replica;
                UPDATE journal_entry SET kind = NULL WHERE document_no = 'PR-1';
                SET session_replication_role = origin;
                """, connection);
            await tamper.ExecuteNonQueryAsync(Ct);
        }

        await using var kernel = await PostgresKernel.CreateAsync(db, AllModules(), null, Ct);
        var old = Assert.Single(await kernel.ReadJournalAsync(Ct), e => e.CommandId == Ids[8]);
        Assert.Null(old.Entry.Kind);
        var explainer = new ExplainService(kernel.Catalog, kernel);
        var oldExplained = Assert.Single((await explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(old.EntryId)), Ct))!.Entries);
        Assert.All(oldExplained.Lines, l => Assert.Contains(l.Facts, f => f.Code == PaymentLineFacts.No && f.Value == "PR-1"));

        var reverse = new ReversePayment(Ids[9], "PR-1", Nov11);
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(reverse), Ct);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Equal(PaymentKind, Assert.Single(result.JournalEntries).Kind);
        var reversal = Assert.Single(await kernel.ReadJournalAsync(Ct), e => e.CommandId == reverse.CommandId);
        Assert.Equal(PaymentKind, reversal.Entry.Kind);
        var explained = Assert.Single((await explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(reversal.EntryId)), Ct))!.Entries);
        Assert.Equal(PaymentKind, explained.Kind);
        Assert.All(explained.Lines, l =>
        {
            Assert.Equal([Family.Reversal], Families(l.Facts));
            Assert.Equal("PR-1", Assert.Single(l.Facts, f => f.Code == PostingLineFacts.ReversalOf).Value);
        });
    }
}
