using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;

namespace NewDay.Localization.EE;

/// <summary>Account numbers of the Estonian chart of accounts that posting rules and tests refer to.</summary>
public static class EstonianAccounts
{
    /// <summary>1000 Kassa (cash).</summary>
    public const string Cash = "1000";

    /// <summary>1020 Arvelduskontod (bank accounts).</summary>
    public const string Bank = "1020";

    /// <summary>1200 Nõuded ostjate vastu (trade receivables).</summary>
    public const string Receivables = "1200";

    /// <summary>2990 Aruandeaasta kasum (result for the year): the ledger setup's year-end result account (pack version 19, spec year-end-close YE3/YE4).</summary>
    public const string YearEndResult = "2990";

    /// <summary>1500 Varud (inventory): no direct posting from pack version 12, the GOODS inventory account.</summary>
    public const string Inventory = "1500";

    /// <summary>
    /// 1510 Lähetatud arveteta kaubad (shipped not invoiced): no direct posting, the GOODS order setup's SNI account (pack
    /// version 13, spec orders).
    /// </summary>
    public const string ShippedNotInvoiced = "1510";

    /// <summary>1310 Sisendkäibemaks (input VAT, deductible).</summary>
    public const string VatDeductible = "1310";

    /// <summary>
    /// 1350 Maksu- ja Tolliameti ettemaksukonto (the tax authority's prepayment account): the VAT settlement moves each
    /// filed KMD's result here (spec slice-4/vat-settlement, pack version 9). Debit balance: a claim on the authority;
    /// credit balance: tax owed.
    /// </summary>
    public const string TaxAuthority = "1350";

    /// <summary>2100 Võlad tarnijatele (trade payables).</summary>
    public const string Payables = "2100";

    /// <summary>
    /// 2110 Saabunud arveteta kaubad (goods received not invoiced): no direct posting, the GOODS order setup's GRNI account
    /// (pack version 13, spec orders).
    /// </summary>
    public const string GoodsReceivedNotInvoiced = "2110";

    /// <summary>2410 Käibemaks (VAT payable, output VAT).</summary>
    public const string VatPayable = "2410";

    /// <summary>2411 Pöördmaksustatud käibemaks (self-assessed VAT on reverse-charged purchases).</summary>
    public const string ReverseChargeVatPayable = "2411";

    /// <summary>3000 Müügitulu (revenue).</summary>
    public const string Revenue = "3000";

    /// <summary>4000 Kaubad, materjal ja teenused (goods, materials and services bought).</summary>
    public const string Purchases = "4000";

    /// <summary>1520 Lõpetamata toodang (work in progress): no direct posting, the manufacturing setups' WIP (pack version 17).</summary>
    public const string WorkInProgress = "1520";

    /// <summary>1530 Valmistoodang (finished goods): no direct posting, the PRODUCTS inventory account (pack version 17).</summary>
    public const string FinishedGoods = "1530";

    /// <summary>4030 Müüdud valmistoodangu kulu (cost of products sold): the PRODUCTS order setup's COGS (pack version 17).</summary>
    public const string CostOfProductsSold = "4030";

    /// <summary>4040 Ostuhinna hälbed (purchase price variance) of the GOODS and PRODUCTS inventory setups (pack version 17).</summary>
    public const string PurchasePriceVariance = "4040";

    /// <summary>4050 Tootmise hälbed (production variances): every variance type of the manufacturing setups (pack version 17).</summary>
    public const string ProductionVariances = "4050";

    /// <summary>4060 Standardkulu ümberhindlus (standard revaluation) of the GOODS and PRODUCTS inventory setups (pack version 17).</summary>
    public const string StandardRevaluation = "4060";

    /// <summary>4070 Ebatavalised tootmiskaod (abnormal production loss, IAS 2.16) of the manufacturing setups (pack version 17).</summary>
    public const string AbnormalLoss = "4070";

    /// <summary>4400 Toodangu kulude kapitaliseerimine varudesse (capitalisation of production costs): applied labour and machine (pack version 17).</summary>
    public const string Capitalisation = "4400";

    /// <summary>4080 Valmistoodangu varude korrigeerimine (finished goods adjustment) of the PRODUCTS inventory setup (pack version 18).</summary>
    public const string ProductsAdjustment = "4080";

    /// <summary>4900 Ümardamine (rounding differences).</summary>
    public const string Rounding = "4900";

    /// <summary>Realised exchange gains (Kasum valuutakursi muutustest).</summary>
    public const string RealizedExchangeGains = "3510";

    /// <summary>Realised exchange losses (Kahjum valuutakursi muutustest).</summary>
    public const string RealizedExchangeLosses = "4510";

    /// <summary>Unrealised exchange gains (Realiseerimata kasum valuutakursi muutustest; from pack version 8).</summary>
    public const string UnrealizedExchangeGains = "3520";

    /// <summary>Unrealised exchange losses (Realiseerimata kahjum valuutakursi muutustest; from pack version 8).</summary>
    public const string UnrealizedExchangeLosses = "4520";
}

/// <summary>The VAT categories of the Estonian pack.</summary>
public static class EstonianTaxCategories
{
    /// <summary>Standard rate: 20% from 1 Jul 2009, 22% from 1 Jan 2024, 24% from 1 Jul 2025.</summary>
    public const string Standard = "STANDARD";

    /// <summary>Accommodation: 9% from 1 Jan 2009, 13% from 1 Jan 2025.</summary>
    public const string Accommodation = "ACCOMMODATION";

    /// <summary>Reduced 9%: books, listed medicines and medical devices.</summary>
    public const string Reduced9 = "REDUCED-9";

    /// <summary>Press publications: 9% from 1 Jan 2009, 5% from 1 Aug 2022, 9% from 1 Jan 2025 (pack version 20).</summary>
    public const string Press = "PRESS";

    /// <summary>0%, domestic listed cases.</summary>
    public const string Zero = "ZERO";

    /// <summary>0%, export of goods.</summary>
    public const string Export = "EXPORT";

    /// <summary>0%, intra-EU supply of goods; tax point the 15th of the month after dispatch, or the invoice date if earlier.</summary>
    public const string EuGoods = "EU-GOODS";

    /// <summary>Services to a taxable person in another EU member state: the buyer reverse-charges, the seller charges none.</summary>
    public const string EuServices = "EU-SERVICES";

    /// <summary>Exempt supplies.</summary>
    public const string Exempt = "EXEMPT";

    /// <summary>Reverse-charged purchases (services from abroad, intra-EU acquisitions): self-assessed at the standard rate and deducted.</summary>
    public const string ReverseChargePurchase = "RC-PURCHASE";

    /// <summary>Intra-EU acquisition of goods: self-assessed at the standard rate and deducted; tax point the 15th of the month after dispatch, or the invoice date if earlier.</summary>
    public const string ReverseChargeEuGoods = "RC-EU-GOODS";

    /// <summary>
    /// Outside the scope of Estonian VAT: services whose place of supply is outside the EU (e.g. to a non-EU customer);
    /// 0%, no Estonian VAT, reported separately (its return code comes with the VAT return work, #64).
    /// </summary>
    public const string OutsideScope = "OUTSIDE-SCOPE";
}

/// <summary>The posting groups of the Estonian pack.</summary>
public static class EstonianPostingGroups
{
    /// <summary>Customers and vendors in Estonia.</summary>
    public const string Domestic = "DOMESTIC";

    /// <summary>Customers and vendors in other EU member states.</summary>
    public const string EuropeanUnion = "EU";

    /// <summary>Customers and vendors outside the EU.</summary>
    public const string Foreign = "FOREIGN";

    /// <summary>Product posting group for services.</summary>
    public const string Services = "SERVICES";

    /// <summary>Product posting group for goods.</summary>
    public const string Goods = "GOODS";

    /// <summary>Products (Valmistooted): finished goods the company makes (pack version 17).</summary>
    public const string Products = "PRODUCTS";
}

/// <summary>The number series of the Estonian pack.</summary>
public static class EstonianNumberSeries
{
    /// <summary>Sales invoices: SI-1, SI-2, …</summary>
    public const string SalesInvoice = "SI";

    /// <summary>Sales credit memos: SC-1, SC-2, …</summary>
    public const string SalesCreditMemo = "SC";

    /// <summary>Purchase invoices: PI-1, PI-2, … (from pack version 4).</summary>
    public const string PurchaseInvoice = "PI";

    /// <summary>Purchase credit memos: PC-1, PC-2, … (from pack version 4).</summary>
    public const string PurchaseCreditMemo = "PC";

    /// <summary>Sales quotes: SQ-1, SQ-2, … (a revision shows as SQ-1/2; from pack version 5).</summary>
    public const string SalesQuote = "SQ";

    /// <summary>Received payments: PR-1, PR-2, … (payments module series PR, from pack version 6).</summary>
    public const string PaymentReceived = "PR";

    /// <summary>Payments made: PM-1, PM-2, … (payments module series PM, from pack version 6).</summary>
    public const string PaymentMade = "PM";

    /// <summary>General journals: GJ-1, GJ-2, … (ledger module series GJ, from pack version 8).</summary>
    public const string GeneralJournal = "GJ";

    /// <summary>Revaluations: RV-1, RV-2, … (ledger module series RV, from pack version 8).</summary>
    public const string Revaluation = "RV";

    /// <summary>Customer numbers: C-0001, C-0002, … (sales module series C, from pack version 10, spec slice-4/parties decision 1).</summary>
    public const string Customer = "C";

    /// <summary>Vendor numbers: V-0001, V-0002, … (purchasing module series V, from pack version 10).</summary>
    public const string Vendor = "V";

    /// <summary>Bank postings: BP-1, BP-2, … (bank module series BP, from pack version 11, spec bank-web BW1).</summary>
    public const string BankPosting = "BP";

    /// <summary>Stock documents: ST-1, ST-2, … (inventory module series ST, from pack version 12, spec inventory).</summary>
    public const string Stock = InventoryNumberSeries.Stock;

    /// <summary>Purchase orders: PO-1, PO-2, … (orders module series PO, from pack version 13, spec orders).</summary>
    public const string PurchaseOrder = OrderNumberSeries.PurchaseOrder;

    /// <summary>Purchase receipts: GR-1, GR-2, … (orders module series GR, from pack version 13, spec orders; not PR, the received-payments series).</summary>
    public const string PurchaseReceipt = OrderNumberSeries.PurchaseReceipt;

    /// <summary>Sales orders: SO-1, SO-2, … (orders module series SO, from pack version 14, spec orders O2).</summary>
    public const string SalesOrder = OrderNumberSeries.SalesOrder;

    /// <summary>Sales shipments: SH-1, SH-2, … (orders module series SH, from pack version 14, spec orders O2).</summary>
    public const string Shipment = OrderNumberSeries.Shipment;

    /// <summary>Return shipments to vendors: PRT-1, PRT-2, … (orders module series PRT, from pack version 16, spec orders O3).</summary>
    public const string PurchaseReturn = OrderNumberSeries.PurchaseReturn;

    /// <summary>Return receipts from customers: SRT-1, SRT-2, … (orders module series SRT, from pack version 16, spec orders O3).</summary>
    public const string SalesReturn = OrderNumberSeries.SalesReturn;

    /// <summary>Cost adjustments: CA-1, CA-2, … (inventory module series CA, from pack version 15, spec costing).</summary>
    public const string CostAdjustment = InventoryNumberSeries.CostAdjustment;

    /// <summary>The standard revaluation series (pack version 17).</summary>
    public const string StandardRevaluation = StandardCostNumberSeries.StandardRevaluation;

    /// <summary>The production order series (pack version 17).</summary>
    public const string ProductionOrder = "MO";

    /// <summary>The production posting series (pack version 17).</summary>
    public const string ProductionPosting = "MP";

    /// <summary>The planning proposal set series (pack version 21, planning P3).</summary>
    public const string PlanningProposals = "PLN";
}

/// <summary>
/// The Estonian setup pack: chart of accounts, VAT categories with dated rates and tax point
/// rules, posting groups and number series, applied with <c>countrypack.apply</c> and pack code
/// <see cref="EstonianLocalizationModule.PackCode"/>.
/// </summary>
public static class EstonianSetup
{
    /// <summary>
    /// The pack version; increases whenever the content changes (2: tax category names no longer repeat the
    /// rate, ADR 0008 item 10; 3: product posting groups SERVICES and GOODS with descriptions, ADR 0009 item 5;
    /// 4: vendor posting groups DOMESTIC, EU and FOREIGN on payables 2100 and the purchase series PI and PC, spec
    /// purchases P1; 5: sales quote series SQ, CRM spec; 6: the payment series PR and PM, spec payments open
    /// question 12, with the payment setup EE-731, 3510 and 4510 from the payments slot; 7: SERVICES and GOODS default
    /// to STANDARD, the EU and non-EU VAT treatment mappings and the category OUTSIDE-SCOPE, spec vat-from-item; 8: the
    /// unrealised exchange accounts 3520 and 4520 and the ledger series GJ and RV, spec month-end, with the ledger setup
    /// 3520 / 4520 from the ledger slot; 9: account 1350 Maksu- ja Tolliameti ettemaksukonto, spec slice-4/vat-settlement;
    /// 10: the customer and vendor number series C and V, spec slice-4/parties; 11: the bank posting series BP, spec
    /// bank-web BW1; 12: 1500 Varud without direct posting, the guarded update of an existing 1500, the inventory posting
    /// setup GOODS → 1500 / 4000 and the stock series ST, spec inventory; 13: 2110 Saabunud arveteta kaubad and 1510
    /// Lähetatud arveteta kaubad without direct posting, the order posting setup GOODS → 2110 / 1510 / 4000 / 4000 and the
    /// purchase order series PO, spec orders; purchase receipts take the series GR of the orders module, not PR, which
    /// received payments use; 14: the sales order and shipment series SO and SH, spec orders O2; 15: the cost adjustment
    /// series CA, spec costing; 16: the return series PRT and SRT, spec orders O3; 17: manufacturing M1, each step in the
    /// module that owns it (spec manufacturing, "Localization", decisions 71 and 81): with inventory 1530, 4030, 4040, 4060,
    /// PRODUCTS, the PRODUCTS inventory setup, PPV 4040 and revaluation 4060 on GOODS and PRODUCTS (a guarded update of a
    /// pack-made GOODS setup), the general setup DOMESTIC × PRODUCTS → 3000 / 4030 and the series SV; with orders the
    /// PRODUCTS order setup → 2110 / 1510 / 4030 / 4000; with manufacturing 1520, 4050, 4070, 4400, the GOODS and PRODUCTS
    /// manufacturing setups, the settings and the series MO and MP); 18: manufacturing M2: with inventory 4080 and the
    /// PRODUCTS setup's adjustment and revaluation on it (a guarded update of a PRODUCTS setup as version 17 made it);
    /// with manufacturing the capitalisation account 4400 in the settings and the GOODS consumption pair (consumption
    /// 4000), each a guarded update of what version 17 made); 19: year-end close (spec year-end-close YE3/YE4, erratum
    /// YEE20): the ledger setup's year-end result account 2990, a Modifying step that fills the account only where the
    /// company has none set (YEE25 ruling 3); a company without a ledger setup gets 2990 from the ledger slot with 3520 /
    /// 4520; 20: press publications 5 % from 1 Aug 2022, not 1 Jan 2022 (spec vat-returns-history "EE pack v20", E5–E6):
    /// PRESS's rate-row step tax-rate:PRESS:2022-08-01 in place of tax-rate:PRESS:2022-01-01, and as the last step
    /// tax-rate-correction:PRESS:2022-01-01, a Modifying step that sets the 2022-01-01 row back to 9 % only while it is
    /// still the 5 % earlier versions made (it never overwrites a rate the tenant set); 21: planning P3 (spec planning
    /// "Proposal sets and acceptance (P3)"): with planning (the slot <c>planning.registered</c>) the proposal set series PLN,
    /// appended after version 20's last step; 22: EU and non-EU VAT for products (spec ee-products-vat-mapping, Option A, #599):
    /// with inventory the general setups EU × PRODUCTS and FOREIGN × PRODUCTS → 3000 / 4030 (Additive) and the Modifying
    /// steps tax-treatment-mapping-products:eu and :non-eu, each setting the whole version-22 table (version 7's rows, then
    /// the GOODS rows with the group PRODUCTS) only on a mapping that is exactly version 7's, never over a company's own.
    /// </summary>
    public const int Version = 22;

    /// <summary>The pack content.</summary>
    public static SetupPack Pack { get; } = Build();

    private static SetupPack Build()
    {
        // Rate history: standard 20% from 1 Jul 2009, 22% from 1 Jan 2024, 24% from 1 Jul 2025 (KMS §15).
        // Accommodation 9% until 2024, 13% from 1 Jan 2025. Press publications 5% from 1 Aug 2022 to 2024 (S11; pack version 20).
        TaxRate[] standard = [new(new DateOnly(2009, 7, 1), 20m), new(new DateOnly(2024, 1, 1), 22m), new(new DateOnly(2025, 7, 1), 24m)];
        var general = new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment);
        var euGoods = new TaxPointRule(TaxPointBasis.DayOfFollowingMonthOrDocumentDate, 15); // KMS §11(2)

        var builder = new SetupPackBuilder(EstonianLocalizationModule.PackCode, Version, EstonianLocalizationModule.PackCode)
            // Assets
            .Account(EstonianAccounts.Cash, "Kassa", AccountCategory.Asset)
            .Account(EstonianAccounts.Bank, "Arvelduskontod", AccountCategory.Asset)
            .Account(EstonianAccounts.Receivables, "Nõuded ostjate vastu", AccountCategory.Asset, directPosting: false)
            .Account("1210", "Ebatõenäoliselt laekuvad nõuded", AccountCategory.Asset)
            .Account("1300", "Muud nõuded", AccountCategory.Asset)
            .Account(EstonianAccounts.VatDeductible, "Sisendkäibemaks", AccountCategory.Asset)
            .Account(EstonianAccounts.TaxAuthority, "Maksu- ja Tolliameti ettemaksukonto", AccountCategory.Asset)
            .Account("1400", "Ettemaksed tarnijatele", AccountCategory.Asset)
            .Account(EstonianAccounts.Inventory, InventoryName, AccountCategory.Asset, directPosting: false)
            .Account(EstonianAccounts.ShippedNotInvoiced, ShippedNotInvoicedName, AccountCategory.Asset, directPosting: false)
            .Account("1700", "Materiaalne põhivara", AccountCategory.Asset)
            .Account("1790", "Materiaalse põhivara akumuleeritud kulum", AccountCategory.Asset)
            // Liabilities
            .Account("2000", "Lühiajalised laenukohustused", AccountCategory.Liability)
            .Account(EstonianAccounts.Payables, "Võlad tarnijatele", AccountCategory.Liability, directPosting: false)
            .Account(EstonianAccounts.GoodsReceivedNotInvoiced, GoodsReceivedNotInvoicedName, AccountCategory.Liability, directPosting: false)
            .Account("2200", "Võlad töövõtjatele", AccountCategory.Liability)
            .Account("2300", "Saadud ettemaksed", AccountCategory.Liability)
            .Account(EstonianAccounts.VatPayable, "Käibemaks", AccountCategory.Liability)
            .Account(EstonianAccounts.ReverseChargeVatPayable, "Pöördmaksustatud käibemaks", AccountCategory.Liability)
            .Account("2420", "Sotsiaalmaks", AccountCategory.Liability)
            .Account("2430", "Üksikisiku tulumaks", AccountCategory.Liability)
            .Account("2440", "Kohustuslik kogumispension", AccountCategory.Liability)
            .Account("2450", "Töötuskindlustusmakse", AccountCategory.Liability)
            .Account("2460", "Ettevõtte tulumaks", AccountCategory.Liability)
            .Account("2500", "Pikaajalised laenukohustused", AccountCategory.Liability)
            // Equity
            .Account("2800", "Osakapital", AccountCategory.Equity)
            .Account("2850", "Kohustuslik reservkapital", AccountCategory.Equity)
            .Account("2900", "Eelmiste perioodide jaotamata kasum", AccountCategory.Equity)
            .Account(EstonianAccounts.YearEndResult, "Aruandeaasta kasum", AccountCategory.Equity)
            // Income
            .Account(EstonianAccounts.Revenue, "Müügitulu", AccountCategory.Income)
            .Account("3100", "Muud äritulud", AccountCategory.Income)
            .Account("3500", "Finantstulud", AccountCategory.Income)
            .Account(EstonianAccounts.RealizedExchangeGains, "Kasum valuutakursi muutustest", AccountCategory.Income)
            .Account(EstonianAccounts.UnrealizedExchangeGains, "Realiseerimata kasum valuutakursi muutustest", AccountCategory.Income)
            // Expenses
            .Account(EstonianAccounts.Purchases, "Kaubad, materjal ja teenused", AccountCategory.Expense)
            .Account("4100", "Mitmesugused tegevuskulud", AccountCategory.Expense)
            .Account("4200", "Palgakulu", AccountCategory.Expense)
            .Account("4210", "Sotsiaalmaksu kulu", AccountCategory.Expense)
            .Account("4300", "Põhivara kulum", AccountCategory.Expense)
            .Account("4500", "Finantskulud", AccountCategory.Expense)
            .Account(EstonianAccounts.RealizedExchangeLosses, "Kahjum valuutakursi muutustest", AccountCategory.Expense)
            .Account(EstonianAccounts.UnrealizedExchangeLosses, "Realiseerimata kahjum valuutakursi muutustest", AccountCategory.Expense)
            .Account("4800", "Ettevõtte tulumaksu kulu", AccountCategory.Expense)
            .Account(EstonianAccounts.Rounding, "Ümardamine", AccountCategory.Expense)
            // VAT categories (KMS §15, §11). Report codes (vat_type, EMTA KMDTYYP) follow with #64.
            .TaxCategory(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, standard, general,
                EstonianAccounts.VatPayable, EstonianAccounts.VatDeductible)
            .TaxCategory(EstonianTaxCategories.Accommodation, "Majutusteenus", TaxTreatment.Normal,
                [new(new DateOnly(2009, 1, 1), 9m), new(new DateOnly(2025, 1, 1), 13m)], general,
                EstonianAccounts.VatPayable, EstonianAccounts.VatDeductible)
            .TaxCategory(EstonianTaxCategories.Reduced9, "Vähendatud määr (raamatud, ravimid)", TaxTreatment.Normal,
                [new(new DateOnly(2009, 1, 1), 9m)], general,
                EstonianAccounts.VatPayable, EstonianAccounts.VatDeductible)
            .TaxCategory(EstonianTaxCategories.Press, "Ajakirjandusväljaanded", TaxTreatment.Normal,
                [new(new DateOnly(2009, 1, 1), 9m), new(PressReducedFrom, 5m), new(new DateOnly(2025, 1, 1), 9m)], general,
                EstonianAccounts.VatPayable, EstonianAccounts.VatDeductible)
            .TaxCategory(EstonianTaxCategories.Zero, "Nullmääraga käive", TaxTreatment.ZeroRated, [], general)
            .TaxCategory(EstonianTaxCategories.Export, "Kauba eksport", TaxTreatment.ZeroRated, [], general)
            .TaxCategory(EstonianTaxCategories.EuGoods, "Kauba ühendusesisene käive", TaxTreatment.ZeroRated, [], euGoods)
            .TaxCategory(EstonianTaxCategories.EuServices, "Teenus teise liikmesriigi maksukohustuslasele", TaxTreatment.ReverseCharge, [], general,
                invoiceNote: "pöördmaksustamine")
            .TaxCategory(EstonianTaxCategories.Exempt, "Maksuvaba käive", TaxTreatment.Exempt, [], general)
            // Services supplied outside the EU (place of supply abroad, KMS §10): no Estonian VAT, reported apart (version 7).
            .TaxCategory(EstonianTaxCategories.OutsideScope, "Käibemaksu objektiks mitteolev käive (teenus väljaspool EL-i)", TaxTreatment.OutsideScope,
                [new(new DateOnly(2004, 5, 1), 0m)], general)
            .TaxCategory(EstonianTaxCategories.ReverseChargePurchase, "Pöördmaksustatav ost (teenused välismaalt)", TaxTreatment.ReverseCharge, standard, general,
                deductibleAccount: EstonianAccounts.VatDeductible, reverseChargePayableAccount: EstonianAccounts.ReverseChargeVatPayable)
            .TaxCategory(EstonianTaxCategories.ReverseChargeEuGoods, "Kauba ühendusesisene soetamine", TaxTreatment.ReverseCharge, standard, euGoods,
                deductibleAccount: EstonianAccounts.VatDeductible, reverseChargePayableAccount: EstonianAccounts.ReverseChargeVatPayable);

        // Posting groups: one receivables account; revenue and purchases by product group.
        (string Code, string Description)[] groups =
        [
            (EstonianPostingGroups.Domestic, "Kodumaised kliendid"),
            (EstonianPostingGroups.EuropeanUnion, "Kliendid teistes EL-i liikmesriikides"),
            (EstonianPostingGroups.Foreign, "Kliendid väljaspool EL-i"),
        ];
        foreach (var (code, description) in groups)
        {
            builder.CustomerPostingGroup(code, description, EstonianAccounts.Receivables);
        }

        // Vendor posting groups: one payables account (spec purchases P1). Purchase lines name their own expense account.
        builder
            .VendorPostingGroup(EstonianPostingGroups.Domestic, "Kodumaised tarnijad", EstonianAccounts.Payables)
            .VendorPostingGroup(EstonianPostingGroups.EuropeanUnion, "Tarnijad teistes EL-i liikmesriikides", EstonianAccounts.Payables)
            .VendorPostingGroup(EstonianPostingGroups.Foreign, "Tarnijad väljaspool EL-i", EstonianAccounts.Payables);

        // Product posting groups name the revenue lines of a sales document ("SI-1 Teenused").
        builder
            .ProductPostingGroup(EstonianPostingGroups.Services, "Teenused")
            .ProductPostingGroup(EstonianPostingGroups.Goods, "Kaubad");

        // A line's VAT category comes from what is sold or bought (spec vat-from-item, version 7): both groups default
        // to the standard rate, and a party's VAT treatment maps it. The reduced sales rates map like STANDARD (their
        // place of supply follows the buyer); ACCOMMODATION is never mapped (taxed where the property is). Goods bought
        // from outside the EU are not mapped: import VAT is on the customs declaration.
        builder
            .ProductGroupTaxDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard)
            .ProductGroupTaxDefault(EstonianPostingGroups.Goods, EstonianTaxCategories.Standard)
            .TaxTreatmentMapping(PartyVatTreatment.Eu, Version7MappingRows(PartyVatTreatment.Eu))
            .TaxTreatmentMapping(PartyVatTreatment.NonEu, Version7MappingRows(PartyVatTreatment.NonEu));

        foreach (var (code, _) in groups)
        {
            builder
                .GeneralPostingSetup(code, EstonianPostingGroups.Services, EstonianAccounts.Revenue, EstonianAccounts.Purchases)
                .GeneralPostingSetup(code, EstonianPostingGroups.Goods, EstonianAccounts.Revenue, EstonianAccounts.Purchases);
        }

        // Version 17, the inventory step (decision 71): finished goods, cost of products sold, PPV, standard revaluation
        // and the PRODUCTS group, only where the system has the inventory module.
        Gated(builder, InventoryRegistered, b => b
            .Account(EstonianAccounts.FinishedGoods, FinishedGoodsName, AccountCategory.Asset, directPosting: false)
            .Account(EstonianAccounts.CostOfProductsSold, CostOfProductsSoldName, AccountCategory.Expense)
            .Account(EstonianAccounts.PurchasePriceVariance, "Ostuhinna hälbed", AccountCategory.Expense)
            .Account(EstonianAccounts.StandardRevaluation, "Standardkulu ümberhindlus", AccountCategory.Expense)
            .ProductPostingGroup(EstonianPostingGroups.Products, "Valmistooted")
            .ProductGroupTaxDefault(EstonianPostingGroups.Products, EstonianTaxCategories.Standard)
            .GeneralPostingSetup(EstonianPostingGroups.Domestic, EstonianPostingGroups.Products, EstonianAccounts.Revenue, EstonianAccounts.CostOfProductsSold)
            // Version 22 (spec ee-products-vat-mapping, Option A): PRODUCTS sells abroad as GOODS does. The general setups
            // are additive (a company that has one keeps its own); the mappings are guarded updates a person accepts.
            .GeneralPostingSetup(EstonianPostingGroups.EuropeanUnion, EstonianPostingGroups.Products, EstonianAccounts.Revenue, EstonianAccounts.CostOfProductsSold)
            .GeneralPostingSetup(EstonianPostingGroups.Foreign, EstonianPostingGroups.Products, EstonianAccounts.Revenue, EstonianAccounts.CostOfProductsSold)
            .Step(ProductsMapping(PartyVatTreatment.Eu))
            .Step(ProductsMapping(PartyVatTreatment.NonEu))
            // Version 18 (M2): the finished goods adjustment account.
            .Account(EstonianAccounts.ProductsAdjustment, ProductsAdjustmentName, AccountCategory.Expense));

        // Version 17, the manufacturing step: WIP, production variances, abnormal loss and capitalisation.
        Gated(builder, ManufacturingRegistered, b => b
            .Account(EstonianAccounts.WorkInProgress, WorkInProgressName, AccountCategory.Asset, directPosting: false)
            .Account(EstonianAccounts.ProductionVariances, "Tootmise hälbed", AccountCategory.Expense)
            .Account(EstonianAccounts.AbnormalLoss, "Ebatavalised tootmiskaod", AccountCategory.Expense)
            .Account(EstonianAccounts.Capitalisation, "Toodangu kulude kapitaliseerimine varudesse", AccountCategory.Expense));

        builder
            .NumberSeries(EstonianNumberSeries.SalesInvoice, "SI-")
            .NumberSeries(EstonianNumberSeries.SalesCreditMemo, "SC-")
            .NumberSeries(EstonianNumberSeries.PurchaseInvoice, "PI-")
            .NumberSeries(EstonianNumberSeries.PurchaseCreditMemo, "PC-")
            .NumberSeries(EstonianNumberSeries.SalesQuote, "SQ-")
            .NumberSeries(EstonianNumberSeries.PaymentReceived, "PR-")
            .NumberSeries(EstonianNumberSeries.PaymentMade, "PM-")
            .NumberSeries(EstonianNumberSeries.GeneralJournal, "GJ-")
            .NumberSeries(EstonianNumberSeries.Revaluation, "RV-")
            .NumberSeries(EstonianNumberSeries.Customer, "C-", 4)
            .NumberSeries(EstonianNumberSeries.Vendor, "V-", 4)
            .NumberSeries(EstonianNumberSeries.BankPosting, "BP-")
            // Version 12 (spec inventory, "The pack upgrade of 1500"): an existing 1500 still as the pack made it loses
            // direct posting, then GOODS names it; a 1500 or 4000 the tenant changed leaves both steps out, so the
            // upgrade always commits and the setup page warns.
            .AccountUpdate(EstonianAccounts.Inventory, InventoryName, AccountCategory.Asset, directPosting: false, AdjustmentUsable)
            // The setup itself is additive, but it names 1500, so it waits while the 1500 update waits (spec
            // auto-pack-updates AP3).
            .Step(new SetupStep(
                "inventory-setup:" + EstonianPostingGroups.Goods,
                PackStepKind.Additive,
                id => new SetInventoryPostingSetup(
                    id, EstonianPostingGroups.Goods, EstonianAccounts.Inventory, EstonianAccounts.Purchases, EstonianAccounts.PurchasePriceVariance, EstonianAccounts.StandardRevaluation),
                GoodsSetupExists)
            {
                Requires = ["account-update:" + EstonianAccounts.Inventory + ":no-direct-posting"],
            })
            .NumberSeries(EstonianNumberSeries.Stock, "ST-")
            // Version 13 (spec orders): the order setup GOODS → 2110 / 1510 / 4000 / 4000, only where the system has the
            // orders module and both held accounts are as the pack makes them; otherwise the pack still applies.
            .Step(new SetupStep(
                "order-setup:" + EstonianPostingGroups.Goods,
                PackStepKind.Additive,
                id => new SetOrderPostingSetup(id, EstonianPostingGroups.Goods, EstonianAccounts.GoodsReceivedNotInvoiced, EstonianAccounts.ShippedNotInvoiced, EstonianAccounts.Purchases, EstonianAccounts.Purchases),
                GoodsOrderSetupExists))
            .NumberSeries(EstonianNumberSeries.PurchaseOrder, "PO-")
            .NumberSeries(EstonianNumberSeries.PurchaseReceipt, "GR-")
            // Version 14 (spec orders O2): sales orders and shipments.
            .NumberSeries(EstonianNumberSeries.SalesOrder, "SO-")
            .NumberSeries(EstonianNumberSeries.Shipment, "SH-")
            // Version 15 (spec costing, part B): cost adjustment entries.
            .NumberSeries(EstonianNumberSeries.CostAdjustment, "CA-")
            // Version 16 (spec orders O3): return shipments to vendors and return receipts from customers.
            .NumberSeries(EstonianNumberSeries.PurchaseReturn, "PRT-")
            .NumberSeries(EstonianNumberSeries.SalesReturn, "SRT-")
            // Version 17 (spec manufacturing, "Localization"), the inventory step: PPV and revaluation on a GOODS setup
            // still as the pack made it, the PRODUCTS setup and the standard revaluation series.
            .Step(new SetupStep(
                "inventory-setup-standard:" + EstonianPostingGroups.Goods,
                PackStepKind.Modifying, // changes the GOODS setup the company already has
                id => new SetInventoryPostingSetup(
                    id, EstonianPostingGroups.Goods, EstonianAccounts.Inventory, EstonianAccounts.Purchases, EstonianAccounts.PurchasePriceVariance, EstonianAccounts.StandardRevaluation),
                GoodsStandardUpdateSkipped))
            .Step(new SetupStep(
                "inventory-setup:" + EstonianPostingGroups.Products,
                PackStepKind.Additive,
                id => new SetInventoryPostingSetup(
                    id, EstonianPostingGroups.Products, EstonianAccounts.FinishedGoods, EstonianAccounts.Purchases, EstonianAccounts.PurchasePriceVariance, EstonianAccounts.StandardRevaluation),
                ProductsSetupExists));
        Gated(builder, InventoryRegistered, b => b.NumberSeries(EstonianNumberSeries.StandardRevaluation, "SV-"));

        // The orders step: PRODUCTS → GRNI 2110, SNI 1510, COGS 4030, price difference 4000 (review M10).
        builder.Step(new SetupStep(
            "order-setup:" + EstonianPostingGroups.Products,
            PackStepKind.Additive,
            id => new SetOrderPostingSetup(
                id, EstonianPostingGroups.Products, EstonianAccounts.GoodsReceivedNotInvoiced, EstonianAccounts.ShippedNotInvoiced, EstonianAccounts.CostOfProductsSold, EstonianAccounts.Purchases),
            ProductsOrderSetupExists));

        // The manufacturing step (manufacturing.registered): GOODS and PRODUCTS → WIP 1520, every variance 4050, abnormal
        // loss 4070; applied labour and machine 4400; series MO and MP.
        builder
            .Step(ManufacturingSetup(EstonianPostingGroups.Goods))
            .Step(ManufacturingSetup(EstonianPostingGroups.Products))
            .Step(new SetupStep(
                "manufacturing-settings",
                PackStepKind.Additive,
                id => new SetManufacturingSettings(id, EstonianAccounts.Capitalisation, EstonianAccounts.Capitalisation),
                ManufacturingSettingsExist));
        Gated(builder, ManufacturingRegistered, b => b
            .NumberSeries(EstonianNumberSeries.ProductionOrder, "MO-")
            .NumberSeries(EstonianNumberSeries.ProductionPosting, "MP-"));

        // Version 18 (manufacturing M2), the inventory step: PRODUCTS adjustment and revaluation on 4080.
        builder.Step(new SetupStep(
            "inventory-setup-adjustment:" + EstonianPostingGroups.Products,
            PackStepKind.Modifying, // a guarded update of a record the company already has: a person confirms it
            id => new SetInventoryPostingSetup(
                id, EstonianPostingGroups.Products, EstonianAccounts.FinishedGoods, EstonianAccounts.ProductsAdjustment, EstonianAccounts.PurchasePriceVariance, EstonianAccounts.ProductsAdjustment),
            ProductsAdjustmentSkipped));

        // Version 18, the manufacturing step: the capitalisation account and the GOODS consumption pair (I-M9).
        builder
            .Step(new SetupStep(
                "manufacturing-settings-capitalisation",
                PackStepKind.Modifying, // a guarded update of a record the company already has: a person confirms it
                id => new SetManufacturingSettings(id, EstonianAccounts.Capitalisation, EstonianAccounts.Capitalisation, EstonianAccounts.Capitalisation),
                CapitalisationSkipped))
            .Step(new SetupStep(
                "inventory-setup-consumption:" + EstonianPostingGroups.Goods,
                PackStepKind.Modifying, // a guarded update of a record the company already has: a person confirms it
                id => new SetInventoryPostingSetup(
                    id, EstonianPostingGroups.Goods, EstonianAccounts.Inventory, EstonianAccounts.Purchases, EstonianAccounts.PurchasePriceVariance, EstonianAccounts.StandardRevaluation, EstonianAccounts.Purchases),
                GoodsConsumptionSkipped));

        // Version 19 (spec year-end-close YE4, erratum YEE20): the year-end result account on a ledger setup that has none.
        // It changes a record the company already has, so the automatic update holds it until an admin applies the pack.
        builder.Step(new SetupStep(
            "ledger-setup:year-end-result-account",
            PackStepKind.Modifying, // a guarded update of a record the company already has: a person confirms it
            id => new SetLedgerSetup(id, YearEndResultAccount: EstonianAccounts.YearEndResult),
            YearEndResultAccountSkipped));

        // Version 20 (spec vat-returns-history "EE pack v20", E6): the 2022-01-01 row versions 1–19 made at 5 % goes back
        // to 9 %. The last step of the pack; it changes the PRESS category the company already has, so a person confirms it.
        builder.Step(new SetupStep(
            "tax-rate-correction:" + EstonianTaxCategories.Press + ":2022-01-01",
            PackStepKind.Modifying, // a rate row changes the VAT of later documents: a person confirms it
            id => new SetTaxRate(id, EstonianTaxCategories.Press, PressReducedBefore20, 9m),
            PressCorrectionSkipped)
        {
            Requires = [FormattableString.Invariant($"tax-rate:{EstonianTaxCategories.Press}:{PressReducedFrom:yyyy-MM-dd}")],
        });

        // Version 21 (planning P3): the proposal set series PLN, only with the planning module.
        Gated(builder, PlanningRegistered, b => b.NumberSeries(EstonianNumberSeries.PlanningProposals, "PLN-"));
        return builder.Build();
    }

    /// <summary>
    /// Version 7's rows of a treatment's mapping, in their order (spec vat-from-item): the base mapping step sends them, and
    /// version 22's PRODUCTS step sends them first and guards on them, so the two cannot drift.
    /// </summary>
    private static TaxTreatmentMappingRow[] Version7MappingRows(PartyVatTreatment treatment)
    {
        string[] salesMapped = [EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Press];
        return treatment == PartyVatTreatment.Eu
            ?
            [
                .. salesMapped.SelectMany(c => new TaxTreatmentMappingRow[]
                {
                    new(TaxDirection.Sales, c, EstonianTaxCategories.EuServices, EstonianPostingGroups.Services),
                    new(TaxDirection.Sales, c, EstonianTaxCategories.EuGoods, EstonianPostingGroups.Goods),
                }),
                new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianPostingGroups.Services),
                new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargeEuGoods, EstonianPostingGroups.Goods),
            ]
            :
            [
                .. salesMapped.SelectMany(c => new TaxTreatmentMappingRow[]
                {
                    new(TaxDirection.Sales, c, EstonianTaxCategories.OutsideScope, EstonianPostingGroups.Services),
                    new(TaxDirection.Sales, c, EstonianTaxCategories.Export, EstonianPostingGroups.Goods),
                }),
                new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianPostingGroups.Services),
            ];
    }

    /// <summary>
    /// Version 22's whole table of a treatment (spec ee-products-vat-mapping, Option A): version 7's rows in their order,
    /// then the GOODS rows with the group changed to PRODUCTS (eu: sales STANDARD, REDUCED-9, PRESS → EU-GOODS and purchase
    /// STANDARD → RC-EU-GOODS; non-eu: sales STANDARD, REDUCED-9, PRESS → EXPORT). Products are goods for VAT (KMS §2(1)).
    /// </summary>
    private static TaxTreatmentMappingRow[] Version22MappingRows(PartyVatTreatment treatment)
    {
        var version7 = Version7MappingRows(treatment);
        return
        [
            .. version7,
            .. version7.Where(r => r.ProductGroup == EstonianPostingGroups.Goods).Select(r => r with { ProductGroup = EstonianPostingGroups.Products }),
        ];
    }

    /// <summary>
    /// Version 22's step <c>tax-treatment-mapping-products:{treatment}</c>: sets the whole version-22 table. Modifying: on an
    /// existing company it changes what the VAT return declares, so a person accepts it. Gated on inventory (where PRODUCTS
    /// exists or the PRODUCTS group step makes it in the same apply) and guarded by <see cref="ProductsMappingSkipped"/>.
    /// </summary>
    private static SetupStep ProductsMapping(PartyVatTreatment treatment)
    {
        var table = Version22MappingRows(treatment);
        return new SetupStep(
            "tax-treatment-mapping-products:" + TaxCategoryDefaults.Code(treatment),
            PackStepKind.Modifying, // replaces a mapping the company already has: a person confirms it
            id => new SetTaxTreatmentMapping(id, treatment, table),
            (company, reads) => ProductsMappingSkipped(company, treatment, reads));
    }

    /// <summary>
    /// The version 22 mapping step runs only on a mapping that is exactly version 7's rows in their order, or on none yet
    /// (the base mapping step makes version 7's in the same apply). It is skipped (complete) when the mapping already is the
    /// version-22 table, and skipped when the company changed its mapping in any other way: the pack never overwrites a
    /// company's own mapping; such a company maps PRODUCTS itself (<c>tax.set-treatment-mapping</c>).
    /// </summary>
    private static bool ProductsMappingSkipped(CompanyId company, PartyVatTreatment treatment, IReadContext reads) =>
        reads.Use<TaxTreatmentMappingState, bool>(
            FinanceStreams.TaxTreatmentMapping(company, treatment),
            s => s is not null && !s.Rows.SequenceEqual(Version7MappingRows(treatment)));

    /// <summary>The first day of PRESS's 5 % rate (S11): 1 Aug 2022, from pack version 20. A property, not a field: <see cref="Pack"/> is built before later static fields are set.</summary>
    private static DateOnly PressReducedFrom => new(2022, 8, 1);

    /// <summary>The first day of PRESS's 5 % rate in pack versions 1–19, which version 20 sets back to 9 %.</summary>
    private static DateOnly PressReducedBefore20 => new(2022, 1, 1);

    /// <summary>
    /// The version 20 correction runs only while PRESS has a row from 2022-01-01 at exactly 5 %, as versions 1–19 made it;
    /// it is skipped when PRESS does not exist, has no such row, or the tenant changed that row's rate.
    /// </summary>
    private static bool PressCorrectionSkipped(CompanyId company, IReadContext reads) =>
        reads.Use<TaxCategoryState, bool>(
            FinanceStreams.TaxCategory(company, EstonianTaxCategories.Press),
            s => s is null || !s.Rates.Any(r => r.ValidFrom == PressReducedBefore20 && r.Percent == 5m));

    private const string FinishedGoodsName = "Valmistoodang";

    private const string ProductsAdjustmentName = "Valmistoodangu varude korrigeerimine";

    /// <summary>
    /// The version 18 update of PRODUCTS runs only with inventory and 4080 usable, on a PRODUCTS setup exactly as version 17
    /// made it (1530 / 4000 / 4040 / 4060), or with none yet where version 17's step makes it in the same apply.
    /// </summary>
    private static bool ProductsAdjustmentSkipped(CompanyId company, IReadContext reads)
    {
        if (!InventoryRegistered(company, reads) || !DirectUsable(company, EstonianAccounts.ProductsAdjustment, reads))
        {
            return true;
        }

        var setup = reads.Use<InventoryPostingSetupState, InventoryPostingSetupState?>(InventoryStreams.PostingSetup(company, EstonianPostingGroups.Products), s => s);
        return setup is null
            ? ProductsSetupExists(company, reads)
            : !(setup.InventoryAccount == EstonianAccounts.FinishedGoods
                && setup.AdjustmentAccount == EstonianAccounts.Purchases
                && setup.PurchasePriceVarianceAccount == EstonianAccounts.PurchasePriceVariance
                && setup.StandardRevaluationAccount == EstonianAccounts.StandardRevaluation
                && setup.ProductionConsumptionAccount is null);
    }

    /// <summary>The version 18 capitalisation runs with manufacturing and 4400 usable, on settings as version 17 made them (4400 / 4400, none) or none yet.</summary>
    private static bool CapitalisationSkipped(CompanyId company, IReadContext reads)
    {
        if (!ManufacturingRegistered(company, reads) || !DirectUsable(company, EstonianAccounts.Capitalisation, reads))
        {
            return true;
        }

        var settings = reads.Use<ManufacturingSettingsState, ManufacturingSettingsState?>(ManufacturingStreams.Settings(company), s => s);
        return settings is not null
            && !(settings.AppliedLabourAccount == EstonianAccounts.Capitalisation
                && settings.AppliedMachineAccount == EstonianAccounts.Capitalisation
                && settings.CapitalisationAccount is null);
    }

    /// <summary>
    /// The version 18 GOODS consumption pair runs with manufacturing and inventory, on a GOODS setup exactly as version 17
    /// made it (1500 / 4000 / 4040 / 4060) or with none yet where the earlier steps make it in the same apply.
    /// </summary>
    private static bool GoodsConsumptionSkipped(CompanyId company, IReadContext reads)
    {
        if (!ManufacturingRegistered(company, reads) || !InventoryRegistered(company, reads) || !AdjustmentUsable(company, reads))
        {
            return true;
        }

        var setup = reads.Use<InventoryPostingSetupState, InventoryPostingSetupState?>(InventoryStreams.PostingSetup(company, EstonianPostingGroups.Goods), s => s);
        return setup is null
            ? GoodsSetupExists(company, reads)
            : !(setup.InventoryAccount == EstonianAccounts.Inventory
                && setup.AdjustmentAccount == EstonianAccounts.Purchases
                && setup.PurchasePriceVarianceAccount == EstonianAccounts.PurchasePriceVariance
                && setup.StandardRevaluationAccount == EstonianAccounts.StandardRevaluation
                && setup.ProductionConsumptionAccount is null);
    }

    private const string CostOfProductsSoldName = "Müüdud valmistoodangu kulu";

    private const string WorkInProgressName = "Lõpetamata toodang";

    private static bool InventoryRegistered(CompanyId company, IReadContext reads) => reads.Provide(InventorySlots.Registered, company);

    private static bool ManufacturingRegistered(CompanyId company, IReadContext reads) => reads.Provide(ManufacturingSlots.Registered, company);

    /// <summary>
    /// True when the planning module is in the system. The pack names its slot by name only (<c>planning.registered</c>,
    /// the slot Planning provides), so the localization takes no reference to Planning.
    /// </summary>
    private static readonly ProviderSlot<CompanyId, bool> PlanningSlot = ProviderSlot.Chained<CompanyId, bool>("planning.registered", _ => false);

    private static bool PlanningRegistered(CompanyId company, IReadContext reads) => reads.Provide(PlanningSlot, company);

    /// <summary>The steps of <paramref name="steps"/>, each skipped as well when the owning module is not in the system.</summary>
    private static IEnumerable<SetupStep> Gate(Func<CompanyId, IReadContext, bool> registered, SetupPackBuilder steps) =>
        steps.Build().Steps.Select(s => s with { Exists = (company, reads) => !registered(company, reads) || s.Exists(company, reads) });

    private static void Gated(SetupPackBuilder builder, Func<CompanyId, IReadContext, bool> registered, Func<SetupPackBuilder, SetupPackBuilder> add)
    {
        foreach (var step in Gate(registered, add(new SetupPackBuilder(EstonianLocalizationModule.PackCode, Version, null))))
        {
            builder.Step(step);
        }
    }

    /// <summary>
    /// The version 19 step runs only with the ledger module, on a ledger setup without a year-end result account, with
    /// 2990 as <c>ledger-setup.set</c> would accept it (equity, not blocked, direct posting, no control account), so the
    /// apply never fails on it. It never overwrites an account the company has set (YEE25 ruling 3); a company without a
    /// ledger setup gets 2990 from the ledger slot when the pack's ledger setup is made.
    /// </summary>
    private static bool YearEndResultAccountSkipped(CompanyId company, IReadContext reads) =>
        !reads.Provide(LedgerSlots.Registered, company)
        || reads.Use<LedgerSetupState, bool>(LedgerStreams.Setup(company), s => s is null || s.YearEndResultAccount is not null)
        || !LedgerSetupRules.CanBeYearEndResultAccount(company, EstonianAccounts.YearEndResult, reads);

    /// <summary>An expense account the pack names on a setup: created now, or existing unblocked with direct posting.</summary>
    private static bool DirectUsable(CompanyId company, string number, IReadContext reads) =>
        reads.Use<AccountState, bool>(FinanceStreams.Account(company, number), a => a is null || (!a.Blocked && a.DirectPosting));

    /// <summary>
    /// The update of an existing GOODS setup runs only with inventory, while GOODS is exactly as version 12 made it
    /// (1500 / 4000 and neither standard account) and 4040 and 4060 can be named; a GOODS setup the tenant changed is left
    /// alone, so the upgrade always commits.
    /// </summary>
    private static bool GoodsStandardUpdateSkipped(CompanyId company, IReadContext reads) =>
        !InventoryRegistered(company, reads)
        || !reads.Use<InventoryPostingSetupState, bool>(
            InventoryStreams.PostingSetup(company, EstonianPostingGroups.Goods),
            s => s is not null
                && s.InventoryAccount == EstonianAccounts.Inventory
                && s.AdjustmentAccount == EstonianAccounts.Purchases
                && s.PurchasePriceVarianceAccount is null
                && s.StandardRevaluationAccount is null)
        || !StandardAccountsUsable(company, reads);

    private static bool StandardAccountsUsable(CompanyId company, IReadContext reads) =>
        DirectUsable(company, EstonianAccounts.PurchasePriceVariance, reads) && DirectUsable(company, EstonianAccounts.StandardRevaluation, reads);

    /// <summary>The PRODUCTS inventory setup is skipped without inventory, when it exists, or unless 1530 is held as the pack makes it and 4000, 4040 and 4060 can be named.</summary>
    private static bool ProductsSetupExists(CompanyId company, IReadContext reads) =>
        !InventoryRegistered(company, reads)
        || reads.Use<InventoryPostingSetupState, bool>(InventoryStreams.PostingSetup(company, EstonianPostingGroups.Products), s => s is not null)
        || !(HeldUsable(company, EstonianAccounts.FinishedGoods, FinishedGoodsName, AccountCategory.Asset, null, reads)
            && AdjustmentUsable(company, reads)
            && StandardAccountsUsable(company, reads));

    /// <summary>The PRODUCTS order setup is skipped without orders, when it exists, or unless 2110 and 1510 are held as the pack makes them and 4030 and 4000 can be named.</summary>
    private static bool ProductsOrderSetupExists(CompanyId company, IReadContext reads) =>
        !reads.Provide(OrderSlots.Registered, company)
        || reads.Get<OrderPostingSetupState>(OrderStreams.PostingSetup(company, EstonianPostingGroups.Products)) is not null
        || !(HeldUsable(company, EstonianAccounts.GoodsReceivedNotInvoiced, GoodsReceivedNotInvoicedName, AccountCategory.Liability, OrdersModule.ModuleName, reads)
            && HeldUsable(company, EstonianAccounts.ShippedNotInvoiced, ShippedNotInvoicedName, AccountCategory.Asset, OrdersModule.ModuleName, reads)
            && DirectUsable(company, EstonianAccounts.CostOfProductsSold, reads)
            && AdjustmentUsable(company, reads));

    /// <summary>
    /// The manufacturing setup of a group: skipped without manufacturing, when it exists, or unless 1520 is held as the pack
    /// makes it (another use only as Manufacturing's WIP) and 4050 and 4070 can be named.
    /// </summary>
    private static SetupStep ManufacturingSetup(string group) => new(
        "manufacturing-setup:" + group,
        PackStepKind.Additive,
        id => new SetManufacturingPostingSetup(
            id,
            group,
            EstonianAccounts.WorkInProgress,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.ProductionVariances,
            EstonianAccounts.AbnormalLoss),
        (company, reads) =>
            !ManufacturingRegistered(company, reads)
            || reads.Use<ManufacturingPostingSetupState, bool>(ManufacturingStreams.PostingSetup(company, group), s => s is not null)
            || !(HeldUsable(company, EstonianAccounts.WorkInProgress, WorkInProgressName, AccountCategory.Asset, ManufacturingModule.ModuleName, reads)
                && DirectUsable(company, EstonianAccounts.ProductionVariances, reads)
                && DirectUsable(company, EstonianAccounts.AbnormalLoss, reads)));

    private static bool ManufacturingSettingsExist(CompanyId company, IReadContext reads) =>
        !ManufacturingRegistered(company, reads)
        || reads.Use<ManufacturingSettingsState, bool>(ManufacturingStreams.Settings(company), s => s is not null)
        || !DirectUsable(company, EstonianAccounts.Capitalisation, reads);

    private const string InventoryName = "Varud";

    private const string ShippedNotInvoicedName = "Lähetatud arveteta kaubad";

    private const string GoodsReceivedNotInvoicedName = "Saabunud arveteta kaubad";

    /// <summary>The inventory setups the pack's version 12 makes: GOODS → 1500 / 4000.</summary>
    internal static IReadOnlyList<InventoryPackSetup> InventorySetups { get; } =
        [new InventoryPackSetup(EstonianPostingGroups.Goods, EstonianAccounts.Inventory, EstonianAccounts.Purchases)];

    /// <summary>The first pack version with the inventory setup.</summary>
    internal const int InventoryVersion = 12;

    /// <summary>The inventory setups the pack's version 17 adds: PRODUCTS → 1530 / 4000.</summary>
    internal static IReadOnlyList<InventoryPackSetup> ProductsSetups { get; } =
        [new InventoryPackSetup(EstonianPostingGroups.Products, EstonianAccounts.FinishedGoods, EstonianAccounts.Purchases)];

    /// <summary>The first pack version with the PRODUCTS inventory setup.</summary>
    internal const int ProductsVersion = 17;

    /// <summary>
    /// The GOODS setup step is skipped when the setup exists, when the system has no inventory module, or unless 1500 is
    /// pack-shaped (<see cref="InventoryPackShaped"/>) and 4000 can be its adjustment account (<see cref="AdjustmentUsable"/>).
    /// Both checks read committed state, so the plan's order of evaluation does not matter.
    /// </summary>
    private static bool GoodsSetupExists(CompanyId company, IReadContext reads) =>
        !reads.Provide(InventorySlots.Registered, company)
        || reads.Use<InventoryPostingSetupState, bool>(InventoryStreams.PostingSetup(company, EstonianPostingGroups.Goods), s => s is not null)
        || !(InventoryPackShaped(company, reads) && AdjustmentUsable(company, reads) && StandardAccountsUsable(company, reads));

    /// <summary>
    /// 1500 is pack-shaped when the pack creates it now (it does not exist yet), or it exists unblocked with the pack's name
    /// and category and no use in <c>account.uses</c>, whether it still allows direct posting (the guarded update turns it
    /// off) or already does not.
    /// </summary>
    private static bool InventoryPackShaped(CompanyId company, IReadContext reads)
    {
        var account = reads.Use<AccountState, AccountState?>(FinanceStreams.Account(company, EstonianAccounts.Inventory), a => a);
        if (account is null)
        {
            return true;
        }

        return !account.Blocked
            && account.Name == InventoryName
            && account.Category == AccountCategory.Asset
            && !reads.Provide(FinanceSlots.AccountUses, company).Any(u => u.Account == EstonianAccounts.Inventory);
    }

    /// <summary>
    /// The GOODS order setup step is skipped when the system has no orders module, when the setup exists, or unless 2110 and
    /// 1510 are held as the pack makes them (no direct posting, not blocked, or created now) and 4000 allows direct posting.
    /// </summary>
    private static bool GoodsOrderSetupExists(CompanyId company, IReadContext reads) =>
        !reads.Provide(OrderSlots.Registered, company)
        || reads.Get<OrderPostingSetupState>(OrderStreams.PostingSetup(company, EstonianPostingGroups.Goods)) is not null
        || !(HeldUsable(company, EstonianAccounts.GoodsReceivedNotInvoiced, GoodsReceivedNotInvoicedName, AccountCategory.Liability, OrdersModule.ModuleName, reads)
            && HeldUsable(company, EstonianAccounts.ShippedNotInvoiced, ShippedNotInvoicedName, AccountCategory.Asset, OrdersModule.ModuleName, reads)
            && AdjustmentUsable(company, reads));

    /// <summary>
    /// A held account as the pack makes it: created now, or existing unblocked with the pack's name and category, without
    /// direct posting and without another use (as <see cref="InventoryPackShaped"/> checks 1500).
    /// </summary>
    private static bool HeldUsable(CompanyId company, string number, string name, AccountCategory category, string? owner, IReadContext reads) =>
        reads.Use<AccountState, bool>(FinanceStreams.Account(company, number), a => a is null || (!a.Blocked && !a.DirectPosting && a.Name == name && a.Category == category))
        && !reads.Provide(FinanceSlots.AccountUses, company).Any(u => u.Account == number && u.Owner != owner);

    /// <summary>4000 can be the adjustment account: the pack creates it now, or it exists unblocked and allows direct posting.</summary>
    private static bool AdjustmentUsable(CompanyId company, IReadContext reads) =>
        reads.Use<AccountState, bool>(FinanceStreams.Account(company, EstonianAccounts.Purchases), a => a is null || (!a.Blocked && a.DirectPosting));
}
