using System.Globalization;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.PriceRules.PendingPlanningPrice;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md PR39 and decision 14 ("Saves from the plan read leave the sourcing price out"): the scheduled
/// save's input (<see cref="PlanningProposalsInput"/>) sends no <c>unitPrice</c> on any purchase proposal, and the save
/// fills each from the sourcing with <c>priceDefaulted</c> true, at the read's price. MRP79's own world (MRP51, DOOR)
/// plans no purchase proposal, so PR39 runs on MRP54's world (BLANK cut from purchased coils at PLANT), where the plan
/// read has purchase proposals with sourcing prices; the occurrence is 7 Dec, as MRP79's.
/// </summary>
public sealed class ScheduledSavePriceTests
{
    private const string Code = "planning-proposals";

    private static async Task<(InMemoryKernel Kernel, JsonObject[] Rows, SaveProposals Filled)> FilledAsync()
    {
        var (k, _) = Mrp54();
        var (rows, _) = await ReadProposalsAsync(k, Blank, Dec(7));
        Assert.Contains(rows, r => Txt(r, "kind") == "purchase" && NumOpt(r, "unitPrice") is not null);
        var step = new SaveProposals(Id(), Plant, Dec(1), [], Scope: new ProposalScope([Blank], 90));
        var result = await new PlanningProposalsInput(_ => ScopeOf(k, Dec(1)))
            .PrepareAsync(new ScheduledInputRequest(P, Code, 0, new DateTimeOffset(2026, 12, 7, 4, 0, 0, TimeSpan.Zero), Dec(7), step, k), PlanningKit.Ct);
        Assert.Empty(result.Errors);
        return (k, rows, Assert.IsType<SaveProposals>(result.Command));
    }

    [Fact]
    public async Task PR39_the_scheduled_save_sends_no_unit_price_on_its_purchase_proposals()
    {
        // [SCENARIO] PR39: everything else is as the read (MRP79's comparison), the price left out.
        var (_, rows, filled) = await FilledAsync();

        var expected = rows.Select(ToInput).Select(p => p.Kind == ProposalKind.Purchase ? p with { UnitPrice = null } : p);
        Assert.Equal(expected.Select(Canon), filled.Proposals.Select(Canon));
        Assert.All(filled.Proposals.Where(p => p.Kind == ProposalKind.Purchase), p => Assert.Null(p.UnitPrice));
        Assert.All(filled.Proposals.Where(p => p.Kind == ProposalKind.Purchase), p => Assert.NotNull(p.Currency));
    }

    [Fact]
    public async Task PR39_the_saved_purchase_prices_equal_the_reads_each_marked_defaulted()
    {
        // [SCENARIO] PR39: unbound, the saved price is the read's (decision 14, "For unbound companies the saved price is
        // the same as today"); production proposals carry no price and priceDefaulted null.
        var (k, rows, filled) = await FilledAsync();

        var saved = EventsOf<ProposalsSaved>(Commit(k, filled, P)).Single().Proposals;

        var read = rows.ToDictionary(r => Txt(r, "id"), StringComparer.Ordinal);
        Assert.Equal(rows.Select(r => Txt(r, "id")), saved.Select(p => p.Id));
        foreach (var p in saved)
        {
            if (p.Kind == ProposalKind.Purchase)
            {
                Assert.Equal((NumOpt(read[p.Id], "unitPrice"), Opt(read[p.Id], "currency"), (bool?)true), (p.UnitPrice, p.Currency, PriceDefaultedOf(p)));
            }
            else
            {
                Assert.Null(PriceDefaultedOf(p));
            }
        }
    }

    private static string Canon(ProposalInput p) =>
        $"{p.Id} {p.Kind} {p.ItemNo} {p.DueDate:yyyy-MM-dd} {p.StartDate:yyyy-MM-dd} {p.OrderDate:yyyy-MM-dd} {p.BomAlternative} {p.VendorId} "
        + $"{p.UnitPrice?.ToString(CultureInfo.InvariantCulture) ?? "-"} {p.Currency} q={p.Quantity?.ToString(CultureInfo.InvariantCulture)} b={p.Batches?.ToString(CultureInfo.InvariantCulture)} "
        + "cuts=[" + string.Join(", ", (p.Cuts ?? []).Select(c => $"{c.Batches.ToString(CultureInfo.InvariantCulture)} {c.Lot} {c.Receipt?.OrderNo}/{c.Receipt?.LineNo} {c.PurchaseProposal}")) + "]";
}
