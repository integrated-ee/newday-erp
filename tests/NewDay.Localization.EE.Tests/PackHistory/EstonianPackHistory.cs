using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// The Estonian pack as it stood at each version 1–21, rebuilt from the current pack with no product change
/// (docs/specs/auto-pack-updates.md section 10, ruling M4; #505). <see cref="At"/> returns pack EE at a version: the
/// current pack's steps whose key that version had (<see cref="IntroducedIn"/>, read from
/// <see cref="EstonianSetup.Version"/>'s doc comment), with the content differences the comment names:
/// <list type="bullet">
/// <item>before v2, tax category names repeat the rate;</item>
/// <item>before v12, <c>account:1500</c> is created with direct posting;</item>
/// <item>in v12–16, <c>inventory-setup:GOODS</c> names no PPV and no revaluation account;</item>
/// <item>before v20, <c>PRESS</c> has its 5 % row from 2022-01-01, not 2022-08-01: the category step and its rate rows are
/// rebuilt with the public builder from the current category command and that table, in the same place, so the rate-row
/// step is <c>tax-rate:PRESS:2022-01-01</c> where v20 has <c>tax-rate:PRESS:2022-08-01</c> (spec vat-returns-history,
/// "EE pack v20", decision E8; #499).</item>
/// </list>
/// <para>
/// Not modelled (everything else is the current content): rate rows the comment does not name (a category's rows come
/// with the category), descriptions, and the payment and ledger setups, which the current providers give for every version
/// (the reactors are current; except that before v8 no ledger setup is given, see
/// <see cref="EstonianPackHistoryModule.FirstWithLedgerSetup"/>, and before v19 it names no year-end result account). Two consistency rules keep each version applicable: a general posting setup row comes with
/// its product group, and a step's <c>Requires</c> keeps only keys the version has.
/// </para>
/// Before v21 there is no planning proposal set series PLN (planning P3, #492).
/// Before v22 there are no VAT treatment mapping rows for PRODUCTS and no general setups EU × PRODUCTS and FOREIGN ×
/// PRODUCTS (spec ee-products-vat-mapping, #599).
/// Test only: linked into the inventory, tax returns and host tests. Version 22 is <see cref="EstonianSetup.Pack"/> itself.
/// </summary>
public static class EstonianPackHistory
{
    /// <summary>The first version.</summary>
    public const int First = 1;

    /// <summary>The last version before the current one.</summary>
    public const int Last = 21;

    /// <summary>v20's PRESS rate-row step (the 5 % row from 2022-08-01); before v20 the same place has <see cref="PressRowBefore20"/>.</summary>
    public const string PressRow20 = "tax-rate:PRESS:2022-08-01";

    /// <summary>v20's step that sets PRESS's row from 2022-01-01 to 9 % on a company that has it at 5 % (the last step of the pack).</summary>
    public const string PressCorrection20 = "tax-rate-correction:PRESS:2022-01-01";

    /// <summary>The PRESS rate-row step of versions 1–19 (the 5 % row from 2022-01-01), which v20 replaces with <see cref="PressRow20"/>.</summary>
    public const string PressRowBefore20 = "tax-rate:PRESS:2022-01-01";

    private const string PressCategory = "tax-category:PRESS";

    private static readonly DateOnly PressFrom20 = new(2022, 8, 1);

    private static readonly DateOnly PressBefore20 = new(2022, 1, 1);

    /// <summary>The versions the fixture defines below the current one, 1–21.</summary>
    public static IReadOnlyList<int> Versions { get; } = [.. Enumerable.Range(First, Last - First + 1)];

    private static readonly Dictionary<string, int> Introduced = new(StringComparer.Ordinal)
    {
        // v3: product groups SERVICES, GOODS.
        ["product-posting-group:SERVICES"] = 3,
        ["product-posting-group:GOODS"] = 3,

        // v4: vendor groups DOMESTIC, EU, FOREIGN; series PI, PC.
        ["vendor-posting-group:DOMESTIC"] = 4,
        ["vendor-posting-group:EU"] = 4,
        ["vendor-posting-group:FOREIGN"] = 4,
        ["number-series:PI"] = 4,
        ["number-series:PC"] = 4,

        // v5: series SQ. v6: series PR, PM.
        ["number-series:SQ"] = 5,
        ["number-series:PR"] = 6,
        ["number-series:PM"] = 6,

        // v7: the tax defaults of SERVICES and GOODS, the EU and non-EU treatment mappings, category OUTSIDE-SCOPE.
        ["product-group-tax-default:SERVICES"] = 7,
        ["product-group-tax-default:GOODS"] = 7,
        ["tax-treatment-mapping:eu"] = 7,
        ["tax-treatment-mapping:non-eu"] = 7,
        ["tax-category:OUTSIDE-SCOPE"] = 7,

        // v8: accounts 3520, 4520; series GJ, RV. v9: account 1350. v10: series C, V. v11: series BP.
        ["account:3520"] = 8,
        ["account:4520"] = 8,
        ["number-series:GJ"] = 8,
        ["number-series:RV"] = 8,
        ["account:1350"] = 9,
        ["number-series:C"] = 10,
        ["number-series:V"] = 10,
        ["number-series:BP"] = 11,

        // v12: the 1500 update, the GOODS inventory setup, series ST.
        ["account-update:1500:no-direct-posting"] = 12,
        ["inventory-setup:GOODS"] = 12,
        ["number-series:ST"] = 12,

        // v13: accounts 2110, 1510, the GOODS order setup, series PO, GR. v14: SO, SH. v15: CA. v16: PRT, SRT.
        ["account:2110"] = 13,
        ["account:1510"] = 13,
        ["order-setup:GOODS"] = 13,
        ["number-series:PO"] = 13,
        ["number-series:GR"] = 13,
        ["number-series:SO"] = 14,
        ["number-series:SH"] = 14,
        ["number-series:CA"] = 15,
        ["number-series:PRT"] = 16,
        ["number-series:SRT"] = 16,

        // v17: the manufacturing spec's Localization.
        ["account:1530"] = 17,
        ["account:4030"] = 17,
        ["account:4040"] = 17,
        ["account:4060"] = 17,
        ["account:1520"] = 17,
        ["account:4050"] = 17,
        ["account:4070"] = 17,
        ["account:4400"] = 17,
        ["product-posting-group:PRODUCTS"] = 17,
        ["general-posting-setup:DOMESTIC:PRODUCTS"] = 17,
        ["product-group-tax-default:PRODUCTS"] = 17,
        ["inventory-setup-standard:GOODS"] = 17,
        ["inventory-setup:PRODUCTS"] = 17,
        ["number-series:SV"] = 17,
        ["order-setup:PRODUCTS"] = 17,
        ["manufacturing-setup:GOODS"] = 17,
        ["manufacturing-setup:PRODUCTS"] = 17,
        ["manufacturing-settings"] = 17,
        ["number-series:MO"] = 17,
        ["number-series:MP"] = 17,

        // v18: manufacturing M2 (#151). 4080 is additive; the other three modify earlier steps (a person confirms them).
        ["account:4080"] = 18,
        ["inventory-setup-adjustment:PRODUCTS"] = 18,
        ["manufacturing-settings-capitalisation"] = 18,
        ["inventory-setup-consumption:GOODS"] = 18,

        // v19: year-end close (#71). It modifies the ledger setup the company already has (a person confirms it).
        ["ledger-setup:year-end-result-account"] = 19,

        // v20: the press 5 % rate from 2022-08-01 (#499). Both modify PRESS, which every company has (a person confirms them).
        [PressRow20] = 20,
        [PressCorrection20] = 20,

        // v21: planning P3's proposal set series PLN (#492), only with the planning module.
        [PlanningSeries21] = 21,

        // v22: products VAT (spec ee-products-vat-mapping, #599), only with the inventory module: the PRODUCTS rows of the
        // eu and non-eu mappings (Modifying, a person accepts them) and the general setups EU × PRODUCTS and FOREIGN ×
        // PRODUCTS (Additive).
        [ProductsMappingEu22] = 22,
        [ProductsMappingNonEu22] = 22,
        [GeneralSetupEuProducts22] = 22,
        [GeneralSetupForeignProducts22] = 22,
    };

    /// <summary>v21's step: the planning proposal set series PLN.</summary>
    public const string PlanningSeries21 = "number-series:PLN";

    /// <summary>The keys the comment says version 17 brought.</summary>
    public static IReadOnlyList<string> Version17Keys { get; } = [.. Introduced.Where(k => k.Value == 17).Select(k => k.Key)];

    /// <summary>The keys the comment says version 18 brought.</summary>
    public static IReadOnlyList<string> Version18Keys { get; } = [.. Introduced.Where(k => k.Value == 18).Select(k => k.Key)];

    /// <summary>The keys the comment says version 19 brought.</summary>
    public static IReadOnlyList<string> Version19Keys { get; } = [.. Introduced.Where(k => k.Value == 19).Select(k => k.Key)];

    /// <summary>The keys version 20 brought, in pack order: <see cref="PressRow20"/>, <see cref="PressCorrection20"/>.</summary>
    public static IReadOnlyList<string> Version20Keys { get; } = [PressRow20, PressCorrection20];

    /// <summary>The keys version 21 brought: <see cref="PlanningSeries21"/>.</summary>
    public static IReadOnlyList<string> Version21Keys { get; } = [PlanningSeries21];

    /// <summary>v22's Modifying step that sets the eu mapping to version 7's rows plus the PRODUCTS rows.</summary>
    public const string ProductsMappingEu22 = "tax-treatment-mapping-products:eu";

    /// <summary>v22's Modifying step that sets the non-eu mapping to version 7's rows plus the PRODUCTS rows.</summary>
    public const string ProductsMappingNonEu22 = "tax-treatment-mapping-products:non-eu";

    /// <summary>v22's Additive general posting setup EU × PRODUCTS → 3000 / 4030.</summary>
    public const string GeneralSetupEuProducts22 = "general-posting-setup:EU:PRODUCTS";

    /// <summary>v22's Additive general posting setup FOREIGN × PRODUCTS → 3000 / 4030.</summary>
    public const string GeneralSetupForeignProducts22 = "general-posting-setup:FOREIGN:PRODUCTS";

    /// <summary>The keys version 22 brought (spec ee-products-vat-mapping, "How companies get it"), as a set.</summary>
    public static IReadOnlyList<string> Version22Keys { get; } = [ProductsMappingEu22, ProductsMappingNonEu22, GeneralSetupEuProducts22, GeneralSetupForeignProducts22];

    /// <summary>v22's Modifying steps (they wait for a person on a company that has inventory).</summary>
    public static IReadOnlyList<string> Version22Modifying { get; } = [ProductsMappingEu22, ProductsMappingNonEu22];

    /// <summary>The version that introduced <paramref name="key"/>: the table, a rate row with its category, a general setup row with its product group, otherwise 1.</summary>
    public static int IntroducedIn(string key)
    {
        if (Introduced.TryGetValue(key, out var version))
        {
            return version;
        }

        var parts = key.Split(':');
        return parts[0] switch
        {
            "tax-rate" => IntroducedIn("tax-category:" + parts[1]),
            "general-posting-setup" => Math.Max(IntroducedIn("customer-posting-group:" + parts[1]), IntroducedIn("product-posting-group:" + parts[2])),
            _ => 1,
        };
    }

    /// <summary>Pack EE as it was at <paramref name="version"/> (1–21), or the current pack at 22.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The version is outside 1–22.</exception>
    public static SetupPack At(int version)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, First);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(version, EstonianSetup.Version);
        if (version == EstonianSetup.Version)
        {
            return EstonianSetup.Pack;
        }

        var current = version < 20 ? WithPressBefore20(EstonianSetup.Pack.Steps) : EstonianSetup.Pack.Steps;
        var steps = current.Where(s => IntroducedIn(s.Key) <= version).ToArray();
        var keys = steps.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        return new SetupPack(
            EstonianLocalizationModule.PackCode,
            version,
            EstonianLocalizationModule.PackCode,
            [.. steps.Select(s => Then(s, version) with { Requires = [.. s.Requires.Where(keys.Contains)] })]);
    }

    /// <summary>
    /// The steps with PRESS as versions 1–19 had it: the category step and its rate rows rebuilt with the public builder
    /// from the current category command and the table with the 5 % row from 2022-01-01, in the category's place.
    /// </summary>
    private static IEnumerable<SetupStep> WithPressBefore20(IEnumerable<SetupStep> current)
    {
        foreach (var step in current)
        {
            if (step.Key == PressCategory)
            {
                var c = (CreateTaxCategory)step.Create(Guid.Empty);
                TaxRate[] rates = [.. c.Rates.Select(r => r.ValidFrom == PressFrom20 ? new TaxRate(PressBefore20, r.Percent) : r)];
                var rebuilt = new SetupPackBuilder(EstonianLocalizationModule.PackCode, Last, EstonianLocalizationModule.PackCode)
                    .TaxCategory(c.Code, c.Name, c.Treatment, rates, c.TaxPoint, c.PayableAccount, c.DeductibleAccount, c.ReverseChargePayableAccount, c.ReportCode, c.InvoiceNote)
                    .Build();
                foreach (var s in rebuilt.Steps)
                {
                    yield return s;
                }
            }
            else if (!step.Key.StartsWith("tax-rate:PRESS:", StringComparison.Ordinal))
            {
                yield return step;
            }
        }
    }

    private static SetupStep Then(SetupStep step, int version)
    {
        var create = step.Create;
        if (version < 2 && step.Key.StartsWith("tax-category:", StringComparison.Ordinal))
        {
            return step with { Create = id => create(id) is CreateTaxCategory c ? c with { Name = c.Name + " " + Rate(c) } : create(id) };
        }

        if (version < 12 && step.Key == "account:1500")
        {
            return step with { Create = id => create(id) is CreateAccount a ? a with { DirectPosting = true } : create(id) };
        }

        if (version is >= 12 and < 17 && step.Key == "inventory-setup:GOODS")
        {
            return step with
            {
                Create = id => create(id) is SetInventoryPostingSetup s ? s with { PurchasePriceVarianceAccount = null, StandardRevaluationAccount = null } : create(id),
            };
        }

        return step;
    }

    private static string Rate(CreateTaxCategory category) =>
        (category.Rates.Count == 0 ? 0m : category.Rates[^1].Percent).ToString("0.##", CultureInfo.InvariantCulture) + "%";
}

/// <summary>
/// Supplies <see cref="EstonianPackHistory.At"/> for pack EE while <see cref="Version"/> is set, and passes the request on
/// (to the current pack) when it is null. Before v8 it also withholds the ledger setup (see
/// <see cref="FirstWithLedgerSetup"/>), and before v19 the ledger setup names no year-end result account. Install it after the Estonian localization.
/// </summary>
public sealed class EstonianPackHistoryModule(int? version = null) : IModule
{
    /// <summary>The version supplied now; null for the current pack.</summary>
    public int? Version { get; set; } = version;

    public string Name => "ee-pack-history";

    /// <summary>The first version whose ledger setup the ledger slot gave (3520 / 4520, which arrived in v8).</summary>
    public const int FirstWithLedgerSetup = 8;

    /// <summary>The first version whose ledger setup named the year-end result account 2990 (spec year-end-close YE3).</summary>
    public const int FirstWithYearEndResultAccount = 19;

    public void Register(IModuleBuilder builder) => builder
        .Provide(SetupPacks.Content, new Supplier(this))
        .Provide(LedgerSlots.PackSetup, new LedgerSetupSupplier(this));

    /// <summary>
    /// Before v8 the ledger slot gave no setup: today's provider names 3520 and 4520, which those versions do not create,
    /// so the current answer would refuse the apply. A deviation from section 10 ("the reactors are current"), recorded
    /// under Choices; the payment setup stays current, as section 10 says.
    /// </summary>
    private sealed class LedgerSetupSupplier(EstonianPackHistoryModule owner) : IChainedProvider<LedgerPackSetupRequest, LedgerSetupDefaults?>
    {
        public LedgerSetupDefaults? Provide(LedgerPackSetupRequest request, LedgerSetupDefaults? previous, IReadContext reads) =>
            owner.Version is not { } version || request.PackCode != EstonianLocalizationModule.PackCode ? previous
            : version < FirstWithLedgerSetup ? null
            : version < FirstWithYearEndResultAccount && previous is not null ? previous with { YearEndResultAccount = null }
            : previous;
    }

    private sealed class Supplier(EstonianPackHistoryModule owner) : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
            owner.Version is { } version && request.PackCode == EstonianLocalizationModule.PackCode ? EstonianPackHistory.At(version) : previous;
    }
}
