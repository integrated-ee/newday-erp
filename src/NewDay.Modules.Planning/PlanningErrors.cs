using NewDay.Kernel;

namespace NewDay.Modules.Planning;

/// <summary>
/// The error and warning codes of P1 (docs/specs/planning.md "Errors"); each has en/et texts and a next step in both
/// (MRP85). Never rename or reuse a shipped code.
/// </summary>
public static class PlanningErrors
{
    /// <summary>A planning parameter or sourcing value is out of range (args <c>min</c>, <c>max</c>).</summary>
    [Text("en", "The value is out of range, or has more than 6 decimals.")]
    [Text("et", "Väärtus on lubatud vahemikust väljas või sellel on üle 6 komakoha.")]
    [NextStep("en", "Correct the value and run the same planning command again.")]
    [NextStep("et", "Paranda väärtus ja käivita sama planeerimise käsk uuesti.")]
    public const string ParameterInvalid = "planning.parameter-invalid";

    /// <summary>Nominal dimensions on an item whose quantity is not a length with those lot attributes.</summary>
    [Text("en", "Nominal dimensions are only for an item whose quantity is a length and whose lots carry that dimension.")]
    [Text("et", "Nominaalmõõdud on ainult kaubal, mille kogus on pikkus ja mille partiidel on see mõõde.")]
    [NextStep("en", "Make the item a length item with that lot dimension, or leave the field empty.")]
    [NextStep("et", "Muuda kaup pikkusega kaubaks, mille partiidel on see mõõde, või jäta väli tühjaks.")]
    public const string NominalNeedsLengthItem = "planning.nominal-needs-length-item";

    /// <summary>A sourcing version starts on or before the last one (arg <c>lastValidFrom</c>).</summary>
    [Text("en", "Sourcing versions are only added: a new version starts after {lastValidFrom}.")]
    [Text("et", "Hankeallika versioone ainult lisatakse: uus versioon algab pärast {lastValidFrom}.")]
    [NextStep("en", "Set the sourcing again with a valid-from date after {lastValidFrom}.")]
    [NextStep("et", "Määra hankeallikas uuesti kehtivuse algusega pärast {lastValidFrom}.")]
    public const string SourcingVersionPast = "planning.sourcing-version-past";

    /// <summary>The scope's BOM graph has a cycle (arg <c>items</c>, sorted, comma-separated).</summary>
    [Text("en", "The items {items} use each other in their bills of materials, so they cannot be planned.")]
    [Text("et", "Kaubad {items} kasutavad oma koosluses üksteist, seega neid ei saa planeerida.")]
    [NextStep("en", "Save a BOM version that breaks the loop, or plan another item.")]
    [NextStep("et", "Salvesta koosluse versioon, mis katkestab ringi, või planeeri muud kaupa.")]
    public const string CycleInScope = "planning.cycle-in-scope";

    /// <summary>The scope is too large: more than 200 items, 2,000 rows of one item or 20,000 rows in all.</summary>
    [Text("en", "The plan is too large to read at once (at most {max}).")]
    [Text("et", "Plaan on korraga lugemiseks liiga suur (kuni {max}).")]
    [NextStep("en", "Read the plan for fewer items.")]
    [NextStep("et", "Loe plaani vähemate kaupade kohta.")]
    public const string ScopeTooLarge = "planning.scope-too-large";

    /// <summary>The plan changed between two pages of a read.</summary>
    [Text("en", "The plan has changed since the first page was read.")]
    [Text("et", "Plaan on pärast esimese lehe lugemist muutunud.")]
    [NextStep("en", "Read the plan again from the first page.")]
    [NextStep("et", "Loe plaani uuesti esimesest lehest.")]
    public const string PlanChanged = "planning.plan-changed";

    /// <summary>Warning: an item of the scope is also used by BOMs outside it (args <c>item</c>, <c>usedBy</c>, <c>more</c>).</summary>
    [Text("en", "{item} is also used by {usedBy}, which this plan does not include; their planned orders are not counted.")]
    [Text("et", "Kaupa {item} kasutab ka {usedBy}, mis ei kuulu sellesse plaani; nende planeeritud tellimusi ei arvestata.")]
    [NextStep("en", "Add those items to the plan to see their needs too.")]
    [NextStep("et", "Lisa need kaubad plaani, et näha ka nende vajadusi.")]
    public const string PartialScope = "planning.partial-scope";

    /// <summary>Warning: an item planned with replenishment none has uncovered demand (arg <c>item</c>).</summary>
    [Text("en", "{item} is not replenished by planning, so part of its demand stays uncovered.")]
    [Text("et", "Kaupa {item} planeerimine ei täienda, seega osa selle vajadusest jääb katmata.")]
    [NextStep("en", "Set a replenishment for the item, or cover the demand by hand.")]
    [NextStep("et", "Määra kaubale täiendamise viis või kata vajadus käsitsi.")]
    public const string ReplenishmentNone = "planning.replenishment-none";

    /// <summary>Warning: a purchased item has no usable sourcing, so its proposal has no vendor (arg <c>item</c>).</summary>
    [Text("en", "{item} has no usable sourcing, so its purchase proposal has no vendor.")]
    [Text("et", "Kaubal {item} pole kasutatavat hankeallikat, seega selle ostuettepanekul pole hankijat.")]
    [NextStep("en", "Set a sourcing for the item.")]
    [NextStep("et", "Määra kaubale hankeallikas.")]
    public const string NoSourcing = "planning.no-sourcing";

    /// <summary>Warning: a sourcing was skipped because its currency's rate lookup failed (args <c>currency</c>, <c>date</c>, <c>error</c>, <c>item</c>).</summary>
    [Text("en", "Sourcings in {currency} were skipped: there is no usable rate on {date} ({error}).")]
    [Text("et", "Hankeallikad valuutas {currency} jäeti välja: kuupäeval {date} pole kasutatavat kurssi ({error}).")]
    [NextStep("en", "Set or import the exchange rate, then read the plan again.")]
    [NextStep("et", "Määra või impordi valuutakurss ja loe plaani uuesti.")]
    public const string RateMissing = "planning.rate-missing";

    /// <summary>Warning: a production proposal starts on a day no certified BOM version is valid on (args <c>item</c>, <c>date</c>).</summary>
    [Text("en", "{item} has no certified BOM version valid on {date}, so the inputs of its proposal are not planned.")]
    [Text("et", "Kaubal {item} pole kuupäeval {date} kehtivat kinnitatud koosluse versiooni, seega selle ettepaneku sisendeid ei planeerita.")]
    [NextStep("en", "Certify a BOM version valid on that date, then read the plan again.")]
    [NextStep("et", "Kinnita sel kuupäeval kehtiv koosluse versioon ja loe plaani uuesti.")]
    public const string NoBomVersion = "planning.no-bom-version";

    /// <summary>A cut pattern's BOM alternative is not one co-product input of a lot-tracked length item with width (arg <c>reason</c>: <c>kind</c>, <c>inputs</c>, <c>not-length</c>, <c>no-width</c>).</summary>
    [Text("en", "A cutting pattern needs a co-product BOM with exactly one input: a lot-tracked item whose quantity is a length and whose lots carry a width ({reason}).")]
    [Text("et", "Lõikemuster vajab kaaskoosluse versiooni, millel on täpselt üks sisend: partiidega kaup, mille kogus on pikkus ja mille partiidel on laius ({reason}).")]
    [NextStep("en", "Save and certify a BOM version of that alternative with one such input.")]
    [NextStep("et", "Salvesta ja kinnita selle alternatiivi koosluse versioon, millel on üks selline sisend.")]
    public const string PatternInputInvalid = "planning.pattern-input-invalid";

    /// <summary>A piece of a cut pattern is not an output of the BOM version, or the planned item is not among the pieces.</summary>
    [Text("en", "Every piece of a cutting pattern must be an output of the BOM version, and the planned item must be one of the pieces.")]
    [Text("et", "Lõikemustri iga tükk peab olema koosluse versiooni väljund ja planeeritav kaup peab olema üks tükkidest.")]
    [NextStep("en", "Save a BOM version with that output, or remove the piece.")]
    [NextStep("et", "Salvesta koosluse versioon selle väljundiga või eemalda tükk.")]
    public const string PatternOutputUnknown = "planning.pattern-output-unknown";

    /// <summary>A cut pattern does not match the BOM version valid on a proposal's start date (args <c>item</c>, <c>alternative</c>, <c>version</c>).</summary>
    [Text("en", "The cutting pattern of {item} alternative {alternative} does not match BOM version {version}, valid on the start date, so it is not used there.")]
    [Text("et", "Kauba {item} alternatiivi {alternative} lõikemuster ei vasta alguskuupäeval kehtivale koosluse versioonile {version}, seega seda seal ei kasutata.")]
    [NextStep("en", "Set the cutting pattern again for that version, or plan another start date.")]
    [NextStep("et", "Määra lõikemuster selle versiooni jaoks uuesti või planeeri muu alguskuupäev.")]
    public const string PatternMismatch = "planning.pattern-mismatch";

    /// <summary>Warning: a material has no nominal width, so its incoming and proposed (virtual) coils fit nothing (arg <c>item</c>; erratum PE32).</summary>
    [Text("en", "{item} has no nominal width, so its incoming and proposed coils are not cut.")]
    [Text("et", "Kaubal {item} puudub nominaallaius, seega selle saabuvaid ja ettepanekurulle ei lõigata.")]
    [NextStep("en", "Set the nominal width in the item's planning parameters.")]
    [NextStep("et", "Määra kauba planeerimisparameetrites nominaallaius.")]
    public const string NominalWidthMissing = "planning.nominal-width-missing";

    /// <summary>A cutting pattern names an alternative the item has no BOM for (field <c>alternative</c>; erratum PE32).</summary>
    [Text("en", "The item has no BOM with this alternative.")]
    [Text("et", "Kaubal pole selle alternatiiviga koosluseid.")]
    [NextStep("en", "Choose an existing BOM alternative of the item, or save a BOM version with this alternative first.")]
    [NextStep("et", "Vali kauba olemasolev koosluse alternatiiv või salvesta enne selle alternatiiviga koosluse versioon.")]
    public const string BomAlternativeUnknown = "planning.bom-alternative-unknown";

    /// <summary>Warning: a cut item's material is itself a cut item (a slitting chain), which P2 does not plan (args <c>item</c>, <c>material</c>; erratum PE32(n)).</summary>
    [Text("en", "{material} is itself cut from coils, so the plan does not propose supply of it for {item}; that part stays uncovered.")]
    [Text("et", "Kaup {material} lõigatakse ise rullidest, seega plaan ei paku selle varu kaubale {item}; see osa jääb katmata.")]
    [NextStep("en", "Plan {material} on its own first, or order it by hand.")]
    [NextStep("et", "Planeeri esmalt kaupa {material} eraldi või telli see käsitsi.")]
    public const string CutChainUnsupported = "planning.cut-chain-unsupported";

    /// <summary>An amount of the plan is outside <c>decimal</c>'s range (field <c>itemNo</c>, arg <c>item</c>: the item being planned; planning-extensions decision 8).</summary>
    [Text("en", "The plan of {item} has an amount too large to compute.")]
    [Text("et", "Kauba {item} plaanis on summa, mis on arvutamiseks liiga suur.")]
    [NextStep("en", "Correct the item's demand, sourcing or parameters, or plan fewer items.")]
    [NextStep("et", "Paranda kauba vajadust, hankeallikat või parameetreid või planeeri vähem kaupu.")]
    public const string AmountOutOfRange = "planning.amount-out-of-range";

    /// <summary>Warning: the company's sourcing rule chose none of the item's vendors, so its proposal has no vendor (field <c>itemNo</c>, args <c>item</c> and <c>provider</c>: the bound provider, left out when none is bound and a refinement declined; planning-extensions decision 12).</summary>
    [Text("en", "The company's vendor choice[ ({provider})] chose none of the vendors for {item}; it is proposed without a vendor.")]
    [Text("et", "Ettevõtte hankija valik[ ({provider})] ei valinud ühtegi kauba {item} hankijat; ostuettepanek tehakse ilma hankijata.")]
    [NextStep("en", "Choose another provider for the purchase vendor choice, or the built-in rule.")]
    [NextStep("et", "Vali hankija valikule ostul teine pakkuja või sisseehitatud reegel.")]
    public const string SourcingDeclined = "planning.sourcing-declined";

    /// <summary>Warning (X3, PX3-4): in the cut step, the company's sourcing rule chose none of a material's fitting vendors, so that material is not bought for the cut (field <c>itemNo</c>, args <c>item</c> = the material, <c>provider</c> as <see cref="SourcingDeclined"/>, <c>cutItem</c>).</summary>
    [Text("en", "The company's vendor choice[ ({provider})] chose none of the vendors for {item}, so {item} is not bought for cutting {cutItem}.")]
    [Text("et", "Ettevõtte hankija valik[ ({provider})] ei valinud ühtegi kauba {item} hankijat, seega kaupa {item} ei osteta kauba {cutItem} lõikamiseks.")]
    [NextStep("en", "Choose another provider for the purchase vendor choice, or the built-in rule.")]
    [NextStep("et", "Vali hankija valikule ostul teine pakkuja või sisseehitatud reegel.")]
    public const string CutSourcingDeclined = "planning.cut-sourcing-declined";

    /// <summary>P3: A set id (field setId, arg max 50): at most {max} characters of A–Z, a–z, 0–9, '.', '_' and '-'.</summary>
    [Text("en", "The set id is at most {max} characters of letters A–Z, digits, '.', '_' and '-'.")]
    [Text("et", "Komplekti tunnus on kuni {max} märki tähti A–Z, numbreid, '.', '_' ja '-'.")]
    [NextStep("en", "Choose another set id, or leave it out to use the command id.")]
    [NextStep("et", "Vali teine komplekti tunnus või jäta see ära, et kasutada käsu tunnust.")]
    public const string SetIdInvalid = "planning.set-id-invalid";

    /// <summary>P3: A set with this id already exists (field setId).</summary>
    [Text("en", "A proposal set with this id already exists.")]
    [Text("et", "Selle tunnusega ettepanekute komplekt on juba olemas.")]
    [NextStep("en", "Save the proposals with another set id, or open the existing set.")]
    [NextStep("et", "Salvesta ettepanekud teise komplekti tunnusega või ava olemasolev komplekt.")]
    public const string SetExists = "planning.set-exists";

    /// <summary>P3: No proposals were given, or none is left after skipping (field proposals).</summary>
    [Text("en", "There are no proposals to save.")]
    [Text("et", "Salvestamiseks pole ühtegi ettepanekut.")]
    [NextStep("en", "Read the plan's proposals again, or give at least one proposal with a vendor.")]
    [NextStep("et", "Loe plaani ettepanekud uuesti või anna vähemalt üks hankijaga ettepanek.")]
    public const string ProposalsRequired = "planning.proposals-required";

    /// <summary>P3: Two proposals share an id (field proposals[i].id, the second).</summary>
    [Text("en", "Two proposals have the same id.")]
    [Text("et", "Kahel ettepanekul on sama tunnus.")]
    [NextStep("en", "Give each proposal its own id and save again.")]
    [NextStep("et", "Anna igale ettepanekule oma tunnus ja salvesta uuesti.")]
    public const string ProposalDuplicateId = "planning.proposal-duplicate-id";

    /// <summary>P3: A proposal id is empty, has other characters than [A-Za-z0-9._-] or is over 30 (field proposals[i].id, arg max; PE48).</summary>
    [Text("en", "A proposal id is 1 to {max} letters, digits, '.', '_' or '-'.")]
    [Text("et", "Ettepaneku tunnus on 1 kuni {max} tähte, numbrit, '.', '_' või '-'.")]
    [NextStep("en", "Give the proposal a shorter id of letters, digits, '.', '_' or '-' and save again.")]
    [NextStep("et", "Anna ettepanekule lühem tunnus tähtedest, numbritest, '.', '_' või '-' ja salvesta uuesti.")]
    public const string ProposalIdInvalid = "planning.proposal-id-invalid";

    /// <summary>
    /// P3: The set would need more than 249 follow-ups (args followUps, max), or has more than 500 proposals (args
    /// proposals, max; PE51, checked first).
    /// </summary>
    [Text("en", "The set is too large[: it would create {followUps} orders][: it has {proposals} proposals]; at most {max} at once.")]
    [Text("et", "Komplekt on liiga suur[: see looks {followUps} tellimust][: selles on {proposals} ettepanekut]; korraga kuni {max}.")]
    [NextStep("en", "Save the proposals in smaller sets.")]
    [NextStep("et", "Salvesta ettepanekud väiksemate komplektidena.")]
    public const string ProposalSetTooLarge = "planning.proposal-set-too-large";

    /// <summary>P3: A quantity is not above 0, or batches are not whole.</summary>
    [Text("en", "The quantity must be above 0, and batches whole.")]
    [Text("et", "Kogus peab olema üle 0 ja partiide arv täisarv.")]
    [NextStep("en", "Correct the quantity or the batches and save again.")]
    [NextStep("et", "Paranda kogus või partiide arv ja salvesta uuesti.")]
    public const string QuantityInvalid = "planning.quantity-invalid";

    /// <summary>P3: A due date is before the start or order date, or a date is missing (field proposals[i].dueDate).</summary>
    [Text("en", "The due date is before the start or order date.")]
    [Text("et", "Tähtaeg on enne algus- või tellimuse kuupäeva.")]
    [NextStep("en", "Set a due date on or after the start or order date.")]
    [NextStep("et", "Määra tähtaeg algus- või tellimuse kuupäevale või hilisemaks.")]
    public const string DateInvalid = "planning.date-invalid";

    /// <summary>P3: A cut proposal's alternative has no active cutting pattern (field proposals[i].bomAlternative).</summary>
    [Text("en", "This BOM alternative has no active cutting pattern.")]
    [Text("et", "Sellel koosluse alternatiivil pole aktiivset lõikemustrit.")]
    [NextStep("en", "Set a cutting pattern for the alternative, or choose another alternative.")]
    [NextStep("et", "Määra alternatiivile lõikemuster või vali teine alternatiiv.")]
    public const string PatternNotFound = "planning.pattern-not-found";

    /// <summary>P3: A cut's lot has no stock at the location (field proposals[i].cuts[j].lot, arg lot).</summary>
    [Text("en", "Lot {lot} has no stock at this location.")]
    [Text("et", "Partiil {lot} pole selles laos varu.")]
    [NextStep("en", "Choose a lot with stock at the location.")]
    [NextStep("et", "Vali partii, millel on selles laos varu.")]
    public const string CutLotNotFound = "planning.cut-lot-not-found";

    /// <summary>P3: A cut's lot is not of the pattern's input item (args lot, item, expected).</summary>
    [Text("en", "Lot {lot} is of {item}, but the cutting pattern needs {expected}.")]
    [Text("et", "Partii {lot} on kaup {item}, kuid lõikemuster vajab kaupa {expected}.")]
    [NextStep("en", "Choose a lot of {expected}.")]
    [NextStep("et", "Vali kauba {expected} partii.")]
    public const string CutLotWrongItem = "planning.cut-lot-wrong-item";

    /// <summary>P3: A cut's lot is narrower than the pattern's used width (args width, usedWidth).</summary>
    [Text("en", "The lot is {width} mm wide, but the pattern uses {usedWidth} mm.")]
    [Text("et", "Partii on {width} mm lai, kuid muster kasutab {usedWidth} mm.")]
    [NextStep("en", "Choose a wider lot or another pattern.")]
    [NextStep("et", "Vali laiem partii või teine muster.")]
    public const string CutTooNarrow = "planning.cut-too-narrow";

    /// <summary>P3: The set's cuts on a lot, counted in order up to this one, need more than its available length (args lot, available, needed).</summary>
    [Text("en", "The cuts need {needed} of lot {lot}, but only {available} is available.")]
    [Text("et", "Lõiked vajavad partiist {lot} kogust {needed}, kuid saadaval on ainult {available}.")]
    [NextStep("en", "Cut fewer batches from the lot, or take another lot.")]
    [NextStep("et", "Lõika partiist vähem partiisid või võta teine partii.")]
    public const string CutOverLength = "planning.cut-over-length";

    /// <summary>P3: A cut names no single source, or a receipt or purchase proposal of another item, or more than its outstanding or proposed length (args available, needed).</summary>
    [Text("en", "The cut's source is not usable: it must be one lot, receipt or purchase proposal of the pattern's input with enough length.")]
    [Text("et", "Lõike allikas pole kasutatav: see peab olema üks mustri sisendi partii, laekumine või ostuettepanek, millel on piisavalt pikkust.")]
    [NextStep("en", "Name one source of the pattern's input with enough length.")]
    [NextStep("et", "Nimeta üks piisava pikkusega mustri sisendi allikas.")]
    public const string CutSourceInvalid = "planning.cut-source-invalid";

    /// <summary>P3: Warning: a proposal was not stored (args id, reason no-vendor or depends-on-skipped).</summary>
    [Text("en", "Proposal {id} was not saved ({reason}).")]
    [Text("et", "Ettepanekut {id} ei salvestatud ({reason}).")]
    [NextStep("en", "Set a sourcing for the item and read the plan again, or add a vendor to the proposal.")]
    [NextStep("et", "Määra kaubale hankeallikas ja loe plaani uuesti või lisa ettepanekule hankija.")]
    public const string ProposalSkipped = "planning.proposal-skipped";

    /// <summary>P3: Only a person accepts proposals (field setId, rule person-required).</summary>
    [Text("en", "Only a person can accept proposals.")]
    [Text("et", "Ettepanekuid saab kinnitada ainult inimene.")]
    [NextStep("en", "Ask a person to review and accept the set.")]
    [NextStep("et", "Palu inimesel komplekt üle vaadata ja kinnitada.")]
    public const string AcceptNeedsPerson = "planning.accept-needs-person";

    /// <summary>P3: No set has this id (field setId).</summary>
    [Text("en", "There is no proposal set with this id.")]
    [Text("et", "Selle tunnusega ettepanekute komplekti pole.")]
    [NextStep("en", "Open the planning proposals list and pick a set.")]
    [NextStep("et", "Ava planeerimise ettepanekute loend ja vali komplekt.")]
    public const string SetNotFound = "planning.set-not-found";

    /// <summary>P3: The set is not saved any more (field setId, arg status).</summary>
    [Text("en", "The set is {status}, so it can no longer be accepted or discarded.")]
    [Text("et", "Komplekt on olekus {status}, seega seda ei saa enam kinnitada ega sellest loobuda.")]
    [NextStep("en", "Save new proposals from the current plan.")]
    [NextStep("et", "Salvesta uued ettepanekud praegusest plaanist.")]
    public const string SetNotOpen = "planning.set-not-open";

    /// <summary>P3: An accepted id is not a proposal of the set (field proposalIds[i]).</summary>
    [Text("en", "The set has no proposal with this id.")]
    [Text("et", "Komplektis pole selle tunnusega ettepanekut.")]
    [NextStep("en", "Choose proposals of the set.")]
    [NextStep("et", "Vali komplekti ettepanekud.")]
    public const string ProposalNotFound = "planning.proposal-not-found";

    /// <summary>P3: A cut proposal is accepted without the purchase proposal it draws on (field proposalIds, arg needs).</summary>
    [Text("en", "The accepted proposals also need {needs}.")]
    [Text("et", "Kinnitatud ettepanekud vajavad ka ettepanekut {needs}.")]
    [NextStep("en", "Accept {needs} too, or leave out the proposals that draw on it.")]
    [NextStep("et", "Kinnita ka {needs} või jäta välja ettepanekud, mis seda kasutavad.")]
    public const string ProposalDepends = "planning.proposal-depends";

    /// <summary>P3: Another set was accepted at the location after this one was saved (field setId, args savedAt, current).</summary>
    [Text("en", "Superseded by a later acceptance: the set was saved at acceptance {savedAt}, the location is at {current}.")]
    [Text("et", "Asendatud hilisema kinnitusega: komplekt salvestati kinnituse {savedAt} ajal, ladu on kinnitusel {current}.")]
    [NextStep("en", "Read the plan again and save new proposals.")]
    [NextStep("et", "Loe plaani uuesti ja salvesta uued ettepanekud.")]
    public const string ProposalsSuperseded = "planning.proposals-superseded";

    /// <summary>P3: Warning: the plan's basis changed since the set was saved (field basis).</summary>
    [Text("en", "The plan has changed since these proposals were saved.")]
    [Text("et", "Plaan on pärast nende ettepanekute salvestamist muutunud.")]
    [NextStep("en", "Review the set, or read the plan again and save new proposals.")]
    [NextStep("et", "Vaata komplekt üle või loe plaani uuesti ja salvesta uued ettepanekud.")]
    public const string ProposalsStale = "planning.proposals-stale";

    /// <summary>P3: Warning: the plan could not be read to check the set (field basis, args code, provider, slot).</summary>
    [Text("en", "The plan could not be read to check whether these proposals are current ({code}).")]
    [Text("et", "Plaani ei saanud lugeda, et kontrollida, kas need ettepanekud on ajakohased ({code}).")]
    [NextStep("en", "Fix the planning rule binding, or review the set by hand.")]
    [NextStep("et", "Paranda planeerimise reegli sidumine või vaata komplekt käsitsi üle.")]
    public const string StaleCheckFailed = "planning.stale-check-failed";

    /// <summary>P3: The plan has no proposals to save (field scope): a scheduled run is skipped.</summary>
    [Text("en", "The plan has no proposals, so nothing was saved.")]
    [Text("et", "Plaanis pole ettepanekuid, seega midagi ei salvestatud.")]
    [NextStep("en", "None needed: the next run saves when there is something to propose.")]
    [NextStep("et", "Midagi pole vaja teha: järgmine käivitus salvestab, kui on midagi pakkuda.")]
    public const string NothingToSave = "planning.nothing-to-save";

    /// <summary>P3: A basis is given without the scope it was read with (field scope).</summary>
    [Text("en", "A plan basis needs the plan scope it was read with.")]
    [Text("et", "Plaani alus vajab plaani ulatust, millega see loeti.")]
    [NextStep("en", "Give the scope of the read, or leave the basis out.")]
    [NextStep("et", "Anna lugemise ulatus või jäta alus ära.")]
    public const string ScopeRequired = "planning.scope-required";

    /// <summary>P3: The source system is not 1–50 characters of A–Z, a–z, 0–9, '.', '_' and '-' (field source, arg max).</summary>
    [Text("en", "The source system is 1 to {max} characters of letters A–Z, digits, '.', '_' and '-'.")]
    [Text("et", "Lähtesüsteem on 1 kuni {max} märki tähti A–Z, numbreid, '.', '_' ja '-'.")]
    [NextStep("en", "Correct the source system name, or leave it out.")]
    [NextStep("et", "Paranda lähtesüsteemi nimi või jäta see ära.")]
    public const string SourceInvalid = "planning.source-invalid";

    /// <summary>P3: The external reference is longer than 100 characters or has a control character (field externalRef, arg max).</summary>
    [Text("en", "The external reference is at most {max} printable characters.")]
    [Text("et", "Väline viide on kuni {max} prinditavat märki.")]
    [NextStep("en", "Shorten the reference or remove its control characters.")]
    [NextStep("et", "Lühenda viidet või eemalda sellest juhtmärgid.")]
    public const string ExternalRefInvalid = "planning.external-ref-invalid";

    /// <summary>C1: The order a change proposal names does not exist or no acceptance created it (field proposals[i].changesOrder, arg order).</summary>
    [Text("en", "There is no draft order {order} that a planning acceptance created.")]
    [Text("et", "Planeerimise kinnitusega loodud mustandtellimust {order} pole.")]
    [NextStep("en", "Read the planned orders again and save what the plan proposes.")]
    [NextStep("et", "Loe planeeritud tellimused uuesti ja salvesta, mida plaan pakub.")]
    public const string OrderNotFound = "planning.order-not-found";

    /// <summary>C1: The order a change proposal names is no longer a draft (args order, status; proposal at acceptance).</summary>
    [Text("en", "The order {order} is {status}; only a draft order is changed by planning.")]
    [Text("et", "Tellimus {order} on olekus {status}; planeerimine muudab ainult mustandtellimust.")]
    [NextStep("en", "Read the planned orders again: the plan proposes a new order instead.")]
    [NextStep("et", "Loe planeeritud tellimused uuesti: plaan pakub selle asemel uue tellimuse.")]
    public const string OrderNotDraft = "planning.order-not-draft";

    /// <summary>C1: The order changed since the plan read it (args order, version, current; proposal at acceptance).</summary>
    [Text("en", "The order {order} has changed since the plan read it (version {version}, now {current}).")]
    [Text("et", "Tellimus {order} on pärast plaani lugemist muutunud (versioon {version}, nüüd {current}).")]
    [NextStep("en", "Read the planned orders again and save new proposals.")]
    [NextStep("et", "Loe planeeritud tellimused uuesti ja salvesta uued ettepanekud.")]
    public const string OrderChanged = "planning.order-changed";

    /// <summary>C1: A change proposal does not match its order (field proposals[i].&lt;member&gt;, args member, order).</summary>
    [Text("en", "The change proposal's {member} does not match the order {order}.")]
    [Text("et", "Muudatusettepaneku väli {member} ei vasta tellimusele {order}.")]
    [NextStep("en", "Read the planned orders again and save the change proposal as the plan gives it.")]
    [NextStep("et", "Loe planeeritud tellimused uuesti ja salvesta muudatusettepanek nii, nagu plaan selle annab.")]
    public const string ChangeMismatch = "planning.change-mismatch";

    /// <summary>C1: Two proposals of a set change the same order or order line (field proposals[i].changesOrder, args order, line, first).</summary>
    [Text("en", "The order {order} is already changed by proposal {first} of this set.")]
    [Text("et", "Tellimust {order} muudab juba selle komplekti ettepanek {first}.")]
    [NextStep("en", "Save one change proposal per order or order line.")]
    [NextStep("et", "Salvesta üks muudatusettepanek tellimuse või tellimuse rea kohta.")]
    public const string ChangeDuplicate = "planning.change-duplicate";
}
