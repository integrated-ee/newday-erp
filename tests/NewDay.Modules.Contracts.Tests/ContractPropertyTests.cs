using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// The invariants of spec contracts over random command sequences (CsCheck, in memory): every entry balances, replay
/// rebuilds identical state, every committed step has one audit record and simulate equals execute
/// (<see cref="KernelProperties.Check"/>); never billed twice; the billing ledger agrees with the posted invoices and
/// credit memos; the supply date is the period's end once it has ended and the VAT date min(billing date, period end); runs never re-bill a credited period; SI numbers stay gapless.
/// </summary>
public sealed class ContractPropertyTests
{
    private static readonly string[] Codes = ["CT-A", "CT-B"];

    private static readonly DateOnly[] Starts = [Sep(1), Oct(1), Nov(1), Sep(15)];

    private static readonly DateOnly[] PeriodStarts = [Sep(1), Oct(1), Nov(1), Dec(1), Sep(15), Oct(15), Nov(15)];

    private static readonly Gen<DateOnly> BillingDate = Gen.Int[0, 121].Select(d => Sep(1).AddDays(d));

    private static readonly Gen<ContractLine> LineGen =
        Gen.Select(Gen.Int[1, 5_000], Gen.Int[0, 100_000], Gen.OneOf<string?>(EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, null), (q, p, category) =>
            new ContractLine("Line", q / 100m, p / 100m, EstonianPostingGroups.Services, category));

    private static readonly Gen<Command> CreateGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Codes), Gen.OneOf(Starts), Gen.Enum<BillingInterval>(), Gen.Enum<BillingTiming>(), LineGen.Array[1, 3], Gen.Bool, Gen.OneOf<DateOnly?>(null, null, Oct(1), Nov(1)), (id, code, start, interval, timing, lines, toD, billFrom) =>
            (Command)new CreateContract(id, code, toD ? CustomerD : CustomerC, "Contract " + code, start, interval, timing, lines, BillFrom: billFrom));

    private static readonly Gen<Command> RunGen =
        Gen.Select(Gen.Guid, BillingDate, Gen.OneOf<string?>(null, null, "CT-A", "CT-B"), (id, date, code) => (Command)new RunContractBilling(id, date, code));

    private static readonly Gen<Command> BillPeriodGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Codes), Gen.OneOf(PeriodStarts), BillingDate, (id, code, start, date) => (Command)new BillContractPeriod(id, code, start, date));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 8], (id, n) => (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{n}"), Dec(31)));

    private static readonly Gen<Command> IndexGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Codes), Gen.OneOf(2.5m, -1m, 3.5m, 10m), Gen.OneOf(PeriodStarts), (id, code, percent, from) => (Command)new IndexContractPrices(id, code, percent, from));

    private static readonly Gen<Command> UpdateGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Codes), LineGen.Array[1, 3], (id, code, lines) => (Command)new UpdateContract(id, code, Lines: lines));

    private static InMemoryKernel NewContractKernel() => NewKernel();

    /// <summary>Asserts the contract invariants on a kernel.</summary>
    private static void Invariants(InMemoryKernel kernel)
    {
        var invoices = kernel.Log.Select(e => e.Event).OfType<SalesInvoicePosted>().ToDictionary(i => i.No, StringComparer.Ordinal);

        // Invoice numbers stay gapless: SI-1 … SI-n.
        Assert.Equal(
            Enumerable.Range(1, invoices.Count).Select(n => FormattableString.Invariant($"SI-{n}")).Order(StringComparer.Ordinal),
            invoices.Keys.Order(StringComparer.Ordinal));

        // #508 IL19e: contract billing never sets a person text on an invoice line.
        Assert.All(invoices.Values.SelectMany(i => i.Lines), l => Assert.Null(l.PersonText));

        var ledgerEntries = 0;
        foreach (var code in Codes)
        {
            var contract = Contract(kernel, code);
            var billing = Billing(kernel, code);
            if (billing is null)
            {
                continue;
            }

            Assert.NotNull(contract);
            ledgerEntries += billing.Periods.Count;
            foreach (var period in billing.Periods.GroupBy(p => p.PeriodStart))
            {
                // Never billed twice: at most one invoice without a credit memo per period.
                Assert.True(period.Count(p => p.CreditMemoNo is null) <= 1, $"{code} {period.Key} is invoiced twice: {Json(period.ToArray())}");
            }

            foreach (var entry in billing.Periods)
            {
                var invoice = invoices[entry.InvoiceNo];
                var state = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, entry.InvoiceNo))!;
                Assert.Equal(contract.CustomerId, invoice.CustomerId);
                Assert.Equal(invoice.Net, entry.Net);
                Assert.Equal(state.CreditMemoNo, entry.CreditMemoNo);

                // Tax point facts: the supply date is the period's end once the period has ended by the billing (posting)
                // date, else empty; with the EE pack the VAT date is min(billing date, period end).
                var billingDate = invoice.PostingDate;
                var step = kernel.Audit.Single(a => a.Command is PostSalesInvoice && a.Numbers.Any(n => n.Value == entry.InvoiceNo));
                Assert.Equal(entry.PeriodEnd <= billingDate ? entry.PeriodEnd : (DateOnly?)null, ((PostSalesInvoice)step.Command).SupplyDate);
                Assert.Equal(entry.PeriodEnd <= billingDate ? entry.PeriodEnd : billingDate, invoice.VatDate);

                // No period ending before the contract's bill-from is invoiced (bill-from is never moved here; read from the
                // committed command, so a handler that dropped it from the state cannot hide a violation).
                var billFrom = kernel.Audit.Select(x => x.Command).OfType<CreateContract>().Single(x => x.Code == code).BillFrom;
                Assert.False(billFrom is { } from && entry.PeriodEnd < from, $"{code} billed {entry.PeriodStart} before bill-from {billFrom}");
                Assert.Equal(billFrom, contract.BillFrom);

                // The period is one of the contract's periods.
                var k = Enumerable.Range(0, 40).First(i => ContractPeriods.Period(contract.StartDate, contract.Interval, i).Start >= entry.PeriodStart);
                Assert.Equal(new ContractPeriod(entry.PeriodStart, entry.PeriodEnd), ContractPeriods.Period(contract.StartDate, contract.Interval, k));
            }
        }

        // Every period-invoiced event is in a ledger and vice versa, and every posted invoice (all are contract invoices
        // here) has exactly one mark.
        Assert.Equal(ledgerEntries, kernel.Log.Count(e => e.Event is ContractPeriodInvoiced));
        Assert.Equal(invoices.Count, kernel.Log.Count(e => e.Event is ContractPeriodInvoiced));
        Assert.Equal(invoices.Keys.Order(StringComparer.Ordinal), kernel.Log.Select(e => e.Event).OfType<ContractPeriodInvoiced>().Select(e => e.InvoiceNo).Order(StringComparer.Ordinal));
    }

    /// <summary>Without <c>contract.bill-period</c>, a credited period is never invoiced again.</summary>
    private static void RunsNeverRebill(InMemoryKernel kernel)
    {
        Invariants(kernel);
        foreach (var code in Codes)
        {
            foreach (var period in (Billing(kernel, code)?.Periods ?? []).GroupBy(p => p.PeriodStart))
            {
                Assert.Single(period);
            }
        }
    }

    [Fact]
    public void Billing_keeps_every_contract_invariant_over_random_sequences() =>
        KernelProperties.Check(
            NewContractKernel,
            Gen.OneOf(CreateGen, CreateGen, RunGen, RunGen, RunGen, BillPeriodGen, CreditGen, CreditGen, IndexGen, UpdateGen),
            Invariants,
            iterations: 60,
            maxLength: 15);

    [Fact]
    public void Runs_never_bill_a_credited_period_again() =>
        KernelProperties.Check(
            NewContractKernel,
            Gen.OneOf(CreateGen, CreateGen, RunGen, RunGen, RunGen, CreditGen, CreditGen, IndexGen),
            RunsNeverRebill,
            iterations: 60,
            maxLength: 15);

    [Fact]
    public void A_run_on_a_date_after_another_never_bills_less_and_running_twice_changes_nothing()
    {
        // Idempotent runs: the second run on the same date finds nothing; a later date bills only newly due periods.
        Gen.Select(Gen.Enum<BillingInterval>(), Gen.Enum<BillingTiming>(), Gen.OneOf(Starts), BillingDate, BillingDate).Sample(
            (interval, timing, start, a, b) =>
            {
                var (first, second) = a <= b ? (a, b) : (b, a);
                var kernel = NewKernel(new CreateContract(Id(), "CT-A", CustomerC, "Contract", start, interval, timing, [Line("Seat", 1m, 10m)]));

                kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(first)));
                var afterFirst = LastInvoiceNo(kernel);
                var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(first)));
                Assert.Empty(again.Numbers);
                kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(second)));

                // Exactly the periods due by each date are billed.
                var expected = Enumerable.Range(0, 40)
                    .Select(i => ContractPeriods.Period(start, interval, i))
                    .Count(p => ContractPeriods.Due(p, timing) <= second);
                var expectedFirst = Enumerable.Range(0, 40)
                    .Select(i => ContractPeriods.Period(start, interval, i))
                    .Count(p => ContractPeriods.Due(p, timing) <= first);
                Assert.Equal(expectedFirst, afterFirst);
                Assert.Equal(expected, LastInvoiceNo(kernel));
            },
            iter: 40,
            threads: 1);
    }
}
