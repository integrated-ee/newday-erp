using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md, invariant "Revaluation stays current" (decision 13): random USD invoices,
/// credit memos, payments applied to invoices, unapplications, corrections of the 30 Nov rate, revaluations, their
/// reversals, closes and reopens of November. Before each close the oracle simulates what posting the revaluation again
/// would revalue (<c>revaluation.reverse</c> of the holding one, then <c>revaluation.post</c> on 30 Nov, as one plan); the
/// close commits exactly when that equals the holding revaluation's items (or, without one, when there is nothing to
/// revalue). The simulation (the preview) equals the execution every time; replay rebuilds identical state.
/// </summary>
public sealed class PeriodClosePropertyTests
{
    private static readonly decimal[] Rates = [0.92m, 0.921m, 0.925m, 0.93m, 0.95m, 0.9m];

    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3"];

    private static readonly string[] Payments = ["PR-1", "PR-2", "PR-3"];

    // A small pool, so unapplications find settlements.
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 4).Select(i => new Guid($"5e771e00-0000-4000-8000-{i:D12}"))];

    private static readonly Gen<decimal> Cents = Gen.Int[1, 200_000].Select(c => c / 100m);

    private static readonly Gen<DateOnly> NovemberDay = Gen.Int[1, 30].Select(Nov);

    private static readonly Gen<Command> SaleGen = Gen.Select(Cents, NovemberDay, (net, day) => (Command)SalesInvoice(net, Usd, day));

    private static readonly Gen<Command> PurchaseGen =
        Gen.Select(Cents, NovemberDay, Gen.Int[1, 1_000_000], (total, day, n) => (Command)PurchaseInvoice(total, Usd, day, "V-" + n));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.OneOf(Invoices), NovemberDay, (no, day) => (Command)new PostSalesCreditMemo(Guid.NewGuid(), no, day));

    private static readonly Gen<Command> PaymentGen = Gen.Select(Cents, NovemberDay, (amount, day) => (Command)Receive(amount, day));

    private static readonly Gen<Command> ApplyGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Payments), Gen.OneOf(Invoices), NovemberDay, Gen.Bool, Cents, (id, payment, invoice, day, full, part) =>
            (Command)new ApplyPayment(id, payment, day, [new PaymentApplication(invoice, full ? null : part)]));

    private static readonly Gen<Command> UnapplyGen =
        Gen.Select(Gen.OneOf(SettlementIds), NovemberDay, (settlement, day) => (Command)new UnapplySettlement(Guid.NewGuid(), settlement, day));

    private static readonly Gen<Command> RateGen = Gen.OneOf(Rates).Select(r => (Command)UsdRate(Nov30, r));

    private static readonly Gen<Command> RevalueGen = Gen.Const(0).Select(_ => (Command)new PostRevaluation(Guid.NewGuid(), Nov30));

    private static readonly Gen<Command> ReverseGen = Gen.OneOf("RV-1", "RV-2", "RV-3").Select(no => (Command)new ReverseRevaluation(Guid.NewGuid(), no));

    private static readonly Gen<Command> CloseGen = Gen.Const(0).Select(_ => (Command)new ClosePeriod(Guid.NewGuid(), Nov(1)));

    private static readonly Gen<Command> ReopenGen = Gen.Const(0).Select(_ => (Command)new ReopenPeriod(Guid.NewGuid(), Nov(1)));

    private static readonly Gen<Command[]> Sequences = Gen.Frequency(
        (3, SaleGen), (2, PurchaseGen), (1, CreditGen), (2, PaymentGen), (3, ApplyGen), (1, UnapplyGen),
        (2, RateGen), (3, RevalueGen), (1, ReverseGen), (4, CloseGen), (2, ReopenGen)).Array[1, 24];

    [Fact]
    public void A_close_commits_exactly_when_posting_the_revaluation_again_would_give_the_same_items() =>
        Sequences.Sample(
            commands =>
            {
                var kernel = NewKernel(NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov(1), 0.92m));
                string? holdingNo = null;
                IReadOnlyList<RevaluedItem> holdingItems = [];
                var closed = false;

                foreach (var command in commands)
                {
                    bool? shouldBlock = command is ClosePeriod && !closed ? WouldRevalueDifferently(kernel, holdingNo, holdingItems) : null;

                    var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
                    var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
                    Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));

                    switch (command)
                    {
                        case ClosePeriod when closed:
                            Assert.Equal(PeriodErrorCodes.AlreadyClosed, Assert.Single(executed.Errors).Code);
                            break;
                        case ClosePeriod when shouldBlock == true:
                            Assert.False(executed.Committed, "The close committed although posting the revaluation again would give other items.");
                            Assert.Equal(PeriodErrorCodes.CloseBlocked, executed.Errors[0].Code);
                            var blocker = Assert.Single(executed.Errors.Skip(1));
                            Assert.Equal(LedgerErrors.RevaluationNotPosted, blocker.Code);
                            Assert.Equal(holdingNo, blocker.Args!.GetValueOrDefault("no"));
                            break;
                        case ClosePeriod:
                            Assert.True(executed.Committed, $"The close was refused although the revaluation is current: {Json(executed.Errors)}");
                            closed = true;
                            break;
                        case ReopenPeriod when executed.Committed:
                            closed = false;
                            break;
                        case PostRevaluation when executed.Committed:
                            var posted = Assert.Single(EventsOf<RevaluationPosted>(executed));
                            (holdingNo, holdingItems) = (posted.No, posted.Items);
                            break;
                        case ReverseRevaluation reverse when executed.Committed && reverse.RevaluationNo == holdingNo:
                            (holdingNo, holdingItems) = (null, []);
                            break;
                    }
                }

                var replayed = kernel.Replay();
                Assert.Equal(
                    Json(kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Value.State)),
                    Json(replayed.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Value.State)));
            },
            iter: 400);

    /// <summary>
    /// The oracle: simulates posting the revaluation again on 30 Nov (after reversing the holding one, if any) and says
    /// whether its items differ from the holding revaluation's. Nothing to revalue is an empty list.
    /// </summary>
    private static bool WouldRevalueDifferently(InMemoryKernel kernel, string? holdingNo, IReadOnlyList<RevaluedItem> holdingItems)
    {
        Command[] plan = holdingNo is null
            ? [new PostRevaluation(Guid.NewGuid(), Nov30)]
            : [new ReverseRevaluation(Guid.NewGuid(), holdingNo), new PostRevaluation(Guid.NewGuid(), Nov30)];
        var again = kernel.Simulate(TestContexts.Default, new CommandPlan(Guid.NewGuid(), plan));
        IReadOnlyList<RevaluedItem> items;
        if (again.Succeeded)
        {
            items = Assert.Single(EventsOf<RevaluationPosted>(again)).Items;
        }
        else
        {
            Assert.True(
                again.Errors.Any(e => e.Code == LedgerErrors.NothingToRevalue),
                $"The oracle's revaluation was refused for another reason: {Json(again.Errors)}");
            items = [];
        }

        return Json(items) != Json(holdingItems);
    }
}
