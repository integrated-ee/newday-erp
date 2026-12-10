using NewDay.Kernel;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// A localization-style module that supplies setup packs through <see cref="SetupPacks.Content"/>:
/// it answers the codes of its packs and passes every other request through.
/// </summary>
/// <param name="packs">The packs it supplies.</param>
public sealed class TestPackModule(params SetupPack[] packs) : IModule
{
    public string Name => "testpack";

    public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(packs));

    private sealed class Supplier(SetupPack[] packs) : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
            Array.Find(packs, p => p.Code == request.PackCode) ?? previous;
    }
}

/// <summary>The fictional packs of the finance tests.</summary>
public static class TestPacks
{
    /// <summary>The code (and country) of the main test pack.</summary>
    public const string Code = "XX";

    /// <summary>A regional pack without a country.</summary>
    public const string RegionalCode = "XR";

    /// <summary>A pack whose posting group points at an account the pack does not create.</summary>
    public const string BrokenCode = "XB";

    public static readonly TaxRate Std2024 = new(new DateOnly(2024, 1, 1), 20m);

    public static readonly TaxRate Std2026 = new(new DateOnly(2026, 7, 1), 25m);

    /// <summary>The step keys of version 1, in order.</summary>
    public static IReadOnlyList<string> Version1Keys { get; } =
    [
        "account:1000",
        "account:1200",
        "account:2400",
        "account:3000",
        "tax-category:STD",
        "tax-rate:STD:2024-01-01",
        "customer-posting-group:DOMESTIC",
        "product-posting-group:SERVICES",
        "general-posting-setup:DOMESTIC:SERVICES",
        "number-series:SI",
    ];

    /// <summary>
    /// The keys of version 1 whose steps run for a company that has none of the records: the rate
    /// steps of a category the pack creates in the same plan are skipped, the category brings its rows.
    /// </summary>
    public static IReadOnlyList<string> Version1FreshKeys { get; } = [.. Version1Keys.Where(k => !k.StartsWith("tax-rate:", StringComparison.Ordinal))];

    /// <summary>Version 1: four accounts, a tax category, a customer posting group, a posting setup row and a number series.</summary>
    public static SetupPack Version1() => Version1Content(1).Build();

    /// <summary>Version 2: version 1 plus account 1100 and a 25% rate on STD from 1 Jul 2026.</summary>
    public static SetupPack Version2() => Version1Content(2)
        .Account("1100", "Bank", AccountCategory.Asset)
        .TaxRate("STD", Std2026.ValidFrom, Std2026.Percent)
        .Build();

    /// <summary>A pack for no particular country: applies to a company of any country.</summary>
    public static SetupPack Regional() => new SetupPackBuilder(RegionalCode, 1, null)
        .Account("1900", "Regional clearing", AccountCategory.Liability)
        .Build();

    /// <summary>Its second step refers to account 9999, which nothing creates, so the step is refused.</summary>
    public static SetupPack Broken() => new SetupPackBuilder(BrokenCode, 1, Code)
        .Account("1000", "Cash", AccountCategory.Asset)
        .CustomerPostingGroup("DOMESTIC", "Domestic customers", "9999")
        .Build();

    /// <summary>Version 2 made by editing STD's rate table to [20% 2024, 25% 1 Jul 2026], without an explicit rate step.</summary>
    public static SetupPack Version2ByTable() => Version1Content(2, [Std2024, Std2026]).Build();

    /// <summary>The code of <see cref="RateTable"/>.</summary>
    public const string RateTableCode = "XT";

    /// <summary>Account 2400 and STD (normal, 20% from 2024 and 25% from 1 Jul 2026, payable 2400).</summary>
    public static SetupPack RateTable() => new SetupPackBuilder(RateTableCode, 1, Code)
        .Account("2400", "Tax payable", AccountCategory.Liability)
        .TaxCategory("STD", "Standard rate", TaxTreatment.Normal, [Std2024, Std2026], new TaxPointRule(TaxPointBasis.SupplyDate), payableAccount: "2400")
        .Build();

    /// <summary>The code of <see cref="Accounts"/>.</summary>
    public const string LargeCode = "XL";

    /// <summary>A pack of <paramref name="count"/> accounts, numbered 1000, 1001, …</summary>
    /// <param name="count">How many accounts (and so steps).</param>
    public static SetupPack Accounts(int count)
    {
        var builder = new SetupPackBuilder(LargeCode, 1, Code);
        for (var i = 0; i < count; i++)
        {
            builder = builder.Account((1000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), "Account", AccountCategory.Asset);
        }

        return builder.Build();
    }

    private static SetupPackBuilder Version1Content(int version, IReadOnlyList<TaxRate>? stdRates = null) => new SetupPackBuilder(Code, version, Code)
        .Account("1000", "Cash", AccountCategory.Asset)
        .Account("1200", "Receivables", AccountCategory.Asset)
        .Account("2400", "Tax payable", AccountCategory.Liability, directPosting: false)
        .Account("3000", "Revenue", AccountCategory.Income)
        .TaxCategory(
            "STD",
            "Standard rate",
            TaxTreatment.Normal,
            stdRates ?? [Std2024],
            new TaxPointRule(TaxPointBasis.SupplyDate),
            payableAccount: "2400",
            reportCode: "S1")
        .CustomerPostingGroup("DOMESTIC", "Domestic customers", "1200")
        .ProductPostingGroup("SERVICES", "Services")
        .GeneralPostingSetup("DOMESTIC", "SERVICES", salesAccount: "3000")
        .NumberSeries("SI", "SI-");
}
