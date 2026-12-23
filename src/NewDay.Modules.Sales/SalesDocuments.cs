using System.Text.Json.Serialization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>One line of a sales invoice.</summary>
/// <param name="Description">What is sold; required.</param>
/// <param name="Quantity">How many; greater than 0, at most 6 decimals.</param>
/// <param name="UnitPrice">Price of one unit, without tax, in the invoice's currency; 0 or more, at most 6 decimals.</param>
/// <param name="ProductGroup">The product posting group, e.g. <c>SERVICES</c>: with the customer's posting group it decides the revenue account.</param>
/// <param name="TaxCategory">The tax category, e.g. <c>STANDARD</c>: decides the tax rate, tax date and tax account. Left out, defaulted from the product posting group and the customer's VAT treatment (spec vat-from-item).</param>
/// <param name="Dimensions">Dimension values of the line (e.g. department, project); null or empty for none.</param>
/// <param name="ShipmentNo">
/// The shipment the line invoices (docs/specs/orders.md S2): the orders module checks it through
/// <see cref="SalesSlots.ShipmentMatch"/> and moves the shipment's cost from shipped not invoiced to the cost of goods
/// sold; null for an ordinary line.
/// </param>
/// <param name="ShipmentLineNo">The shipment line the line invoices, with <paramref name="ShipmentNo"/>.</param>
/// <param name="SupplyDate">
/// The line's own delivery date (docs/specs/orders.md S1): the tax engine uses it ahead of the invoice's. Left out on a
/// line that invoices a shipment, the shipment's posting date.
/// </param>
/// <param name="PersonText">
/// The line as it names a person, sealed with that person's document key (spec invoice-line-person-names decision 9), or
/// null. Set by modules (Projects under <c>name</c>), never typed by people, so hidden in generated forms. Shown in place
/// of <paramref name="Description"/> unless it reads as the erasure placeholder (<see cref="SalesLineText.Display"/>).
/// </param>
/// <remarks>
/// The shipment and supply date members are <see cref="FieldImportance.Tertiary"/> (#478): a line typed by hand rarely
/// needs them, so the lines grid of every form with these lines (invoice, credit memo, quote) shows them behind its
/// "More fields" toggle, and always when a line has a value or an error in them.
/// </remarks>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesLine(
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6), Money("currency")] decimal UnitPrice,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory), Hint("en", "Left empty, the product posting group's default for this customer."), Hint("et", "Tühjaks jättes toote konteerimisgrupi vaikimisi kategooria selle kliendi jaoks.")] string? TaxCategory = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Shipment no."), Label("et", "Lähetuse nr"), Reference(SalesReadNames.ShipmentToInvoice), Importance(FieldImportance.Tertiary)] string? ShipmentNo = null,
    [Label("en", "Shipment line no."), Label("et", "Lähetuse rea nr"), Reference(SalesReadNames.ShipmentLineToInvoice), Importance(FieldImportance.Tertiary)] int? ShipmentLineNo = null,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev"), Importance(FieldImportance.Tertiary)] DateOnly? SupplyDate = null,
    [Label("en", "Text with the person's name"), Label("et", "Tekst isiku nimega"), Hidden] LinePersonText? PersonText = null);

/// <summary>
/// Posts a sales invoice to a customer: draws the next number of series
/// <see cref="SalesNumberSeries.Invoice"/>, calculates tax per line with the finance tax engine, and
/// posts one journal entry: the receivables account of the customer's posting group is debited with
/// the total (naming the customer as the line's party), revenue and tax accounts are credited.
/// <para>
/// Line amount = quantity × unit price, rounded to the currency's precision half away from zero; tax
/// is calculated and rounded per line. In a foreign currency the amounts are kept on the invoice in
/// that currency and posted in the base currency at the exchange rate valid on the posting date.
/// </para>
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer; must exist.</param>
/// <param name="PostingDate">The date the invoice posts on; decides the period and the exchange rate.</param>
/// <param name="Lines">The lines; at least one.</param>
/// <param name="DocumentDate">The invoice date; null means the posting date. Decides the due date and, with the supply date, the tax date.</param>
/// <param name="SupplyDate">The delivery or service date, when it differs from the document date; null means unknown (the tax point rules then use the document date).</param>
/// <param name="DueDate">The due date; null means the document date plus the customer's payment terms. Not before the document date.</param>
/// <param name="Currency">ISO 4217 code of the invoice currency; null means the company's base currency.</param>
/// <param name="Reference">The customer's reference (e.g. their order number); optional.</param>
/// <param name="QuoteId">
/// The accepted quote this invoice comes from; optional. The sales module only carries it onto the posted
/// invoice (<see cref="SalesInvoicePosted.QuoteId"/>); the CRM module, when installed, fills the quote's
/// lines, currency and reference where they are left empty, checks the quote and links it to the invoice.
/// </param>
/// <param name="Custom">The company's custom field values of the invoice (spec slice-4/custom-fields); defaults fill what is left out.</param>
/// <param name="IssuedNo">
/// The number the invoice was already issued under elsewhere, e.g. <c>MA2600040</c> for an invoice migrated or imported from
/// another system (spec docs/specs/issued-numbers-and-annex-warnings.md IN1–IN19); optional, trimmed, empty means none, at
/// most 50 characters. Unique among the company's sales invoices that are not credited and its sales credit memos (trimmed,
/// case-insensitive), and never a number the company's own invoice or credit memo series can draw. The invoice still draws
/// its number of series <see cref="SalesNumberSeries.Invoice"/>, which stays its key; the issued number is what the customer
/// received, so the record, the lists, the PDF and the tax return annexes show it.
/// </param>
/// <param name="DraftId">
/// The invoice draft this posting closes in the same commit (docs/specs/sales-invoice-drafts.md decision 4), or null. The
/// invoice is posted from this command's content, not the draft's. Left out of the canonical JSON while null, so the
/// fingerprint of a posting without a draft does not change (decision 18).
/// </param>
/// <param name="DraftVersion">The version of the draft the caller saw; required with <paramref name="DraftId"/>, ignored without it.</param>
[ContractName("sales.post-invoice")]
[Keywords("en", "invoice", "new invoice", "bill customer")]
[Keywords("et", "arve", "müügiarve", "uus arve", "arve koostamine")]
[Label("en", "Post sales invoice")]
[Label("et", "Kinnita müügiarve")]
public sealed record PostSalesInvoice(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesLine> Lines,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev")] DateOnly? SupplyDate = null,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference = null,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference("sales-quote")] Guid? QuoteId = null,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] [Label("en", "Custom fields"), Label("et", "Lisaväljad"), CustomFields("sales-invoice")] CustomValues? Custom = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr"), Hint("en", "The number the invoice was issued under elsewhere (e.g. in the system it is migrated from); unique in the company. Left empty, the invoice is issued under its own number."), Hint("et", "Number, millega arve on mujal väljastatud (nt süsteemis, kust see üle tuuakse); ettevõttes unikaalne. Tühjaks jättes väljastatakse arve tema enda numbriga.")] string? IssuedNo = null,
    [Hidden, Label("en", "Draft"), Label("et", "Mustand"), Reference(SalesReadNames.InvoiceDraft), Hint("en", "The invoice draft this posting closes; optional."), Hint("et", "Arve mustand, mille see kinnitamine sulgeb; valikuline.")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DraftId = null,
    [Hidden, Label("en", "Draft version"), Label("et", "Mustandi versioon"), Hint("en", "The version the draft's record read returned; required with the draft."), Hint("et", "Versioon, mille mustandi kirje lugemine andis; mustandi korral kohustuslik.")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? DraftVersion = null) : Command(CommandId);

/// <summary>
/// Credits a posted sales invoice in full (the compensating command of <see cref="PostSalesInvoice"/>):
/// draws the next number of series <see cref="SalesNumberSeries.CreditMemo"/>, links the credit memo
/// and the invoice, and posts the invoice's lines reversed: the same accounts, dimensions and party,
/// the same tax rates (read for the invoice's tax dates) and the invoice's exchange rate, so the
/// customer's balance from the invoice goes back to zero. The credit memo's own dates decide its tax
/// date and period. An invoice can be credited once.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InvoiceNo">The number of the posted invoice, e.g. <c>SI-1</c>.</param>
/// <param name="PostingDate">The date the credit memo posts on; not before the invoice's posting date.</param>
/// <param name="DocumentDate">The credit memo date; null means the posting date.</param>
/// <param name="Reason">
/// Why the invoice is credited, in plain words (e.g. "Wrong price"), shown on the credit memo record; optional, trimmed,
/// empty means none, at most 250 characters (docs/specs/ui-polish.md U13, U14).
/// </param>
/// <param name="IssuedNo">
/// The number the credit memo was already issued under elsewhere (spec docs/specs/issued-numbers-and-annex-warnings.md
/// IN11); optional, trimmed, empty means none, at most 50 characters; unique as an invoice's issued number is.
/// </param>
/// <param name="Lines">
/// The invoice lines and quantities to credit (docs/specs/orders.md decision 8, S4); null or empty credits everything not
/// yet credited, the whole invoice when nothing is.
/// </param>
[ContractName("sales.post-credit-memo")]
[RequiresReason(Member = nameof(Reason))]
[Keywords("en", "credit note", "refund")]
[Keywords("et", "kreeditarve", "arve tühistamine")]
[Label("en", "Post credit memo")]
[Label("et", "Kinnita kreeditarve")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PostSalesCreditMemo(
    Guid CommandId,
    [Label("en", "Invoice no."), Label("et", "Arve nr"), Reference(SalesReadNames.Invoice)] string InvoiceNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Reason"), Label("et", "Põhjus"), Hint("en", "Why the invoice is credited; at most 250 characters."), Hint("et", "Miks arve krediteeritakse; kuni 250 märki.")] string? Reason = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr"), Hint("en", "The number the credit memo was issued under elsewhere (e.g. when migrating); unique in the company. Left empty, its own number."), Hint("et", "Number, millega kreeditarve on mujal väljastatud (nt üleviimisel); ettevõttes unikaalne. Tühjaks jättes tema enda number.")] string? IssuedNo = null,
    [Label("en", "Lines"), Label("et", "Read"), Hint("en", "The invoice lines and quantities to credit. Left empty, everything not yet credited."), Hint("et", "Krediteeritavad arveread ja kogused. Tühjaks jättes kõik, mis on veel krediteerimata.")] IReadOnlyList<SalesCreditMemoLine>? Lines = null) : Command(CommandId);

/// <summary>
/// One line of a partial credit memo (docs/specs/orders.md decision 8, S4): a quantity of an invoice line, credited at that
/// line's price, tax rate, exchange rate and dimensions.
/// </summary>
/// <param name="InvoiceLineNo">The invoice line.</param>
/// <param name="Quantity">Above 0; with the credit memo's other lines of the invoice line, at most what is not yet credited.</param>
/// <param name="ReturnReceiptNo">
/// The customer return whose line this credits (review M1/M2): it picks which returned goods are credited. Without it, a
/// line of a shipment-matched invoice line credits the line's returned, invoiced goods not yet credited first, in return
/// order, and the rest is a price allowance.
/// </param>
/// <param name="ReturnLineNo">The return line.</param>
public sealed record SalesCreditMemoLine(
    [Label("en", "Invoice line no."), Label("et", "Arve rea nr")] int InvoiceLineNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Return no."), Label("et", "Tagastuse nr"), Hint("en", "The customer return to credit. Left empty, returned goods are credited first, the rest as a price reduction."), Hint("et", "Krediteeritav kliendi tagastus. Tühjaks jättes krediteeritakse esmalt tagastatud kaup, ülejäänu hinnaalandusena.")] string? ReturnReceiptNo = null,
    [Label("en", "Return line no."), Label("et", "Tagastuse rea nr")] int? ReturnLineNo = null);

/// <summary>
/// Posts a credit memo to a customer for an invoice that is not in New Day (docs/specs/standalone-credit-memos.md, #405):
/// its own lines and tax like a sales invoice, posted negated. Draws the next number of series
/// <see cref="SalesNumberSeries.CreditMemo"/> and emits <see cref="SalesCreditMemoPosted"/> with no invoice.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer; must exist.</param>
/// <param name="PostingDate">The date the credit memo posts on; decides the period and the exchange rate.</param>
/// <param name="OriginalInvoiceNo">The number of the invoice it credits (issued before New Day), as text; required, at most 50 characters.</param>
/// <param name="Lines">The lines as printed on the credit memo (positive amounts, which the credit memo negates); at least one.</param>
/// <param name="DocumentDate">The credit memo date; null means the posting date.</param>
/// <param name="OriginalInvoiceDate">The date of the credited invoice; when given it decides the tax rate (the rate that was charged). Not after the document date.</param>
/// <param name="Currency">ISO 4217 code of the credit memo currency; null means the company's base currency.</param>
/// <param name="Reason">Why the invoice is credited; optional, trimmed, at most 250 characters (as <see cref="PostSalesCreditMemo.Reason"/>).</param>
/// <param name="IssuedNo">
/// The number the credit memo was already issued under elsewhere (spec docs/specs/issued-numbers-and-annex-warnings.md
/// section 2b, S1); optional, normalised and validated as <see cref="PostSalesCreditMemo.IssuedNo"/>, unique in the
/// company among invoices that are not credited and credit memos. A reversal does not free it (S3).
/// </param>
[ContractName("sales.post-standalone-credit-memo")]
[Keywords("en", "credit note", "credit note without invoice", "refund")]
[Keywords("et", "kreeditarve", "kreeditarve ilma arveta")]
[Label("en", "Post credit memo with lines")]
[Label("et", "Kinnita kreeditarve ridadega")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PostStandaloneSalesCreditMemo(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Original invoice no."), Label("et", "Algse arve nr")] string OriginalInvoiceNo,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesLine> Lines,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Original invoice date"), Label("et", "Algse arve kuupäev")] DateOnly? OriginalInvoiceDate = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Reason"), Label("et", "Põhjus"), Hint("en", "Why the invoice is credited; at most 250 characters."), Hint("et", "Miks arve krediteeritakse; kuni 250 märki.")] string? Reason = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr"), Hint("en", "The number the credit memo was issued under elsewhere (e.g. in the system it is migrated from); unique in the company. Left empty, its own number."), Hint("et", "Number, millega kreeditarve on mujal väljastatud (nt süsteemis, kust üle tullakse); ettevõttes unikaalne. Tühjaks jättes tema enda number.")] string? IssuedNo = null) : Command(CommandId);

/// <summary>
/// Reverses a standalone sales credit memo (the compensating command of <see cref="PostStandaloneSalesCreditMemo"/>,
/// docs/specs/standalone-credit-memos.md SCM44): posts its entry negated under the same number on its own date, at the
/// credit memo's rates and exchange rate. A credit memo of an invoice is refused, unless its lines invoice shipments
/// (docs/specs/orders.md OR126): its reversal matches them again and the invoice is no longer credited.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CreditMemoNo">The standalone credit memo, e.g. <c>SC-1</c>.</param>
/// <param name="PostingDate">The reversal's date; not before the credit memo's posting date.</param>
[ContractName("sales.reverse-credit-memo")]
[RequiresReason]
[Label("en", "Reverse credit memo")]
[Label("et", "Tühista kreeditarve")]
public sealed record ReverseSalesCreditMemo(
    Guid CommandId,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr"), Reference(SalesReadNames.CreditMemo)] string CreditMemoNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>One posted line of a sales document, in the document's currency.</summary>
/// <param name="LineNo">The line's position in the document, from 1.</param>
/// <param name="Description">What was sold.</param>
/// <param name="Quantity">How many.</param>
/// <param name="UnitPrice">Price of one unit, without tax.</param>
/// <param name="Amount">Quantity × unit price, rounded to the currency's precision.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="TaxCategory">The tax category.</param>
/// <param name="TaxRate">The tax rate in percent used.</param>
/// <param name="TaxAmount">The tax of the line (what the customer is charged; 0 for untaxed treatments).</param>
/// <param name="TaxDate">The line's tax date.</param>
/// <param name="SalesAccount">The revenue account the line posted to.</param>
/// <param name="Dimensions">The line's resolved dimensions.</param>
/// <param name="TaxDefault">How the category was defaulted; null when the line named it (spec vat-from-item T8).</param>
/// <param name="Shipment">The shipment line the line invoices (docs/specs/orders.md S2); null for an ordinary line.</param>
/// <param name="PersonText">The command line's person text as given (invoice-line-person-names decision 9), or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PostedSalesLine(
    [Label("en", "Line no."), Label("et", "Rea nr")] int LineNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind")] decimal UnitPrice,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string TaxCategory,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal TaxRate,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal TaxAmount,
    [Label("en", "Tax date"), Label("et", "Maksukuupäev")] DateOnly TaxDate,
    [Label("en", "Sales account"), Label("et", "Müügikonto")] string SalesAccount,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] Dimensions Dimensions,
    [Label("en", "Source of the tax category"), Label("et", "Maksukategooria allikas")] TaxCategoryDefault? TaxDefault = null,
    [Label("en", "Shipment"), Label("et", "Lähetus")] PostedShipmentMatch? Shipment = null,
    [Label("en", "Text with the person's name"), Label("et", "Tekst isiku nimega")] LinePersonText? PersonText = null);

/// <summary>
/// The shipment line a sales document line invoices (docs/specs/orders.md S2). Sales posts the line's revenue as on any
/// line; the orders module posts the cost of goods sold against shipped not invoiced.
/// </summary>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="LineNo">The shipment line.</param>
/// <param name="Quantity">The quantity invoiced.</param>
/// <param name="ReturnReceiptNo">On a partial credit memo: the customer return the credited goods came back on (O3, S4); null otherwise.</param>
/// <param name="ReturnLineNo">The return line.</param>
public sealed record PostedShipmentMatch(
    [Label("en", "Shipment no."), Label("et", "Lähetuse nr")] string ShipmentNo,
    [Label("en", "Shipment line no."), Label("et", "Lähetuse rea nr")] int LineNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Return no."), Label("et", "Tagastuse nr")] string? ReturnReceiptNo = null,
    [Label("en", "Return line no."), Label("et", "Tagastuse rea nr")] int? ReturnLineNo = null);

/// <summary>
/// The tax of a sales document per tax category, rate, tax date and tax account: what the tax return
/// and explain read. Amounts are positive on an invoice and on a credit memo alike.
/// </summary>
/// <param name="EntryLine">The index of the journal line this tax posted to in the document's entry; null when no tax was posted (zero-rated, exempt, reverse charge).</param>
/// <param name="Category">The tax category code.</param>
/// <param name="Treatment">The category's treatment.</param>
/// <param name="Rate">The rate in percent.</param>
/// <param name="RateValidFrom">The date the rate row used is valid from (the category's dated rate table); null when no row was used.</param>
/// <param name="TaxDate">The tax date.</param>
/// <param name="Base">The taxable amount, in the document's currency.</param>
/// <param name="Amount">The tax, in the document's currency.</param>
/// <param name="BaseAccounting">The taxable amount in the base currency.</param>
/// <param name="AmountAccounting">The tax in the base currency (the amount on the journal line).</param>
/// <param name="Account">The tax account posted to; null when none.</param>
public sealed record PostedTaxLine(
    [Label("en", "Journal line"), Label("et", "Kande rida")] int? EntryLine,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string Category,
    [Label("en", "Tax treatment"), Label("et", "Maksustamise viis")] TaxTreatment Treatment,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal Rate,
    [Label("en", "Rate valid from"), Label("et", "Määr kehtib alates")] DateOnly? RateValidFrom,
    [Label("en", "Tax date"), Label("et", "Maksukuupäev")] DateOnly TaxDate,
    [Label("en", "Tax base"), Label("et", "Maksustatav summa")] decimal Base,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal Amount,
    [Label("en", "Tax base in base currency"), Label("et", "Maksustatav summa põhivaluutas")] decimal BaseAccounting,
    [Label("en", "VAT in base currency"), Label("et", "Käibemaks põhivaluutas")] decimal AmountAccounting,
    [Label("en", "Account"), Label("et", "Konto")] string? Account);

/// <summary>A sales invoice was posted.</summary>
/// <param name="No">The invoice number, e.g. <c>SI-1</c>.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="CustomerName">The customer's name at posting.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The invoice date.</param>
/// <param name="VatDate">The invoice's tax (VAT) date: the earliest tax date of its lines.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The invoice currency.</param>
/// <param name="ExchangeRate">Base currency per one unit of the invoice currency; 1 in the base currency.</param>
/// <param name="Net">The sum of the line amounts, in the invoice currency.</param>
/// <param name="Tax">The tax charged, in the invoice currency.</param>
/// <param name="Total">Net plus tax: what the customer owes, in the invoice currency.</param>
/// <param name="TotalAccounting">What the customer owes in the base currency (the receivables line).</param>
/// <param name="ReceivablesAccount">The receivables account debited.</param>
/// <param name="Lines">The lines.</param>
/// <param name="TaxLines">The tax per category, rate, tax date and account.</param>
/// <param name="Customer">The customer as the invoice names it: its master data of the version read at posting. Null on an invoice posted before snapshots existed.</param>
/// <param name="QuoteId">The quote the invoice comes from (the command's <c>quoteId</c>), or null.</param>
/// <param name="PostingGroup">The customer posting group the invoice was posted with (it chose the receivables and revenue accounts); null on an invoice posted before it was recorded.</param>
/// <param name="PaymentTermsDays">The customer's payment terms in days when they gave the due date; null when the due date was given on the invoice (or on an invoice posted before it was recorded).</param>
/// <param name="Custom">The invoice's custom field values as validated at posting, defaults filled (spec slice-4/custom-fields); null when none.</param>
/// <param name="IssuedNo">The number the invoice was issued under elsewhere (the command's, trimmed); null when it is issued under <paramref name="No"/> (and on invoices posted before issued numbers).</param>
/// <param name="DueDateRule">The provider of <c>finance.due-date</c> that gave the due date when the company's binding names one other than <c>built-in</c> (docs/specs/reservation-due-date-numbering-rules.md decision 14); null for the built-in rule and when the due date was given.</param>
[ContractName("sales.invoice-posted")]
[Label("et", "Müügiarve kinnitatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoicePosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Customer"), Label("et", "Klient")] Guid CustomerId,
    [Label("en", "Customer name"), Label("et", "Kliendi nimi")] [PersonalData("customer", nameof(CustomerId), Document = true)] string CustomerName,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss")] decimal ExchangeRate,
    [Label("en", "Net"), Label("et", "Netosumma")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku")] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas")] decimal TotalAccounting,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto")] string ReceivablesAccount,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PostedSalesLine> Lines,
    [Label("en", "VAT lines"), Label("et", "Käibemaksu read")] IReadOnlyList<PostedTaxLine> TaxLines,
    [Label("en", "Customer details"), Label("et", "Kliendi andmed")] [PersonalData("customer", nameof(CustomerId), Document = true)] PartySnapshot? Customer = null,
    [Label("en", "Quote"), Label("et", "Pakkumine")] Guid? QuoteId = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string? PostingGroup = null,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)")] int? PaymentTermsDays = null,
    [Label("en", "Custom fields"), Label("et", "Lisaväljad")] [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] CustomValues? Custom = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr")] string? IssuedNo = null,
    [Label("en", "Due date rule"), Label("et", "Maksetähtaja reegel")] string? DueDateRule = null) : Event;

/// <summary>A sales credit memo was posted for an invoice in full. Amounts are positive, as printed on the credit memo; its journal entry reverses the invoice's.</summary>
/// <param name="No">The credit memo number, e.g. <c>SC-1</c>.</param>
/// <param name="InvoiceNo">The invoice it credits; null on a standalone credit memo (one whose invoice is not in New Day, docs/specs/standalone-credit-memos.md).</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="CustomerName">The customer's name on the invoice.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The credit memo date.</param>
/// <param name="VatDate">The credit memo's tax date: the earliest tax date the tax point rules give its lines for the credit memo's own dates (its tax lines carry these dates; <paramref name="Lines"/> keep the invoice's).</param>
/// <param name="Currency">The currency (the invoice's).</param>
/// <param name="ExchangeRate">The invoice's exchange rate.</param>
/// <param name="Net">The sum of the line amounts, in the currency.</param>
/// <param name="Tax">The tax credited, in the currency.</param>
/// <param name="Total">Net plus tax, in the currency.</param>
/// <param name="TotalAccounting">The total in the base currency (the receivables line, credited).</param>
/// <param name="ReceivablesAccount">The receivables account credited.</param>
/// <param name="Lines">The lines exactly as on the invoice, including the invoice's tax dates.</param>
/// <param name="TaxLines">The tax per category, rate, tax date and account.</param>
/// <param name="Customer">The customer as the credited invoice names it (the invoice's snapshot, not the customer's current data). Null when the invoice has none.</param>
/// <param name="PostingGroup">The customer posting group of the credited invoice; null when the invoice does not record it.</param>
/// <param name="Reason">The reason given with the command, trimmed; null when none (and for credit memos posted before reasons, docs/specs/ui-polish.md U13).</param>
/// <param name="IssuedNo">The number the credit memo was issued under elsewhere (the command's, trimmed); null when it is issued under <paramref name="No"/>.</param>
/// <param name="OriginalInvoiceNo">A standalone credit memo's original invoice number, as text (docs/specs/standalone-credit-memos.md); null on a credit memo of an invoice.</param>
/// <param name="OriginalInvoiceDate">A standalone credit memo's original invoice date; null when not given and on a credit memo of an invoice.</param>
[ContractName("sales.credit-memo-posted")]
[Label("et", "Müügi kreeditarve kinnitatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesCreditMemoPosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Invoice no."), Label("et", "Arve nr")] [OptionalInContract] string? InvoiceNo,
    [Label("en", "Customer"), Label("et", "Klient")] Guid CustomerId,
    [Label("en", "Customer name"), Label("et", "Kliendi nimi")] [PersonalData("customer", nameof(CustomerId), Document = true)] string CustomerName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss")] decimal ExchangeRate,
    [Label("en", "Net"), Label("et", "Netosumma")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku")] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas")] decimal TotalAccounting,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto")] string ReceivablesAccount,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PostedSalesLine> Lines,
    [Label("en", "VAT lines"), Label("et", "Käibemaksu read")] IReadOnlyList<PostedTaxLine> TaxLines,
    [Label("en", "Customer details"), Label("et", "Kliendi andmed")] [PersonalData("customer", nameof(CustomerId), Document = true)] PartySnapshot? Customer = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string? PostingGroup = null,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr")] string? IssuedNo = null,
    [Label("en", "Original invoice no."), Label("et", "Algse arve nr")] string? OriginalInvoiceNo = null,
    [Label("en", "Original invoice date"), Label("et", "Algse arve kuupäev")] DateOnly? OriginalInvoiceDate = null) : Event;

/// <summary>A posted invoice was credited by a credit memo (in the invoice's stream).</summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="Lines">What a partial credit memo credited per invoice line (docs/specs/orders.md S4); null when it credited the whole invoice.</param>
[ContractName("sales.invoice-credited")]
[Label("et", "Müügiarvele kreeditarve tehtud")]
public sealed record SalesInvoiceCredited(
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<InvoiceLineCredit>? Lines = null) : Event;

/// <summary>What a credit memo credited of one invoice line, in the document currency (positive).</summary>
/// <param name="LineNo">The invoice line.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="Amount">The amount without tax.</param>
/// <param name="TaxAmount">The tax.</param>
/// <param name="AmountAccounting">The amount in the accounting currency, as posted (review m5).</param>
/// <param name="TaxAccounting">The tax in the accounting currency, as posted.</param>
/// <param name="BaseAccounting">The tax base in the accounting currency, as posted (review m-e).</param>
public sealed record InvoiceLineCredit(
    [Label("en", "Line no."), Label("et", "Rea nr")] int LineNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal TaxAmount,
    [Label("en", "Amount in base currency"), Label("et", "Summa põhivaluutas")] decimal AmountAccounting = 0m,
    [Label("en", "VAT in base currency"), Label("et", "Käibemaks põhivaluutas")] decimal TaxAccounting = 0m,
    [Label("en", "Tax base in base currency"), Label("et", "Maksustatav summa põhivaluutas")] decimal BaseAccounting = 0m);

/// <summary>What one credit memo credited of an invoice line and stands.</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="Line">What it credited.</param>
public sealed record InvoiceCredit(string CreditMemoNo, InvoiceLineCredit Line);

/// <summary>
/// The credit memo of a posted sales invoice was reversed (in the invoice's stream): the invoice is no longer credited.
/// Only a credit memo with lines that invoice shipments is reversed (docs/specs/orders.md OR126).
/// </summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="CreditMemoNo">The reversed credit memo.</param>
[ContractName("sales.invoice-credit-reversed")]
[Label("et", "Müügiarve kreeditarve tühistatud")]
public sealed record SalesInvoiceCreditReversed(
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo) : Event;

/// <summary>The state of a posted sales invoice (stream <see cref="SalesStreams.Invoice"/>).</summary>
/// <param name="Invoice">The posted invoice.</param>
/// <param name="CreditMemoNo">The credit memo that credited it in full (the last one, when partial credit memos did), or null.</param>
/// <param name="Credits">What partial credit memos credited per line and stands (docs/specs/orders.md S4); null when none did.</param>
public sealed record SalesInvoiceState(SalesInvoicePosted Invoice, string? CreditMemoNo, IReadOnlyList<InvoiceCredit>? Credits = null)
{
    /// <summary>What is not yet credited of an invoice line: quantity, amount and tax.</summary>
    /// <param name="line">The invoice line.</param>
    public (decimal Quantity, decimal Amount, decimal TaxAmount) NotCredited(PostedSalesLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (CreditMemoNo is not null && (Credits is null || Credits.Count == 0))
        {
            return (0m, 0m, 0m);
        }

        var credits = (Credits ?? []).Where(c => c.Line.LineNo == line.LineNo).Select(c => c.Line).ToArray();
        return (line.Quantity - credits.Sum(c => c.Quantity), line.Amount - credits.Sum(c => c.Amount), line.TaxAmount - credits.Sum(c => c.TaxAmount));
    }
}

/// <summary>
/// A standalone sales credit memo was reversed (<see cref="ReverseSalesCreditMemo"/>, in the credit memo's stream,
/// docs/specs/standalone-credit-memos.md SCM44): its entry posted negated under the same number on <paramref name="PostingDate"/>,
/// at the credit memo's rates and exchange rate. Amounts are positive, as on the credit memo; its tax lines carry the
/// reversal's tax date, so a VAT return counts them positive in the reversal's own period.
/// </summary>
/// <param name="No">The credit memo's number, e.g. <c>SC-1</c> (no number is drawn).</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="CustomerName">The customer's name on the credit memo.</param>
/// <param name="PostingDate">The reversal's posting date.</param>
/// <param name="DocumentDate">The credit memo's document date.</param>
/// <param name="VatDate">The reversal's tax date: its posting date.</param>
/// <param name="Currency">The credit memo's currency.</param>
/// <param name="ExchangeRate">The credit memo's exchange rate (the reversal posts at it).</param>
/// <param name="Net">The credit memo's net, in its currency.</param>
/// <param name="Tax">The credit memo's tax, in its currency.</param>
/// <param name="Total">Net plus tax, in its currency.</param>
/// <param name="TotalAccounting">The total in the base currency (the receivables line, debited).</param>
/// <param name="ReceivablesAccount">The receivables account debited.</param>
/// <param name="Lines">The credit memo's lines, as posted.</param>
/// <param name="TaxLines">The tax per category, rate and account, with the reversal's tax date and entry lines.</param>
/// <param name="Customer">The customer as the credit memo names it.</param>
/// <param name="PostingGroup">The customer posting group of the credit memo.</param>
/// <param name="IssuedNo">
/// The reversed credit memo's issued number (spec issued-numbers-and-annex-warnings S4); null when it has none, and for
/// events stored before #423. The reversal does not free it.
/// </param>
[ContractName("sales.credit-memo-reversed")]
[Label("et", "Müügi kreeditarve tühistatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesCreditMemoReversed(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Customer"), Label("et", "Klient")] Guid CustomerId,
    [Label("en", "Customer name"), Label("et", "Kliendi nimi")] [PersonalData("customer", nameof(CustomerId), Document = true)] string CustomerName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss")] decimal ExchangeRate,
    [Label("en", "Net"), Label("et", "Netosumma")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku")] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas")] decimal TotalAccounting,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto")] string ReceivablesAccount,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PostedSalesLine> Lines,
    [Label("en", "VAT lines"), Label("et", "Käibemaksu read")] IReadOnlyList<PostedTaxLine> TaxLines,
    [Label("en", "Customer details"), Label("et", "Kliendi andmed")] [PersonalData("customer", nameof(CustomerId), Document = true)] PartySnapshot? Customer = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string? PostingGroup = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr")] string? IssuedNo = null) : Event;

/// <summary>The state of a posted sales credit memo (stream <see cref="SalesStreams.CreditMemo"/>).</summary>
/// <param name="CreditMemo">The posted credit memo.</param>
/// <param name="ReversedOn">
/// The posting date of its reversal, or null: a standalone credit memo, or the credit memo of an invoice with lines that
/// invoice shipments (docs/specs/orders.md OR126).
/// </param>
/// <param name="InternalCorrection">
/// True while the credit memo, and so the pair with its invoice, is marked an internal correction (spec
/// annex-internal-pairs decision 2): its latest mark event is <see cref="SalesInternalCorrectionMarked"/>.
/// </param>
/// <param name="InternalCorrectionVersion">The version of the latest mark or unmark; 0 when never marked.</param>
public sealed record SalesCreditMemoState(
    SalesCreditMemoPosted CreditMemo,
    DateOnly? ReversedOn = null,
    bool InternalCorrection = false,
    long InternalCorrectionVersion = 0);

/// <summary>The number series the sales module draws from. A country pack defines them per company (<c>number-series.define</c>).</summary>
public static class SalesNumberSeries
{
    /// <summary>Sales invoices.</summary>
    public const string Invoice = "SI";

    /// <summary>Sales credit memos.</summary>
    public const string CreditMemo = "SC";

    /// <summary>Customer numbers, drawn by <c>customer.create</c> (spec slice-4/parties decision 1).</summary>
    public const string Customer = "C";

    /// <summary>The document kind of an invoice in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string InvoiceKind = "sales.invoice";

    /// <summary>The document kind of a credit memo in <c>numbering.series</c>.</summary>
    public const string CreditMemoKind = "sales.credit-memo";

    /// <summary>The document kind of a customer in <c>numbering.series</c>.</summary>
    public const string CustomerKind = "customer";
}
