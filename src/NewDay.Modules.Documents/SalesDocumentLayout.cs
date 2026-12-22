namespace NewDay.Modules.Documents;

/// <summary>
/// The words a shipped sales document template prints, in one language. The documents module ships English ones for
/// every company; a country module passes its own (with its legal wording) to <see cref="SalesDocumentLayout"/>.
/// </summary>
/// <param name="InvoiceTitle">The invoice's title, e.g. "Invoice".</param>
/// <param name="CreditMemoTitle">The credit memo's title, e.g. "Credit memo".</param>
/// <param name="Draft">The watermark of a preview, e.g. "DRAFT".</param>
/// <param name="RegistrationNumber">Label of a registration (registry) number.</param>
/// <param name="VatNumber">Label of a VAT number.</param>
/// <param name="Address">Label of the buyer's address.</param>
/// <param name="Buyer">Caption of the buyer's block, e.g. "Bill to".</param>
/// <param name="InvoiceDate">Label of the invoice date.</param>
/// <param name="CreditMemoDate">Label of the credit memo date.</param>
/// <param name="SupplyDate">Label of the supply date (printed only when it differs from the document date).</param>
/// <param name="DueDate">Label of the due date.</param>
/// <param name="CustomerReference">Label of the customer's own reference.</param>
/// <param name="PaymentReference">Label of the payment reference (printed only when one was issued).</param>
/// <param name="CreditedInvoice">Label of the invoice a credit memo credits.</param>
/// <param name="Currency">Label of the currency.</param>
/// <param name="ExchangeRate">Label of the exchange rate (printed for a foreign currency).</param>
/// <param name="LineNo">Column: line number.</param>
/// <param name="Description">Column: description.</param>
/// <param name="Quantity">Column: quantity.</param>
/// <param name="UnitPrice">Column: unit price without tax.</param>
/// <param name="TaxRate">Column: tax rate.</param>
/// <param name="Amount">Column: line amount without tax.</param>
/// <param name="TaxableAmount">Label of the taxable amount per rate.</param>
/// <param name="Tax">Label of the tax, e.g. "VAT".</param>
/// <param name="Net">Label of the total without tax.</param>
/// <param name="Total">Label of the total with tax.</param>
/// <param name="PaymentDetails">Caption of the bank accounts.</param>
public sealed record SalesDocumentLabels(
    string InvoiceTitle,
    string CreditMemoTitle,
    string Draft,
    string RegistrationNumber,
    string VatNumber,
    string Address,
    string Buyer,
    string InvoiceDate,
    string CreditMemoDate,
    string SupplyDate,
    string DueDate,
    string CustomerReference,
    string PaymentReference,
    string CreditedInvoice,
    string Currency,
    string ExchangeRate,
    string LineNo,
    string Description,
    string Quantity,
    string UnitPrice,
    string TaxRate,
    string Amount,
    string TaxableAmount,
    string Tax,
    string Net,
    string Total,
    string PaymentDetails);

/// <summary>
/// The layout of the shipped sales invoice and credit memo templates (spec D34–D38a), filled with the words of one
/// language. It prints: number and dates; the seller's name, address, registration and VAT numbers; the buyer as
/// posted (its party snapshot) with "—" for a field the posted document does not have; every line in full (the
/// headings in a <c>thead</c>, so they repeat on every page); the taxable amount and the tax per category and rate;
/// the tax in the base currency for a foreign currency; the categories' notes; the due date, the payment reference
/// (when issued) and the bank accounts. A credit memo names the invoice it credits and prints its (negative) amounts.
/// It never prints the render time, so a later version of the same document gives the same HTML.
/// </summary>
public static class SalesDocumentLayout
{
    /// <summary>
    /// The version of every template built from this layout, the neutral ones and a country's own. Raise it with every
    /// change to <see cref="Css"/>, the body or a label of any shipped template, a country module's included
    /// (<see cref="SystemTemplate.Version"/>), so a stored PDF says which content made it.
    /// 2: the line table's columns keep a clear gap and its headings stay on one line (#503).
    /// 3: the company's logo above the seller's name, when the document was issued with one (#503).
    /// </summary>
    public const long Version = 3;

    /// <summary>
    /// The style sheet of the shipped templates (A4, the module's embedded font). The gaps of the line table are wider
    /// than the 12 pt they must keep (#503), because a cell's text can print wider than it was laid out: Gotenberg's
    /// PDF/A pass redraws the page in a font of its own when Roboto is not installed in its image.
    /// </summary>
    public const string Css = """
        @page { size: A4; }
        body { font-size: 9.5pt; line-height: 1.35; color: #1a1a1a; margin: 0; }
        h1 { font-size: 20pt; margin: 0; font-weight: 700; }
        table { border-collapse: collapse; width: 100%; }
        th { text-align: left; font-weight: 700; }
        .head td { vertical-align: top; padding: 0; }
        .title { text-align: right; }
        .number { font-size: 12pt; font-weight: 700; margin-top: 2pt; }
        .seller-name, .buyer-name { font-weight: 700; font-size: 11pt; }
        .caption { color: #555; font-size: 8pt; text-transform: uppercase; letter-spacing: 0.04em; margin-bottom: 2pt; }
        .parties { margin-top: 18pt; }
        .facts { width: auto; margin-left: auto; }
        .facts th { font-weight: 400; color: #555; padding: 1pt 10pt 1pt 0; }
        .facts td { text-align: right; padding: 1pt 0; }
        .lines { margin-top: 18pt; }
        .lines thead { display: table-header-group; }
        .lines th { border-bottom: 1pt solid #1a1a1a; padding: 3pt 4pt; font-size: 8.5pt; white-space: nowrap; }
        .lines td { border-bottom: 0.5pt solid #ccc; padding: 3pt 4pt; vertical-align: top; }
        .lines th + th, .lines td + td { padding-left: 16pt; }
        .lines tr { break-inside: avoid; page-break-inside: avoid; }
        .lines .description { padding-right: 14pt; overflow-wrap: anywhere; word-break: break-word; }
        .num { text-align: right; white-space: nowrap; }
        .lines th.num { text-align: right; }
        .summary { margin-top: 10pt; width: 55%; margin-left: auto; break-inside: avoid; page-break-inside: avoid; }
        .summary th { font-weight: 400; padding: 2pt 4pt; }
        .summary td { text-align: right; white-space: nowrap; padding: 2pt 4pt; }
        .summary .grand th, .summary .grand td { font-weight: 700; border-top: 1pt solid #1a1a1a; font-size: 11pt; }
        .notes { margin-top: 10pt; }
        .payment { margin-top: 16pt; break-inside: avoid; page-break-inside: avoid; }
        .contacts { margin-top: 24pt; color: #555; font-size: 8pt; border-top: 0.5pt solid #ccc; padding-top: 4pt; }
        .draft { position: fixed; top: 40%; left: 0; right: 0; text-align: center; font-size: 54pt; font-weight: 700; color: #e3e3e3; transform: rotate(-30deg); z-index: -1; }
        """;

    /// <summary>
    /// The logo, at most 48 pt high and 180 pt wide in its own proportions. It stands on the line of the seller's name and
    /// carries its own style, so a page without a logo is the same, byte for byte, as before there were logos (#503).
    /// </summary>
    private const string Logo =
        """{% if document.company.logo %}<img src="{{ document.company.logo }}" alt="{{ document.company.name }}" style="display:block;max-height:48pt;max-width:180pt;margin-bottom:6pt">{% endif %}""";

    /// <summary>The template of a posted sales invoice.</summary>
    /// <param name="labels">The words to print.</param>
    public static TemplateContent Invoice(SalesDocumentLabels labels) => new(Body(labels, creditMemo: false), Css: Css);

    /// <summary>The template of a posted sales credit memo.</summary>
    /// <param name="labels">The words to print.</param>
    public static TemplateContent CreditMemo(SalesDocumentLabels labels) => new(Body(labels, creditMemo: true), Css: Css);

    private static string Body(SalesDocumentLabels labels, bool creditMemo)
    {
        ArgumentNullException.ThrowIfNull(labels);
        var l = Encode(labels);
        var title = creditMemo ? l.CreditMemoTitle : l.InvoiceTitle;
        var dates = creditMemo
            ? $$$"""
                <tr><th>{{{l.CreditMemoDate}}}</th><td>{{ document.document_date | date }}</td></tr>
                <tr><th>{{{l.CreditedInvoice}}}</th><td>{{ document.credited_invoice_number }}{% if document.credited_invoice_date %} ({{ document.credited_invoice_date | date }}){% endif %}</td></tr>
                """
            : $$$"""
                <tr><th>{{{l.InvoiceDate}}}</th><td>{{ document.document_date | date }}</td></tr>
                {% if document.supply_date %}<tr><th>{{{l.SupplyDate}}}</th><td>{{ document.supply_date | date }}</td></tr>{% endif %}
                <tr><th>{{{l.DueDate}}}</th><td>{{ document.due_date | date }}</td></tr>
                {% if document.reference %}<tr><th>{{{l.CustomerReference}}}</th><td>{{ document.reference }}</td></tr>{% endif %}
                {% if document.payment_reference %}<tr><th>{{{l.PaymentReference}}}</th><td>{{ document.payment_reference }}</td></tr>{% endif %}
                """;
        var payment = creditMemo
            ? ""
            : $$$"""
                {% if document.company.bank_accounts.size > 0 %}<div class="payment">
                <div class="caption">{{{l.PaymentDetails}}}</div>
                {% for account in document.company.bank_accounts %}<div>{% if account.bank_name %}{{ account.bank_name }} {% endif %}{{ account.iban }}{% if account.bic %} ({{ account.bic }}){% endif %}</div>
                {% endfor %}</div>{% endif %}
                """;
        var body = $$$"""
            {% if render.is_draft %}<div class="draft">{{{l.Draft}}}</div>{% endif %}
            <table class="head"><tr>
            <td class="seller">
            {{{Logo}}}<div class="seller-name">{{ document.company.name }}</div>
            {% if document.company.address %}<div>{{ document.company.address }}</div>{% endif %}
            {% if document.company.registration_number %}<div>{{{l.RegistrationNumber}}} {{ document.company.registration_number }}</div>{% endif %}
            {% if document.company.vat_number %}<div>{{{l.VatNumber}}} {{ document.company.vat_number }}</div>{% endif %}
            </td>
            <td class="title"><h1>{{{title}}}</h1><div class="number">{{ document.number }}</div></td>
            </tr></table>
            <table class="head parties"><tr>
            <td class="buyer">
            <div class="caption">{{{l.Buyer}}}</div>
            <div class="buyer-name">{{ document.customer.name }}</div>
            <div>{{{l.RegistrationNumber}}} {% if document.customer.registration_number %}{{ document.customer.registration_number }}{% else %}—{% endif %}</div>
            <div>{{{l.VatNumber}}} {% if document.customer.vat_number %}{{ document.customer.vat_number }}{% else %}—{% endif %}</div>
            <div>{{{l.Address}}} {% if document.customer.address %}{{ document.customer.address }}{% else %}—{% endif %}</div>
            </td>
            <td><table class="facts">
            {{{dates}}}
            <tr><th>{{{l.Currency}}}</th><td>{{ document.currency }}</td></tr>
            {% if document.currency != document.base_currency %}<tr><th>{{{l.ExchangeRate}}}</th><td>{{ document.exchange_rate | number }} {{ document.base_currency }}</td></tr>{% endif %}
            </table></td>
            </tr></table>
            <table class="lines">
            <thead><tr><th>{{{l.LineNo}}}</th><th>{{{l.Description}}}</th><th class="num">{{{l.Quantity}}}</th><th class="num">{{{l.UnitPrice}}}</th><th class="num">{{{l.TaxRate}}}</th><th class="num">{{{l.Amount}}}</th></tr></thead>
            <tbody>
            {% for line in document.lines %}<tr><td>{{ line.line_no }}</td><td class="description">{{ line.description }}</td><td class="num">{{ line.quantity | quantity }}</td><td class="num">{{ line.unit_price | price }}</td><td class="num">{{ line.tax_rate | percent }}</td><td class="num">{{ line.amount | money }}</td></tr>
            {% endfor %}</tbody>
            </table>
            <table class="summary">
            {% for tax in document.tax_lines %}<tr><th>{{{l.TaxableAmount}}} {{ tax.category_name }} {{ tax.rate | percent }}</th><td>{{ tax.base | money }}</td></tr>
            <tr><th>{{{l.Tax}}} {{ tax.rate | percent }}</th><td>{{ tax.amount | money }}</td></tr>
            {% endfor %}<tr><th>{{{l.Net}}}</th><td>{{ document.totals.net | money }}</td></tr>
            <tr><th>{{{l.Tax}}}</th><td>{{ document.totals.tax | money }}</td></tr>
            {% if document.currency != document.base_currency %}<tr><th>{{{l.Tax}}} ({{ document.base_currency }})</th><td>{{ document.totals.tax_base_currency | money: document.base_currency_decimals }}</td></tr>{% endif %}
            <tr class="grand"><th>{{{l.Total}}} ({{ document.currency }})</th><td>{{ document.totals.total | money }}</td></tr>
            </table>
            {% if document.notes.size > 0 %}<div class="notes">{% for note in document.notes %}<p>{{ note }}</p>{% endfor %}</div>{% endif %}
            {{{payment}}}
            <div class="contacts">{{ document.company.name }}{% if document.company.email %} · {{ document.company.email }}{% endif %}{% if document.company.phone %} · {{ document.company.phone }}{% endif %}{% if document.company.website %} · {{ document.company.website }}{% endif %}</div>

            """;
        return body.ReplaceLineEndings("\n");
    }

    /// <summary>The labels with markup characters encoded (and Liquid's braces), so a word with '&amp;' or '&lt;' prints as text.</summary>
    private static SalesDocumentLabels Encode(SalesDocumentLabels labels) => new(
        E(labels.InvoiceTitle), E(labels.CreditMemoTitle), E(labels.Draft), E(labels.RegistrationNumber), E(labels.VatNumber), E(labels.Address),
        E(labels.Buyer), E(labels.InvoiceDate), E(labels.CreditMemoDate), E(labels.SupplyDate), E(labels.DueDate), E(labels.CustomerReference),
        E(labels.PaymentReference), E(labels.CreditedInvoice), E(labels.Currency), E(labels.ExchangeRate), E(labels.LineNo), E(labels.Description),
        E(labels.Quantity), E(labels.UnitPrice), E(labels.TaxRate), E(labels.Amount), E(labels.TaxableAmount), E(labels.Tax), E(labels.Net),
        E(labels.Total), E(labels.PaymentDetails));

    private static string E(string text) => (text ?? "")
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal)
        .Replace("{", "&#123;", StringComparison.Ordinal)
        .Replace("}", "&#125;", StringComparison.Ordinal);
}

/// <summary>The documents module's neutral English system templates (no country's legal wording).</summary>
internal static class NeutralTemplates
{
    /// <summary>The English words of the neutral templates.</summary>
    public static SalesDocumentLabels English { get; } = new(
        InvoiceTitle: "Invoice",
        CreditMemoTitle: "Credit memo",
        Draft: "DRAFT",
        RegistrationNumber: "Registration number",
        VatNumber: "VAT number",
        Address: "Address",
        Buyer: "Bill to",
        InvoiceDate: "Invoice date",
        CreditMemoDate: "Credit memo date",
        SupplyDate: "Supply date",
        DueDate: "Due date",
        CustomerReference: "Your reference",
        PaymentReference: "Payment reference",
        CreditedInvoice: "Credits invoice",
        Currency: "Currency",
        ExchangeRate: "Exchange rate",
        LineNo: "No.",
        Description: "Description",
        Quantity: "Quantity",
        UnitPrice: "Unit price",
        TaxRate: "Tax rate",
        Amount: "Amount",
        TaxableAmount: "Taxable amount",
        Tax: "Tax",
        Net: "Total without tax",
        Total: "Total",
        PaymentDetails: "Payment details");

    /// <summary><c>system.sales-invoice.en</c> and <c>system.sales-credit-memo.en</c>, for every company.</summary>
    public static IReadOnlyList<SystemTemplate> All { get; } =
    [
        new("system.sales-invoice.en", DocumentTypes.SalesInvoice, DocumentLanguages.En, null, SalesDocumentLayout.Version, SalesDocumentLayout.Invoice(English)),
        new("system.sales-credit-memo.en", DocumentTypes.SalesCreditMemo, DocumentLanguages.En, null, SalesDocumentLayout.Version, SalesDocumentLayout.CreditMemo(English)),
    ];
}
