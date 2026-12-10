using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;
using static NewDay.Modules.Purchasing.Tests.StandaloneCreditMemoData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md invariants on PostgreSQL (#405, Testcontainers, needs Docker): a vendor's credit
/// memo number is unique per vendor under real concurrency, across standalone credit memos and credit memos of
/// invoices, and PC numbers stay gapless; SCM5 posts the same on PostgreSQL as in memory.
/// </summary>
public sealed class StandaloneCreditMemoPostgresTests(PurchasePostgres postgres) : IClassFixture<PurchasePostgres>
{
    [Fact]
    public async Task Concurrent_credit_memos_with_one_vendor_number_commit_once_and_PC_stays_gapless()
    {
        // [INVARIANT] Six writers post V's "DUP-CN" at once (four standalone, two crediting PI-1 and PI-2) next to four
        // standalone credit memos with their own numbers: exactly one DUP-CN commits, the others are refused as
        // duplicates, and the committed credit memos are PC-1 … PC-5 without gaps.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewVendor(), P21Invoice(), P21Invoice(vendorInvoiceNo: "A-1002") })
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        Command[] commands =
        [
            Standalone(VendorV, "DUP-CN", Nov20, Line(1m, 10.00m)),
            Standalone(VendorV, "dup-cn ", Nov20, Line(1m, 11.00m)),
            Standalone(VendorV, "DUP-CN", Nov21, Line(1m, 12.00m)),
            Standalone(VendorV, " DUP-CN", Nov21, Line(1m, 13.00m)),
            CreditMemo("PI-1", Nov20, "DUP-CN"),
            CreditMemo("PI-2", Nov20, "Dup-Cn"),
            Standalone(VendorV, "U-1", Nov20, Line(1m, 1.00m)),
            Standalone(VendorV, "U-2", Nov20, Line(1m, 2.00m)),
            Standalone(VendorV, "U-3", Nov20, Line(1m, 3.00m)),
            Standalone(VendorV, "U-4", Nov20, Line(1m, 4.00m)),
        ];

        var results = await Task.WhenAll(commands.Select(c => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct), Ct)));

        var committed = results.Where(r => r.Committed).ToArray();
        Assert.Equal(5, committed.Length);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == PurchaseErrors.CreditMemoDuplicateVendorCreditMemo));
        Assert.Equal(
            Enumerable.Range(1, 5).Select(n => FormattableString.Invariant($"PC-{n}")).ToArray(),
            committed.Select(r => Assert.Single(r.Numbers)).OrderBy(n => n.Sequence).Select(n => n.Value).ToArray());
        Assert.Single(committed, r => Assert.Single(r.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>()).VendorCreditMemoNo!.Trim().Equals("DUP-CN", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(5L, await pg.LastSequenceAsync(TestContexts.Default.Company, PurchaseNumberSeries.CreditMemo, Ct));
    }

    [Fact]
    public async Task The_US_vendors_credit_note_and_its_reversal_post_the_same_on_PostgreSQL_as_in_memory()
    {
        // [INVARIANT] SCM5 and SCM21 on both kernels: same events, same lines.
        Command[] givens = [NewCompany(), ApplyPack(), NewVendorA(), CreateUsd(), UsdRate(Nov1, UsdRate0865)];
        var post = Scm5(new Guid("9a1e0000-0000-4000-8000-000000000405"));
        var reverse = Reverse("PC-1", Nov30, new Guid("9a1e0000-0000-4000-8000-000000000406"));
        var memory = NewKernel(null, givens[2..]);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in givens)
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        var outcomes = new List<decimal[]>();
        foreach (var command in new Command[] { post, reverse })
        {
            var inMemory = memory.Execute(TestContexts.Default, CommandPlan.Of(command));
            var onPostgres = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(inMemory.Committed && onPostgres.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit on both: {Json(inMemory.Errors)} / {Json(onPostgres.Errors)}");
            Assert.Equal(Json(inMemory.Events.Select(e => e.Event)), Json(onPostgres.Events.Select(e => e.Event)));
            Assert.Equal(
                Json(inMemory.JournalEntries.SelectMany(e => e.Lines).Select(l => (l.Account, l.Amount.Amount, l.SourceAmount?.Amount))),
                Json(onPostgres.JournalEntries.SelectMany(e => e.Lines).Select(l => (l.Account, l.Amount.Amount, l.SourceAmount?.Amount))));
            outcomes.Add([.. onPostgres.JournalEntries.SelectMany(e => e.Lines).Select(l => l.Amount.Amount)]);
        }

        Assert.Equal(new[] { 187.01m, -187.01m, -44.88m, 44.88m }, outcomes[0]);
        Assert.Equal(new[] { -187.01m, 187.01m, 44.88m, -44.88m }, outcomes[1]);
    }
}
