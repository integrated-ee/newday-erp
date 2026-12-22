using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReturnedShare.ReturnedShareKit;

namespace NewDay.Modules.Manufacturing.Tests.ReturnedShare;

/// <summary>
/// #919 (docs/specs/orders.md, erratum to C1; docs/specs/manufacturing.md, MF112): what costing changes on a purchase return, its base
/// cost and its share of a late cost, goes to the price-difference account with the vendor the goods went back to. The
/// PostgreSQL cases need Docker.
/// </summary>
public sealed class ReturnedShareTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    public static TheoryData<string, string> Cases
    {
        get
        {
            var cases = new TheoryData<string, string>();
            foreach (var history in Histories.Keys)
            {
                foreach (var costing in Enum.GetNames<Costing>())
                {
                    cases.Add(history, costing);
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task What_costing_changes_on_a_purchase_return_is_the_vendors(string history, string costing)
    {
        // [SCENARIO] MF112, OR207 to OR213 and OR215, by the names in ReturnedShareKit.Histories.
        var given = Histories[history]();
        var outcome = await RunAsync(given, Enum.Parse<Costing>(costing), postgres);

        Assert.Equal(given.Expected, outcome.Books);
        Assert.True(outcome.Layers is null || outcome.Layers == outcome.Books.Stock, $"The layers hold {outcome.Layers}, the ledger {outcome.Books.Stock}.");
    }

    [Theory]
    [InlineData("invoice, return", nameof(Costing.KeepsUp))]
    [InlineData("invoice, return", nameof(Costing.Behind))]
    [InlineData("invoice, return", nameof(Costing.Postgres))]
    [InlineData("invoice, return, return reversed", nameof(Costing.KeepsUp))]
    [InlineData("invoice, return, return reversed", nameof(Costing.Behind))]
    [InlineData("invoice, return, return reversed", nameof(Costing.Postgres))]
    public async Task OR208_costing_posts_nothing_for_a_return_that_left_at_its_invoiced_cost(string history, string costing)
    {
        // [SCENARIO] OR208: 7.50 is the 6.00 and the 1.50 of the layer. Not two amounts that cancel, on one account or on two.
        var outcome = await RunAsync(Histories[history](), Enum.Parse<Costing>(costing), postgres);

        Assert.DoesNotContain(outcome.Entries, e => e.DocumentNo?.StartsWith("CA-", StringComparison.Ordinal) == true);
        Assert.Contains(outcome.Entries, e => e.Lines.Any(l => l.Account == Grni && l.Amount.Amount == 7.50m && l.Party == Vendor(V1)));
    }

    [Fact]
    public void Property_a_return_never_reaches_4000_and_nothing_gets_lost()
    {
        // [PROPERTY] #919: returns of 1 to 3, their reversals, freight and credits of it in any order, on one FIFO receipt of 10 at
        // 2.00. 4000 and the carrier's 4020 end at 0.00. Stock and V1's 4020 together are the goods that are left and all of the
        // freight; V1's is 0.00 when no return stands. The same with costing behind.
        var (stood, reversed, credited) = (0, 0, 0);
        Gen.Select(Gen.Int[0, 5], Gen.Int[1, 3]).Array[3, 9].Sample(
            steps =>
            {
                var (standing, freights, kept, late, returns, day) = (new Stack<(string No, int Quantity)>(), new Stack<decimal>(), 10, 0m, 0, 4);
                var then = new List<Func<Command>>();
                foreach (var (kind, size) in steps)
                {
                    var date = Nov(++day);
                    if (kind <= 1 && kept >= size)
                    {
                        then.Add(() => new PostPurchaseReturnShipment(Id(), V1, date, [new PurchaseReturnShipmentLineInput("GR-5", 1, size)]));
                        standing.Push(($"PRT-{++returns}", size));
                        kept -= size;
                    }
                    else if (kind == 2 && standing.TryPop(out var back))
                    {
                        then.Add(() => new ReversePurchaseReturnShipment(Id(), back.No, date));
                        kept += back.Quantity;
                        reversed++;
                    }
                    else if (kind == 3 && freights.TryPop(out var charged))
                    {
                        then.Add(() => ChargeCredit(V4, $"C-{date.Day}", date, "GR-5", 1, charged));
                        late -= charged;
                        credited++;
                    }
                    else if (kind >= 4)
                    {
                        var amount = size * 1.11m;
                        then.Add(() => ChargeInvoice(V4, $"F-{date.Day}", date, "GR-5", 1, amount));
                        freights.Push(amount);
                        late += amount;
                    }
                }

                if (then.Count == 0)
                {
                    return;
                }

                stood += standing.Count > 0 && late > 0m ? 1 : 0;
                foreach (var costing in new[] { Costing.KeepsUp, Costing.Behind })
                {
                    var outcome = RunAsync(new(CostingMethod.Fifo, FromV1(), [.. then.Select(c => c())], new(0m, 0m, 0m, 0m, 0m)), costing, postgres).GetAwaiter().GetResult();
                    var books = outcome.Books;
                    Assert.Equal((0m, 0m, 0m), (books.Expense, books.V3, books.Rest));
                    Assert.Equal((2.00m * kept) + late, books.Stock + books.V1);
                    Assert.True(standing.Count > 0 || books.V1 == 0m, $"4020 (V1) has {books.V1} and no return stands.");
                    Assert.Equal(outcome.Layers, books.Stock);
                }
            },
            iter: 60, threads: 1);
        Assert.True(stood > 5 && reversed > 5 && credited > 5, $"The histories were too thin: {stood}, {reversed}, {credited}.");
    }
}
