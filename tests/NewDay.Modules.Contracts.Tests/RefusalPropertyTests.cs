using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;
using static NewDay.Modules.Contracts.Tests.RefusalData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// The invariants spec contracts §9.6 adds (#304), over random contracts and refusals (CsCheck, in memory): the
/// pre-check property; gapless numbers whichever contracts are listed; a run bills no listed contract and records each
/// listed contract with a due period once; with the same list the billed contracts come out as if the listed ones were
/// not due; simulate equals execute for the composed command, refusals and warnings included.
/// </summary>
public sealed class RefusalPropertyTests
{
    /// <summary>How a generated contract fares at the pre-check.</summary>
    public enum Kind
    {
        /// <summary>For C in EUR: passes.</summary>
        Ok,

        /// <summary>For E, blocked: <c>customer.blocked</c>.</summary>
        Blocked,

        /// <summary>For C in USD without a rate: <c>currency.no-rate</c>.</summary>
        NoRate,
    }

    private static readonly DateOnly[] Starts = [D(2026, 1, 1), Sep(1), Oct(1), Nov(1)];

    /// <summary>The due periods of a monthly in-advance contract from <paramref name="start"/> on <paramref name="date"/>.</summary>
    private static int DueMonths(DateOnly start, DateOnly date) =>
        Enumerable.Range(0, 24).Count(k => ContractPeriods.Due(ContractPeriods.Period(start, BillingInterval.Monthly, k), BillingTiming.InAdvance) <= date);

    /// <summary>True when the contract has a due period never invoiced on <paramref name="date"/> (no end date, no bill-from).</summary>
    private static bool HasDue(InMemoryKernel kernel, string code, DateOnly date)
    {
        var contract = Contract(kernel, code);
        if (contract is null)
        {
            return false;
        }

        var invoiced = (Billing(kernel, code)?.Periods ?? []).Select(p => p.PeriodStart).ToHashSet();
        return Enumerable.Range(0, 24)
            .Select(k => ContractPeriods.Period(contract.StartDate, contract.Interval, k))
            .TakeWhile(p => ContractPeriods.Due(p, contract.Timing) <= date)
            .Any(p => !invoiced.Contains(p.Start));
    }

    /// <summary>How many due periods were never invoiced on <paramref name="date"/>.</summary>
    private static int DueCount(InMemoryKernel kernel, string code, DateOnly date)
    {
        var contract = Contract(kernel, code)!;
        var invoiced = (Billing(kernel, code)?.Periods ?? []).Select(p => p.PeriodStart).ToHashSet();
        return Enumerable.Range(0, 24)
            .Select(k => ContractPeriods.Period(contract.StartDate, contract.Interval, k))
            .TakeWhile(p => ContractPeriods.Due(p, contract.Timing) <= date)
            .Count(p => !invoiced.Contains(p.Start));
    }

    [Fact]
    public void The_pre_check_never_refuses_the_occurrence_for_a_contract_except_systemically_and_accounts_for_every_contract()
    {
        // Invariant "the pre-check property": random contracts with random refusals, no state change between prepare and
        // commit. Up to 14 contracts from 1 Jan, 1 Sep, 1 Oct or 1 Nov: sometimes more than 50 periods are due.
        var contractGen = Gen.Select(Gen.Enum<Kind>(), Gen.OneOf(Starts));
        Gen.Int[1, 14].SelectMany(n => contractGen.Array[n]).Sample(
            contracts =>
            {
                var codes = contracts.Select((_, i) => Code2("CT-", i + 1)).ToArray();
                Command[] givens =
                [
                    new CreateCurrency(Id(), Usd, "US dollar", 2),
                    .. contracts.Select((c, i) => (Command)(c.Item1 switch
                    {
                        Kind.Blocked => ContractFor(codes[i], CustomerE, c.Item2),
                        Kind.NoRate => ContractFor(codes[i], CustomerC, c.Item2, currency: Usd),
                        _ => ContractFor(codes[i], CustomerC, c.Item2),
                    })),
                    Block(CustomerE),
                ];
                var kit = RefusalKit.Start(givens);

                var report = kit.TickAsync(Nov(1)).GetAwaiter().GetResult();

                var bad = codes.Where((_, i) => contracts[i].Item1 != Kind.Ok).ToHashSet(StringComparer.Ordinal);
                var firstCodes = contracts.Select(c => c.Item1).Distinct().ToArray();
                var systemic = codes.Length >= 10 && bad.Count == codes.Length && firstCodes.Length == 1;
                var simulated = kit.Spy.SimulatedCodes().OfType<string>().ToHashSet(StringComparer.Ordinal);
                if (systemic)
                {
                    Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
                    var error = Assert.Single(report.Errors);
                    Assert.Equal(firstCodes[0] == Kind.Blocked ? SalesErrors.CustomerBlocked : FinanceErrors.CurrencyNoRate, error.Code);
                    AssertGapless(kit.Kernel, 0);
                    Assert.Empty(Refusals(kit.Kernel));
                    return;
                }

                Assert.True(report.Outcome == ScheduleRunOutcome.Succeeded, $"A contract-level refusal refused the occurrence: {Json(report.Errors)}");
                var run = kit.RunOf(Nov(1));
                var listed = (run.Refused ?? []).Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
                var billed = Invoiced(kit.Kernel).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);

                // Every contract billed or listed was simulated by the input; exactly the bad ones are listed.
                var unsimulated = billed.Union(listed).Where(c => !simulated.Contains(c)).ToArray();
                Assert.True(unsimulated.Length == 0, "Billed or listed without a simulation: " + string.Join(", ", unsimulated));
                Assert.Equal(bad.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
                Assert.Empty(billed.Intersect(listed));

                // Every due period of a contract not listed is billed or counts in remaining.
                var due = codes.Where(c => !listed.Contains(c)).Sum(c => DueMonths(Contract(kit.Kernel, c)!.StartDate, Nov(1)));
                var invoiced = Invoiced(kit.Kernel).Length;
                Assert.Equal(Math.Min(due, ContractsModule.MaxPeriodsPerRun), invoiced);
                if (invoiced > 0 || listed.Count > 0)
                {
                    JsonEqual(new ContractBillingRunCompleted(Nov(1), null, invoiced, due - invoiced, listed.Count == 0 ? null : listed.Count), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));
                }

                Assert.Equal(listed.Order(StringComparer.Ordinal), Refusals(kit.Kernel).Select(r => r.Code).Order(StringComparer.Ordinal));
                AssertGapless(kit.Kernel, invoiced);
            },
            iter: 25,
            threads: 1);
    }

    [Fact]
    public void A_run_bills_no_listed_contract_records_each_listed_one_with_a_due_period_once_and_numbers_stay_gapless()
    {
        // Invariants "a run bills no period of a contract in refused, and records exactly one contract.billing-refused for
        // each listed contract that has a due period" and "invoice numbers stay gapless whichever contracts are listed".
        // Each run is simulated, then executed: they must agree (events, numbers, warnings).
        string[] codes = ["CT-A", "CT-B", "CT-C", "CT-D"];
        var contractsGen = Gen.OneOf(Starts.Skip(1).Append(Dec(1)).ToArray()).Array[codes.Length];
        var runGen = Gen.Select(Gen.Int[0, 121].Select(d => Sep(1).AddDays(d)), Gen.Bool.Array[codes.Length + 1]);
        Gen.Select(contractsGen, runGen.Array[1, 4]).Sample(
            (starts, runs) =>
            {
                var kernel = NewKernel([.. codes.Select((c, i) => (Command)ContractFor(c, i % 2 == 0 ? CustomerC : CustomerD, starts[i]))]);
                foreach (var (date, picks) in runs)
                {
                    // The last pick lists a code that is no contract: ignored (decision 2).
                    var listed = codes.Append("CT-X").Where((_, i) => picks[i]).ToArray();
                    var dueListed = listed.Where(c => HasDue(kernel, c, date)).ToHashSet(StringComparer.Ordinal);
                    var expectedBilled = codes.Where(c => !listed.Contains(c)).Sum(c => DueCount(kernel, c, date));
                    var numbersBefore = LastInvoiceNo(kernel);
                    var command = SchedulerRun(date, listed.Length == 0 ? null : [.. listed.Select(c => Refusal(c, CustomerBlocked))]);

                    var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

                    Assert.True(result.Committed, Json(result.Errors));
                    Assert.Equal(Describe(simulated), Describe(result));
                    Assert.Equal(Json(simulated.Warnings), Json(result.Warnings));
                    Assert.DoesNotContain(EventsOf<ContractPeriodInvoiced>(result), e => listed.Contains(e.Code));
                    Assert.Equal(dueListed.Order(StringComparer.Ordinal), EventsOf<ContractBillingRefused>(result).Select(e => e.Code).Order(StringComparer.Ordinal));
                    Assert.Equal(dueListed.Order(StringComparer.Ordinal), result.Warnings.Where(w => w.Code == ContractErrors.PeriodNotBilled).Select(w => w.Args!["contract"]).Order(StringComparer.Ordinal));
                    Assert.Equal(expectedBilled, EventsOf<ContractPeriodInvoiced>(result).Length);
                    if (expectedBilled > 0 || dueListed.Count > 0)
                    {
                        JsonEqual(new ContractBillingRunCompleted(date, null, expectedBilled, 0, dueListed.Count == 0 ? null : dueListed.Count), Assert.Single(EventsOf<ContractBillingRunCompleted>(result)));
                    }
                    else
                    {
                        Assert.Empty(result.Events);
                    }

                    AssertGapless(kernel, numbersBefore + expectedBilled);
                }

                ReplayAssert.RebuildsIdenticalState(kernel);
                LedgerAssert.Balanced(kernel);
            },
            iter: 40,
            threads: 1);
    }

    [Fact]
    public void With_the_same_list_the_billed_contracts_come_out_as_if_the_listed_ones_were_not_due()
    {
        // Invariant: with the same refused, the billed contracts' events, lines and numbers are the same as for a run in
        // which the refused contracts are not due (here: do not exist), as long as everything due fits under the cap.
        string[] codes = ["CT-A", "CT-B", "CT-C", "CT-D", "CT-E", "CT-F"];
        Gen.Select(Gen.OneOf(Sep(1), Oct(1), Nov(1)).Array[codes.Length], Gen.Bool.Array[codes.Length], Gen.Int[0, 60].Select(d => Nov(1).AddDays(d))).Sample(
            (starts, picks, date) =>
            {
                var listed = codes.Where((_, i) => picks[i]).ToHashSet(StringComparer.Ordinal);
                Command Create(int i) => ContractFor(codes[i], i % 2 == 0 ? CustomerC : CustomerD, starts[i], unitPrice: 10m + i);
                var full = NewKernel([.. codes.Select((_, i) => Create(i))]);
                var reduced = NewKernel([.. codes.Select((_, i) => i).Where(i => !listed.Contains(codes[i])).Select(Create)]);

                var a = full.Execute(TestContexts.Default, CommandPlan.Of(SchedulerRun(date, listed.Count == 0 ? null : [.. listed.Select(c => Refusal(c, CustomerBlocked))])));
                var b = reduced.Execute(TestContexts.Default, CommandPlan.Of(SchedulerRun(date, null)));

                Assert.True(a.Committed && b.Committed, Json(a.Errors) + Json(b.Errors));
                Assert.Equal(b.Numbers.Select(n => n.Value), a.Numbers.Select(n => n.Value));
                Assert.Equal(Json(EventsOf<ContractPeriodInvoiced>(b)), Json(EventsOf<ContractPeriodInvoiced>(a)));
                static object Shown(SalesInvoicePosted i) => new { i.No, i.CustomerId, i.PostingDate, i.VatDate, i.Net, i.Tax, i.Total, i.Reference, Lines = i.Lines.Select(l => new { l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxAmount }) };
                Assert.Equal(Json(EventsOf<SalesInvoicePosted>(b).Select(Shown)), Json(EventsOf<SalesInvoicePosted>(a).Select(Shown)));
                Assert.Equal(
                    Json(b.JournalEntries.Select(e => new { e.DocumentNo, Lines = AccountsAndAmounts(e) })),
                    Json(a.JournalEntries.Select(e => new { e.DocumentNo, Lines = AccountsAndAmounts(e) })));
            },
            iter: 30,
            threads: 1);
    }
}
