using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>One line of a purchase invoice.</summary>
/// <param name="Description">What was bought; required. Kept on the document, never copied into the ledger.</param>
/// <param name="Quantity">How many; greater than 0, at most 6 decimals.</param>
/// <param name="UnitPrice">Price of one unit, without tax, in the invoice's currency; 0 or more, at most 6 decimals.</param>
/// <param name="Account">The G/L account the line's amount is debited to (e.g. an expense account); must exist, not be blocked and allow direct posting. Required, except on a line matched to a receipt, a return or a charge, where it is left out (docs/specs/orders.md); forms mark it required on the other lines (#468).</param>
/// <param name="TaxCategory">The tax category, e.g. <c>STANDARD</c>: decides the tax rate, tax date, deductible and reverse-charge accounts. Left out, defaulted from <paramref name="ProductGroup"/> and the vendor's VAT treatment (spec vat-from-item).</param>
/// <param name="Dimensions">Dimension values of the line (e.g. department, project); null or empty for none.</param>
/// <param name="ProductGroup">The product posting group; optional. A line without a tax category defaults it from the group (spec vat-from-item T19); the account named on the line stays the expense account.</param>
/// <param name="ReceiptNo">The receipt the line invoices (docs/specs/orders.md): the line then posts GRNI cleared and the price difference, from the order posting setup; null for an ordinary line.</param>
/// <param name="ReceiptLineNo">The receipt line the line invoices, with <paramref name="ReceiptNo"/>.</param>
/// <param name="ReturnShipmentNo">The return to the vendor a standalone credit memo line credits (docs/specs/orders.md S3): the line then clears the return line's GRNI debit and posts the price difference; null for an ordinary line. Not on an invoice.</param>
/// <param name="ReturnLineNo">The return line the credit memo line credits, with <paramref name="ReturnShipmentNo"/>.</param>
/// <param name="ChargeReceiptNo">The receipt a landed-cost charge line adds its amount to (docs/specs/manufacturing.md O-M2, erratum E23): the line posts to the order posting setup's price-difference account and the amount follows the received goods; null for an ordinary line.</param>
/// <param name="ChargeReceiptLineNo">The receipt line the charge goes to, with <paramref name="ChargeReceiptNo"/>.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseLine(
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6), Money("currency")] decimal UnitPrice,
    [Label("en", "Account"), Label("et", "Konto"), Reference(FinanceReadNames.PostingAccount), Hint("en", "Left empty on a line matched to a receipt."), Hint("et", "Vastuvõtuga seotud real jääb tühjaks."), OptionalInContract,
     RequiredUnless(nameof(PurchaseLine.ReceiptNo), nameof(PurchaseLine.ReceiptLineNo), nameof(PurchaseLine.ReturnShipmentNo), nameof(PurchaseLine.ReturnLineNo), nameof(PurchaseLine.ChargeReceiptNo), nameof(PurchaseLine.ChargeReceiptLineNo))] string? Account,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory), Hint("en", "Left empty, the product posting group's default for this vendor."), Hint("et", "Tühjaks jättes toote konteerimisgrupi vaikimisi kategooria selle hankija jaoks.")] string? TaxCategory = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string? ProductGroup = null,
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr"), Reference(PurchaseReadNames.ReceiptToInvoice)] string? ReceiptNo = null,
    [Label("en", "Receipt line no."), Label("et", "Vastuvõtu rea nr"), Reference(PurchaseReadNames.ReceiptLineToInvoice)] int? ReceiptLineNo = null,
    [Label("en", "Return no."), Label("et", "Tagastuse nr"), Reference(PurchaseReadNames.ReturnToCredit), Hint("en", "On a vendor's credit memo for goods returned to them."), Hint("et", "Hankijale tagastatud kauba kreeditarvel.")] string? ReturnShipmentNo = null,
    [Label("en", "Return line no."), Label("et", "Tagastuse rea nr"), Reference(PurchaseReadNames.ReturnLineToCredit)] int? ReturnLineNo = null,
    [Label("en", "Charge to receipt no."), Label("et", "Lisakulu vastuvõtule nr"), Hint("en", "A landed cost (freight, duty) charged to a received line."), Hint("et", "Vastuvõetud reale lisatav kulu (vedu, toll).")] string? ChargeReceiptNo = null,
    [Label("en", "Charge to receipt line no."), Label("et", "Lisakulu vastuvõtu rea nr")] int? ChargeReceiptLineNo = null);

/// <summary>
/// Posts a vendor's invoice: draws the next number of series <see cref="PurchaseNumberSeries.Invoice"/>,
/// calculates tax per line with the finance tax engine (direction purchase) and posts one journal entry: the
/// payables account of the vendor's posting group is credited with the total (naming the vendor as the line's
/// party), each line's account and the deductible tax are debited, and reverse-charged tax is also credited
/// to the self-assessed tax account. A vendor's invoice number can be posted once (until that invoice is
/// credited in full).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor; must exist.</param>
/// <param name="VendorInvoiceNo">The vendor's own invoice number; required, at most 50 characters after trimming, unique per vendor (trimmed, case-insensitive).</param>
/// <param name="DocumentDate">The vendor's invoice date: payment terms count from it, and with the supply date it decides the tax date.</param>
/// <param name="PostingDate">The date the invoice posts on; decides the period and the exchange rate.</param>
/// <param name="Lines">The lines; at least one.</param>
/// <param name="SupplyDate">The delivery or service date, when it differs from the invoice date; null means unknown (the tax point rules then use the invoice date).</param>
/// <param name="DueDate">The due date; null means the invoice date plus the vendor's payment terms. Not before the invoice date.</param>
/// <param name="Currency">ISO 4217 code of the invoice currency; null means the company's base currency.</param>
/// <param name="InboundEInvoiceId">
/// The received e-invoice this invoice books (spec e-invoicing N51); optional. The purchasing module only carries it
/// onto the posted invoice (<see cref="PurchaseInvoicePosted.InboundEInvoiceId"/>); the e-invoicing module, when
/// installed, checks the link (a person, the same vendor, number, currency and total) and marks the e-invoice converted.
/// </param>
[ContractName("purchase.post-invoice")]
[Keywords("en", "bill", "vendor invoice", "supplier invoice")]
[Keywords("et", "arve", "ostuarve", "hankija arve", "sisestatud arve")]
[Label("en", "Post purchase invoice")]
[Label("et", "Kinnita ostuarve")]
public sealed record PostPurchaseInvoice(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Vendor invoice no."), Label("et", "Hankija arve nr"), Hint("en", "As on the vendor's invoice; at most 50 characters."), Hint("et", "Nagu hankija arvel; kuni 50 märki.")] string VendorInvoiceNo,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseLine> Lines,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev")] DateOnly? SupplyDate = null,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve"), Reference("inbound-e-invoice")] Guid? InboundEInvoiceId = null) : Command(CommandId);

/// <summary>
/// Credits a posted purchase invoice in full (the compensating command of <see cref="PostPurchaseInvoice"/>):
/// draws the next number of series <see cref="PurchaseNumberSeries.CreditMemo"/>, links the credit memo and the
/// invoice, and posts the invoice's entry reversed line by line, at the invoice's tax rates and exchange rate,
/// so the vendor's payables from the invoice go back to zero. The credit memo's own dates decide its tax date
/// and period. An invoice can be credited once; crediting it frees the vendor's invoice number.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InvoiceNo">The number of the posted purchase invoice, e.g. <c>PI-1</c>.</param>
/// <param name="PostingDate">The date the credit memo posts on; not before the invoice's posting date.</param>
/// <param name="DocumentDate">The vendor's credit memo date; null means the posting date. Not before the invoice's date.</param>
/// <param name="VendorCreditMemoNo">The vendor's own credit memo number, when there is one; at most 50 characters after trimming, unique per vendor.</param>
[ContractName("purchase.post-credit-memo")]
[RequiresReason]
[Keywords("en", "credit note")]
[Keywords("et", "kreeditarve", "ostu kreeditarve")]
[Label("en", "Post purchase credit memo")]
[Label("et", "Kinnita ostu kreeditarve")]
public sealed record PostPurchaseCreditMemo(
    Guid CommandId,
    [Label("en", "Invoice no."), Label("et", "Arve nr"), Reference(PurchaseReadNames.Invoice)] string InvoiceNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Vendor credit memo no."), Label("et", "Hankija kreeditarve nr"), Hint("en", "As on the vendor's credit memo; at most 50 characters."), Hint("et", "Nagu hankija kreeditarvel; kuni 50 märki.")] string? VendorCreditMemoNo = null) : Command(CommandId);

/// <summary>
/// Posts a vendor's credit memo whose invoice is not in New Day (docs/specs/standalone-credit-memos.md, #405): its own
/// lines and tax like a purchase invoice, posted negated. Draws the next number of series
/// <see cref="PurchaseNumberSeries.CreditMemo"/> and emits <see cref="PurchaseCreditMemoPosted"/> with no invoice.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor; must exist.</param>
/// <param name="VendorCreditMemoNo">The vendor's own credit memo number; required, at most 50 characters after trimming, unique per vendor across all its credit memos.</param>
/// <param name="DocumentDate">The vendor's credit memo date; with the category's tax point rule it decides the tax date.</param>
/// <param name="PostingDate">The date the credit memo posts on; decides the period and the exchange rate.</param>
/// <param name="Lines">The lines as printed on the credit memo (positive amounts, which the credit memo negates); at least one.</param>
/// <param name="OriginalInvoiceNo">The number of the vendor's invoice it credits, as text (the invoice is not in New Day); optional, at most 50 characters.</param>
/// <param name="OriginalInvoiceDate">The date of the credited invoice; when given it decides the tax rate (the rate that was charged). Not after the document date.</param>
/// <param name="Currency">ISO 4217 code of the credit memo currency; null means the company's base currency.</param>
[ContractName("purchase.post-standalone-credit-memo")]
[Keywords("en", "credit note", "credit note without invoice", "vendor credit note")]
[Keywords("et", "kreeditarve", "ostu kreeditarve", "kreeditarve ilma arveta")]
[Label("en", "Post purchase credit memo with lines")]
[Label("et", "Kinnita ostu kreeditarve ridadega")]
public sealed record PostStandalonePurchaseCreditMemo(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Vendor credit memo no."), Label("et", "Hankija kreeditarve nr"), Hint("en", "As on the vendor's credit memo; at most 50 characters."), Hint("et", "Nagu hankija kreeditarvel; kuni 50 märki.")] string VendorCreditMemoNo,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read"), HiddenItemMembers(nameof(PurchaseLine.ReceiptNo), nameof(PurchaseLine.ReceiptLineNo))] IReadOnlyList<PurchaseLine> Lines,
    [Label("en", "Original invoice no."), Label("et", "Algse arve nr")] string? OriginalInvoiceNo = null,
    [Label("en", "Original invoice date"), Label("et", "Algse arve kuupäev")] DateOnly? OriginalInvoiceDate = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null) : Command(CommandId);

/// <summary>
/// Reverses a standalone purchase credit memo (the compensating command of <see cref="PostStandalonePurchaseCreditMemo"/>,
/// docs/specs/standalone-credit-memos.md SCM20–SCM24): posts its entry negated under the same number on its own date, at
/// the credit memo's rates and exchange rate, and frees the vendor's credit memo number. A credit memo of an invoice is
/// refused.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CreditMemoNo">The standalone credit memo, e.g. <c>PC-1</c>.</param>
/// <param name="PostingDate">The reversal's date; not before the credit memo's posting date.</param>
[ContractName("purchase.reverse-credit-memo")]
[RequiresReason]
[Label("en", "Reverse purchase credit memo")]
[Label("et", "Tühista ostu kreeditarve")]
public sealed record ReversePurchaseCreditMemo(
    Guid CommandId,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr"), Reference(PurchaseReadNames.CreditMemo)] string CreditMemoNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>One posted line of a purchase document, in the document's currency.</summary>
/// <param name="LineNo">The line's position in the document, from 1.</param>
/// <param name="Description">What was bought.</param>
/// <param name="Quantity">How many.</param>
/// <param name="UnitPrice">Price of one unit, without tax.</param>
/// <param name="Amount">Quantity × unit price, rounded to the currency's precision.</param>
/// <param name="Account">The account the line posted to.</param>
/// <param name="TaxCategory">The tax category.</param>
/// <param name="TaxRate">The tax rate in percent used.</param>
/// <param name="ChargedTax">The tax the vendor charged on the line (part of what is owed); 0 for reverse charge and untaxed treatments.</param>
/// <param name="SelfAssessedTax">The tax the company self-assesses on a reverse-charged line (deducted and payable, not owed to the vendor); 0 otherwise.</param>
/// <param name="TaxDate">The line's tax date.</param>
/// <param name="Dimensions">The line's resolved dimensions.</param>
/// <param name="ProductGroup">The product posting group the line named, or null.</param>
/// <param name="TaxDefault">How the category was defaulted; null when the line named it (spec vat-from-item T19).</param>
/// <param name="TaxPoint">The line's tax point when it is reported on a later tax date (a late purchase invoice, spec slice-3/tax-returns K27); null when the tax date is the tax point.</param>
/// <param name="Receipt">The receipt line the line is matched to, and how it posted (docs/specs/orders.md); null on an unmatched line. A matched line's <paramref name="Account"/> is the GRNI account.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PostedPurchaseLine(
    [Label("en", "Line no."), Label("et", "Rea nr")] int LineNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind")] decimal UnitPrice,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount,
    [Label("en", "Account"), Label("et", "Konto")] string Account,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string TaxCategory,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal TaxRate,
    [Label("en", "VAT on the invoice"), Label("et", "Käibemaks arvel")] decimal ChargedTax,
    [Label("en", "Self-assessed VAT"), Label("et", "Pöördmaksustatud käibemaks")] decimal SelfAssessedTax,
    [Label("en", "Tax date"), Label("et", "Maksukuupäev")] DateOnly TaxDate,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] Dimensions Dimensions,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string? ProductGroup = null,
    [Label("en", "Source of the tax category"), Label("et", "Maksukategooria allikas")] TaxCategoryDefault? TaxDefault = null,
    [Label("en", "Tax point"), Label("et", "Maksustamise hetk")] DateOnly? TaxPoint = null,
    [Label("en", "Receipt"), Label("et", "Vastuvõtt")] PostedReceiptMatch? Receipt = null);

/// <summary>
/// How a purchase document line matched to a receipt line posted (docs/specs/orders.md): GRNI debited C at the receipt
/// line's dimensions, the price-difference account debited D = A − C at the line's (a credit when negative), both with
/// the vendor as party; amounts in the accounting currency, positive as on the invoice.
/// </summary>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="LineNo">The receipt line.</param>
/// <param name="Quantity">The quantity matched.</param>
/// <param name="Cleared">C: the GRNI cleared, the receipt line's take for the quantity.</param>
/// <param name="Difference">D = A − C: the price difference.</param>
/// <param name="GrniAccount">The GRNI account.</param>
/// <param name="PriceDifferenceAccount">The price-difference account.</param>
/// <param name="GrniDimensions">The receipt line's dimensions.</param>
/// <param name="IsReturn">True when the line credits a return line (S3): <paramref name="ReceiptNo"/> and <paramref name="LineNo"/> then name the return and its line.</param>
/// <param name="IsCharge">True for a landed-cost charge on the receipt line (docs/specs/manufacturing.md MF123): <paramref name="Cleared"/> is 0 and the whole amount is <paramref name="Difference"/>.</param>
public sealed record PostedReceiptMatch(
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr")] string ReceiptNo,
    [Label("en", "Receipt line no."), Label("et", "Vastuvõtu rea nr")] int LineNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Goods received not invoiced, cleared"), Label("et", "Saabunud arveteta kaupade vähendus")] decimal Cleared,
    [Label("en", "Price difference"), Label("et", "Hinnavahe")] decimal Difference,
    [Label("en", "Goods received not invoiced account"), Label("et", "Saabunud arveteta kaupade konto")] string GrniAccount,
    [Label("en", "Price difference account"), Label("et", "Hinnavahe konto")] string PriceDifferenceAccount,
    [Label("en", "Dimensions of the receipt"), Label("et", "Vastuvõtu dimensioonid")] Dimensions GrniDimensions,
    [Label("en", "Return"), Label("et", "Tagastus")] bool IsReturn = false,
    [Label("en", "Landed cost"), Label("et", "Lisakulu")] bool IsCharge = false);

/// <summary>
/// The tax of a purchase document per tax category, rate and tax date: what the tax return and explain read.
/// Amounts are positive on an invoice and on a credit memo alike. All of it is deducted in this slice.
/// </summary>
/// <param name="DeductibleEntryLine">The index of the journal line the deductible tax posted to; null when none was posted.</param>
/// <param name="ReverseChargeEntryLine">The index of the journal line the self-assessed tax posted to (reverse charge); null otherwise.</param>
/// <param name="Category">The tax category code.</param>
/// <param name="Treatment">The category's treatment.</param>
/// <param name="Rate">The rate in percent.</param>
/// <param name="RateValidFrom">The date the rate row used is valid from (the category's dated rate table); null when no row was used.</param>
/// <param name="TaxDate">The tax date.</param>
/// <param name="Base">The taxable amount, in the document's currency.</param>
/// <param name="Amount">The tax (charged by the vendor, or self-assessed), in the document's currency.</param>
/// <param name="BaseAccounting">The taxable amount in the base currency.</param>
/// <param name="AmountAccounting">The tax in the base currency (the amount on the journal lines).</param>
/// <param name="DeductibleAccount">The deductible (input) tax account; null when none was posted.</param>
/// <param name="ReverseChargeAccount">The self-assessed tax account; null unless reverse-charged.</param>
public sealed record PostedPurchaseTaxLine(
    [Label("en", "Journal line of the deductible tax"), Label("et", "Sisendmaksu kande rida")] int? DeductibleEntryLine,
    [Label("en", "Journal line of the reverse-charged tax"), Label("et", "Pöördmaksustatud maksu kande rida")] int? ReverseChargeEntryLine,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string Category,
    [Label("en", "Tax treatment"), Label("et", "Maksustamise viis")] TaxTreatment Treatment,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal Rate,
    [Label("en", "Rate valid from"), Label("et", "Määr kehtib alates")] DateOnly? RateValidFrom,
    [Label("en", "Tax date"), Label("et", "Maksukuupäev")] DateOnly TaxDate,
    [Label("en", "Tax base"), Label("et", "Maksustatav summa")] decimal Base,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal Amount,
    [Label("en", "Tax base in base currency"), Label("et", "Maksustatav summa põhivaluutas")] decimal BaseAccounting,
    [Label("en", "VAT in base currency"), Label("et", "Käibemaks põhivaluutas")] decimal AmountAccounting,
    [Label("en", "Tax deductible account"), Label("et", "Sisendmaksu konto")] string? DeductibleAccount,
    [Label("en", "Reverse charge payable account"), Label("et", "Pöördmaksustatud maksu konto")] string? ReverseChargeAccount);

/// <summary>A purchase invoice was posted.</summary>
/// <param name="No">Our invoice number, e.g. <c>PI-1</c>.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="VendorName">The vendor's name at posting.</param>
/// <param name="VendorInvoiceNo">The vendor's own invoice number, trimmed.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The vendor's invoice date.</param>
/// <param name="VatDate">The invoice's tax (VAT) date: the earliest tax date of its lines.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The invoice currency.</param>
/// <param name="ExchangeRate">Base currency per one unit of the invoice currency; 1 in the base currency.</param>
/// <param name="Net">The sum of the line amounts, in the invoice currency.</param>
/// <param name="Tax">The tax the vendor charged, in the invoice currency (self-assessed tax is not in it).</param>
/// <param name="Total">Net plus charged tax: what the company owes the vendor, in the invoice currency.</param>
/// <param name="TotalAccounting">What the company owes in the base currency (the payables line, credited).</param>
/// <param name="PayablesAccount">The payables account credited.</param>
/// <param name="Lines">The lines.</param>
/// <param name="TaxLines">The tax per category, rate and tax date.</param>
/// <param name="Vendor">The vendor as the invoice names it: its master data of the version read at posting (bank accounts are not part of it). Null on an invoice posted before snapshots existed.</param>
/// <param name="PostingGroup">The vendor posting group the invoice was posted with (it chose the payables account); null on an invoice posted before it was recorded.</param>
/// <param name="PaymentTermsDays">The vendor's payment terms in days when they gave the due date; null when the due date was given on the invoice (or on an invoice posted before it was recorded).</param>
/// <param name="InboundEInvoiceId">The received e-invoice it books (the command's <c>inboundEInvoiceId</c>), or null.</param>
/// <param name="DueDateRule">The provider of <c>finance.due-date</c> that gave the due date when the company's binding names one other than <c>built-in</c> (docs/specs/reservation-due-date-numbering-rules.md decision 14); null for the built-in rule and when the due date was given.</param>
[ContractName("purchase.invoice-posted")]
[Label("et", "Ostuarve kinnitatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseInvoicePosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Vendor"), Label("et", "Hankija")] Guid VendorId,
    [Label("en", "Vendor name"), Label("et", "Hankija nimi")] [PersonalData("vendor", nameof(VendorId), Document = true)] string VendorName,
    [Label("en", "Vendor invoice no."), Label("et", "Hankija arve nr")] string VendorInvoiceNo,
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
    [Label("en", "Payables account"), Label("et", "Hankijate võlgade konto")] string PayablesAccount,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PostedPurchaseLine> Lines,
    [Label("en", "VAT lines"), Label("et", "Käibemaksu read")] IReadOnlyList<PostedPurchaseTaxLine> TaxLines,
    [Label("en", "Vendor details"), Label("et", "Hankija andmed")] [PersonalData("vendor", nameof(VendorId), Document = true)] PartySnapshot? Vendor = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string? PostingGroup = null,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)")] int? PaymentTermsDays = null,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve")] Guid? InboundEInvoiceId = null,
    [Label("en", "Due date rule"), Label("et", "Maksetähtaja reegel")] string? DueDateRule = null) : Event;

/// <summary>A purchase credit memo was posted for an invoice in full. Amounts are positive, as on the vendor's credit memo; its journal entry reverses the invoice's.</summary>
/// <param name="No">Our credit memo number, e.g. <c>PC-1</c>.</param>
/// <param name="InvoiceNo">The invoice it credits; null on a standalone credit memo (one whose invoice is not in New Day, docs/specs/standalone-credit-memos.md).</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="VendorName">The vendor's name on the invoice.</param>
/// <param name="VendorCreditMemoNo">The vendor's own credit memo number, trimmed, or null.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The credit memo date.</param>
/// <param name="VatDate">The credit memo's tax date: the earliest tax date the tax point rules give its lines for the credit memo's own dates.</param>
/// <param name="Currency">The currency (the invoice's).</param>
/// <param name="ExchangeRate">The invoice's exchange rate.</param>
/// <param name="Net">The sum of the line amounts, in the currency.</param>
/// <param name="Tax">The charged tax credited, in the currency.</param>
/// <param name="Total">Net plus tax, in the currency.</param>
/// <param name="TotalAccounting">The total in the base currency (the payables line, debited).</param>
/// <param name="PayablesAccount">The payables account debited.</param>
/// <param name="Lines">The lines exactly as on the invoice, including the invoice's tax dates.</param>
/// <param name="TaxLines">The tax per category, rate and tax date, with the credit memo's tax dates.</param>
/// <param name="Vendor">The vendor as the credited invoice names it (the invoice's snapshot, not the vendor's current data). Null when the invoice has none.</param>
/// <param name="PostingGroup">The vendor posting group of the credited invoice; null when the invoice does not record it.</param>
/// <param name="OriginalInvoiceNo">A standalone credit memo's original invoice number, as text (docs/specs/standalone-credit-memos.md); null on a credit memo of an invoice.</param>
/// <param name="OriginalInvoiceDate">A standalone credit memo's original invoice date; null when not given and on a credit memo of an invoice.</param>
[ContractName("purchase.credit-memo-posted")]
[Label("et", "Ostu kreeditarve kinnitatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseCreditMemoPosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Invoice no."), Label("et", "Arve nr")] [OptionalInContract] string? InvoiceNo,
    [Label("en", "Vendor"), Label("et", "Hankija")] Guid VendorId,
    [Label("en", "Vendor name"), Label("et", "Hankija nimi")] [PersonalData("vendor", nameof(VendorId), Document = true)] string VendorName,
    [Label("en", "Vendor credit memo no."), Label("et", "Hankija kreeditarve nr")] string? VendorCreditMemoNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss")] decimal ExchangeRate,
    [Label("en", "Net"), Label("et", "Netosumma")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku")] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas")] decimal TotalAccounting,
    [Label("en", "Payables account"), Label("et", "Hankijate võlgade konto")] string PayablesAccount,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PostedPurchaseLine> Lines,
    [Label("en", "VAT lines"), Label("et", "Käibemaksu read")] IReadOnlyList<PostedPurchaseTaxLine> TaxLines,
    [Label("en", "Vendor details"), Label("et", "Hankija andmed")] [PersonalData("vendor", nameof(VendorId), Document = true)] PartySnapshot? Vendor = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string? PostingGroup = null,
    [Label("en", "Original invoice no."), Label("et", "Algse arve nr")] string? OriginalInvoiceNo = null,
    [Label("en", "Original invoice date"), Label("et", "Algse arve kuupäev")] DateOnly? OriginalInvoiceDate = null) : Event;

/// <summary>A posted purchase invoice was credited by a credit memo (in the invoice's stream).</summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
[ContractName("purchase.invoice-credited")]
[Label("et", "Ostuarvele kreeditarve tehtud")]
public sealed record PurchaseInvoiceCredited(
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo) : Event;

/// <summary>
/// The credit memo of a posted purchase invoice was reversed (in the invoice's stream): the invoice is no longer credited.
/// Only a credit memo with lines matched to receipts is reversed (docs/specs/orders.md OR75).
/// </summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="CreditMemoNo">The reversed credit memo.</param>
[ContractName("purchase.invoice-credit-reversed")]
[Label("et", "Ostuarve kreeditarve tühistatud")]
public sealed record PurchaseInvoiceCreditReversed(
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo) : Event;

/// <summary>The state of a posted purchase invoice (stream <see cref="PurchaseStreams.Invoice"/>).</summary>
/// <param name="Invoice">The posted invoice.</param>
/// <param name="CreditMemoNo">The credit memo that credited it, or null.</param>
public sealed record PurchaseInvoiceState(PurchaseInvoicePosted Invoice, string? CreditMemoNo);

/// <summary>
/// A standalone purchase credit memo was reversed (<see cref="ReversePurchaseCreditMemo"/>, in the credit memo's stream,
/// docs/specs/standalone-credit-memos.md SCM20): its entry posted negated under the same number on <paramref name="PostingDate"/>,
/// at the credit memo's rates and exchange rate. Amounts are positive, as on the credit memo; its tax lines carry the
/// reversal's tax date, so a VAT return counts them positive in the reversal's own period.
/// </summary>
/// <param name="No">The credit memo's number, e.g. <c>PC-1</c> (no number is drawn).</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="VendorName">The vendor's name on the credit memo.</param>
/// <param name="VendorCreditMemoNo">The vendor's own credit memo number, as on the credit memo; freed by the reversal.</param>
/// <param name="PostingDate">The reversal's posting date.</param>
/// <param name="DocumentDate">The credit memo's document date.</param>
/// <param name="VatDate">The reversal's tax date: its posting date.</param>
/// <param name="Currency">The credit memo's currency.</param>
/// <param name="ExchangeRate">The credit memo's exchange rate (the reversal posts at it).</param>
/// <param name="Net">The credit memo's net, in its currency.</param>
/// <param name="Tax">The credit memo's charged tax, in its currency.</param>
/// <param name="Total">Net plus tax, in its currency.</param>
/// <param name="TotalAccounting">The total in the base currency (the payables line, credited).</param>
/// <param name="PayablesAccount">The payables account credited.</param>
/// <param name="Lines">The credit memo's lines, as posted.</param>
/// <param name="TaxLines">The tax per category and rate, with the reversal's tax date and entry lines.</param>
/// <param name="Vendor">The vendor as the credit memo names it.</param>
/// <param name="PostingGroup">The vendor posting group of the credit memo.</param>
[ContractName("purchase.credit-memo-reversed")]
[Label("et", "Ostu kreeditarve tühistatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseCreditMemoReversed(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Vendor"), Label("et", "Hankija")] Guid VendorId,
    [Label("en", "Vendor name"), Label("et", "Hankija nimi")] [PersonalData("vendor", nameof(VendorId), Document = true)] string VendorName,
    [Label("en", "Vendor credit memo no."), Label("et", "Hankija kreeditarve nr")] string? VendorCreditMemoNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss")] decimal ExchangeRate,
    [Label("en", "Net"), Label("et", "Netosumma")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku")] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas")] decimal TotalAccounting,
    [Label("en", "Payables account"), Label("et", "Hankijate võlgade konto")] string PayablesAccount,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PostedPurchaseLine> Lines,
    [Label("en", "VAT lines"), Label("et", "Käibemaksu read")] IReadOnlyList<PostedPurchaseTaxLine> TaxLines,
    [Label("en", "Vendor details"), Label("et", "Hankija andmed")] [PersonalData("vendor", nameof(VendorId), Document = true)] PartySnapshot? Vendor = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string? PostingGroup = null) : Event;

/// <summary>The state of a posted purchase credit memo (stream <see cref="PurchaseStreams.CreditMemo"/>).</summary>
/// <param name="CreditMemo">The posted credit memo.</param>
/// <param name="ReversedOn">The posting date of its reversal (standalone credit memos only), or null.</param>
/// <param name="InternalCorrection">
/// True while the credit memo, and so the pair with its invoice, is marked an internal correction (spec
/// annex-internal-pairs decision 2): its latest mark event is <see cref="PurchaseInternalCorrectionMarked"/>.
/// </param>
/// <param name="InternalCorrectionVersion">The version of the latest mark or unmark; 0 when never marked.</param>
public sealed record PurchaseCreditMemoState(
    PurchaseCreditMemoPosted CreditMemo,
    DateOnly? ReversedOn = null,
    bool InternalCorrection = false,
    long InternalCorrectionVersion = 0);

/// <summary>The number series the purchasing module draws from. A country pack defines them per company (<c>number-series.define</c>).</summary>
public static class PurchaseNumberSeries
{
    /// <summary>Purchase invoices.</summary>
    public const string Invoice = "PI";

    /// <summary>Purchase credit memos.</summary>
    public const string CreditMemo = "PC";

    /// <summary>Vendor numbers, drawn by <c>vendor.create</c> (spec slice-4/parties decision 1).</summary>
    public const string Vendor = "V";

    /// <summary>The document kind of an invoice in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string InvoiceKind = "purchase.invoice";

    /// <summary>The document kind of a credit memo in <c>numbering.series</c>.</summary>
    public const string CreditMemoKind = "purchase.credit-memo";

    /// <summary>The document kind of a vendor in <c>numbering.series</c>.</summary>
    public const string VendorKind = "vendor";
}
