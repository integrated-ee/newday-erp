using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing;

/// <summary>The stable error codes of manufacturing (docs/specs/manufacturing.md, "New error codes"). Never rename or reuse a shipped code.</summary>
public static class ManufacturingErrors
{
    /// <summary>The work center code is not 1–20 characters of the code alphabet.</summary>
    [Text("en", "The work center code must be 1–20 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Töökeskuse kood peab olema 1–20 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string WorkCenterCodeInvalid = "work-center.code-invalid";

    /// <summary>The name is blank or longer than 100 characters.</summary>
    [Text("en", "The work center needs a name of at most 100 characters.")]
    [Text("et", "Töökeskusel peab olema nimetus, kuni 100 märki.")]
    public const string WorkCenterNameRequired = "work-center.name-required";

    /// <summary>A subcontract work center names no existing, unblocked vendor.</summary>
    [Text("en", "A subcontract work center needs an existing vendor that is not blocked.")]
    [Text("et", "Allhanke töökeskusel peab olema olemasolev blokeerimata hankija.")]
    public const string WorkCenterVendorRequired = "work-center.vendor-required";

    /// <summary>A subcontract work center has rates.</summary>
    [Text("en", "A subcontract work center has no labour or machine rates; its operations carry a subcontract price.")]
    [Text("et", "Allhanke töökeskusel pole tööjõu- ega masinatöö määrasid; selle operatsioonidel on allhanke hind.")]
    public const string WorkCenterRatesNotUsed = "work-center.rates-not-used";

    /// <summary>A rate is negative or has more than 6 decimals.</summary>
    [Text("en", "A rate must be at least 0 with at most 6 decimals.")]
    [Text("et", "Määr peab olema vähemalt 0 ja kuni 6 komakohaga.")]
    public const string WorkCenterRateInvalid = "work-center.rate-invalid";

    /// <summary>A rate version changes or drops a stored one, or does not start after the last one (arg <c>lastValidFrom</c>).</summary>
    [Text("en", "Stored rate versions cannot change; a new rate version starts after {lastValidFrom}.")]
    [Text("et", "Salvestatud määrade versioone ei saa muuta; uus versioon algab pärast {lastValidFrom}.")]
    public const string WorkCenterRateVersionPast = "work-center.rate-version-past";

    /// <summary>The work center has no rate on the date (arg <c>date</c>).</summary>
    [Text("en", "The work center has no rate valid on {date}.")]
    [Text("et", "Töökeskusel pole kuupäeval {date} kehtivat määra.")]
    [NextStep("en", "Add a rate version valid on {date}.")]
    [NextStep("et", "Lisa määrade versioon, mis kehtib kuupäeval {date}.")]
    public const string WorkCenterNoRate = "work-center.no-rate";

    /// <summary>No work center has the code (arg <c>workCenter</c>).</summary>
    [Text("en", "There is no work center {workCenter}.")]
    [Text("et", "Töökeskust {workCenter} pole.")]
    public const string WorkCenterNotFound = "work-center.not-found";

    /// <summary>The work center is blocked (arg <c>workCenter</c>).</summary>
    [Text("en", "Work center {workCenter} is blocked.")]
    [Text("et", "Töökeskus {workCenter} on blokeeritud.")]
    public const string WorkCenterBlocked = "work-center.blocked";

    /// <summary>The overhead rule code is not 1–20 characters of the code alphabet.</summary>
    [Text("en", "The overhead rule code must be 1–20 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Üldkulu reegli kood peab olema 1–20 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string OverheadRuleCodeInvalid = "overhead-rule.code-invalid";

    /// <summary>A material-percent or per-unit rule names no item or product group.</summary>
    [Text("en", "A material-percent or per-unit rule names an item or a product group.")]
    [Text("et", "Materjali protsendi või ühiku põhine reegel nimetab kauba või tootegrupi.")]
    public const string OverheadRuleScopeRequired = "overhead-rule.scope-required";

    /// <summary>A fixed rule names 1–20 existing expense accounts, and no (account, filter) pair overlaps another fixed rule's.</summary>
    [Text("en", "A fixed rule names 1 to 20 existing expense accounts, none overlapping another fixed rule's.")]
    [Text("et", "Püsiüldkulu reegel nimetab 1–20 olemasolevat kulukontot, mis ei kattu teise püsireegli kontodega.")]
    public const string OverheadRuleExpenseAccountsInvalid = "overhead-rule.expense-accounts-invalid";

    /// <summary>A work-center-hour rule names no work center.</summary>
    [Text("en", "A work-center-hour rule names a work center.")]
    [Text("et", "Töökeskuse tunni põhine reegel nimetab töökeskuse.")]
    public const string OverheadRuleWorkCenterRequired = "overhead-rule.work-center-required";

    /// <summary>The rate is negative or has more than 6 decimals.</summary>
    [Text("en", "The rate must be at least 0 with at most 6 decimals.")]
    [Text("et", "Määr peab olema vähemalt 0 ja kuni 6 komakohaga.")]
    public const string OverheadRuleRateInvalid = "overhead-rule.rate-invalid";

    /// <summary>A version code is not 1–20 characters of the code alphabet.</summary>
    [Text("en", "The version code must be 1–20 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Versiooni kood peab olema 1–20 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string VersionCodeInvalid = "bom.version-code-invalid";

    /// <summary>A BOM version has no lines.</summary>
    [Text("en", "A BOM version needs at least one line.")]
    [Text("et", "Koosluse versioonil peab olema vähemalt üks rida.")]
    public const string BomLinesRequired = "bom.lines-required";

    /// <summary>The BOM version is certified, so it cannot change (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "BOM version {version} of {item} is certified and cannot change.")]
    [Text("et", "Kauba {item} koosluse versioon {version} on kinnitatud ja seda ei saa muuta.")]
    [NextStep("en", "Save the change as a new BOM version.")]
    [NextStep("et", "Salvesta muudatus uue koosluse versioonina.")]
    public const string BomVersionCertified = "bom.version-certified";

    /// <summary>Certifying would put an item that is not average into a production cycle (args <c>item</c>, <c>path</c>).</summary>
    [Text("en", "{item} would be part of a production cycle ({path}); only items with average cost can be.")]
    [Text("et", "Kaup {item} jääks tootmistsüklisse ({path}); tsüklis saavad olla ainult keskmise kuluga kaubad.")]
    public const string BomCycleMethod = "bom.cycle-method";

    /// <summary>A returned output names an item that is not one of the BOM's inputs.</summary>
    [Text("en", "A returned output gives back one of the BOM's input items.")]
    [Text("et", "Tagastatav väljund tagastab ühe koosluse sisendkaupadest.")]
    public const string BomReturnedComponentInvalid = "bom.returned-component-invalid";

    /// <summary>A quantity is not above 0 or has more than 6 decimals.</summary>
    [Text("en", "The quantity must be above 0 with at most 6 decimals.")]
    [Text("et", "Kogus peab olema suurem kui 0 ja kuni 6 komakohaga.")]
    public const string BomQuantityInvalid = "bom.quantity-invalid";

    /// <summary>A scrap percentage is outside 0–100 or has more than 2 decimals.</summary>
    [Text("en", "The scrap percentage must be 0–100 with at most 2 decimals.")]
    [Text("et", "Praagi protsent peab olema 0–100 ja kuni 2 komakohaga.")]
    public const string BomScrapInvalid = "bom.scrap-invalid";

    /// <summary>A co-product BOM's first output is not its own item.</summary>
    [Text("en", "The first output of a co-product BOM is the BOM's own item.")]
    [Text("et", "Kaasväljunditega koosluse esimene väljund on koosluse enda kaup.")]
    public const string BomPrimaryOutput = "bom.primary-output";

    /// <summary>A co-product BOM has no co-product with a weight above 0.</summary>
    [Text("en", "A co-product BOM needs at least one co-product with a weight above 0.")]
    [Text("et", "Kaasväljunditega kooslusel peab olema vähemalt üks kaastoode kaaluga üle 0.")]
    public const string BomNoCoProduct = "bom.no-co-product";

    /// <summary>A by-product has no fixed value of at least 0.</summary>
    [Text("en", "Every by-product has a fixed value of at least 0.")]
    [Text("et", "Igal kõrvalsaadusel on fikseeritud väärtus vähemalt 0.")]
    public const string BomFixedValueRequired = "bom.fixed-value-required";

    /// <summary>No BOM version has the code (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "{item} has no BOM version {version}.")]
    [Text("et", "Kaubal {item} pole koosluse versiooni {version}.")]
    public const string BomNotFound = "bom.not-found";

    /// <summary>A version is in a status the command does not take (args <c>version</c>, <c>status</c>).</summary>
    [Text("en", "Version {version} is {status}.")]
    [Text("et", "Versioon {version} on olekus {status}.")]
    public const string VersionStatusInvalid = "bom.version-status-invalid";

    /// <summary>A routing version has no operations.</summary>
    [Text("en", "A routing version needs at least one operation.")]
    [Text("et", "Marsruudi versioonil peab olema vähemalt üks operatsioon.")]
    public const string RoutingOperationsRequired = "routing.operations-required";

    /// <summary>An operation number is outside 1–9999.</summary>
    [Text("en", "An operation number is 1–9999.")]
    [Text("et", "Operatsiooni number on 1–9999.")]
    public const string RoutingOperationNoInvalid = "routing.operation-no-invalid";

    /// <summary>Hours or crew on a subcontract operation, or invalid hours or crew on an internal one.</summary>
    [Text("en", "Hours and crew size are for operations at internal work centers, at least 0 with at most 6 decimals.")]
    [Text("et", "Tunnid ja meeskonna suurus on sisemiste töökeskuste operatsioonidel, vähemalt 0 ja kuni 6 komakohaga.")]
    public const string RoutingHoursNotUsed = "routing.hours-not-used";

    /// <summary>A subcontract price on an internal operation, or a subcontract operation without a valid price.</summary>
    [Text("en", "A subcontract price, at least 0 with at most 6 decimals, is for operations at subcontract work centers only.")]
    [Text("et", "Allhanke hind, vähemalt 0 ja kuni 6 komakohaga, on ainult allhanke töökeskuste operatsioonidel.")]
    public const string RoutingSubcontractPriceNotUsed = "routing.subcontract-price-not-used";

    /// <summary>Two operations have the same number (arg <c>operationNo</c>).</summary>
    [Text("en", "Operation {operationNo} appears twice.")]
    [Text("et", "Operatsioon {operationNo} on kaks korda.")]
    public const string RoutingOperationDuplicate = "routing.operation-duplicate";

    /// <summary>The standard lot size is not above 0 or has more than 6 decimals.</summary>
    [Text("en", "The standard lot size must be above 0 with at most 6 decimals.")]
    [Text("et", "Standardpartii suurus peab olema suurem kui 0 ja kuni 6 komakohaga.")]
    public const string RoutingLotSizeInvalid = "routing.lot-size-invalid";

    /// <summary>The routing version is certified, so it cannot change (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "Routing version {version} of {item} is certified and cannot change.")]
    [Text("et", "Kauba {item} marsruudi versioon {version} on kinnitatud ja seda ei saa muuta.")]
    [NextStep("en", "Save the change as a new routing version.")]
    [NextStep("et", "Salvesta muudatus uue marsruudi versioonina.")]
    public const string RoutingVersionCertified = "routing.version-certified";

    /// <summary>No routing version has the code (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "{item} has no routing version {version}.")]
    [Text("et", "Kaubal {item} pole marsruudi versiooni {version}.")]
    [NextStep("en", "Save the routing version first.")]
    [NextStep("et", "Salvesta esmalt marsruudi versioon.")]
    public const string RoutingNotFound = "routing.not-found";

    /// <summary>The WIP account allows direct posting (arg <c>account</c>).</summary>
    [Text("en", "WIP account {account} allows direct posting; only production postings may post to it.")]
    [Text("et", "Lõpetamata toodangu kontole {account} on lubatud otsekanded; sellele tohivad kanda ainult tootmiskanded.")]
    [NextStep("en", "Turn direct posting off on account {account}.")]
    [NextStep("et", "Keela kontol {account} otsekanded.")]
    public const string AccountAllowsDirectPosting = "manufacturing.account-allows-direct-posting";

    /// <summary>The WIP account of the group is set and cannot change (args <c>productGroup</c>, <c>account</c>).</summary>
    [Text("en", "The WIP account of {productGroup} is {account} and cannot change.")]
    [Text("et", "Grupi {productGroup} lõpetamata toodangu konto on {account} ja seda ei saa muuta.")]
    public const string AccountLocked = "manufacturing.account-locked";

    /// <summary>The output's product group has no manufacturing posting setup (arg <c>productGroup</c>).</summary>
    [Text("en", "Product group {productGroup} has no manufacturing posting setup.")]
    [Text("et", "Tootegrupil {productGroup} pole tootmise konteerimist.")]
    [NextStep("en", "Set the manufacturing posting setup of {productGroup}.")]
    [NextStep("et", "Määra tootegrupi {productGroup} tootmise konteerimine.")]
    public const string SetupMissing = "manufacturing.setup-missing";

    /// <summary>
    /// <c>record.restore-version</c> names a manufacturing record whose versions are append-only or derived: the production
    /// graph, where-used rows, the posting setup and work centers (arg <c>category</c>; review ruling R4).
    /// </summary>
    [Text("en", "Records of {category} are not set back to an earlier version; change them with their own commands.")]
    [Text("et", "Kategooria {category} kirjeid ei taastata varasemale versioonile; muuda neid nende oma käskudega.")]
    public const string RestoreNotAllowed = "manufacturing.restore-not-allowed";

    /// <summary>An overhead rule version starts on or before the latest stored one, or changes a stored one (arg <c>lastValidFrom</c>; review ruling R8).</summary>
    [Text("en", "Stored overhead rule versions cannot change; a new version starts after {lastValidFrom}.")]
    [Text("et", "Salvestatud üldkulureegli versioone ei saa muuta; uus versioon algab pärast {lastValidFrom}.")]
    public const string OverheadRuleVersionPast = "overhead-rule.version-past";
}
