using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing;

/// <summary>The stable error codes of production orders (docs/specs/manufacturing.md section 18, M2). Never rename or reuse a shipped code.</summary>
public static class ProductionErrors
{
    /// <summary>No certified BOM version is valid on the order's start date.</summary>
    [Text("en", "No certified BOM version is valid on the order's start date.")]
    [Text("et", "Tellimuse alguskuupäeval ei kehti ühtki kinnitatud koosluse versiooni.")]
    [NextStep("en", "Certify a BOM version valid on the start date.")]
    [NextStep("et", "Kinnita koosluse versioon, mis kehtib alguskuupäeval.")]
    public const string BomMissing = "production.bom-missing";

    /// <summary>
    /// A planned lot of <c>production.create-order</c> is not of its component line's item, has no stock at the line's
    /// location, or the line's planned lots add up to more than its expected quantity (field <c>plannedLots[i].lot</c>,
    /// args <c>lot</c>, <c>line</c>; docs/specs/planning.md P3).
    /// </summary>
    [Text("en", "Lot {lot} cannot be planned for component line {line}: it is not of the line's item, has no stock at its location, or the line's planned lots exceed its expected quantity.")]
    [Text("et", "Partiid {lot} ei saa komponendi reale {line} plaanida: see pole rea kaup, sel pole rea laos varu või rea plaanitud partiid ületavad oodatava koguse.")]
    [NextStep("en", "Check the lots in stock of the line's item at its location, and plan at most the line's expected quantity.")]
    [NextStep("et", "Vaata rea kauba partiisid selle laos ja plaani kuni rea oodatav kogus.")]
    public const string PlannedLotInvalid = "production.planned-lot-invalid";

    /// <summary>A production order's <c>sourceRef</c> is longer than 50 characters (field <c>sourceRef</c>, rule <c>max-length</c>, arg <c>max</c>; docs/specs/planning.md PE33).</summary>
    [Text("en", "The source can be at most {max} characters.")]
    [Text("et", "Allikas võib olla kuni {max} märki.")]
    [NextStep("en", "Create the order again with a source of at most {max} characters, or without one.")]
    [NextStep("et", "Loo tellimus uuesti kuni {max}-märgilise allikaga või ilma selleta.")]
    public const string SourceRefInvalid = "production.source-ref-invalid";

    /// <summary>
    /// A warning: the by-products' fixed value is above the order's joint material cost, so the co-products carry a negative
    /// share (args <c>order</c>, <c>byproducts</c>, <c>joint</c>; manufacturing MF133).
    /// </summary>
    [Text("en", "The by-products of {order} are worth {byproducts}, more than the joint material cost {joint}; the co-products get a negative share.")]
    [Text("et", "Tellimuse {order} kõrvalsaaduste väärtus {byproducts} ületab ühise materjalikulu {joint}; põhitooted saavad negatiivse osa.")]
    [NextStep("en", "Check the by-products' fixed values on the BOM.")]
    [NextStep("et", "Kontrolli koosluse kõrvalsaaduste fikseeritud väärtusi.")]
    public const string ByproductExceedsJoint = "production.byproduct-exceeds-joint";

    /// <summary>The quantity must be above 0 with at most 6 decimals, and whole for serial outputs.</summary>
    [Text("en", "The quantity must be above 0 with at most 6 decimals, and whole for serial outputs.")]
    [Text("et", "Kogus peab olema üle 0, kuni 6 komakohaga, seerianumbriga toodangul täisarv.")]
    public const string QuantityInvalid = "production.quantity-invalid";

    /// <summary>An actual-cost output must use FIFO or specific costing.</summary>
    [Text("en", "An actual-cost output must use FIFO or specific costing.")]
    [Text("et", "Tegeliku kuluga toodangu kuluarvestus peab olema FIFO või individuaalne.")]
    [NextStep("en", "Change the item's costing method to FIFO or specific.")]
    [NextStep("et", "Muuda kauba kuluarvestus FIFO-ks või individuaalseks.")]
    public const string AverageOutput = "production.average-output";

    /// <summary>A cycle output has neither a settled unit cost of its stream nor a provisional unit cost (field <c>lines[i]</c>, args <c>item</c>; M3b).</summary>
    [Text("en", "{item} is part of a production cycle and has no settled or provisional unit cost to enter stock at.")]
    [Text("et", "Kaup {item} kuulub tootmistsüklisse ja tal ei ole arveldatud ega esialgset ühiku omahinda, millega lattu tulla.")]
    [NextStep("en", "Give the BOM version or output a provisionalUnitCost (bom.save-version).")]
    [NextStep("et", "Anna koosluse versioonile või väljundile ühiku esialgne omahind (bom.save-version).")]
    public const string ProvisionalCostMissing = "production.provisional-cost-missing";

    /// <summary>A co-product order's quantity is changed through its batches (erratum E39).</summary>
    [Text("en", "A co-product order is planned in batches; change its batches, not its quantity.")]
    [Text("et", "Kaastoodetega tellimust planeeritakse partiidena; muuda partiide arvu, mitte kogust.")]
    [NextStep("en", "Change the order's batches.")]
    [NextStep("et", "Muuda tellimuse partiide arvu.")]
    public const string CoProductQuantity = "production.co-product-quantity";

    /// <summary>A sales-value co-product needs a price in the price list version valid on the release date (M3).</summary>
    [Text("en", "Co-product {item} has no price in the price list valid on {date}; sales value allocation cannot weigh it.")]
    [Text("et", "Kaastootel {item} pole kuupäeval {date} kehtivas hinnakirjas hinda; müügiväärtuse järgi ei saa seda kaaluda.")]
    [NextStep("en", "Add the item's price to the BOM's price list, or give the order its own allocation.")]
    [NextStep("et", "Lisa kauba hind koosluse hinnakirja või anna tellimusele oma jaotus.")]
    public const string CoProductPriceMissing = "production.co-product-price-missing";

    /// <summary>The quantity cannot go below what was already output.</summary>
    [Text("en", "The quantity cannot go below what was already output.")]
    [Text("et", "Kogus ei saa olla väiksem juba toodetust.")]
    public const string QuantityBelowOutput = "production.quantity-below-output";

    /// <summary>An order with postings cannot be cancelled; close it instead.</summary>
    [Text("en", "An order with postings cannot be cancelled; close it instead.")]
    [Text("et", "Kannetega tellimust ei saa tühistada; sulge see.")]
    [NextStep("en", "Close the order instead.")]
    [NextStep("et", "Sulge tellimus.")]
    public const string OrderHasPostings = "production.order-has-postings";

    /// <summary>The production order does not exist.</summary>
    [Text("en", "The production order does not exist.")]
    [Text("et", "Tootmistellimust ei ole.")]
    public const string OrderNotFound = "production.order-not-found";

    /// <summary>The production order is not released.</summary>
    [Text("en", "The production order is not released.")]
    [Text("et", "Tootmistellimus ei ole vabastatud.")]
    [NextStep("en", "Release the order first.")]
    [NextStep("et", "Vabasta tellimus kõigepealt.")]
    public const string OrderNotReleased = "production.order-not-released";

    /// <summary>The production order is closed.</summary>
    [Text("en", "The production order is closed.")]
    [Text("et", "Tootmistellimus on suletud.")]
    [NextStep("en", "Reopen order {order}.")]
    [NextStep("et", "Ava tellimus {order} uuesti.")]
    public const string OrderClosed = "production.order-closed";

    /// <summary>Only a closed production order can be reopened.</summary>
    [Text("en", "Only a closed production order can be reopened.")]
    [Text("et", "Uuesti avada saab ainult suletud tootmistellimust.")]
    public const string OrderNotClosed = "production.order-not-closed";

    /// <summary>Only a draft production order can be released.</summary>
    [Text("en", "Only a draft production order can be released.")]
    [Text("et", "Vabastada saab ainult mustandis tootmistellimust.")]
    public const string OrderNotDraft = "production.order-not-draft";

    /// <summary>A posting cannot be dated before the order's start date.</summary>
    [Text("en", "A posting cannot be dated before the order's start date.")]
    [Text("et", "Kanne ei saa olla enne tellimuse alguskuupäeva.")]
    public const string PostingBeforeOrder = "production.posting-before-order";

    /// <summary>A posting cannot be dated before the order's last posting.</summary>
    [Text("en", "The order already has a posting on {lastDate}; post on or after that date.")]
    [Text("et", "Tellimusel on juba kanne kuupäevaga {lastDate}; konteeri sellest kuupäevast alates.")]
    public const string Backdated = "production.backdated";

    /// <summary>An order cannot consume its own output.</summary>
    [Text("en", "An order cannot consume its own output.")]
    [Text("et", "Tellimus ei saa tarbida enda toodangut.")]
    public const string ComponentIsOutput = "production.component-is-output";

    /// <summary>Only items with average cost can be part of a production cycle.</summary>
    [Text("en", "Only items with average cost can be part of a production cycle.")]
    [Text("et", "Tootmistsüklis saavad olla ainult keskmise kuluga kaubad.")]
    public const string CycleMethod = "production.cycle-method";

    /// <summary>The unit must name an output item of the order with its tracking.</summary>
    [Text("en", "The unit must name an output item of the order with its tracking.")]
    [Text("et", "Ühik peab olema tellimuse toodangukaup koos selle jälgimisega.")]
    public const string UnitInvalid = "production.unit-invalid";

    /// <summary>The component line is not on the order.</summary>
    [Text("en", "The component line is not on the order.")]
    [Text("et", "Komponendi rida ei ole tellimusel.")]
    public const string ComponentNotFound = "production.component-not-found";

    /// <summary>The operation is not on the order.</summary>
    [Text("en", "The operation is not on the order.")]
    [Text("et", "Operatsiooni ei ole tellimusel.")]
    public const string OperationNotFound = "production.operation-not-found";

    /// <summary>Time is not posted on a subcontract operation.</summary>
    [Text("en", "Time is not posted on a subcontract operation.")]
    [Text("et", "Allhanke operatsioonile aega ei kanta.")]
    [NextStep("en", "Order the operation from the subcontractor.")]
    [NextStep("et", "Telli toiming alltöövõtjalt.")]
    public const string OperationIsSubcontracted = "production.operation-is-subcontracted";

    /// <summary>A subcontract purchase order line names an operation the order does not have, or one at an internal work center (docs/specs/manufacturing.md MF144, erratum E45).</summary>
    [Text("en", "The operation is not one the order buys from a subcontractor.")]
    [Text("et", "See operatsioon ei ole tellimusel allhanketöö.")]
    [NextStep("en", "Name an operation of the order at a subcontract work center.")]
    [NextStep("et", "Vali tellimuse operatsioon, mis on allhanke töökeskuses.")]
    public const string OperationNotSubcontracted = "production.operation-not-subcontracted";

    /// <summary>The purchase order's vendor is not the subcontractor of the operation's work center (MF144, erratum E44).</summary>
    [Text("en", "The vendor is not the subcontractor of the operation's work center.")]
    [Text("et", "Hankija ei ole operatsiooni töökeskuse alltöövõtja.")]
    [NextStep("en", "Order the work from the work center's subcontractor.")]
    [NextStep("et", "Telli töö töökeskuse alltöövõtjalt.")]
    public const string SubcontractVendorMismatch = "production.subcontract-vendor-mismatch";

    /// <summary>Hours must be above 0 with at most 6 decimals.</summary>
    [Text("en", "Hours must be above 0 with at most 6 decimals.")]
    [Text("et", "Tunnid peavad olema üle 0, kuni 6 komakohaga.")]
    public const string HoursInvalid = "production.hours-invalid";

    /// <summary>Progress is reported only on equivalent-units orders.</summary>
    [Text("en", "Progress is reported only on equivalent-units orders.")]
    [Text("et", "Valmidust kantakse ainult ekvivalentühikutega tellimustele.")]
    public const string ProgressNotUsed = "production.progress-not-used";

    /// <summary>Progress must be between 0 and 1 with at most 6 decimals.</summary>
    [Text("en", "Progress must be between 0 and 1 with at most 6 decimals.")]
    [Text("et", "Valmidus peab olema 0 kuni 1, kuni 6 komakohaga.")]
    public const string ProgressInvalid = "production.progress-invalid";

    /// <summary>The output exceeds the planned quantity and its tolerance.</summary>
    [Text("en", "{requested} more is above the {allowed} allowed: {planned} planned, {output} output so far.")]
    [Text("et", "Veel {requested} on üle lubatud {allowed}: plaanitud {planned}, toodetud seni {output}.")]
    [NextStep("en", "Raise the order's quantity.")]
    [NextStep("et", "Suurenda tellimuse kogust.")]
    public const string OverOutput = "production.over-output";

    /// <summary>The output line is not on the order.</summary>
    [Text("en", "The output line is not on the order.")]
    [Text("et", "Toodangurida ei ole tellimusel.")]
    public const string OutputLineNotFound = "production.output-line-not-found";

    /// <summary>The production posting does not exist.</summary>
    [Text("en", "The production posting does not exist.")]
    [Text("et", "Tootmiskannet ei ole.")]
    public const string PostingNotFound = "production.posting-not-found";

    /// <summary>The production posting is already reversed.</summary>
    [Text("en", "The production posting is already reversed.")]
    [Text("et", "Tootmiskanne on juba tühistatud.")]
    public const string PostingAlreadyReversed = "production.posting-already-reversed";

    /// <summary>A reversal cannot be dated before its posting.</summary>
    [Text("en", "A reversal cannot be dated before its posting.")]
    [Text("et", "Tühistus ei saa olla enne kannet.")]
    public const string ReverseBeforePosting = "production.reverse-before-posting";

    /// <summary>The close cannot be dated before the order's last posting.</summary>
    [Text("en", "The close cannot be dated before the order's last posting.")]
    [Text("et", "Sulgemine ei saa olla enne tellimuse viimast kannet.")]
    public const string CloseBeforePosting = "production.close-before-posting";

    /// <summary>The reopening cannot be dated before the close.</summary>
    [Text("en", "The reopening cannot be dated before the close.")]
    [Text("et", "Uuesti avamine ei saa olla enne sulgemist.")]
    public const string ReopenBeforeClose = "production.reopen-before-close";

    /// <summary>
    /// Nothing is left to cost or to settle. With arg <c>notice</c> only the order's own postings are costed: its cost notices from
    /// that number on still wait (#814).
    /// </summary>
    [Text("en", "The production cost is up to date[ as far as the order's own postings go; its cost notices from {notice} on wait to be applied].")]
    [Text("et", "Tootmiskulu on ajakohane[ tellimuse enda kannete osas; tellimuse kuluteated alates numbrist {notice} ootavad rakendamist].")]
    [NextStep("en", "Apply the order's cost notices, starting with {notice}.")]
    [NextStep("et", "Rakenda tellimuse kuluteated alates numbrist {notice}.")]
    public const string CostUpToDate = "production.cost-up-to-date";

    /// <summary>This batch does not start where the production cost stands.</summary>
    [Text("en", "This batch does not start where the production cost stands.")]
    [Text("et", "See partii ei alga sealt, kus tootmiskulu on.")]
    public const string StaleBatch = "production.stale-batch";

    /// <summary>Earlier cost notices of the order must be applied first.</summary>
    [Text("en", "Earlier cost notices of the order must be applied first.")]
    [Text("et", "Tellimuse varasemad kuluteated tuleb enne rakendada.")]
    [NextStep("en", "Apply the order's cost notices first.")]
    [NextStep("et", "Rakenda kõigepealt tellimuse kuluteated.")]
    public const string SourcePending = "production.source-pending";

    /// <summary>A cost notice names a posting of the order that is not costed yet (field <c>sources</c>, args <c>order</c>, <c>posting</c>, <c>notice</c>; #814).</summary>
    [Text("en", "Posting {posting} of order {order} is not costed yet, so cost notice {notice} cannot be applied.")]
    [Text("et", "Tellimuse {order} kande {posting} kulu on veel töötlemata, seega ei saa kuluteadet {notice} rakendada.")]
    [NextStep("en", "First apply any waiting cost notices numbered below {notice}. Then cost the order's own postings: adjust the cost of order {order} with the notice run left empty.")]
    [NextStep("et", "Rakenda kõigepealt ootel kuluteated, mille number on väiksem kui {notice}. Seejärel töötle tellimuse enda kannete kulu: korrigeeri tellimuse {order} kulu, jättes teadete vahemiku tühjaks.")]
    public const string PostingNotCosted = "production.posting-not-costed";

    /// <summary>An earlier period of the order is not settled.</summary>
    [Text("en", "Settle the variances of {order} for {period} first.")]
    [Text("et", "Arvelda tellimuse {order} hälbed kõigepealt perioodiks {period}.")]
    [NextStep("en", "Settle the order's variances for the period.")]
    [NextStep("et", "Arvelda tellimuse hälbed perioodi kohta.")]
    public const string VariancePreviousUnsettled = "production.variance-previous-unsettled";

    /// <summary>The actual fixed overhead must be at least 0 with at most 2 decimals.</summary>
    [Text("en", "The actual fixed overhead must be at least 0 with at most 2 decimals.")]
    [Text("et", "Tegelik püsiüldkulu peab olema vähemalt 0, kuni 2 komakohaga.")]
    public const string FixedOverheadActualInvalid = "production.fixed-overhead-actual-invalid";

    /// <summary>The overhead rule is not a fixed rule.</summary>
    [Text("en", "The overhead rule is not a fixed rule.")]
    [Text("et", "Üldkulureegel ei ole püsireegel.")]
    public const string OverheadRuleNotFixed = "production.overhead-rule-not-fixed";

    /// <summary>Reversing time into an earlier month before a closed month that already settled returns for the same order and original month would drift cumulative returns (#650).</summary>
    [Text("en", "Cannot date a time reversal before a closed month that already settled fixed overhead returns for this order and original month.")]
    [Text("et", "Ajakande tühistamist ei saa kuupäevastada enne suletud kuud, mis on selle tellimuse ja algkuu püsiüldkulu tagastused juba arveldanud.")]
    [NextStep("en", "Date the reversal in an open month after the closed month, or reopen the closed month first.")]
    [NextStep("et", "Määra tühistamise kuupäev suletud kuust hilisemasse avatud kuusse või ava suletud kuu uuesti.")]
    public const string ReversalBeforeClosedReturnMonth = "production.reversal-before-closed-return-month";

    /// <summary>A by-nature consumption needs a capitalisation account in the manufacturing settings.</summary>
    [Text("en", "A by-nature consumption needs a capitalisation account in the manufacturing settings.")]
    [Text("et", "Liigipõhine tarbimine vajab tootmise seadetes kapitaliseerimise kontot.")]
    [NextStep("en", "Set the capitalisation account in the manufacturing settings.")]
    [NextStep("et", "Määra tootmise seadetes kapitaliseerimise konto.")]
    public const string CapitalisationAccountMissing = "production.capitalisation-account-missing";

    /// <summary>A production order has unprocessed cost.</summary>
    [Text("en", "A production order has unprocessed cost.")]
    [Text("et", "Tootmistellimusel on töötlemata kulu.")]
    [NextStep("en", "Adjust the cost of order {order}.")]
    [NextStep("et", "Korrigeeri tellimuse {order} kulu.")]
    public const string CostPending = "production.cost-pending";

    /// <summary>A production order has more WIP entries than the reconciliation reads for one order; its total would be incomplete.</summary>
    [Text("en", "Production order {order} has more entries on WIP account {account} than the reconciliation reads.")]
    [Text("et", "Tootmistellimusel {order} on lõpetamata toodangu kontol {account} rohkem kandeid, kui võrdlus loeb.")]
    [NextStep("en", "Compare production.wip with the WIP account's balance instead.")]
    [NextStep("et", "Võrdle selle asemel päringut production.wip lõpetamata toodangu konto saldoga.")]
    public const string WipReconciliationTooLarge = "production.wip-reconciliation-too-large";

    /// <summary>Warning: a WIP account has lines without a production reference (args <c>account</c>, <c>balance</c>; #538).</summary>
    [Text("en", "WIP account {account} has {balance} on lines without a production reference.")]
    [Text("et", "Lõpetamata toodangu kontol {account} on tootmisviiteta ridadel {balance}.")]
    [NextStep("en", "Explain WIP account {account} filtered to lines without a cost object.")]
    [NextStep("et", "Selgita lõpetamata toodangu kontot {account}, filtreerides ilma kuluobjektita read.")]
    public const string WipUnreferencedBalance = "production.wip-unreferenced-balance";

    /// <summary>A production order's variances are not settled for the period.</summary>
    [Text("en", "A production order's variances are not settled for the period.")]
    [Text("et", "Tootmistellimuse hälbed on perioodiks arveldamata.")]
    [NextStep("en", "Settle the order's variances for the period.")]
    [NextStep("et", "Arvelda tellimuse hälbed perioodi kohta.")]
    public const string VarianceUnsettled = "production.variance-unsettled";

    /// <summary>A fixed overhead rule is not settled for the period.</summary>
    [Text("en", "A fixed overhead rule is not settled for the period.")]
    [Text("et", "Püsiüldkulu reegel on perioodiks arveldamata.")]
    [NextStep("en", "Settle the fixed overhead rule for the month.")]
    [NextStep("et", "Arvelda püsiüldkulu reegel kuu kohta.")]
    public const string OverheadUnsettled = "production.overhead-unsettled";

    /// <summary>The ledger WIP of an order differs from its cost charged minus attributed.</summary>
    [Text("en", "The ledger WIP of an order differs from its cost charged minus attributed.")]
    [Text("et", "Tellimuse pearaamatu lõpetamata toodang erineb arvestatud ja jaotatud kulu vahest.")]
    public const string WipMismatch = "production.wip-mismatch";

    /// <summary>The actual fixed overhead changed after the settlement.</summary>
    [Text("en", "The actual fixed overhead changed after the settlement.")]
    [Text("et", "Tegelik püsiüldkulu muutus pärast arveldust.")]
    [NextStep("en", "Settle the fixed overhead rule for the month again.")]
    [NextStep("et", "Arvelda püsiüldkulu reegel kuu kohta uuesti.")]
    public const string OverheadActualChanged = "production.overhead-actual-changed";

    /// <summary>A reservation is at most the component line's open quantity.</summary>
    [Text("en", "A reservation is at most the component line's open quantity.")]
    [Text("et", "Reserveering on kuni komponendirea avatud kogus.")]
    public const string ReservationOverExpected = "reservation.over-expected";

    /// <summary>A reservation is at most what is available.</summary>
    [Text("en", "A reservation is at most what is available.")]
    [Text("et", "Reserveering on kuni saadaolev kogus.")]
    public const string ReservationUnavailable = "reservation.unavailable";

    /// <summary>The reservation could not reserve the whole quantity.</summary>
    [Text("en", "Line {line} is short of {shortage} {item}.")]
    [Text("et", "Real {line} on puudu {shortage} kaupa {item}.")]
    [NextStep("en", "Reserve material for line {line}, or receive {item} first.")]
    [NextStep("et", "Reserveeri real {line} materjal või võta {item} enne vastu.")]
    public const string ReservationShort = "reservation.short";
}
