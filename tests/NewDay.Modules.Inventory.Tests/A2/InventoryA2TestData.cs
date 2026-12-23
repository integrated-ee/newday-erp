using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>
/// Part A2 of docs/specs/inventory.md: transfers, bin moves and counts. Every reference to an A2-only type
/// (<see cref="PostStockTransfer"/>, <see cref="MoveStockBins"/>, <see cref="PostStockCount"/>, their lines and events,
/// <see cref="KernelSlots.CompanyMember"/>) lives under this folder, so the compile errors before the implementation are
/// easy to see. The A1 givens and helpers (<see cref="InventoryTestData"/>) are reused as they are.
/// </summary>
public static class InventoryA2TestData
{
    /// <summary>The persons of the givens. ANNA posts unless a scenario says otherwise; JAAN counts.</summary>
    public const string Anna = "ANNA";

    public const string Jaan = "JAAN";

    /// <summary>A person who is not a member of the company.</summary>
    public const string Outsider = "OUTSIDER";

    /// <summary>A person whose membership was revoked.</summary>
    public const string Former = "FORMER";

    /// <summary>A member whose person id is a GUID, in its canonical form (lower case, hyphens): how the host's ids look.</summary>
    public const string Kadri = "0a0a0a0a-0000-4000-8000-00000000aa01";

    /// <summary>KADRI, a person, posting under her canonical id.</summary>
    public static readonly CommandContext KadriPosts = TestContexts.Default with { Actor = new Actor(Kadri, ActorKind.Person) };

    public const string MonthEnd = "Month-end count";

    public static DateOnly Nov30 => Nov(30);

    public static readonly DateOnly Dec1 = new(2026, 12, 1);

    /// <summary>ANNA, a person, posting (spec givens: "ANNA posts unless a scenario says otherwise").</summary>
    public static readonly CommandContext AnnaPosts = TestContexts.Default with { Actor = new Actor(Anna, ActorKind.Person) };

    /// <summary>An agent acting for ANNA (INV68).</summary>
    public static readonly CommandContext AgentForAnna = TestContexts.Default with
    {
        Actor = new Actor("count-agent", ActorKind.Agent),
        OnBehalfOf = new Actor(Anna, ActorKind.Person),
    };

    /// <summary>An agent with no person behind it (INV67, <c>count.needs-person</c>).</summary>
    public static readonly CommandContext LoneAgent = TestContexts.Default with
    {
        Actor = new Actor("lone-agent", ActorKind.Agent),
        OnBehalfOf = null,
    };

    /// <summary>
    /// The modules of the A1 givens plus the in-memory <c>company.member</c> provider over a fixed member list: ANNA,
    /// JAAN and the shared test person (<c>test-user</c>, who posts in the property tests) are active, FORMER is revoked.
    /// </summary>
    public static IModule[] A2Modules() => [.. TestModules(), new TestCompanyMembers()];

    /// <summary>A scenario with every given (and the member provider), then <paramref name="more"/>, run as ANNA.</summary>
    public static Scenario GivenA2(params Command[] more) =>
        Scenario.For(A2Modules()).As(AnnaPosts).GivenExecuted([.. Givens(), .. more]);

    /// <summary>A kernel with every given and the member provider, then <paramref name="more"/>, each run as ANNA and committed.</summary>
    public static InMemoryKernel NewKernelA2(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(A2Modules()));
        foreach (var command in Givens().Concat(more))
        {
            Run(kernel, command, AnnaPosts);
        }

        return kernel;
    }

    // --- commands -----------------------------------------------------------------------------------------------------

    public static StockTransferLine TLine(string item, decimal quantity, string? fromBin = null, string? toBin = null, string? lot = null, IReadOnlyList<string>? serials = null) =>
        new(item, quantity, fromBin, toBin, lot, serials);

    public static PostStockTransfer Transfer(DateOnly date, string from, string to, params StockTransferLine[] lines) =>
        new(Id(), date, from, to, lines);

    public static StockBinMoveLine MLine(string item, decimal quantity, string fromBin, string toBin, string? lot = null, IReadOnlyList<string>? serials = null) =>
        new(item, quantity, fromBin, toBin, lot, serials);

    public static MoveStockBins Move(DateOnly date, string location, params StockBinMoveLine[] lines) =>
        new(Id(), date, location, lines);

    public static StockCountLine CLine(
        string item,
        decimal counted,
        string? bin = null,
        string? lot = null,
        string? serial = null,
        decimal? expected = null,
        decimal? unitCost = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        new(item, counted, bin, lot, serial, expected, unitCost, dimensions);

    /// <summary>A count posted and counted on <paramref name="date"/>, counted by JAAN, reason "Month-end count".</summary>
    public static PostStockCount Count(DateOnly date, string location, params StockCountLine[] lines) =>
        new(Id(), date, location, date, [Jaan], MonthEnd, lines);

    /// <summary>INV50: 5 Nov, MAIN → SHOP, W 3 from A-01.</summary>
    public static PostStockTransfer Inv50() => Transfer(Nov(5), Main, Shop, TLine(W, 3m, fromBin: A01));

    /// <summary>INV54: 5 Nov at MAIN, W 4 from A-01 to A-02.</summary>
    public static MoveStockBins Inv54() => Move(Nov(5), Main, MLine(W, 4m, A01, A02));

    /// <summary>INV60: posted and counted 30 Nov at MAIN by JAAN: W A-01 counted 5, W A-02 counted 7.</summary>
    public static PostStockCount Inv60() => Count(Nov30, Main, CLine(W, 5m, A01), CLine(W, 7m, A02));

    // --- reading -----------------------------------------------------------------------------------------------------

    /// <summary>The movement event of one stock stream in a result.</summary>
    public static StockMovementPosted MovementOf(ExecutionResult result, string item, string location) =>
        Assert.Single(Emitted<StockMovementPosted>(result), m => m.ItemNo == item && m.LocationCode == location);

    /// <summary>The lines of a movement row as (bin, lot, quantity, value, valuation).</summary>
    public static (string? Bin, string? Lot, decimal Quantity, decimal Value, StockValuation Valuation)[] RowLines(InMemoryKernel kernel, string item, string location, long version)
    {
        var row = Movement(kernel, item, location, version);
        Assert.True(row is not null, $"There is no movement row {item}/{location}:{version}.");
        return [.. row.Lines.Select(l => (l.Bin, l.Lot, l.Quantity, l.Value, l.Valuation))];
    }

    public static long StreamVersion(InMemoryKernel kernel, string item, string location) =>
        kernel.Load(InventoryStreams.Stock(Company, item, location)).Version;
}

/// <summary>
/// The in-memory <c>company.member</c> provider of the spec's givens ("Membership, a kernel seam"): a fixed member list.
/// Chained, so a provider the kernel or host adds still answers for anyone not listed here.
/// </summary>
public sealed class TestCompanyMembers : IModule, IHostModule
{
    private static readonly string[] Active = [InventoryA2TestData.Anna, InventoryA2TestData.Jaan, InventoryA2TestData.Kadri, TestContexts.Default.Actor.Id];

    public string Name => "test-members";

    public void Register(IModuleBuilder builder) => builder.Provide(KernelSlots.CompanyMember, new Provider());

    private sealed class Provider : IChainedProvider<CompanyMemberRequest, CompanyMembership?>
    {
        public CompanyMembership? Provide(CompanyMemberRequest request, CompanyMembership? previous, IReadContext reads)
        {
            if (Active.Contains(request.PersonId, StringComparer.Ordinal))
            {
                return new CompanyMembership(request.PersonId, MembershipStatus.Active);
            }

            return request.PersonId == InventoryA2TestData.Former ? new CompanyMembership(request.PersonId, MembershipStatus.Revoked) : previous;
        }
    }
}
