using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PolicyFacts.OrderFactsKit;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PolicyFacts;

/// <summary>
/// Spec docs/specs/policy-order-totals.md (#566) invariants POT-P1 (facts equal the order) and POT-P6 (no order escapes a
/// base-currency limit by its currency) on the in-memory kernel. The expected figures are computed here from the spec:
/// each line <c>Round(quantity × unitPrice, 2)</c> half away from zero, summed; the base total the net total times the
/// last USD rate valid on or before the order date, rounded to 2 decimals; null without such a rate.
/// </summary>
public sealed class OrderFactsPropertyTests
{
    private const int Iterations = 40;

    private static readonly (DateOnly From, decimal Rate)[][] RateSets =
    [
        [],
        [(Nov(1), 0.90m)],
        [(Nov(1), 0.90m), (Nov(20), 0.95m)],
        [(Nov(15), 1.123457m)],
    ];

    private static readonly DateOnly[] Dates = [Nov(5), Nov(12), Nov(15), Nov(21)];

    private static readonly string[] Currencies = ["EUR", Usd];

    /// <summary>A rule on each of the six commands that always matches, so every Bot command waits and shows its facts.</summary>
    private static PolicyRule[] ShowRules() =>
        [.. new[] { CreatePurchase, ChangePurchase, IssuePurchase, CreateSales, ChangeSales, ReleaseSales }
            .Select((c, i) => Rule("show-" + i, ActorKind.Agent, c, AutonomyLevel.ApprovalRequired, "derived.netTotal >= 0.0"))];

    private static decimal? RateOn((DateOnly From, decimal Rate)[] rates, string currency, DateOnly date) =>
        currency == "EUR" ? 1m : rates.Where(r => r.From <= date).OrderBy(r => r.From).Select(r => (decimal?)r.Rate).LastOrDefault();

    private static decimal? Base(decimal netTotal, string currency, DateOnly date, (DateOnly From, decimal Rate)[] rates) =>
        RateOn(rates, currency, date) is { } rate ? Math.Round(netTotal * rate, 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>A quantity with up to 6 decimals and a price with up to 6 decimals.</summary>
    private static readonly Gen<(decimal Quantity, decimal Price, bool Defaulted)> GenLine =
        Gen.Select(Gen.Int[1, 2_000_000_000], Gen.Int[0, 50_000_000], Gen.Int[0, 3], (q, p, d) => (q / 1_000_000m, p / 1_000_000m, d == 0));

    private static readonly Gen<(bool Purchase, int Currency, int Date, (decimal, decimal, bool)[] Lines)> GenOrder =
        Gen.Select(Gen.Bool, Gen.Int[0, 1], Gen.Int[0, Dates.Length - 1], GenLine.Array[1, 4]);

    /// <summary>A change: new lines, and optionally a new currency and order date.</summary>
    private static readonly Gen<(bool Change, int Currency, int Date, (decimal, decimal, bool)[] Lines, bool Issue)> GenFollow =
        Gen.Select(Gen.Bool, Gen.Int[0, 2], Gen.Int[0, Dates.Length], GenLine.Array[1, 4], Gen.Bool);

    /// <summary>Runs a Bot command under the show rules; when it waits, returns its stored facts and approves it.</summary>
    private static (OrderFacts Facts, ExecutionResult Approved)? HeldThenApproved(InMemoryKernel kernel, Command command)
    {
        var result = Submit(kernel, Bot, command);
        if (!result.Succeeded)
        {
            return null;
        }

        Assert.False(result.Committed, $"{ContractNameAttribute.Of(command.GetType())} must wait under a show rule.");
        var approvalId = result.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Json(result.Errors));
        var facts = Assert.Single(StoredFacts(kernel, approvalId));
        Assert.Equal(command.CommandId, facts.CommandId);
        var approved = Approve(kernel, approvalId);
        Assert.True(approved.Committed, $"Approving unchanged facts must commit: {Json(approved.Errors)}");
        return (facts, approved);
    }

    private static decimal LineTotal(IEnumerable<(decimal Quantity, decimal? UnitPrice)> lines) =>
        NetTotal(lines.Select(l => (l.Quantity, l.UnitPrice ?? throw new Xunit.Sdk.XunitException("A decided line has no price."))));

    [Fact]
    public void POT_P1_facts_equal_the_order() =>
        Gen.Select(Gen.Int[0, RateSets.Length - 1], GenOrder, GenFollow).Sample(
            sample =>
            {
                // [INVARIANT] POT-P1
                var (rateSet, order, follow) = sample;
                var rates = RateSets[rateSet];
                var kernel = GOrd(ShowRules(), rates);
                var currency = Currencies[order.Currency];
                var date = Dates[order.Date];

                Command create = order.Purchase
                    ? CreatePoIn(currency, V1, date, Main, [.. order.Lines.Select(l => PoLine(W, l.Item1, l.Item3 ? null : l.Item2))])
                    : CreateSoIn(currency, C1, date, Main, [.. order.Lines.Select(l => SoLine(W, l.Item1, l.Item2))]);
                if (HeldThenApproved(kernel, create) is not { } created)
                {
                    // Refused by its own step (e.g. a defaulted price in USD without a rate): no facts, nothing to compare.
                    Assert.DoesNotContain(kernel.Log, e => e.Event is ApprovalRequested);
                    return;
                }

                var (no, net, decidedLines) = created.Approved.Steps.Select(s => s.Command).OfType<CreatePurchaseOrder>().SingleOrDefault() is { } po
                    ? (((PurchaseOrderCreated)Assert.Single(kernel.Log, e => e.Event is PurchaseOrderCreated).Event).No,
                       ((PurchaseOrderCreated)Assert.Single(kernel.Log, e => e.Event is PurchaseOrderCreated).Event).NetTotal,
                       po.Lines.Select(l => (l.Quantity, l.UnitPrice)).ToArray())
                    : (((SalesOrderCreated)Assert.Single(kernel.Log, e => e.Event is SalesOrderCreated).Event).No,
                       ((SalesOrderCreated)Assert.Single(kernel.Log, e => e.Event is SalesOrderCreated).Event).NetTotal,
                       created.Approved.Steps.Select(s => s.Command).OfType<CreateSalesOrder>().Single().Lines.Select(l => (l.Quantity, (decimal?)l.UnitPrice)).ToArray());
                Assert.Equal(net, created.Facts.Number("netTotal"));
                Assert.Equal(LineTotal(decidedLines), created.Facts.Number("netTotal"));
                Assert.Equal((currency, "EUR"), (created.Facts.Text("currency"), created.Facts.Text("baseCurrency")));
                Assert.Equal(Base(net, currency, date, rates), created.Facts.Number("netTotalBase"));

                var previousNet = net;
                var previousCurrency = currency;
                var orderDate = date;
                if (follow.Change)
                {
                    var newCurrency = follow.Currency < 2 ? Currencies[follow.Currency] : null;
                    DateOnly? newDate = follow.Date < Dates.Length ? Dates[follow.Date] : null;
                    Command change = order.Purchase
                        ? new ChangePurchaseOrder(Id(), no, [.. follow.Lines.Select(l => PoLine(W, l.Item1, l.Item3 ? null : l.Item2))], Currency: newCurrency, OrderDate: newDate)
                        : new ChangeSalesOrder(Id(), no, [.. follow.Lines.Select(l => SoLine(W, l.Item1, l.Item2))], Currency: newCurrency, OrderDate: newDate);
                    if (HeldThenApproved(kernel, change) is { } changed)
                    {
                        var (changedNet, changedCurrency, changedDate) = order.Purchase
                            ? (((PurchaseOrderChanged)kernel.Log.Last(e => e.Event is PurchaseOrderChanged).Event).NetTotal,
                               ((PurchaseOrderChanged)kernel.Log.Last(e => e.Event is PurchaseOrderChanged).Event).Currency,
                               ((PurchaseOrderChanged)kernel.Log.Last(e => e.Event is PurchaseOrderChanged).Event).OrderDate)
                            : (((SalesOrderChanged)kernel.Log.Last(e => e.Event is SalesOrderChanged).Event).NetTotal,
                               ((SalesOrderChanged)kernel.Log.Last(e => e.Event is SalesOrderChanged).Event).Currency,
                               ((SalesOrderChanged)kernel.Log.Last(e => e.Event is SalesOrderChanged).Event).OrderDate);
                        Assert.Equal(changedDate, newDate ?? orderDate);
                        Assert.Equal(changedNet, changed.Facts.Number("netTotal"));
                        Assert.Equal(changedCurrency, changed.Facts.Text("currency"));
                        Assert.Equal(Base(changedNet, changedCurrency, changedDate, rates), changed.Facts.Number("netTotalBase"));
                        Assert.Equal((previousNet, previousCurrency), (changed.Facts.Number("previousNetTotal"), changed.Facts.Text("previousCurrency")));
                        Assert.Equal(changedCurrency == previousCurrency ? changedNet - previousNet : changedNet, changed.Facts.Number("netTotalChange"));
                        previousNet = changedNet;
                        previousCurrency = changedCurrency;
                        orderDate = changedDate;
                    }
                }

                if (follow.Issue)
                {
                    Command issue = order.Purchase ? Issue(no) : Release(no);
                    if (HeldThenApproved(kernel, issue) is { } issued)
                    {
                        Assert.Equal(previousNet, issued.Facts.Number("netTotal"));
                        Assert.Equal(previousCurrency, issued.Facts.Text("currency"));
                        Assert.Equal(Base(previousNet, previousCurrency, orderDate, rates), issued.Facts.Number("netTotalBase"));
                        Assert.False(issued.Facts.Values.TryGetProperty("netTotalChange", out _), "Issue and release carry the order-total facts only.");
                    }
                }
            },
            iter: Iterations,
            threads: 1);

    [Fact]
    public void POT_P6_no_agents_create_or_change_over_the_base_limit_or_unknown_commits_without_approval() =>
        Gen.Select(Gen.Int[0, RateSets.Length - 1], Gen.Select(Gen.Int[0, 3], Gen.Int[0, 1], Gen.Int[0, Dates.Length - 1], Gen.Int[0, 25_000], Gen.Int[0, 3]).Array[1, 8]).Sample(
            sample =>
            {
                // [INVARIANT] POT-P6: under po-big and pc-big (POT28), random currencies, rates and sequences of single creates,
                // single changes and [create, change] plans by Bot. Whatever commits without an approval has a known base
                // total of at most 10,000.00 after every create and change in it.
                var (rateSet, steps) = sample;
                var rates = RateSets[rateSet];
                var kernel = GOrd([PoBig, PcBig], rates);
                var orders = new List<string>();
                foreach (var (kind, currencyIndex, dateIndex, amount, which) in steps)
                {
                    var currency = Currencies[currencyIndex];
                    var date = Dates[dateIndex];
                    var price = amount;
                    var next = "PO-" + (kernel.LastSequence(Company, OrderSeries) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Command[] plan = kind switch
                    {
                        0 => [CreatePoIn(currency, V1, date, Main, PoLine(W, 1m, price))],
                        1 when orders.Count > 0 => [new ChangePurchaseOrder(Id(), orders[which % orders.Count], [PoLine(W, 1m, price, lineNo: 1)], Currency: currency, OrderDate: date)],
                        2 => [CreatePoIn(currency, V1, date, Main, PoLine(W, 1m, 1.00m)), new ChangePurchaseOrder(Id(), next, [PoLine(W, 1m, price, lineNo: 1)], Currency: currency)],
                        _ => [CreatePoIn(currency, V1, date, Main, PoLine(W, 1m, price))],
                    };

                    var result = kernel.Execute(Bot, CommandPlan.Of(plan));
                    if (!result.Committed)
                    {
                        continue;
                    }

                    Assert.Null(result.Policy?.ApprovalId);
                    foreach (var e in result.Events.Select(e => e.Event))
                    {
                        var (no, net, cur, on) = e switch
                        {
                            PurchaseOrderCreated c => (c.No, c.NetTotal, c.Currency, c.OrderDate),
                            PurchaseOrderChanged c => (c.OrderNo, c.NetTotal, c.Currency, c.OrderDate),
                            _ => (null!, 0m, null!, default),
                        };
                        if (no is null)
                        {
                            continue;
                        }

                        var total = Base(net, cur, on, rates);
                        Assert.True(total is { } t && t <= 10000.00m, $"{no} committed without approval at {net} {cur} on {on:yyyy-MM-dd} (base {total?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"}).");
                        if (e is PurchaseOrderCreated)
                        {
                            orders.Add(no);
                        }
                    }
                }
            },
            iter: Iterations,
            threads: 1);
}
