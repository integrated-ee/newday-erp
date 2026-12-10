using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class PurchasePostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The slice's purchase scenarios (P5, P11, P12, P21, P27, P31, P42, P47–P50) run with identical inputs on the
/// PostgreSQL kernel and the in-memory kernel: the records, events, journal lines, numbers, explain facts and history
/// must be the same, so what the module tests prove in memory holds in production. And the vendor invoice number is
/// unique per vendor under real concurrency. Needs Docker.
/// </summary>
public sealed class PurchaseKernelParityTests(PurchasePostgres postgres) : IClassFixture<PurchasePostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    // Fixed command ids, so both kernels get exactly the same commands.
    private static readonly Guid CompanyCmd = new("9a1e0000-0000-4000-8000-000000000001");
    private static readonly Guid PackCmd = new("9a1e0000-0000-4000-8000-000000000002");
    private static readonly Guid VendorCmd = new("9a1e0000-0000-4000-8000-000000000003");
    private static readonly Guid ConfirmCmd = new("9a1e0000-0000-4000-8000-000000000004");
    private static readonly Guid PhoneCmd = new("9a1e0000-0000-4000-8000-00000000000c");
    private static readonly Guid CallbackCmd = new("9a1e0000-0000-4000-8000-00000000000d");
    private static readonly Guid VendorWCmd = new("9a1e0000-0000-4000-8000-000000000005");
    private static readonly Guid UsdCmd = new("9a1e0000-0000-4000-8000-000000000006");
    private static readonly Guid RateCmd = new("9a1e0000-0000-4000-8000-000000000007");
    private static readonly Guid InvoiceCmd = new("9a1e0000-0000-4000-8000-000000000008");
    private static readonly Guid ReverseChargeCmd = new("9a1e0000-0000-4000-8000-000000000009");
    private static readonly Guid CreditCmd = new("9a1e0000-0000-4000-8000-00000000000a");
    private static readonly Guid UsdInvoiceCmd = new("9a1e0000-0000-4000-8000-00000000000b");

    private sealed record Outcome(string Steps, IReadOnlyList<string> Numbers, IReadOnlyList<(string Account, decimal Amount)[]> Entries, string Balance, string Documents, string History);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Vendors_purchase_invoices_credit_memos_and_explain_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory, memory, memory.Catalog);
        var onPostgres = await PlayAsync(pg, pg, pg.Catalog);

        foreach (var outcome in new[] { inMemory, onPostgres })
        {
            Assert.Equal(new[] { "PI-1", "PI-2", "PC-1", "PI-3" }, outcome.Numbers);
            Assert.Equal(new[] { (EstonianAccounts.Payables, -421.60m), (EstonianAccounts.Purchases, 300.00m), (OtherExpenses, 40.00m), (EstonianAccounts.VatDeductible, 81.60m) }, outcome.Entries[0]);
            Assert.Equal(new[] { (EstonianAccounts.Payables, -200.00m), (OtherExpenses, 200.00m), (EstonianAccounts.VatDeductible, 48.00m), (EstonianAccounts.ReverseChargeVatPayable, -48.00m) }, outcome.Entries[1]);
            Assert.Equal(new[] { (EstonianAccounts.Payables, 421.60m), (EstonianAccounts.Purchases, -300.00m), (OtherExpenses, -40.00m), (EstonianAccounts.VatDeductible, -81.60m) }, outcome.Entries[2]);
            Assert.Equal(new[] { (EstonianAccounts.Payables, -114.08m), (EstonianAccounts.Purchases, 92.00m), (EstonianAccounts.VatDeductible, 22.08m) }, outcome.Entries[3]);
            // Explain must have produced facts, or the parity below would hold for two empty explanations.
            Assert.Contains("\"reverse-charge\"", outcome.Documents, StringComparison.Ordinal);
            Assert.Contains("\"340.00\"", outcome.Documents, StringComparison.Ordinal);
            Assert.Contains("\"100.00 USD\"", outcome.Documents, StringComparison.Ordinal);
            Assert.Contains("purchase.post-credit-memo", outcome.Balance, StringComparison.Ordinal);
            Assert.Contains("vendor.confirm-bank-account-change", outcome.History, StringComparison.Ordinal);
        }

        Assert.Equal(inMemory.Steps, onPostgres.Steps);
        Assert.Equal(inMemory.Balance, onPostgres.Balance);
        Assert.Equal(inMemory.Documents, onPostgres.Documents);
        Assert.Equal(inMemory.History, onPostgres.History);
    }

    [Fact]
    public async Task Concurrent_postings_of_one_vendor_invoice_number_commit_once_and_the_numbers_stay_gapless()
    {
        // [SCENARIO] P25 under concurrency: five writers post vendor V's "DUP-1" at the same time as five unique numbers.
        // Exactly one "DUP-1" commits, the other four are refused as duplicates (never two payables for one invoice),
        // and the six committed invoices are PI-1 to PI-6 without gaps.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewVendor() })
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var numbers = Enumerable.Range(0, 10).Select(i => i % 2 == 0 ? "DUP-1" : FormattableString.Invariant($"U-{i}")).ToArray();
        var results = await Task.WhenAll(numbers.Select(no => Task.Run(
            () => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(P21Invoice(vendorInvoiceNo: no)), Ct),
            Ct)));

        var committed = results.Where(r => r.Committed).ToArray();
        Assert.Equal(6, committed.Length);
        var refused = results.Where(r => !r.Committed).ToArray();
        Assert.Equal(4, refused.Length);
        Assert.All(refused, r => Assert.Contains(r.Errors, e => e.Code == PurchaseErrors.InvoiceDuplicateVendorInvoice));
        Assert.Equal(
            Enumerable.Range(1, 6).Select(n => FormattableString.Invariant($"PI-{n}")).ToArray(),
            committed.Select(r => Assert.Single(r.Numbers)).OrderBy(n => n.Sequence).Select(n => n.Value).ToArray());
        Assert.Single(committed, r => Assert.Single(r.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).VendorInvoiceNo == "DUP-1");
        Assert.Equal(6L, await pg.LastSequenceAsync(TestContexts.Default.Company, PurchaseNumberSeries.Invoice, Ct));
    }

    private sealed class InjectedFailure(string message) : Exception(message);

    [Fact]
    public async Task Purchase_documents_retried_after_a_rollback_or_a_lost_reply_are_posted_once_without_gaps()
    {
        // [INVARIANT] Gapless and unique numbers under retries, on PostgreSQL. The first attempt of A-1001 fails just
        // before COMMIT (rolled back): its retry is a first commit as PI-1, not a duplicate vendor invoice. A-1002 and
        // the credit memo commit but the reply is lost: the caller retries the same command (in a new plan) and gets the
        // stored PI-2 and PC-1. Result: PI-1, PI-2, PC-1 once each, in the journal and the series.
        var invoice1 = P21Invoice();
        var invoice2 = P21Invoice(vendorInvoiceNo: "A-1002");
        var credit = CreditMemo("PI-1", new DateOnly(2026, 11, 20), "KR-5");
        var rolledBack = new HashSet<Guid>();
        var lostReply = new HashSet<Guid>();
        var hooks = new KernelTestHooks
        {
            BeforeCommit = (plan, attempt, ct) =>
                plan.PlanId == invoice1.CommandId && rolledBack.Add(plan.PlanId)
                    ? throw new InjectedFailure("Injected failure before COMMIT.")
                    : Task.CompletedTask,
            AfterCommit = (plan, ct) =>
                (plan.PlanId == invoice2.CommandId || plan.PlanId == credit.CommandId) && lostReply.Add(plan.PlanId)
                    ? throw new InjectedFailure("Injected lost reply after COMMIT.")
                    : Task.CompletedTask,
        };
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewVendor() })
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        async Task<ExecutionResult> UntilAnsweredAsync(Command command)
        {
            try
            {
                return await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            }
            catch (InjectedFailure)
            {
                // The caller does not know whether it committed; it retries the same command.
                return await pg.ExecuteAsync(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [command]), Ct);
            }
        }

        var first = await UntilAnsweredAsync(invoice1);
        var second = await UntilAnsweredAsync(invoice2);
        var memo = await UntilAnsweredAsync(credit);

        foreach (var (result, number, duplicate) in new[] { (first, "PI-1", false), (second, "PI-2", true), (memo, "PC-1", true) })
        {
            Assert.True(result.Committed && result.Succeeded, $"{number} must commit, but got {Json(result.Errors)}");
            Assert.Equal(duplicate, result.Duplicate);
            Assert.Equal(number, Assert.Single(result.Numbers).Value);
        }

        Assert.Single(rolledBack);
        Assert.Equal(2, lostReply.Count);
        var journal = await pg.ReadJournalAsync(Ct);
        Assert.Equal(["PI-1", "PI-2", "PC-1"], journal.Select(e => e.Entry.DocumentNo).ToArray());
        Assert.Equal(2L, await pg.LastSequenceAsync(TestContexts.Default.Company, PurchaseNumberSeries.Invoice, Ct));
        Assert.Equal(1L, await pg.LastSequenceAsync(TestContexts.Default.Company, PurchaseNumberSeries.CreditMemo, Ct));
    }

    private static async Task<Outcome> PlayAsync(IKernel kernel, IKernelHistory history, ModuleCatalog catalog)
    {
        var steps = new List<object>();
        var numbers = new List<string>();
        var entries = new List<(string, decimal)[]>();

        async Task<ExecutionResult> Exec(CommandContext context, Command command)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
            steps.Add(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
            return result;
        }

        async Task Post(CommandContext context, Command command)
        {
            var result = await Exec(context, command);
            numbers.Add(Assert.Single(result.Numbers).Value);
            entries.Add(AccountsAndAmounts(Assert.Single(result.JournalEntries)));
        }

        await Exec(TestContexts.Default, NewCompany(CompanyCmd));
        await Exec(TestContexts.Default, ApplyPack(PackCmd));
        // P5, P11. Run by a person since #32 (policy-engine decision 7 a): an agent creating a vendor with an IBAN waits for
        // approval. A person's create still leaves the bank account pending (P11); it is a clerk other than the default
        // user, who (like the agent before) must not be the requester when the callback phone goes on file (#194 item 79).
        await Exec(TestContexts.Default with { Actor = new Actor("vendor-clerk", ActorKind.Person) }, NewVendor(bankAccounts: [new VendorBankAccount(IbanA)], commandId: VendorCmd));
        // P12 with #215: the default user puts the callback phone on file and calls back; a third person confirms, both
        // signed in a minute before the kernels' fixed clock.
        var caller = TestContexts.Default with { SignedInAt = At.AddMinutes(-1) };
        var confirmer = caller with { Actor = new Actor("third-user", ActorKind.Person) };
        await Exec(caller, new SetVendorCallbackPhone(PhoneCmd, VendorV, FourEyes.PhoneAsTyped));
        await Exec(caller, FourEyes.Callback(1) with { CommandId = CallbackCmd });
        await Exec(confirmer, new ConfirmVendorBankAccountChange(ConfirmCmd, VendorV, 1)); // P12
        await Exec(TestContexts.Default, NewVendorW(VendorWCmd));
        await Exec(TestContexts.Default, CreateUsd(UsdCmd));
        await Exec(TestContexts.Default, UsdRate(new DateOnly(2026, 11, 1), 0.92m, RateCmd));
        await Post(TestContexts.AgentForUser, P21Invoice(InvoiceCmd)); // P21
        await Post(TestContexts.Default, P27Invoice(ReverseChargeCmd)); // P27
        await Post(TestContexts.Default, CreditMemo("PI-1", new DateOnly(2026, 11, 20), "KR-5", CreditCmd)); // P42
        await Post(TestContexts.Default, new PostPurchaseInvoice(UsdInvoiceCmd, VendorV, "US-1", Nov3, Nov5, [Line(1m, 100.00m)], Currency: Usd)); // P31

        var explainer = new ExplainService(catalog, history);
        var balance = await explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(EstonianAccounts.Payables, PurchaseStreams.Party(VendorV))), Ct);
        var documents = new List<object?>();
        foreach (var no in new[] { "PI-1", "PI-2", "PC-1", "PI-3" })
        {
            documents.Add(Project(await explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget(no)), Ct)));
        }

        var vendor = await explainer.GetHistoryAsync(TestContexts.Default, new HistoryRequest(PurchaseStreams.Vendor(Company, VendorV)), Ct);
        var changes = vendor.Changes.Select(c => new { c.FromVersion, c.ToVersion, c.CommandId, c.CommandName, c.Actor, c.OnBehalfOf, c.Events, c.Before, c.After, c.Fields }).ToArray();

        return new Outcome(Json(steps), numbers, entries, Json(Project(balance)), Json(documents), Json(new { vendor.Version, changes }));
    }

    /// <summary>An explanation without journal sequences and commit times, which differ between kernels by design.</summary>
    private static object? Project(Explanation? explanation) => explanation is null ? null : new
    {
        explanation.Amount,
        explanation.Currency,
        explanation.EntryCount,
        Entries = explanation.Entries.Select(e => new
        {
            e.PostingDate,
            e.DocumentNo,
            e.Description,
            e.Amount,
            Command = new { e.Command.CommandId, e.Command.CommandName, e.Command.Actor, e.Command.OnBehalfOf },
            Lines = e.Lines.Select(l => new
            {
                l.Index,
                l.Line,
                Facts = l.Facts.Select(f => new { f.Code, f.Value, Source = f.Source?.ToString() }).ToArray(),
            }).ToArray(),
        }).ToArray(),
    };
}
