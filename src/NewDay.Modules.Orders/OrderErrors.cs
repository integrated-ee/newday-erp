using NewDay.Kernel;

namespace NewDay.Modules.Orders;

/// <summary>
/// The stable error codes of the orders module (docs/specs/orders.md). Never rename or reuse a shipped code. Orders
/// handlers also pass on finance's <c>account.*</c>, <c>currency.*</c> and <c>dimension.*</c>, purchasing's
/// <c>vendor.*</c>, inventory's <c>item.*</c>, <c>location.*</c>, <c>bin.*</c> and <c>stock.*</c>, and the kernel's
/// <c>period.*</c>.
/// </summary>
public static class OrderErrors
{
    /// <summary>The GRNI or SNI account allows direct posting (arg <c>account</c>).</summary>
    [Text("en", "Account {account} allows direct posting; only order documents may post to it.")]
    [Text("et", "Kontole {account} saab otse konteerida; sellele tohivad konteerida ainult tellimuste dokumendid.")]
    [NextStep("en", "Turn direct posting off on the account, then set the order posting setup again.")]
    [NextStep("et", "Lülita kontol otsekonteerimine välja ja määra tellimuste konteerimine uuesti.")]
    public const string AccountAllowsDirectPosting = "order.account-allows-direct-posting";

    /// <summary>The GRNI or SNI account of a product group cannot change once set (args <c>productGroup</c>, <c>account</c>).</summary>
    [Text("en", "This account of {productGroup} is {account} and cannot change.")]
    [Text("et", "Grupi {productGroup} see konto on {account} ja seda ei saa muuta.")]
    public const string AccountLocked = "order.account-locked";

    /// <summary>GRNI and SNI are the same account (arg <c>account</c>).</summary>
    [Text("en", "Goods received not invoiced and shipped not invoiced need two different accounts.")]
    [Text("et", "Saabunud arveteta kaupade ja lähetatud arveteta kaupade jaoks on vaja kahte eri kontot.")]
    public const string AccountsSame = "order.accounts-same";

    /// <summary>The item's product group has no order posting setup (arg <c>productGroup</c>).</summary>
    [Text("en", "Product posting group {productGroup} has no order posting setup.")]
    [Text("et", "Toote konteerimisgrupil {productGroup} pole tellimuste konteerimist.")]
    [NextStep("en", "Set the order posting setup of the product posting group first.")]
    [NextStep("et", "Määra esmalt toote konteerimisgrupi tellimuste konteerimine.")]
    public const string SetupMissing = "order.setup-missing";

    /// <summary>
    /// A warning of the setup record: the GRNI account holds a balance no receipt posted (args <c>account</c>,
    /// <c>balance</c>).
    /// </summary>
    [Text("en", "Account {account} holds {balance} that no receipt posted.")]
    [Text("et", "Kontol {account} on {balance}, mida ükski vastuvõtt ei konteerinud.")]
    [NextStep("en", "Bring the goods in with an opening receipt of their order.")]
    [NextStep("et", "Võta kaup vastu tellimuse algjäägi vastuvõtuga.")]
    public const string UnreferencedBalance = "order.unreferenced-balance";

    /// <summary>
    /// A line has no unit price and none can be defaulted: no stock at the location (args <c>item</c>, <c>location</c>).
    /// When a bound price rule gave none, arg <c>rule</c> names it and the optional part adds "; the price rule {rule} gave
    /// none" (docs/specs/price-rules.md decision 8); without a binding the text is the earlier message.
    /// </summary>
    [Text("en", "Give a unit price: {item} has no stock at {location} to take the cost from[; the price rule {rule} gave none].")]
    [Text("et", "Sisesta ühiku hind: kaubal {item} pole laos {location} varu, mille hinda kasutada[; hinnareegel {rule} ei andnud hinda].")]
    public const string UnitPriceRequired = "purchase.unit-price-required";

    /// <summary>A purchase order's <c>sourceRef</c> is longer than 50 characters (field <c>sourceRef</c>, rule <c>max-length</c>, arg <c>max</c>; docs/specs/planning.md PE33).</summary>
    [Text("en", "The source can be at most {max} characters.")]
    [Text("et", "Allikas võib olla kuni {max} märki.")]
    [NextStep("en", "Create the order again with a source of at most {max} characters, or without one.")]
    [NextStep("et", "Loo tellimus uuesti kuni {max}-märgilise allikaga või ilma selleta.")]
    public const string SourceRefInvalid = "purchase.source-ref-invalid";

    /// <summary>A subcontract line has no unit price; nothing defaults one (manufacturing M4, args <c>order</c>, <c>operation</c>).</summary>
    [Text("en", "Give the unit price of the subcontracted work on {order} operation {operation}.")]
    [Text("et", "Sisesta allhanketöö ühiku hind ({order}, operatsioon {operation}).")]
    [NextStep("en", "Enter the price agreed with the subcontractor.")]
    [NextStep("et", "Sisesta alltöövõtjaga kokku lepitud hind.")]
    public const string SubcontractUnitPriceRequired = "purchase.subcontract-unit-price-required";

    /// <summary>An opening receipt names a subcontract line: it takes only goods into stock (manufacturing M4, field <c>lines[i].orderLineNo</c>, arg <c>lineNo</c>).</summary>
    [Text("en", "Line {lineNo} is subcontracted work; an opening receipt takes only goods.")]
    [Text("et", "Rida {lineNo} on allhanketöö; algsaldo vastuvõtt võtab vastu ainult kaupa.")]
    [NextStep("en", "Receive the work with a receipt that is not an opening receipt.")]
    [NextStep("et", "Võta töö vastu tavalise (mitte algsaldo) vastuvõtuga.")]
    public const string OpeningReceiptSubcontractLine = "purchase.opening-receipt-subcontract-line";

    /// <summary>The order has no lines.</summary>
    [Text("en", "The order needs at least one line.")]
    [Text("et", "Tellimusel peab olema vähemalt üks rida.")]
    public const string OrderNoLines = "purchase.order-no-lines";

    /// <summary>The order has more than 500 lines.</summary>
    [Text("en", "An order has at most 500 lines.")]
    [Text("et", "Tellimusel võib olla kuni 500 rida.")]
    public const string OrderTooManyLines = "purchase.order-too-many-lines";

    /// <summary>The quantity is not above 0 with at most 6 decimals, or not whole for a serial item.</summary>
    [Text("en", "The quantity must be above 0 with at most 6 decimals, and whole for a serial item.")]
    [Text("et", "Kogus peab olema üle 0, kuni 6 komakohaga ja seerianumbriga kaubal täisarv.")]
    public const string OrderQuantityInvalid = "purchase.order-quantity-invalid";

    /// <summary>The unit price is negative or has more than 6 decimals.</summary>
    [Text("en", "The unit price must be 0 or more with at most 6 decimals.")]
    [Text("et", "Ühiku hind peab olema vähemalt 0 ja kuni 6 komakohaga.")]
    public const string OrderUnitPriceInvalid = "purchase.order-unit-price-invalid";

    /// <summary>The order changed since the version the change was made on (arg <c>version</c>).</summary>
    [Text("en", "The order is at version {version}; reload it and change it again.")]
    [Text("et", "Tellimus on versioonis {version}; laadi see uuesti ja muuda uuesti.")]
    public const string OrderVersionConflict = "purchase.order-version-conflict";

    /// <summary>The item or location of a line with receipts cannot change (arg <c>lineNo</c>).</summary>
    [Text("en", "Line {lineNo} has receipts; its item and location cannot change.")]
    [Text("et", "Real {lineNo} on vastuvõtte; selle kaupa ja ladu ei saa muuta.")]
    public const string OrderLineLocked = "purchase.order-line-locked";

    /// <summary>An <c>item</c> line names no item (docs/specs/manufacturing.md MF192, erratum E51).</summary>
    [Text("en", "An item line names its item.")]
    [Text("et", "Kauba real peab olema kaup.")]
    [NextStep("en", "Give the item, or make the line a subcontract line.")]
    [NextStep("et", "Sisesta kaup või muuda rida allhanke reaks.")]
    public const string OrderLineItemRequired = "purchase.order-line-item-required";

    /// <summary>A <c>subcontract</c> line names no production order or no operation (erratum E51; arg <c>field</c>).</summary>
    [Text("en", "A subcontract line names the production order and the operation it works on.")]
    [Text("et", "Allhanke real peavad olema tootmistellimus ja operatsioon, mida see teeb.")]
    [NextStep("en", "Give the production order and its subcontract operation.")]
    [NextStep("et", "Sisesta tootmistellimus ja selle allhanke operatsioon.")]
    public const string SubcontractLineReferenceRequired = "purchase.subcontract-line-reference-required";

    /// <summary>A <c>subcontract</c> line names an item or a location (erratum E51; arg <c>field</c>).</summary>
    [Text("en", "A subcontract line names a production order and an operation, not an item or a location.")]
    [Text("et", "Allhanke real on tootmistellimus ja operatsioon, mitte kaup ega ladu.")]
    [NextStep("en", "Leave the item and the location out, or make the line an item line.")]
    [NextStep("et", "Jäta kaup ja ladu välja või muuda rida kauba reaks.")]
    public const string SubcontractLineItemNotAllowed = "purchase.subcontract-line-item-not-allowed";

    /// <summary>A subcontract line on a system without Manufacturing, the provider of <c>purchase.subcontract-link</c> (M4).</summary>
    [Text("en", "Subcontract lines need the manufacturing module, which this system does not have.")]
    [Text("et", "Allhanke read vajavad tootmise moodulit, mida selles süsteemis ei ole.")]
    [NextStep("en", "Order the work as an item line, or install manufacturing.")]
    [NextStep("et", "Telli töö kauba reana või paigalda tootmise moodul.")]
    public const string SubcontractUnavailable = "purchase.subcontract-unavailable";

    /// <summary>The quantity is below what was received (args <c>lineNo</c>, <c>received</c>).</summary>
    [Text("en", "Line {lineNo} has {received} received; the quantity cannot be less.")]
    [Text("et", "Real {lineNo} on vastu võetud {received}; kogus ei saa olla väiksem.")]
    public const string OrderQuantityBelowReceived = "purchase.order-quantity-below-received";

    /// <summary>A line with receipts was left out of the change (arg <c>lineNo</c>).</summary>
    [Text("en", "Line {lineNo} has receipts and cannot be removed.")]
    [Text("et", "Real {lineNo} on vastuvõtte ja seda ei saa eemaldada.")]
    public const string OrderLineHasReceipts = "purchase.order-line-has-receipts";

    /// <summary>The vendor of an order with receipts cannot change.</summary>
    [Text("en", "The order has receipts; its vendor cannot change.")]
    [Text("et", "Tellimusel on vastuvõtte; hankijat ei saa muuta.")]
    public const string OrderVendorLocked = "purchase.order-vendor-locked";

    /// <summary>The currency of an order with receipts cannot change.</summary>
    [Text("en", "The order has receipts; its currency cannot change.")]
    [Text("et", "Tellimusel on vastuvõtte; valuutat ei saa muuta.")]
    public const string OrderCurrencyLocked = "purchase.order-currency-locked";

    /// <summary>The order is issued and has not changed since (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is already issued and has not changed since.")]
    [Text("et", "Tellimus {no} on juba saadetud ja pole sellest ajast muutunud.")]
    public const string OrderAlreadyIssued = "purchase.order-already-issued";

    /// <summary>The order is cancelled; that is final (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is cancelled.")]
    [Text("et", "Tellimus {no} on tühistatud.")]
    public const string OrderCancelled = "purchase.order-cancelled";

    /// <summary>An order with receipts cannot be cancelled (arg <c>no</c>).</summary>
    [Text("en", "Order {no} has receipts, so it cannot be cancelled.")]
    [Text("et", "Tellimusel {no} on vastuvõtte, seega seda ei saa tühistada.")]
    [NextStep("en", "Close the order instead: nothing more is expected.")]
    [NextStep("et", "Sulge tellimus: rohkem kaupa ei oodata.")]
    public const string OrderHasReceipts = "purchase.order-has-receipts";

    /// <summary>The order is closed (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is closed.")]
    [Text("et", "Tellimus {no} on suletud.")]
    [NextStep("en", "Reopen the order first.")]
    [NextStep("et", "Ava tellimus esmalt uuesti.")]
    public const string OrderClosed = "purchase.order-closed";

    /// <summary>Only a closed order is reopened (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is not closed.")]
    [Text("et", "Tellimus {no} ei ole suletud.")]
    public const string OrderNotClosed = "purchase.order-not-closed";

    /// <summary>No order has the number (arg <c>no</c>).</summary>
    [Text("en", "There is no purchase order {no}.")]
    [Text("et", "Ostutellimust {no} pole.")]
    public const string OrderNotFound = "purchase.order-not-found";

    /// <summary>A draft order is neither received nor closed (arg <c>no</c>; review M2).</summary>
    [Text("en", "Order {no} is a draft, not issued.")]
    [Text("et", "Tellimus {no} on mustand, seda pole saadetud.")]
    [NextStep("en", "Issue the order to receive goods, or cancel it if it is not needed.")]
    [NextStep("et", "Saada tellimus kauba vastuvõtuks või tühista see, kui seda pole vaja.")]
    public const string OrderNotIssued = "purchase.order-not-issued";

    /// <summary>The order has no line with the number (arg <c>lineNo</c>).</summary>
    [Text("en", "The order has no line {lineNo}.")]
    [Text("et", "Tellimusel pole rida {lineNo}.")]
    public const string OrderLineNotFound = "purchase.order-line-not-found";

    /// <summary>
    /// A receipt takes more than the line still expects; the lines of one receipt add up (args <c>ordered</c>,
    /// <c>received</c>, <c>requested</c>, <c>outstanding</c>).
    /// </summary>
    [Text("en", "Only {outstanding} of this line is still expected: {ordered} ordered, {received} received.")]
    [Text("et", "Sellelt realt oodatakse veel ainult {outstanding}: tellitud {ordered}, vastu võetud {received}.")]
    [NextStep("en", "Raise the order line's quantity first if more was delivered.")]
    [NextStep("et", "Kui tarniti rohkem, suurenda esmalt tellimuse rea kogust.")]
    public const string OverReceipt = "purchase.over-receipt";

    /// <summary>Kept for the shipped message list; an opening receipt needs no offset (docs/specs/orders.md OR40).</summary>
    [Text("en", "An opening receipt takes its offset from the goods received not invoiced account.")]
    [Text("et", "Algjäägi vastuvõtu vastaskonto on saabunud arveteta kaupade konto.")]
    public const string OpeningOffset = "purchase.opening-offset";

    /// <summary>No receipt has the number (arg <c>no</c>).</summary>
    [Text("en", "There is no purchase receipt {no}.")]
    [Text("et", "Kauba vastuvõttu {no} pole.")]
    public const string ReceiptNotFound = "purchase.receipt-not-found";

    /// <summary>The receipt has no line with the number (args <c>receipt</c>, <c>line</c>).</summary>
    [Text("en", "Receipt {receipt} has no line {line}.")]
    [Text("et", "Vastuvõtul {receipt} pole rida {line}.")]
    public const string ReceiptLineNotFound = "purchase.receipt-line-not-found";

    /// <summary>The receipt is reversed (arg <c>receipt</c>).</summary>
    [Text("en", "Receipt {receipt} is reversed.")]
    [Text("et", "Vastuvõtt {receipt} on tühistatud.")]
    public const string ReceiptReversed = "purchase.receipt-reversed";

    /// <summary>The receipt is another vendor's (arg <c>vendor</c>: the receipt's vendor id).</summary>
    [Text("en", "The receipt is from another vendor ({vendor}).")]
    [Text("et", "Vastuvõtt on teiselt hankijalt ({vendor}).")]
    public const string ReceiptVendorMismatch = "purchase.receipt-vendor-mismatch";

    /// <summary>The receipt is in another currency (arg <c>currency</c>: the receipt's).</summary>
    [Text("en", "The receipt is in {currency}; invoice it in {currency}.")]
    [Text("et", "Vastuvõtt on valuutas {currency}; arvelda see valuutas {currency}.")]
    public const string ReceiptCurrencyMismatch = "purchase.receipt-currency-mismatch";

    /// <summary>
    /// A line invoices more than is not yet invoiced; the lines of one invoice add up (args <c>notInvoiced</c>,
    /// <c>requested</c>; on a credit memo reversal also <c>receipt</c> and <c>line</c>).
    /// </summary>
    [Text("en", "Only {notInvoiced} of this receipt line is not yet invoiced.")]
    [Text("et", "Sellest vastuvõtu reast on arveta veel ainult {notInvoiced}.")]
    public const string ReceiptOverInvoiced = "purchase.receipt-over-invoiced";

    /// <summary>An invoiced receipt cannot be reversed (args <c>receipt</c>, <c>invoices</c>).</summary>
    [Text("en", "Receipt {receipt} is invoiced by {invoices}.")]
    [Text("et", "Vastuvõtt {receipt} on arveldatud arvega {invoices}.")]
    [NextStep("en", "Credit the invoice first, then reverse the receipt.")]
    [NextStep("et", "Krediteeri esmalt arve ja tühista siis vastuvõtt.")]
    public const string ReceiptInvoiced = "purchase.receipt-invoiced";

    /// <summary>A receipt with landed-cost charges not credited cannot be reversed (args <c>receipt</c>, <c>lines</c>; review M3, erratum E37).</summary>
    [Text("en", "Receipt {receipt} has landed-cost charges on line {lines} that are not credited.")]
    [Text("et", "Vastuvõtu {receipt} real {lines} on krediteerimata lisakulusid.")]
    [NextStep("en", "Credit the charges with the vendor's credit memo naming the receipt line, then reverse the receipt.")]
    [NextStep("et", "Krediteeri lisakulud hankija kreeditarvega, mis viitab vastuvõtu reale, ja tühista siis vastuvõtt.")]
    public const string ReceiptChargedUncredited = "purchase.receipt-charged-uncredited";

    /// <summary>The receipt is already reversed (arg <c>receipt</c>).</summary>
    [Text("en", "Receipt {receipt} is already reversed.")]
    [Text("et", "Vastuvõtt {receipt} on juba tühistatud.")]
    public const string ReceiptAlreadyReversed = "purchase.receipt-already-reversed";

    /// <summary>The reversal is dated before the receipt.</summary>
    [Text("en", "The reversal cannot be dated before the receipt.")]
    [Text("et", "Tühistamise kuupäev ei saa olla enne vastuvõttu.")]
    public const string ReverseBeforeReceipt = "purchase.reverse-before-receipt";

    /// <summary>The sales order has no lines.</summary>
    [Text("en", "The order needs at least one line.")]
    [Text("et", "Tellimusel peab olema vähemalt üks rida.")]
    public const string SalesOrderNoLines = "sales.order-no-lines";

    /// <summary>The sales order has more than 500 lines.</summary>
    [Text("en", "An order has at most 500 lines.")]
    [Text("et", "Tellimusel võib olla kuni 500 rida.")]
    public const string SalesOrderTooManyLines = "sales.order-too-many-lines";

    /// <summary>The quantity is not above 0 with at most 6 decimals, or not whole for a serial item.</summary>
    [Text("en", "The quantity must be above 0 with at most 6 decimals, and whole for a serial item.")]
    [Text("et", "Kogus peab olema üle 0, kuni 6 komakohaga ja seerianumbriga kaubal täisarv.")]
    public const string SalesOrderQuantityInvalid = "sales.order-quantity-invalid";

    /// <summary>The unit price is negative or has more than 6 decimals.</summary>
    [Text("en", "The unit price must be 0 or more with at most 6 decimals.")]
    [Text("et", "Ühiku hind peab olema vähemalt 0 ja kuni 6 komakohaga.")]
    public const string SalesOrderUnitPriceInvalid = "sales.order-unit-price-invalid";

    /// <summary>
    /// A sales order line has no unit price and no price rule gives one (arg <c>item</c>; docs/specs/price-rules.md
    /// decision 8). When a bound price rule gave none, arg <c>rule</c> names it and the optional part adds ": the price rule
    /// {rule} gave none".
    /// </summary>
    [Text("en", "Give a unit price for {item}[: the price rule {rule} gave none].")]
    [Text("et", "Sisesta ühiku hind kaubale {item}[: hinnareegel {rule} ei andnud hinda].")]
    public const string SalesOrderUnitPriceRequired = "sales.order-unit-price-required";

    /// <summary>The sales order changed since the version the change was made on (arg <c>version</c>).</summary>
    [Text("en", "The order is at version {version}; reload it and change it again.")]
    [Text("et", "Tellimus on versioonis {version}; laadi see uuesti ja muuda uuesti.")]
    public const string SalesOrderVersionConflict = "sales.order-version-conflict";

    /// <summary>The item or location of a line with shipments cannot change (arg <c>lineNo</c>).</summary>
    [Text("en", "Line {lineNo} has shipments; its item and location cannot change.")]
    [Text("et", "Real {lineNo} on lähetusi; selle kaupa ja ladu ei saa muuta.")]
    public const string SalesOrderLineLocked = "sales.order-line-locked";

    /// <summary>The quantity is below what was shipped (args <c>lineNo</c>, <c>shipped</c>).</summary>
    [Text("en", "Line {lineNo} has {shipped} shipped; the quantity cannot be less.")]
    [Text("et", "Realt {lineNo} on lähetatud {shipped}; kogus ei saa olla väiksem.")]
    public const string SalesOrderQuantityBelowShipped = "sales.order-quantity-below-shipped";

    /// <summary>A line with shipments was left out of the change (arg <c>lineNo</c>).</summary>
    [Text("en", "Line {lineNo} has shipments and cannot be removed.")]
    [Text("et", "Real {lineNo} on lähetusi ja seda ei saa eemaldada.")]
    public const string SalesOrderLineHasShipments = "sales.order-line-has-shipments";

    /// <summary>The customer of an order with shipments cannot change.</summary>
    [Text("en", "The order has shipments; its customer cannot change.")]
    [Text("et", "Tellimusel on lähetusi; klienti ei saa muuta.")]
    public const string SalesOrderCustomerLocked = "sales.order-customer-locked";

    /// <summary>The currency of an order with shipments cannot change.</summary>
    [Text("en", "The order has shipments; its currency cannot change.")]
    [Text("et", "Tellimusel on lähetusi; valuutat ei saa muuta.")]
    public const string SalesOrderCurrencyLocked = "sales.order-currency-locked";

    /// <summary>The sales order is released and has not changed since (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is already released and has not changed since.")]
    [Text("et", "Tellimus {no} on juba kinnitatud ja pole sellest ajast muutunud.")]
    public const string SalesOrderAlreadyReleased = "sales.order-already-released";

    /// <summary>The sales order is cancelled; that is final (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is cancelled.")]
    [Text("et", "Tellimus {no} on tühistatud.")]
    public const string SalesOrderCancelled = "sales.order-cancelled";

    /// <summary>A sales order with shipments cannot be cancelled (arg <c>no</c>).</summary>
    [Text("en", "Order {no} has shipments, so it cannot be cancelled.")]
    [Text("et", "Tellimusel {no} on lähetusi, seega seda ei saa tühistada.")]
    [NextStep("en", "Close the order instead: nothing more will be shipped.")]
    [NextStep("et", "Sulge tellimus: rohkem kaupa ei lähetata.")]
    public const string SalesOrderHasShipments = "sales.order-has-shipments";

    /// <summary>The sales order is closed (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is closed.")]
    [Text("et", "Tellimus {no} on suletud.")]
    [NextStep("en", "Reopen the order first.")]
    [NextStep("et", "Ava tellimus esmalt uuesti.")]
    public const string SalesOrderClosed = "sales.order-closed";

    /// <summary>Only a closed sales order is reopened (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is not closed.")]
    [Text("et", "Tellimus {no} ei ole suletud.")]
    public const string SalesOrderNotClosed = "sales.order-not-closed";

    /// <summary>No sales order has the number (arg <c>no</c>).</summary>
    [Text("en", "There is no sales order {no}.")]
    [Text("et", "Müügitellimust {no} pole.")]
    public const string SalesOrderNotFound = "sales.order-not-found";

    /// <summary>A draft sales order is neither shipped nor closed (arg <c>no</c>).</summary>
    [Text("en", "Order {no} is a draft, not released.")]
    [Text("et", "Tellimus {no} on mustand, seda pole kinnitatud.")]
    [NextStep("en", "Release the order to ship goods, or cancel it if it is not needed.")]
    [NextStep("et", "Kinnita tellimus kauba lähetamiseks või tühista see, kui seda pole vaja.")]
    public const string SalesOrderNotReleased = "sales.order-not-released";

    /// <summary>The sales order has no line with the number (arg <c>lineNo</c>).</summary>
    [Text("en", "The order has no line {lineNo}.")]
    [Text("et", "Tellimusel pole rida {lineNo}.")]
    public const string SalesOrderLineNotFound = "sales.order-line-not-found";

    /// <summary>
    /// A shipment takes more than the line still has outstanding; the lines of one shipment add up (args <c>ordered</c>,
    /// <c>shipped</c>, <c>requested</c>, <c>outstanding</c>).
    /// </summary>
    [Text("en", "Only {outstanding} of this line is still to ship: {ordered} ordered, {shipped} shipped.")]
    [Text("et", "Sellelt realt on lähetada veel ainult {outstanding}: tellitud {ordered}, lähetatud {shipped}.")]
    [NextStep("en", "Raise the order line's quantity first if more is to be shipped.")]
    [NextStep("et", "Kui lähetatakse rohkem, suurenda esmalt tellimuse rea kogust.")]
    public const string OverShipment = "sales.over-shipment";

    /// <summary>No shipment has the number (arg <c>shipment</c>).</summary>
    [Text("en", "There is no shipment {shipment}.")]
    [Text("et", "Lähetust {shipment} pole.")]
    public const string ShipmentNotFound = "sales.shipment-not-found";

    /// <summary>The shipment has no line with the number (args <c>shipment</c>, <c>line</c>).</summary>
    [Text("en", "Shipment {shipment} has no line {line}.")]
    [Text("et", "Lähetusel {shipment} pole rida {line}.")]
    public const string ShipmentLineNotFound = "sales.shipment-line-not-found";

    /// <summary>The shipment is reversed (arg <c>shipment</c>).</summary>
    [Text("en", "Shipment {shipment} is reversed.")]
    [Text("et", "Lähetus {shipment} on tühistatud.")]
    public const string ShipmentReversed = "sales.shipment-reversed";

    /// <summary>The shipment is another customer's (arg <c>customer</c>: the shipment's customer id).</summary>
    [Text("en", "The shipment is to another customer ({customer}).")]
    [Text("et", "Lähetus on teisele kliendile ({customer}).")]
    public const string ShipmentCustomerMismatch = "sales.shipment-customer-mismatch";

    /// <summary>The shipment's order is in another currency (arg <c>currency</c>: the shipment's).</summary>
    [Text("en", "The shipment is in {currency}; invoice it in {currency}.")]
    [Text("et", "Lähetus on valuutas {currency}; arvelda see valuutas {currency}.")]
    public const string ShipmentCurrencyMismatch = "sales.shipment-currency-mismatch";

    /// <summary>The invoice line's product group is not the shipped item's (arg <c>productGroup</c>: the item's).</summary>
    [Text("en", "The shipped item is in product posting group {productGroup}; invoice it in that group.")]
    [Text("et", "Lähetatud kaup on toote konteerimisgrupis {productGroup}; arvelda see selles grupis.")]
    public const string ShipmentProductGroupMismatch = "sales.shipment-product-group-mismatch";

    /// <summary>
    /// A line invoices more than is not yet invoiced; the lines of one invoice add up (args <c>notInvoiced</c>,
    /// <c>requested</c>; on a credit memo reversal also <c>shipment</c> and <c>line</c>).
    /// </summary>
    [Text("en", "Only {notInvoiced} of this shipment line is not yet invoiced.")]
    [Text("et", "Sellest lähetuse reast on arveta veel ainult {notInvoiced}.")]
    public const string ShipmentOverInvoiced = "sales.shipment-over-invoiced";

    /// <summary>An invoiced shipment cannot be reversed (args <c>shipment</c>, <c>invoices</c>).</summary>
    [Text("en", "Shipment {shipment} is invoiced by {invoices}.")]
    [Text("et", "Lähetus {shipment} on arveldatud arvega {invoices}.")]
    [NextStep("en", "Credit the invoice first, then reverse the shipment.")]
    [NextStep("et", "Krediteeri esmalt arve ja tühista siis lähetus.")]
    public const string ShipmentInvoiced = "sales.shipment-invoiced";

    /// <summary>The shipment is already reversed (arg <c>shipment</c>).</summary>
    [Text("en", "Shipment {shipment} is already reversed.")]
    [Text("et", "Lähetus {shipment} on juba tühistatud.")]
    public const string ShipmentAlreadyReversed = "sales.shipment-already-reversed";

    /// <summary>The reversal is dated before the shipment.</summary>
    [Text("en", "The reversal cannot be dated before the shipment.")]
    [Text("et", "Tühistamise kuupäev ei saa olla enne lähetust.")]
    public const string ReverseBeforeShipment = "sales.reverse-before-shipment";

    // --- returns (O3, docs/specs/orders.md §9) ---------------------------------------------------------------------------

    /// <summary>
    /// A return takes more of a receipt line than was received and not returned; the lines of one return add up (args
    /// <c>received</c>, <c>returned</c>, <c>requested</c>).
    /// </summary>
    [Text("en", "Only {received} were received on this line and {returned} are returned already; {requested} cannot be returned.")]
    [Text("et", "Sellel real võeti vastu {received} ja {returned} on juba tagastatud; {requested} ei saa tagastada.")]
    public const string OverReturn = "purchase.over-return";

    /// <summary>A returned serial number is not one the receipt line received (arg <c>serial</c>).</summary>
    [Text("en", "Serial number {serial} was not received on this receipt line.")]
    [Text("et", "Seerianumbrit {serial} sellel vastuvõtu real vastu ei võetud.")]
    public const string ReturnSerialNotReceived = "purchase.return-serial-not-received";

    /// <summary>A vendor credit takes more of a return line than is not credited; the lines of one credit memo add up (args <c>notCredited</c>, <c>requested</c>).</summary>
    [Text("en", "Only {notCredited} of this return line is not yet credited.")]
    [Text("et", "Sellest tagastuse reast on krediteerimata veel ainult {notCredited}.")]
    public const string ReturnOverCredited = "purchase.return-over-credited";

    /// <summary>
    /// A landed-cost credit takes back more of a receipt line's charges than is not yet credited; the lines of one credit
    /// memo add up (field <c>lines[n].unitPrice</c>, args <c>notCredited</c>, <c>requested</c>; manufacturing MF137).
    /// </summary>
    [Text("en", "Only {notCredited} of the charges on this receipt line is not yet credited.")]
    [Text("et", "Selle vastuvõtu rea lisakuludest on krediteerimata veel ainult {notCredited}.")]
    public const string ChargeOverCredited = "purchase.charge-over-credited";

    /// <summary>A landed-cost charge names a receipt line that does not exist, or names only half of it (field <c>lines[n].chargeReceiptNo</c>, args <c>receipt</c>, <c>line</c>).</summary>
    [Text("en", "Receipt {receipt} has no line {line} to charge.")]
    [Text("et", "Vastuvõtul {receipt} ei ole rida {line}, millele kulu lisada.")]
    public const string ChargeReceiptLineNotFound = "purchase.charge-receipt-line-not-found";

    /// <summary>A landed-cost charge names a subcontract receipt line, which moved no stock (manufacturing M4, field <c>lines[n].chargeReceiptNo</c>, args <c>receipt</c>, <c>line</c>).</summary>
    [Text("en", "Receipt {receipt} line {line} is subcontracted work; a landed-cost charge needs goods received into stock.")]
    [Text("et", "Vastuvõtu {receipt} rida {line} on allhanketöö; lisakulu saab lisada ainult lattu võetud kaubale.")]
    [NextStep("en", "Charge a goods line of the receipt, or post the cost as a line without a receipt.")]
    [NextStep("et", "Lisa kulu vastuvõtu kaubareale või konteeri see vastuvõtuta reana.")]
    public const string ChargeSubcontractLine = "purchase.charge-subcontract-line";

    /// <summary>The receipt or return is another vendor's (arg <c>vendor</c>).</summary>
    [Text("en", "This document is another vendor's ({vendor}).")]
    [Text("et", "See dokument on teise hankija oma ({vendor}).")]
    public const string ReturnVendorMismatch = "purchase.return-vendor-mismatch";

    /// <summary>A return credited by a vendor credit memo cannot be reversed (args <c>return</c>, <c>creditMemos</c>).</summary>
    [Text("en", "Return {return} is credited by {creditMemos}.")]
    [Text("et", "Tagastus {return} on krediteeritud kreeditarvega {creditMemos}.")]
    [NextStep("en", "Reverse the vendor's credit memo first, then the return.")]
    [NextStep("et", "Tühista esmalt hankija kreeditarve ja siis tagastus.")]
    public const string ReturnCredited = "purchase.return-credited";

    /// <summary>
    /// A receipt with returns that stand cannot be reversed; its invoice cannot be credited while an invoiced return of it is
    /// not credited by the vendor (args <c>receipt</c>, <c>returns</c>).
    /// </summary>
    [Text("en", "Receipt {receipt} has goods returned by {returns}.")]
    [Text("et", "Vastuvõtust {receipt} on kaupa tagastatud tagastusega {returns}.")]
    [NextStep("en", "Reverse the return, or, to credit the invoice, enter the vendor's credit memo for the return first.")]
    [NextStep("et", "Tühista tagastus või, et arvet krediteerida, sisesta enne hankija kreeditarve tagastuse kohta.")]
    public const string ReceiptReturned = "purchase.receipt-returned";

    /// <summary>There is no return shipment with the number (arg <c>no</c>).</summary>
    [Text("en", "There is no return to vendor {no}.")]
    [Text("et", "Tagastust hankijale {no} pole.")]
    public const string ReturnShipmentNotFound = "purchase.return-not-found";

    /// <summary>The return shipment has no line with the number (args <c>return</c>, <c>line</c>).</summary>
    [Text("en", "Return {return} has no line {line}.")]
    [Text("et", "Tagastusel {return} pole rida {line}.")]
    public const string ReturnShipmentLineNotFound = "purchase.return-line-not-found";

    /// <summary>The return shipment is reversed (arg <c>return</c>).</summary>
    [Text("en", "Return {return} is reversed.")]
    [Text("et", "Tagastus {return} on tühistatud.")]
    public const string ReturnShipmentReversed = "purchase.return-reversed";

    /// <summary>The return shipment is already reversed (arg <c>return</c>).</summary>
    [Text("en", "Return {return} is already reversed.")]
    [Text("et", "Tagastus {return} on juba tühistatud.")]
    public const string ReturnShipmentAlreadyReversed = "purchase.return-already-reversed";

    /// <summary>The return's reversal is dated before the return (arg <c>date</c>).</summary>
    [Text("en", "The reversal cannot be dated before the return ({date}).")]
    [Text("et", "Tühistamise kuupäev ei saa olla enne tagastust ({date}).")]
    public const string ReverseBeforeReturn = "purchase.reverse-before-return";

    /// <summary>
    /// A return takes more of a shipment line than was shipped and not returned; the lines of one return add up (args
    /// <c>shipped</c>, <c>returned</c>, <c>requested</c>).
    /// </summary>
    [Text("en", "Only {shipped} were shipped on this line and {returned} are returned already; {requested} cannot be returned.")]
    [Text("et", "Sellel real lähetati {shipped} ja {returned} on juba tagastatud; {requested} ei saa tagastada.")]
    public const string SalesOverReturn = "sales.over-return";

    /// <summary>A returned serial number is not one the shipment line shipped (arg <c>serial</c>).</summary>
    [Text("en", "Serial number {serial} was not shipped on this shipment line.")]
    [Text("et", "Seerianumbrit {serial} sellel lähetuse real ei lähetatud.")]
    public const string ReturnSerialNotShipped = "sales.return-serial-not-shipped";

    /// <summary>The shipment is another customer's (arg <c>customer</c>).</summary>
    [Text("en", "The shipment is to another customer ({customer}).")]
    [Text("et", "Lähetus on teisele kliendile ({customer}).")]
    public const string ReturnCustomerMismatch = "sales.return-customer-mismatch";

    /// <summary>A shipment with returns that stand cannot be reversed (args <c>shipment</c>, <c>returns</c>).</summary>
    [Text("en", "Shipment {shipment} has goods returned by {returns}.")]
    [Text("et", "Lähetusest {shipment} on kaupa tagastatud tagastusega {returns}.")]
    [NextStep("en", "Reverse the return first.")]
    [NextStep("et", "Tühista esmalt tagastus.")]
    public const string ShipmentReturned = "sales.shipment-returned";

    /// <summary>A customer return named by a credit memo cannot be reversed (args <c>return</c>, <c>creditMemos</c>).</summary>
    [Text("en", "Return {return} is credited by {creditMemos}.")]
    [Text("et", "Tagastus {return} on krediteeritud kreeditarvega {creditMemos}.")]
    [NextStep("en", "Reverse the credit memo first, then the return.")]
    [NextStep("et", "Tühista esmalt kreeditarve ja siis tagastus.")]
    public const string SalesReturnCredited = "sales.return-credited";

    /// <summary>There is no return receipt with the number (arg <c>no</c>).</summary>
    [Text("en", "There is no customer return {no}.")]
    [Text("et", "Kliendi tagastust {no} pole.")]
    public const string ReturnReceiptNotFound = "sales.return-not-found";

    /// <summary>The return receipt has no line with the number (args <c>return</c>, <c>line</c>).</summary>
    [Text("en", "Return {return} has no line {line}.")]
    [Text("et", "Tagastusel {return} pole rida {line}.")]
    public const string ReturnReceiptLineNotFound = "sales.return-line-not-found";

    /// <summary>The return receipt is reversed (arg <c>return</c>).</summary>
    [Text("en", "Return {return} is reversed.")]
    [Text("et", "Tagastus {return} on tühistatud.")]
    public const string ReturnReceiptReversed = "sales.return-reversed";

    /// <summary>The return receipt is already reversed (arg <c>return</c>).</summary>
    [Text("en", "Return {return} is already reversed.")]
    [Text("et", "Tagastus {return} on juba tühistatud.")]
    public const string ReturnReceiptAlreadyReversed = "sales.return-already-reversed";

    /// <summary>The return's reversal is dated before the return (arg <c>date</c>).</summary>
    [Text("en", "The reversal cannot be dated before the return ({date}).")]
    [Text("et", "Tühistamise kuupäev ei saa olla enne tagastust ({date}).")]
    public const string ReverseBeforeSalesReturn = "sales.reverse-before-return";

    /// <summary>
    /// A credit memo line naming a return credits more than the return line holds, or names another invoice's goods (args
    /// <c>return</c>, <c>line</c>).
    /// </summary>
    [Text("en", "Return {return} line {line} is not of this invoice line, or is credited already.")]
    [Text("et", "Tagastuse {return} rida {line} ei kuulu sellele arvereale või on juba krediteeritud.")]
    public const string ReturnNotOfInvoice = "sales.return-not-of-invoice";
}
