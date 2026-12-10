using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Settlement;

/// <summary>
/// Spec slice-4/vat-settlement §4 and §5 (V30–V33, V40): the core posts any definition's result through a settlement
/// setup offered by the slot, names no country, refuses a return that does not declare its booked tax, and adds two
/// events and no command to the contract.
/// </summary>
public sealed class CoreSettlementTests
{
    private static InMemoryKernel TsetNovember(TaxSettlementSetup setup) =>
        NewKernel(TaxReturnTestData.Modules(new TestReturnModule(), new SettlementTestModule(true, (SettlementTestModule.Code, setup))), NovemberDocuments());

    [Fact]
    public void V30_a_test_definition_settles_through_the_slot_with_the_authority_line_last()
    {
        // [SCENARIO] V30: the same 287.40 as KMD from lines boxes (no rounding); the authority account 1300 sorts before
        // the tax accounts but its line comes last.
        var kernel = TsetNovember(SettlementTestModule.TsetSetup());

        var result = Run(kernel, File(SettlementTestModule.Code, November));

        var filed = Filed(result);
        Assert.Equal((897.00m, 609.60m, 287.40m, 0.00m), (Box(filed.Return, "OUT"), Box(filed.Return, "IN"), Box(filed.Return, "PAY"), Box(filed.Return, "REF")));
        var lines = NovemberLines(SettlementTestModule.Authority);
        Assert.Equal(
            Json(new TaxReturnSettled(SettlementTestModule.Code, November, 1, Nov(30), "TSET-2026-11-1", 287.40m, lines)),
            Json(Settled(result)));
        Assert.Equal(TaxReturnStreams.Period(Company, SettlementTestModule.Code, November), result.Events[^1].Stream);
        OneEntry(result, Nov(30), "TSET-2026-11-1", lines);
        Assert.Equal(-287.40m, Balance(kernel, SettlementTestModule.Authority));
    }

    [Fact]
    public void V31_a_return_without_a_settlement_setup_is_filed_and_nothing_is_posted()
    {
        // [SCENARIO] V31: the slice-3 test definition TEST keeps its behaviour.
        var kernel = NovemberKernel();

        var result = Run(kernel, File(Test, November));

        Assert.Equal(["vat.return-filed"], Names(result));
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public void V32_a_return_that_does_not_declare_its_booked_tax_is_refused()
    {
        // [SCENARIO] V32: TEST's PAYABLE − REFUND is −24.60 (it leaves out the self-assessed output tax) while the booked
        // tax nets to 287.40: 312.00 is far more than rounding. Nothing filed, nothing posted.
        var setup = new TaxSettlementSetup("1300", "4900", [new TaxReturnTerm("PAYABLE", 1m), new TaxReturnTerm("REFUND", -1m)]);
        var kernel = NewKernel(TaxReturnTestData.Modules(new TestReturnModule(), new SettlementTestModule(false, (Test, setup))), NovemberDocuments());
        var journal = kernel.Journal.Count;

        var refused = Try(kernel, File(Test, November));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((TaxReturnErrors.SettlementDifference, "declared-equals-booked"), (error.Code, error.Rule));
        Assert.Null(Period(kernel, Test, November));
        Assert.Equal(journal, kernel.Journal.Count);

        // The same TEST filing without the setup is fine: the refusal comes from the settlement, not the return.
        Assert.True(Try(NovemberKernel(), File(Test, November)).Committed);
    }

    [Fact]
    public void V33_a_settlement_account_that_does_not_exist_refuses_the_filing()
    {
        // [SCENARIO] V33.
        var kernel = TsetNovember(SettlementTestModule.TsetSetup(authority: "1999"));

        var refused = Try(kernel, File(SettlementTestModule.Code, November));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == FinanceErrors.AccountNotFound);
        Assert.Null(Period(kernel, SettlementTestModule.Code, November));
    }

    [Fact]
    public void V40_the_contract_has_the_settlement_events_with_labels_and_one_internal_command()
    {
        // [SCENARIO] V40.
        var catalog = ModuleCatalog.Build(TaxReturnTestData.Modules());

        Assert.Equal("vat.return-settled", catalog.Events[typeof(TaxReturnSettled)]);
        Assert.Equal("vat.settlement-reversed", catalog.Events[typeof(TaxSettlementReversed)]);
        foreach (var type in new[] { typeof(TaxReturnSettled), typeof(TaxSettlementReversed) })
        {
            Assert.Equal(["en", "et"], type.GetCustomAttributes<LabelAttribute>().Select(l => l.Language).Order(StringComparer.Ordinal));
        }

        // Amended by spec durable-filing-answer DF30 (#312): vat.post-settlement-reversal is new; by vat-returns-history
        // (#495) section 8: vat.set-first-period is new.
        Assert.Equal(
            ["vat.amend-return", "vat.file-return", "vat.post-settlement-reversal", "vat.record-filing-result", "vat.set-first-period"],
            catalog.Commands.Values.Where(c => c.StartsWith("vat.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        var field = typeof(TaxReturnErrors).GetField(nameof(TaxReturnErrors.SettlementDifference))!;
        Assert.Equal(["en", "et"], field.GetCustomAttributes<TextAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal));
        Assert.Equal(["en", "et"], field.GetCustomAttributes<NextStepAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal));
    }

    // V26 is replaced by spec durable-filing-answer DF10 (#312): DurableFilingAnswer/PendingReversalTests.
}
