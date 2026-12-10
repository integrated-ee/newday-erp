using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md "Invariants (property-tested)" PR100–PR106, in memory, over random G-PRICE states (toy price
/// records in EUR and USD, the givens' stock and rates), random bindings of both slots to random valid and invalid toy
/// providers and back to <c>built-in</c>, and random order commands: creates and changes of sales and purchase orders,
/// lines with and without prices and with random markers, in the base currency and USD, on dates with and without a USD
/// rate. Each command is simulated first and must agree with execute (<see cref="PriceKit.Both"/>), and is checked against
/// <see cref="PriceModel"/>. The rerun half of PR106 is on PostgreSQL (<see cref="PricePostgresTests"/>).
/// </summary>
public sealed class PricePropertyTests
{
    private static readonly string[] SalesBindings =
        [RuleBindings.BuiltIn, PriceToys.ListPrice, PriceToys.QuantityBreak, PriceToys.None, PriceToys.Negative, PriceToys.SevenDecimals, PriceToys.Throws];

    private static readonly string[] PurchaseBindings = [RuleBindings.BuiltIn, PriceToys.ListPrice, PriceToys.Markup, PriceToys.Pass, PriceToys.Zero];

    private static readonly decimal[] ToyPrices = [-5m, 0m, 9.00m, 20.00m, 25.00m, 13.97m];

    private static readonly decimal[] Quantities = [1m, 5m, 8m, 99m, 100m];

    private static readonly decimal?[] Prices = [null, null, null, 0m, 15.00m, 19.5m, 20.123456m];

    private static readonly string?[] Markers = [null, null, PriceToys.ListPrice, PriceToys.Markup, "acme.other"];

    private static readonly DateOnly[] Dates = [Nov(5), Nov(12), Nov(25)];

    private static readonly string[] AllowedRefusals =
        [SalesPriceRequired, PurchasePriceRequired, RuleResultInvalid, RuleProviderFailed, RuleProviderMissing];

    private static readonly Gen<int[]> Step = Gen.Int[0, 9999].Array[10];

    private static T Pick<T>(IReadOnlyList<T> list, int n) => list[n % list.Count];

    /// <summary>An order command with the model's view of it.</summary>
    private sealed record Planned(Command Command, bool Sales, PriceModel.Order? Order, DateOnly Date, string Currency, PriceModel.Given[] Lines);

    /// <summary>Turns a step into a command: a binding, a toy price record or an order command.</summary>
    private static Command ToCommand(PriceModel model, int[] s, out Planned? order, bool withBindings = true)
    {
        order = null;
        var kind = s[0] % (withBindings ? 12 : 9);
        if (!withBindings)
        {
            kind += 3;
        }

        switch (kind)
        {
            case 0:
                return new SetRuleBinding(Id(), SalesSlot, Pick(SalesBindings, s[1]));
            case 1:
                return new SetRuleBinding(Id(), PurchaseSlot, Pick(PurchaseBindings, s[1]));
            case 2:
                return new SetToyPrice(Id(), Pick(new[] { W, K }, s[1]), Pick(ToyPrices, s[2]), s[3] % 3 == 0 ? Usd : "EUR");
            case 3:
            case 4:
            case 5:
            {
                var date = Pick(Dates, s[1]);
                var currency = s[2] % 3 == 0 ? Usd : "EUR";
                var lines = Enumerable.Range(0, 1 + (s[3] % 3))
                    .Select(k => new PriceModel.Given(null, (s[4] >> k) % 2 == 0 ? W : K, null, Pick(Quantities, s[5] >> k), Pick(Prices, s[6] >> k), Pick(Markers, s[7] >> k)))
                    .ToArray();
                order = new Planned(CreateSalesOrderOf(date, currency, lines), true, null, date, currency, lines);
                return order.Command;
            }

            case 6:
            case 7:
            case 8:
            {
                var date = Pick(Dates, s[1]);
                var usd = s[2] % 3 == 0;
                var lines = Enumerable.Range(0, 1 + (s[3] % 3))
                    .Select(k => new PriceModel.Given(null, (s[4] >> k) % 2 == 0 ? W : K, (s[8] >> k) % 3 == 0 ? Shop : null, Pick(new[] { 1m, 5m }, s[5] >> k), Pick(Prices, s[6] >> k), Pick(Markers, s[7] >> k)))
                    .ToArray();
                var command = PurchaseOrder(date, usd ? V2 : V1, usd ? Usd : null, [.. lines.Select(ToPurchaseLine)]);
                order = new Planned(command, false, null, date, usd ? Usd : "EUR", lines);
                return command;
            }

            default:
            {
                var sales = s[1] % 2 == 0;
                var orders = model.Orders.Where(o => o.Sales == sales).ToArray();
                if (orders.Length == 0)
                {
                    return new SetToyPrice(Id(), W, 20.00m, "EUR");
                }

                var o = Pick(orders, s[2]);
                var lines = new List<PriceModel.Given>();
                for (var k = 0; k < o.Lines.Count; k++)
                {
                    var stored = o.Lines[k];
                    var option = (s[3] >> (2 * k)) % 4;
                    lines.Add(option switch
                    {
                        0 => new PriceModel.Given(stored.LineNo, stored.Item, stored.Location == Main ? null : stored.Location, stored.Quantity + 1m, null, Pick(Markers, s[7] >> k)),
                        1 => new PriceModel.Given(stored.LineNo, stored.Item, stored.Location == Main ? null : stored.Location, stored.Quantity, stored.Price / 1.000000000000000000000000000000000m, null), // numerically equal, other scale
                        2 => new PriceModel.Given(stored.LineNo, stored.Item, stored.Location == Main ? null : stored.Location, stored.Quantity, 11.11m, Pick(Markers, s[7] >> k)),
                        _ => new PriceModel.Given(stored.LineNo, stored.Item == W ? K : W, stored.Location == Main ? null : stored.Location, stored.Quantity, null, null),
                    });
                }

                if (s[4] % 3 == 0)
                {
                    lines.Add(new PriceModel.Given(null, Pick(new[] { W, K }, s[5]), null, Pick(Quantities, s[6]), null, Pick(Markers, s[7])));
                }

                // Sales only: sometimes the order currency changes, so case (a) no longer applies.
                var currency = sales && s[8] % 4 == 0 ? (o.Currency == "EUR" ? Usd : "EUR") : o.Currency;
                Command command = sales
                    ? new ChangeSalesOrder(Id(), o.No, [.. lines.Select(ToSalesLine)], Currency: currency == o.Currency ? null : currency)
                    : new ChangePurchaseOrder(Id(), o.No, [.. lines.Select(ToPurchaseLine)]);
                order = new Planned(command, sales, o, o.Date, currency, [.. lines]);
                return command;
            }
        }
    }

    private static SalesOrderLineInput ToSalesLine(PriceModel.Given g) => SLine(g.Item, g.Quantity, g.Price, g.Location, g.LineNo, g.Marker);

    private static PurchaseOrderLineInput ToPurchaseLine(PriceModel.Given g) => PLine(g.Item, g.Quantity, g.Price, g.Location, g.LineNo, g.Marker);

    private static CreateSalesOrder CreateSalesOrderOf(DateOnly date, string currency, PriceModel.Given[] lines) =>
        currency == "EUR" ? SalesOrder(date, [.. lines.Select(ToSalesLine)]) : SalesOrderIn(currency, date, [.. lines.Select(ToSalesLine)]);

    /// <summary>Applies a committed binding or price record to the model.</summary>
    private static void TakeSetting(PriceModel model, Command command)
    {
        switch (command)
        {
            case SetRuleBinding b:
                // A binding to the provider already in effect (built-in with no record included) saves nothing
                // (rule-bindings decision 5), so it is no new version.
                if ((model.Binding.TryGetValue(b.Slot, out var current) ? current : RuleBindings.BuiltIn) != b.Provider)
                {
                    model.Binding[b.Slot] = b.Provider;
                    model.BindingVersion[b.Slot]++;
                }

                break;
            case SetToyPrice p:
                model.ToyPrices[p.ItemNo] = (p.Price, p.Currency);
                break;
        }
    }

    /// <summary>Checks one order command's result against the model: PR100–PR103 and PR106's read-set half.</summary>
    private static void Check(PriceWorld w, PriceModel model, Planned planned, ExecutionResult result)
    {
        var expected = model.Expect(planned.Sales, planned.Order, planned.Date, planned.Currency, planned.Lines);
        var slot = planned.Sales ? SalesSlot : PurchaseSlot;
        var context = $"{ContractNameAttribute.Of(planned.Command.GetType())} bound={expected.Bound ?? "-"} {Json(planned.Lines)}";

        // PR102: commit, or refused with an Errors code; never a throw (Both would have thrown).
        if (expected.KernelRefusal is { } kernel)
        {
            Assert.False(result.Committed, context);
            var error = ErrorOf(result, kernel, null);
            Assert.Equal((slot, expected.Bound), (ArgOf(error, "slot"), ArgOf(error, "provider")));
            return;
        }

        if (expected.Lines is null)
        {
            Assert.False(result.Committed, context);
            Assert.Equal(expected.Refusal.Order(StringComparer.Ordinal), result.Errors.Select(e => $"{e.Code} {e.Field}").Order(StringComparer.Ordinal));
            Assert.All(result.Errors, e =>
            {
                Assert.Contains(e.Code, AllowedRefusals);
                Assert.Equal(expected.Bound, ArgOf(e, "rule")); // decision 8: arg rule when the line carries a priceRule
            });
            return;
        }

        Assert.True(result.Committed, $"{context}: {Json(result.Errors)}");

        // PR101 and PR103: explicit prices kept, markers derived; PR102: every price ≥ 0 with at most 6 decimals.
        var lines = planned.Sales ? SalesLines(result).Select(Text).ToArray() : PurchaseLines(result).Select(Text).ToArray();
        Assert.Equal(expected.Lines, lines);
        var prices = planned.Sales ? SalesLines(result).Select(l => l.UnitPrice) : PurchaseLines(result).Select(l => l.UnitPrice);
        Assert.All(prices, p => Assert.True(p >= 0m && decimal.Round(p, 6) == p, $"{p} must be ≥ 0 with at most 6 decimals."));

        // PR101: a command whose lines all had prices called no provider.
        if (expected.Asked.Length == 0)
        {
            Assert.Equal(0, w.Spy.AllCalls);
        }

        // PR100 / PR106: the binding is read exactly when a line asked, at its current version; the list provider's record too.
        var binding = BindingOf(A, slot);
        if (expected.Asked.Length > 0)
        {
            Assert.Contains($"{binding}@{model.BindingVersion[slot]}", Reads(result));
            if (expected.Bound == PriceToys.ListPrice)
            {
                foreach (var item in expected.Asked)
                {
                    Assert.Contains(PriceToys.PriceOf(A, item).ToString(), ReadStreams(result));
                }
            }
        }
        else
        {
            Assert.DoesNotContain(ReadStreams(result), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal) && !s.EndsWith(":" + KernelSlots.SeriesChoice.Name, StringComparison.Ordinal)); // #549 RDN80: numbering reads its own binding
        }

        // Only the bound provider runs, once per asked line (rule-bindings: no fallback, no other provider).
        Assert.Equal(expected.Bound is null ? 0 : expected.Asked.Length, w.Spy.AllCalls);
    }

    [Fact]
    public void PR100_to_PR103_and_PR106_random_bindings_prices_and_order_commands_decide_as_the_model() =>
        Step.Array[1, 14].Sample(
            steps =>
            {
                var w = Toys();
                var model = new PriceModel();
                foreach (var s in steps)
                {
                    var command = ToCommand(model, s, out var planned);
                    var (_, executed) = Both(w, command);
                    if (planned is null)
                    {
                        Assert.True(executed.Committed, Json(executed.Errors));
                        TakeSetting(model, command);
                        continue;
                    }

                    Check(w, model, planned, executed);
                    if (executed.Committed)
                    {
                        model.Take(executed);
                    }
                }
            },
            iter: 60);

    [Fact]
    public void PR100_with_no_binding_record_purchase_orders_take_todays_stock_cost_and_every_marker_is_null() =>
        Step.Array[1, 10].Sample(
            steps =>
            {
                // No binding and no refinement: only order commands (and toy price records, which nothing reads).
                var w = Toys();
                var model = new PriceModel();
                foreach (var s in steps)
                {
                    var command = ToCommand(model, s, out var planned, withBindings: false);
                    var (_, executed) = Both(w, command);
                    if (planned is null)
                    {
                        TakeSetting(model, command);
                        continue;
                    }

                    Check(w, model, planned, executed);
                    Assert.Equal(0, w.Spy.AllCalls);
                    if (executed.Committed)
                    {
                        Assert.All(planned.Sales ? SalesLines(executed).Select(l => PendingPrice.PriceRuleOf(l)) : PurchaseLines(executed).Select(l => PendingPrice.PriceRuleOf(l)), Assert.Null);
                        model.Take(executed);
                    }
                }
            },
            iter: 40);

    [Fact]
    public void PR104_re_simulating_each_committed_order_at_its_read_versions_gives_the_same_prices_and_only_clears_markers() =>
        Step.Array[1, 8].Sample(
            steps =>
            {
                var w = Toys();
                var model = new PriceModel();
                var done = new List<Command>();
                var orders = new List<(int Index, ExecutionResult Result)>();
                foreach (var s in steps)
                {
                    var command = ToCommand(model, s, out var planned);
                    var (_, executed) = Both(w, command);
                    if (!executed.Committed)
                    {
                        continue;
                    }

                    if (planned is null)
                    {
                        TakeSetting(model, command);
                    }
                    else
                    {
                        model.Take(executed);
                        orders.Add((done.Count, executed));
                    }

                    done.Add(command);
                }

                foreach (var (index, committed) in orders)
                {
                    var replay = Toys();
                    foreach (var command in done.Take(index))
                    {
                        Assert.True(replay.Kernel.Execute(Person, CommandPlan.Of(command)).Committed);
                    }

                    var decided = AuditOf(w.Kernel, committed.Steps[0].Command.CommandId).Command;
                    replay.Spy.Reset();
                    var again = replay.Kernel.Simulate(Person, CommandPlan.Of(decided));

                    Assert.True(again.Succeeded, Json(again.Errors));
                    Assert.Equal(0, replay.Spy.AllCalls);
                    Assert.Equal(committed.Numbers.Select(n => n.Value), again.Numbers.Select(n => n.Value));
                    var before = Lines(committed);
                    var after = Lines(again);
                    Assert.Equal(before.Select(l => l.Decision), after.Select(l => l.Decision));
                    // A rule-priced line comes back unmarked (its price is now explicit); a case (a) line keeps its stored marker.
                    Assert.All(after.Zip(before), p => Assert.True(p.First.Marker is null || p.First.Marker == p.Second.Marker, "A re-simulated marker is null or unchanged."));
                }
            },
            iter: 25);

    private static (string Decision, string? Marker)[] Lines(ExecutionResult result) =>
        result.Events.Select(e => e.Event).Any(e => e is SalesOrderCreated or SalesOrderChanged)
            ? [.. SalesLines(result).Select(l => ($"{l.LineNo} {l.ItemNo} {N(l.Quantity)} {N(l.UnitPrice)} {N(l.Amount)}", PendingPrice.PriceRuleOf(l)))]
            : [.. PurchaseLines(result).Select(l => ($"{l.LineNo} {l.ItemNo} {N(l.Quantity)} {N(l.UnitPrice)} {N(l.Amount)}", PendingPrice.PriceRuleOf(l)))];

    [Fact]
    public void PR105_bindings_and_price_records_of_company_A_never_change_a_price_decided_in_company_B() =>
        Gen.Select(Step.Array[1, 12], Gen.Bool.Array[12], (s, b) => (Steps: s, InB: b)).Sample(
            sample =>
            {
                // Run the sequence with each step in A or B; then only B's steps on a kernel where A has nothing. B's
                // decisions (prices, markers, refusals, numbers) must be the same.
                var both = Toys();
                AddCompanyB(both);
                var onlyB = Toys();
                AddCompanyB(onlyB);
                var modelA = new PriceModel();
                var modelB = new PriceModel();
                for (var i = 0; i < sample.Steps.Length; i++)
                {
                    var inB = sample.InB[i];
                    var command = ToCommand(inB ? modelB : modelA, sample.Steps[i], out var planned);
                    var (_, inBoth) = Both(both, command, inB ? InB : Person);
                    if (inBoth.Committed)
                    {
                        if (planned is null)
                        {
                            TakeSetting(inB ? modelB : modelA, command);
                        }
                        else
                        {
                            (inB ? modelB : modelA).Take(inBoth);
                        }
                    }

                    if (!inB)
                    {
                        continue;
                    }

                    var (_, alone) = Both(onlyB, command, InB);
                    Assert.Equal(Outcome(alone), Outcome(inBoth));
                }
            },
            iter: 25);

    private static readonly Gen<Command> AnyCommand = Gen.Select(Step, Gen.Int[1, 3], Gen.Bool, (s, n, sales) =>
    {
        // State-free: a binding, a price record, a create, or a change of an order number that may not exist.
        var command = ToCommand(new PriceModel(), s, out _);
        if (s[9] % 4 != 0)
        {
            return command;
        }

        var lines = Enumerable.Range(0, 1 + (s[3] % 2)).Select(k => new PriceModel.Given(k == 0 ? 1 : null, (s[4] >> k) % 2 == 0 ? W : K, null, 1m + k, Pick(Prices, s[6] >> k), Pick(Markers, s[7] >> k))).ToArray();
        return sales
            ? new ChangeSalesOrder(Id(), $"SO-{n}", [.. lines.Select(ToSalesLine)], Currency: s[8] % 3 == 0 ? Usd : null)
            : new ChangePurchaseOrder(Id(), $"PO-{n}", [.. lines.Select(ToPurchaseLine)]);
    });

    [Fact]
    public void PR102_every_command_commits_or_is_refused_typed_never_throws_and_keeps_the_kernel_invariants() =>
        // KernelProperties: simulate equals execute, a refusal changes nothing, replay rebuilds identical state (the
        // additive priceRule member included), one audit record per committed step. The invariant: every committed order
        // line has a price ≥ 0 with at most 6 decimals and amount = round(quantity × price, 2); no refusal leaks a
        // provider's exception text.
        KernelProperties.Check(
            () => Toys().Kernel,
            AnyCommand,
            kernel =>
            {
                var lines = kernel.Log.Select(e => e.Event).SelectMany(e => e switch
                {
                    SalesOrderCreated c => c.Lines.Select(l => (l.Quantity, l.UnitPrice, l.Amount)),
                    SalesOrderChanged c => c.Lines.Select(l => (l.Quantity, l.UnitPrice, l.Amount)),
                    PurchaseOrderCreated c => c.Lines.Select(l => (l.Quantity, l.UnitPrice, l.Amount)),
                    PurchaseOrderChanged c => c.Lines.Select(l => (l.Quantity, l.UnitPrice, l.Amount)),
                    _ => [],
                });
                Assert.All(lines, l =>
                {
                    Assert.True(l.UnitPrice >= 0m && decimal.Round(l.UnitPrice, 6) == l.UnitPrice, $"{l.UnitPrice}");
                    Assert.Equal(PriceModel.Round2(l.Quantity * l.UnitPrice), l.Amount);
                });
            },
            iterations: 40,
            maxLength: 12);
}
