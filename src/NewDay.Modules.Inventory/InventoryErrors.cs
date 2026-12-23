using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The stable error codes of the inventory module (docs/specs/inventory.md). Never rename or reuse a shipped code. Every
/// error carries the offending field (JSON path, camelCase), the rule and, where one exists, the command that fixes it.
/// Inventory handlers also pass on finance's <c>account.*</c>, <c>posting.group-not-found</c>, <c>dimension.*</c> and
/// <c>account.in-use</c>, and the kernel's <c>period.*</c>.
/// </summary>
public static class InventoryErrors
{
    /// <summary>The item number is not 1–20 characters of uppercase letters, digits, '.', '-' and '_'.</summary>
    [Text("en", "The item number must be 1–20 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Kauba number peab olema 1–20 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string ItemNoInvalid = "item.no-invalid";

    /// <summary>Another item has the number.</summary>
    [Text("en", "Item {no} already exists.")]
    [Text("et", "Kaup {no} on juba olemas.")]
    [NextStep("en", "Change the existing item instead, or choose another number.")]
    [NextStep("et", "Muuda olemasolevat kaupa või vali teine number.")]
    public const string ItemNoTaken = "item.no-taken";

    /// <summary>The description is blank or longer than 100 characters.</summary>
    [Text("en", "The item needs a description of at most 100 characters.")]
    [Text("et", "Kaubal peab olema kirjeldus, kuni 100 märki.")]
    public const string ItemDescriptionRequired = "item.description-required";

    /// <summary>The unit is not 1–10 characters of the item alphabet.</summary>
    [Text("en", "The unit must be 1–10 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Ühik peab olema 1–10 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string ItemUnitInvalid = "item.unit-invalid";

    /// <summary>The costing method is not available yet (arg <c>method</c>).</summary>
    [Text("en", "The costing method {method} is not available yet.")]
    [Text("et", "Kuluarvestuse meetod {method} pole veel saadaval.")]
    public const string ItemCostingMethodNotAvailable = "item.costing-method-not-available";

    /// <summary>Specific costing needs lot or serial tracking (field <c>costingMethod</c>, arg <c>tracking</c>; manufacturing MF25).</summary>
    [Text("en", "Specific costing needs an item tracked by lot or serial number.")]
    [Text("et", "Täpne kuluarvestus vajab partii või seerianumbri järgi jälgitavat kaupa.")]
    public const string ItemSpecificNeedsTracking = "item.specific-needs-tracking";

    /// <summary>A posting of a standard item that has no active standard (arg <c>item</c>; manufacturing MF26).</summary>
    [Text("en", "Item {item} is valued at standard cost but has no active standard.")]
    [Text("et", "Kaupa {item} hinnatakse standardkulus, kuid tal pole kehtivat standardit.")]
    [NextStep("en", "Set the item's standard in a cost version and activate it.")]
    [NextStep("et", "Määra kauba standard kuluversioonis ja aktiveeri see.")]
    public const string ItemStandardCostMissing = "item.standard-cost-missing";

    /// <summary>A member of a production cycle cannot become FIFO or specific (args <c>item</c>, <c>cycle</c>; manufacturing decision 36).</summary>
    [Text("en", "Item {item} is in production cycle {cycle}; a cycle member is average or standard.")]
    [Text("et", "Kaup {item} on tootmistsüklis {cycle}; tsükli liige on keskmise või standardkuluga.")]
    public const string ItemCycleMethod = "item.cycle-method";

    /// <summary>A standard item with production graph edges cannot leave standard (arg <c>item</c>; manufacturing review ruling R6).</summary>
    [Text("en", "Item {item} is valued at standard cost and is in a bill of materials; it stays at standard.")]
    [Text("et", "Kaupa {item} hinnatakse standardkulus ja see on koosluses; see jääb standardkulule.")]
    public const string ItemStandardInGraph = "item.standard-in-graph";

    /// <summary>
    /// <c>record.restore-version</c> of an item would change its costing method (args <c>item</c>, <c>from</c>,
    /// <c>to</c>; manufacturing re-review ruling R6b): the method changes only through <c>item.update</c> and its checks.
    /// </summary>
    [Text("en", "Restoring item {item} would change its costing method from {from} to {to}; change the method with item.update.")]
    [Text("et", "Kauba {item} taastamine muudaks kuluarvestuse meetodit {from} → {to}; muuda meetodit käsuga item.update.")]
    [NextStep("en", "Change the costing method of {item} with item.update.")]
    [NextStep("et", "Muuda kauba {item} kuluarvestuse meetodit käsuga item.update.")]
    public const string ItemRestoreCostingMethod = "item.restore-costing-method";

    /// <summary>The tracking is not available yet.</summary>
    [Text("en", "Lot and serial tracking together is not available yet.")]
    [Text("et", "Partii ja seerianumbri koos jälgimine pole veel saadaval.")]
    public const string ItemTrackingNotAvailable = "item.tracking-not-available";

    /// <summary>The unit, product group, tracking and costing method are locked once the item has moved.</summary>
    [Text("en", "The item has stock movements, so this field can no longer change.")]
    [Text("et", "Kaubal on laoliikumisi, seega seda välja ei saa enam muuta.")]
    public const string ItemLockedAfterMovements = "item.locked-after-movements";

    /// <summary>The item is blocked.</summary>
    [Text("en", "Item {item} is blocked.")]
    [Text("et", "Kaup {item} on blokeeritud.")]
    [NextStep("en", "Unblock the item, or choose another one.")]
    [NextStep("et", "Eemalda kauba blokeering või vali teine kaup.")]
    public const string ItemBlocked = "item.blocked";

    /// <summary>No item has the number.</summary>
    [Text("en", "There is no item {item}.")]
    [Text("et", "Kaupa {item} pole.")]
    [NextStep("en", "Create the item first.")]
    [NextStep("et", "Loo kõigepealt kaup.")]
    public const string ItemNotFound = "item.not-found";

    /// <summary>The location code is not 1–20 characters of the item alphabet.</summary>
    [Text("en", "The location code must be 1–20 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Lao kood peab olema 1–20 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string LocationCodeInvalid = "location.code-invalid";

    /// <summary>Another location has the code.</summary>
    [Text("en", "Location {code} already exists.")]
    [Text("et", "Ladu {code} on juba olemas.")]
    [NextStep("en", "Change the existing location instead, or choose another code.")]
    [NextStep("et", "Muuda olemasolevat ladu või vali teine kood.")]
    public const string LocationCodeTaken = "location.code-taken";

    /// <summary>The name is blank or longer than 100 characters.</summary>
    [Text("en", "The location needs a name of at most 100 characters.")]
    [Text("et", "Laol peab olema nimi, kuni 100 märki.")]
    public const string LocationNameRequired = "location.name-required";

    /// <summary>Bins at a location that does not require them.</summary>
    [Text("en", "This location does not use bins.")]
    [Text("et", "See ladu ei kasuta riiuleid.")]
    public const string LocationBinsNotUsed = "location.bins-not-used";

    /// <summary>A bin code is given twice, or the location already has it.</summary>
    [Text("en", "The location already has bin {bin}.")]
    [Text("et", "Laos on riiul {bin} juba olemas.")]
    public const string LocationBinDuplicate = "location.bin-duplicate";

    /// <summary>No location has the code.</summary>
    [Text("en", "There is no location {location}.")]
    [Text("et", "Ladu {location} pole.")]
    [NextStep("en", "Create the location first.")]
    [NextStep("et", "Loo kõigepealt ladu.")]
    public const string LocationNotFound = "location.not-found";

    /// <summary>The location is blocked; only a reversal moves stock there.</summary>
    [Text("en", "Location {location} is blocked.")]
    [Text("et", "Ladu {location} on blokeeritud.")]
    public const string LocationBlocked = "location.blocked";

    /// <summary>A bin code is not 1–20 characters of the item alphabet.</summary>
    [Text("en", "A bin code must be 1–20 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Riiuli kood peab olema 1–20 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string BinCodeInvalid = "bin.code-invalid";

    /// <summary>The location has no such bin (args <c>location</c>, <c>bin</c>).</summary>
    [Text("en", "Location {location} has no bin {bin}.")]
    [Text("et", "Laos {location} pole riiulit {bin}.")]
    [NextStep("en", "Add the bin to the location first.")]
    [NextStep("et", "Lisa riiul kõigepealt lattu.")]
    public const string BinNotFound = "bin.not-found";

    /// <summary>The bin is blocked: it takes nothing in.</summary>
    [Text("en", "Bin {bin} at {location} is blocked and takes nothing in.")]
    [Text("et", "Riiul {bin} laos {location} on blokeeritud ega võta midagi vastu.")]
    public const string BinBlocked = "bin.blocked";

    /// <summary>The inventory account allows direct posting.</summary>
    [Text("en", "Inventory account {account} allows direct posting; only stock documents may post to it.")]
    [Text("et", "Varude konto {account} lubab otsekonteerimist; sellele tohivad konteerida ainult laodokumendid.")]
    [NextStep("en", "Turn direct posting off on the account, then set the inventory posting setup again.")]
    [NextStep("et", "Lülita kontol otsekonteerimine välja ja määra varude konteerimine uuesti.")]
    public const string AccountAllowsDirectPosting = "inventory.account-allows-direct-posting";

    /// <summary>The adjustment account is an inventory account.</summary>
    [Text("en", "The adjustment account cannot be an inventory account.")]
    [Text("et", "Korrektsioonikonto ei saa olla varude konto.")]
    public const string AdjustmentIsInventory = "inventory.adjustment-is-inventory";

    /// <summary>The inventory account of a setup cannot change once set.</summary>
    [Text("en", "The inventory account of {productGroup} is {account} and cannot change.")]
    [Text("et", "Grupi {productGroup} varude konto on {account} ja seda ei saa muuta.")]
    public const string AccountLocked = "inventory.account-locked";

    /// <summary>The item's product group has no inventory posting setup (arg <c>productGroup</c>).</summary>
    [Text("en", "Product group {productGroup} has no inventory posting setup.")]
    [Text("et", "Tootegrupil {productGroup} pole varude konteerimist määratud.")]
    [NextStep("en", "Set the inventory posting setup of the product group.")]
    [NextStep("et", "Määra tootegrupi varude konteerimine.")]
    public const string SetupMissing = "inventory.setup-missing";

    /// <summary>Warning: the inventory account has a balance no stock document posted (args <c>account</c>, <c>balance</c>).</summary>
    [Text("en", "Inventory account {account} has {balance} that no stock document posted. Bring the stock in with an opening receipt.")]
    [Text("et", "Varude kontol {account} on {balance}, mida ükski laodokument pole konteerinud. Too varud sisse algjäägi sissetulekuga.")]
    [NextStep("en", "Bring the stock in with an opening receipt.")]
    [NextStep("et", "Too varud sisse algjäägi sissetulekuga.")]
    public const string UnreferencedBalance = "inventory.unreferenced-balance";

    /// <summary>Warning: a country pack skipped its inventory setup because the account was changed (args <c>productGroup</c>, <c>account</c>).</summary>
    [Text("en", "The pack did not set up {productGroup}, because account {account} was changed. Set the inventory posting setup by hand.")]
    [Text("et", "Pakett ei seadistanud gruppi {productGroup}, sest kontot {account} on muudetud. Seadista varude konteerimine käsitsi.")]
    [NextStep("en", "Set the inventory posting setup of the product group with an inventory account that allows no direct posting.")]
    [NextStep("et", "Määra tootegrupi varude konteerimine kontoga, mis ei luba otsekonteerimist.")]
    public const string SetupNotApplied = "inventory.setup-not-applied";

    /// <summary>The document has no lines.</summary>
    [Text("en", "The document needs at least one line.")]
    [Text("et", "Dokumendil peab olema vähemalt üks rida.")]
    public const string NoLines = "stock.no-lines";

    /// <summary>The document has more than 500 lines.</summary>
    [Text("en", "A stock document has at most 500 lines.")]
    [Text("et", "Laodokumendil võib olla kuni 500 rida.")]
    public const string TooManyLines = "stock.too-many-lines";

    /// <summary>The quantity is not above 0, has more than 6 decimals, or is not whole for a serial item.</summary>
    [Text("en", "The quantity must be above 0 with at most 6 decimals, and whole for a serial item.")]
    [Text("et", "Kogus peab olema suurem kui 0, kuni 6 komakohaga, ja seerianumbriga kaubal täisarv.")]
    public const string QuantityInvalid = "stock.quantity-invalid";

    /// <summary>The unit cost is below 0 or has more than 6 decimals.</summary>
    [Text("en", "The unit cost must be at least 0 with at most 6 decimals.")]
    [Text("et", "Ühiku omahind peab olema vähemalt 0, kuni 6 komakohaga.")]
    public const string UnitCostInvalid = "stock.unit-cost-invalid";

    /// <summary>A receipt line has no unit cost.</summary>
    [Text("en", "A receipt line needs a unit cost.")]
    [Text("et", "Sissetuleku real peab olema ühiku hind.")]
    public const string UnitCostRequired = "stock.unit-cost-required";

    /// <summary>The location requires a bin and the line names none.</summary>
    [Text("en", "Location {location} requires a bin on every line.")]
    [Text("et", "Ladu {location} nõuab igal real riiulit.")]
    public const string BinRequired = "stock.bin-required";

    /// <summary>The line names a bin at a location without bins.</summary>
    [Text("en", "Location {location} does not use bins.")]
    [Text("et", "Ladu {location} ei kasuta riiuleid.")]
    public const string BinNotUsed = "stock.bin-not-used";

    /// <summary>The offset account is an inventory account.</summary>
    [Text("en", "The offset account cannot be an inventory account.")]
    [Text("et", "Vastaskonto ei saa olla varude konto.")]
    public const string OffsetIsInventory = "stock.offset-is-inventory";

    /// <summary>An opening receipt line names an offset account.</summary>
    [Text("en", "An opening receipt offsets its lines against the inventory account; leave the offset account out.")]
    [Text("et", "Algjäägi sissetulek konteerib read varude kontole; jäta vastaskonto tühjaks.")]
    public const string OpeningOffset = "stock.opening-offset";

    /// <summary>A lot item's line names no lot.</summary>
    [Text("en", "Item {item} is tracked by lot; the line needs a lot.")]
    [Text("et", "Kaupa {item} jälgitakse partii järgi; real peab olema partii.")]
    public const string LotRequired = "stock.lot-required";

    /// <summary>A line names a lot for an item without lots.</summary>
    [Text("en", "Item {item} is not tracked by lot.")]
    [Text("et", "Kaupa {item} ei jälgita partii järgi.")]
    public const string LotNotUsed = "stock.lot-not-used";

    /// <summary>The lot already has another expiry (arg <c>expiry</c>).</summary>
    [Text("en", "The lot expires on {expiry}; a later receipt cannot change it.")]
    [Text("et", "Partii aegub {expiry}; hilisem sissetulek ei saa seda muuta.")]
    public const string LotExpiryConflict = "stock.lot-expiry-conflict";

    /// <summary>A serial received is already in stock (args <c>serial</c>, <c>location</c>, <c>bin</c>).</summary>
    [Text("en", "Serial number {serial} is already in stock at {location}.")]
    [Text("et", "Seerianumber {serial} on juba laos {location}.")]
    public const string SerialInStock = "stock.serial-in-stock";

    /// <summary>A serial issued or reversed is not at the named location and bin (args <c>serial</c>, and where it is).</summary>
    [Text("en", "Serial number {serial} is not in stock here.")]
    [Text("et", "Seerianumbrit {serial} siin laos pole.")]
    public const string SerialNotInStock = "stock.serial-not-in-stock";

    /// <summary>The number of serials is not the quantity (args <c>quantity</c>, <c>serials</c>).</summary>
    [Text("en", "The line has {serials} serial numbers for a quantity of {quantity}; give one per unit.")]
    [Text("et", "Real on {serials} seerianumbrit koguse {quantity} kohta; anna üks iga ühiku kohta.")]
    public const string SerialCountMismatch = "stock.serial-count-mismatch";

    /// <summary>A serial appears twice in one document.</summary>
    [Text("en", "Serial number {serial} appears twice in the document.")]
    [Text("et", "Seerianumber {serial} on dokumendis kaks korda.")]
    public const string SerialDuplicate = "stock.serial-duplicate";

    /// <summary>A line names serials for an item without serials.</summary>
    [Text("en", "Item {item} is not tracked by serial number.")]
    [Text("et", "Kaupa {item} ei jälgita seerianumbri järgi.")]
    public const string SerialsNotUsed = "stock.serials-not-used";

    /// <summary>
    /// An outbound line needs more than its bucket holds (args <c>item</c>, <c>location</c>, <c>bin</c>, <c>lot</c>,
    /// <c>serial</c>, <c>available</c>, <c>requested</c>).
    /// </summary>
    [Text("en", "There is not enough {item} in stock at {location}: {available} available, {requested} requested.")]
    [Text("et", "Kaupa {item} pole laos {location} piisavalt: saadaval {available}, vaja {requested}.")]
    public const string Insufficient = "stock.insufficient";

    /// <summary>The posting date is before the latest movement of a stream the document touches (args <c>item</c>, <c>location</c>, <c>lastDate</c>).</summary>
    [Text("en", "{item} at {location} has a movement on {lastDate}; post on that date or later.")]
    [Text("et", "Kaubal {item} laos {location} on liikumine kuupäeval {lastDate}; konteeri sel kuupäeval või hiljem.")]
    public const string Backdated = "stock.backdated";

    /// <summary>The document is already reversed.</summary>
    [Text("en", "Stock document {no} is already reversed.")]
    [Text("et", "Laodokument {no} on juba tühistatud.")]
    public const string AlreadyReversed = "stock.already-reversed";

    /// <summary>No stock document has the number.</summary>
    [Text("en", "There is no stock document {no}.")]
    [Text("et", "Laodokumenti {no} pole.")]
    public const string DocumentNotFound = "stock.document-not-found";

    /// <summary>
    /// The number is another module's document that moved stock (e.g. a purchase receipt); it is reversed through its own
    /// command, which the suggestion names (args <c>no</c>, <c>command</c>; docs/specs/orders.md I3).
    /// </summary>
    [Text("en", "{no} is not a stock document; reverse it with {command}.")]
    [Text("et", "{no} ei ole laodokument; tühista see käsuga {command}.")]
    [NextStep("en", "Reverse the document through the command that posted it.")]
    [NextStep("et", "Tühista dokument käsuga, mis selle konteeris.")]
    public const string ReverseThroughSource = "stock.reverse-through-source";

    /// <summary>The reversal is dated before the document.</summary>
    [Text("en", "The reversal cannot be dated before the document.")]
    [Text("et", "Tühistamise kuupäev ei saa olla enne dokumenti.")]
    public const string ReverseBeforeDocument = "stock.reverse-before-document";

    /// <summary>A transfer names the same location as source and destination (field <c>toLocationCode</c>).</summary>
    [Text("en", "A transfer needs two different locations.")]
    [Text("et", "Laoliikumisel peavad olema kaks erinevat ladu.")]
    [NextStep("en", "Move stock within one location with a bin move.")]
    [NextStep("et", "Liiguta kaupa ühe lao sees riiulite vahel.")]
    public const string SameLocation = "stock.same-location";

    /// <summary>A bin move names the same bin as source and destination (field <c>lines[i].toBin</c>).</summary>
    [Text("en", "A bin move needs two different bins.")]
    [Text("et", "Riiulite vahel liigutamisel peavad olema kaks erinevat riiulit.")]
    public const string SameBin = "stock.same-bin";

    /// <summary>The book of a counted bucket is not what the count sheet expected (args <c>book</c>, <c>expected</c>): stock moved after counting.</summary>
    [Text("en", "The book quantity is {book}, not the {expected} the count expected: stock moved after counting.")]
    [Text("et", "Laoseis on {book}, mitte loendusel oodatud {expected}: kaup liikus pärast loendust.")]
    [NextStep("en", "Count the bucket again, or post the count without the expected quantity.")]
    [NextStep("et", "Loenda uuesti või konteeri inventuur ilma oodatud koguseta.")]
    public const string CountBookChanged = "count.book-changed";

    /// <summary>A count line of a standard item names a unit cost: its surplus is valued at the standard (manufacturing MF45).</summary>
    [Text("en", "Item {item} is valued at standard cost; a count line of it names no unit cost.")]
    [Text("et", "Kaupa {item} hinnatakse standardkulus; selle inventuurireal ühiku hinda ei anta.")]
    public const string CountUnitCostStandard = "count.unit-cost-standard";

    /// <summary>A count line with a unit cost that is not a surplus: only a surplus takes a unit cost (#194, M1 rulings).</summary>
    [Text("en", "Only a surplus takes a unit cost; this line counts {counted} against a book of {book}.")]
    [Text("et", "Ühiku hinna saab anda ainult ülejäägile; sellel real on loendatud {counted}, arvel {book}.")]
    public const string CountUnitCostNotUsed = "count.unit-cost-not-used";

    /// <summary>A count surplus where there is no stock to take an average from needs a unit cost.</summary>
    [Text("en", "There is no stock here to value the surplus at; give its unit cost.")]
    [Text("et", "Siin pole laoseisu, mille järgi ülejääki hinnata; anna ühiku hind.")]
    public const string CountUnitCostRequired = "count.unit-cost-required";

    /// <summary>A serial line counts 0 or 1.</summary>
    [Text("en", "A serial number is counted as 0 or 1.")]
    [Text("et", "Seerianumbri loendatud kogus on 0 või 1.")]
    public const string CountSerialQuantity = "count.serial-quantity";

    /// <summary>Two lines of one count name the same bucket (or serial).</summary>
    [Text("en", "The count already has a line for this item, bin, lot and serial number.")]
    [Text("et", "Inventuuris on selle kauba, riiuli, partii ja seerianumbri rida juba olemas.")]
    public const string CountDuplicateLine = "count.duplicate-line";

    /// <summary>A count names no counter.</summary>
    [Text("en", "Say who counted.")]
    [Text("et", "Märgi, kes loendas.")]
    public const string CountCountedByRequired = "count.counted-by-required";

    /// <summary>A count names the same counter twice (arg <c>person</c>); ids compare in canonical form.</summary>
    [Text("en", "{person} is already named as a counter.")]
    [Text("et", "{person} on loendajana juba märgitud.")]
    public const string CountCounterDuplicate = "count.counter-duplicate";

    /// <summary>A counter is not an active member of the company (arg <c>person</c>).</summary>
    [Text("en", "{person} is not an active member of the company.")]
    [Text("et", "{person} ei ole ettevõtte aktiivne liige.")]
    [NextStep("en", "Choose a counter from the company's members.")]
    [NextStep("et", "Vali loendaja ettevõtte liikmete hulgast.")]
    public const string CountPersonNotMember = "count.person-not-member";

    /// <summary>A count needs a reason.</summary>
    [Text("en", "Give the reason for the count.")]
    [Text("et", "Märgi inventuuri põhjus.")]
    public const string CountReasonRequired = "count.reason-required";

    /// <summary>The count date is after the posting date.</summary>
    [Text("en", "The count date cannot be after the posting date.")]
    [Text("et", "Loenduse kuupäev ei saa olla hilisem kui kande kuupäev.")]
    public const string CountDateAfterPosting = "count.date-after-posting";

    /// <summary>A count is approved by the person who posts it; an agent with no person behind it cannot post one.</summary>
    [Text("en", "A count is approved by a person; an agent can post it only on a person's behalf.")]
    [Text("et", "Inventuuri kinnitab inimene; agent saab selle konteerida ainult inimese nimel.")]
    public const string CountNeedsPerson = "count.needs-person";

    /// <summary>A warning: the person approving the count also counted it (field <c>countedBy[i]</c>).</summary>
    [Text("en", "The person approving this count also counted it.")]
    [Text("et", "Inventuuri kinnitaja oli ka loendaja.")]
    public const string CountApproverIsCounter = "count.approver-is-counter";

    /// <summary>A <c>cost.adjust</c> whose <c>fromVersion</c> is not the cost position + 1 (arg <c>position</c>).</summary>
    [Text("en", "This cost batch does not start where costing stands (version {position}).")]
    [Text("et", "See kulupakett ei alga sealt, kus kuluarvestus on (versioon {position}).")]
    [NextStep("en", "Send cost.adjust from the version after the position, or without a from version.")]
    [NextStep("et", "Saada kulu korrigeerimine positsioonile järgnevast versioonist või ilma algversioonita.")]
    public const string CostStaleBatch = "cost.stale-batch";

    /// <summary>Nothing to cost: the movement after the cost position does not exist (arg <c>item</c>, <c>location</c>).</summary>
    [Text("en", "The cost of {item} at {location} is up to date.")]
    [Text("et", "Kauba {item} kulu laos {location} on arvestatud.")]
    [NextStep("en", "Nothing to do: every movement is costed.")]
    [NextStep("et", "Midagi pole vaja teha: kõik liikumised on arvestatud.")]
    public const string CostUpToDate = "cost.up-to-date";

    /// <summary>
    /// The batch is not the next one in order. Args <c>item</c> and <c>location</c> name what to cost first. Rule
    /// <c>source-costed</c> (arg <c>version</c>, the movement to cost first): the batch's first movement follows a line of
    /// another item and location that is not costed yet, or a notice of the run names a movement that is not costed yet. Rule
    /// <c>notices-first</c> (arg <c>date</c>, the earliest notice's): movements were given while the notices go first.
    /// </summary>
    [Text("en", "The cost of {item} at {location} must be brought up to date in order first.")]
    [Text("et", "Kauba {item} kulu laos {location} tuleb enne järjekorras lõpuni arvestada.")]
    [NextStep("en", "Send cost.adjust with only item {item} and location {location}, without versions or notices.")]
    [NextStep("et", "Saada kulu korrigeerimine ainult kauba {item} ja laoga {location}, ilma versioonide ja kuluteadeteta.")]
    public const string CostSourcePending = "cost.source-pending";

    /// <summary>
    /// A warning: movements were given while a late cost on an average item is still being shared out. The batch went on with that, and
    /// costed none of them (args <c>item</c>, <c>location</c>, <c>version</c>, the movement to cost next; #943).
    /// </summary>
    [Text("en", "A late cost of {item} at {location} was passed on first. Movement {version} is not costed yet.")]
    [Text("et", "Enne jagati edasi kauba {item} hilinenud kulu laos {location}. Liikumine {version} on veel arvestamata.")]
    [NextStep("en", "Send a new cost.adjust with the same versions, or with only item {item} and location {location}.")]
    [NextStep("et", "Saada uus kulu korrigeerimine samade versioonidega või ainult kauba {item} ja laoga {location}.")]
    public const string CostLateCostFirst = "cost.late-cost-first";

    /// <summary>The batch's range names a stock movement that does not exist, or ends before it starts (args <c>item</c>, <c>location</c>, <c>version</c>).</summary>
    [Text("en", "Stock movement {version} of {item} at {location} does not exist.")]
    [Text("et", "Kauba {item} laoliikumist {version} laos {location} pole olemas.")]
    [NextStep("en", "Send cost.adjust without a to version, or up to the newest movement.")]
    [NextStep("et", "Saada kulu korrigeerimine ilma lõppversioonita või kuni viimase liikumiseni.")]
    public const string CostVersionInvalid = "cost.version-invalid";

    /// <summary>The close blocker: an item and location has cost pending on or before the period's end (args <c>item</c>, <c>location</c>, <c>date</c>, <c>version</c>).</summary>
    [Text("en", "Cost is pending for {item} at {location} from {date}.")]
    [Text("et", "Kauba {item} kulu laos {location} on alates {date} arvestamata.")]
    [NextStep("en", "Adjust the cost of {item} at {location}, then close the period.")]
    [NextStep("et", "Korrigeeri kauba {item} kulu laos {location} ja sulge siis periood.")]
    public const string CostPending = "cost.pending";

    /// <summary>
    /// A standard item's product group has no purchase price variance or standard revaluation account in its inventory
    /// posting setup (args <c>productGroup</c>, <c>item</c>; manufacturing, "Changes to other specs", Inventory).
    /// </summary>
    [Text("en", "Product group {productGroup} needs a purchase price variance and a standard revaluation account for standard items.")]
    [Text("et", "Tootegrupil {productGroup} peab standardkuluga kaupade jaoks olema ostuhinna hälbe ja standardkulu ümberhindluse konto.")]
    [NextStep("en", "Add both accounts to the inventory posting setup of {productGroup}.")]
    [NextStep("et", "Lisa mõlemad kontod tootegrupi {productGroup} laoarvestuse konteerimisseadistusse.")]
    public const string StandardAccountsMissing = "inventory.standard-accounts-missing";

    /// <summary>Lot attributes on an item not tracked by lot (field <c>lotAttributes</c>; manufacturing I-M7).</summary>
    [Text("en", "Lot attributes need an item tracked by lot.")]
    [Text("et", "Partii tunnused vajavad partii järgi jälgitavat kaupa.")]
    public const string ItemLotAttributesNeedLots = "item.lot-attributes-need-lots";

    /// <summary>A line that creates a lot leaves out attributes of its item (args <c>missing</c>).</summary>
    [Text("en", "A new lot states every attribute of its item; missing: {missing}.")]
    [Text("et", "Uuel partiil peavad olema kõik kauba tunnused; puudu: {missing}.")]
    public const string LotAttributesRequired = "lot.attributes-required";

    /// <summary>A later line of a lot gives other attributes than the lot has (field <c>lines[i].lotAttributes.&lt;name&gt;</c>, arg the lot's value).</summary>
    [Text("en", "The lot's attributes are already set; repeat them exactly or leave them out.")]
    [Text("et", "Partii tunnused on juba määratud; korda neid täpselt või jäta ära.")]
    [NextStep("en", "Correct the lot's attributes with lot.correct-attributes.")]
    [NextStep("et", "Paranda partii tunnuseid käsuga lot.correct-attributes.")]
    public const string LotAttributesConflict = "lot.attributes-conflict";

    /// <summary>An attribute is negative or has too many decimals: 6, and 3 for the width in mm (args the attribute).</summary>
    [Text("en", "Lot attributes are at least 0 with at most 6 decimals; the width has at most 3 decimals in mm.")]
    [Text("et", "Partii tunnused on vähemalt 0 ja kuni 6 komakohaga; laiusel on mm-des kuni 3 komakohta.")]
    public const string LotAttributesInvalid = "lot.attributes-invalid";

    /// <summary>The lot to correct does not exist (args <c>item</c>, <c>lot</c>).</summary>
    [Text("en", "Item {item} has no lot {lot}.")]
    [Text("et", "Kaubal {item} ei ole partiid {lot}.")]
    public const string LotNotFound = "lot.not-found";

    /// <summary>An outbound line takes only what is available: on hand − reserved (args <c>onHand</c>, <c>reserved</c>, <c>available</c>).</summary>
    [Text("en", "{item} at {location}: {available} is available; the rest is reserved.")]
    [Text("et", "{item} laos {location}: saadaval on {available}; ülejäänu on reserveeritud.")]
    public const string Reserved = "stock.reserved";

    /// <summary>Only a change from average to FIFO is supported (args <c>from</c>, <c>to</c>).</summary>
    [Text("en", "A costing method change from {from} to {to} is not supported; only average to FIFO.")]
    [Text("et", "Kuluarvestusmeetodi muutmine {from} → {to} ei ole toetatud; ainult keskmine → FIFO.")]
    public const string MethodChangeNotSupported = "item.method-change-not-supported";

    /// <summary>The item moved after its method change, so the change cannot be reversed.</summary>
    [Text("en", "{item} has moved since its costing method changed.")]
    [Text("et", "Kaup {item} on pärast kuluarvestusmeetodi muutmist liikunud.")]
    public const string MovedSinceMethodChange = "item.moved-since-method-change";

    /// <summary>A FIFO opening value is dated on the first day of a financial year (args <c>date</c>, <c>yearStart</c>).</summary>
    [Text("en", "A restatement is dated on the first day of a financial year, e.g. {yearStart}, not {date}.")]
    [Text("et", "Ümberhindlus dateeritakse majandusaasta esimese päevaga, nt {yearStart}, mitte {date}.")]
    public const string RestatementDateInvalid = "item.restatement-date-invalid";

    /// <summary>A FIFO opening value needs the equity account the difference posts against.</summary>
    [Text("en", "Give the equity account the restatement posts against.")]
    [Text("et", "Anna omakapitali konto, millele ümberhindlus kirjendatakse.")]
    public const string RestatementAccountRequired = "item.restatement-account-required";

    /// <summary>The restatement account is an equity account that takes direct postings (args <c>account</c>).</summary>
    [Text("en", "Account {account} is not an equity account open for posting.")]
    [Text("et", "Konto {account} ei ole kirjendatav omakapitali konto.")]
    public const string RestatementAccountInvalid = "item.restatement-account-invalid";

    /// <summary>The item has no method change to reverse.</summary>
    [Text("en", "{item} has no costing method change to reverse.")]
    [Text("et", "Kaubal {item} ei ole tühistatavat kuluarvestusmeetodi muutust.")]
    public const string NoMethodChange = "item.no-method-change";

    /// <summary>
    /// A late-cost rule version starts on or before the end of the last closed period or the latest price-difference or
    /// landed-cost movement (field <c>validFrom</c>, arg <c>date</c>, the day it must start after; manufacturing MF118).
    /// </summary>
    [Text("en", "A late cost rule can only start after {date}.")]
    [Text("et", "Hilinenud kulude reegel saab kehtida alles pärast {date}.")]
    public const string LateCostRulePast = "inventory.late-cost-rule-past";

    /// <summary>The late-cost rule is 1 or 2 (field <c>rule</c>).</summary>
    [Text("en", "The late cost rule is 1 or 2.")]
    [Text("et", "Hilinenud kulude reegel on 1 või 2.")]
    public const string LateCostRuleInvalid = "inventory.late-cost-rule-invalid";
}
