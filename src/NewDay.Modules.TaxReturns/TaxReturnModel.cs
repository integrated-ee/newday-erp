using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.TaxReturns;

/// <summary>The kinds of posted documents whose tax lines returns read.</summary>
public static class TaxDocumentKinds
{
    /// <summary>A posted sales invoice (<c>sales.invoice-posted</c>).</summary>
    public const string SalesInvoice = "sales-invoice";

    /// <summary>A posted sales credit memo (<c>sales.credit-memo-posted</c>); its amounts count negative.</summary>
    public const string SalesCreditMemo = "sales-credit-memo";

    /// <summary>A posted purchase invoice (<c>purchase.invoice-posted</c>).</summary>
    public const string PurchaseInvoice = "purchase-invoice";

    /// <summary>A posted purchase credit memo (<c>purchase.credit-memo-posted</c>); its amounts count negative.</summary>
    public const string PurchaseCreditMemo = "purchase-credit-memo";

    /// <summary>A bank entry posted to accounts with VAT (<c>bank.entry-posted-to-account</c>, docs/specs/bank-web.md BW75); a purchase without a party; its reversal counts negative.</summary>
    public const string BankPosting = "bank-posting";

    /// <summary>
    /// The reversal of a bank posting (<c>bank.entry-posting-reversed</c>): its own document under the posting's number, counted
    /// negative like a credit memo, so the annexes and the settlement never merge it with the posting (review of #370).
    /// </summary>
    public const string BankPostingReversal = "bank-posting-reversal";

    /// <summary>
    /// The reversal of a standalone sales credit memo (<c>sales.credit-memo-reversed</c>, docs/specs/standalone-credit-memos.md
    /// SCM56): its own document under the credit memo's number, counted positive on its own tax date.
    /// </summary>
    public const string SalesCreditMemoReversal = "sales-credit-memo-reversal";

    /// <summary>
    /// The reversal of a standalone purchase credit memo (<c>purchase.credit-memo-reversed</c>, SCM56): its own document under
    /// the credit memo's number and the vendor's credit memo number, counted positive on its own tax date.
    /// </summary>
    public const string PurchaseCreditMemoReversal = "purchase-credit-memo-reversal";
}

/// <summary>A posted document a return or a period refers to.</summary>
/// <param name="Kind">One of <see cref="TaxDocumentKinds"/>.</param>
/// <param name="No">Our document number, e.g. <c>SI-1</c>.</param>
public sealed record TaxDocumentRef(
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string Kind,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string No);

/// <summary>The party of a posted document as the document recorded it (its party snapshot).</summary>
/// <param name="Kind">The party kind, e.g. <c>customer</c> or <c>vendor</c>.</param>
/// <param name="Id">The party's id.</param>
/// <param name="Name">The party's name at posting.</param>
/// <param name="RegistrationNumber">The registration number at posting, or null.</param>
/// <param name="VatNumber">The VAT number at posting, or null.</param>
/// <param name="PostedTreatment">The party's VAT treatment the document's lines recorded (<c>taxDefault.treatment</c> of a defaulted line), or null.</param>
/// <param name="NaturalPerson">
/// The snapshot's <c>naturalPerson</c> (spec issued-numbers-and-annex-warnings IN44): true only when the party record said
/// it is a natural person; null when not set or not recorded.
/// </param>
/// <remarks>
/// The name and codes are the party's personal data when the party is a natural person: document data sealed with the
/// party's own key, its kind and id (spec personal-data PD52), so the tax lines keep no plaintext copy of them.
/// </remarks>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxReturnParty(
    string Kind,
    string Id,
    [PersonalData(TaxReturnParty.DefaultKind, nameof(TaxReturnParty.SubjectId), KindMember = nameof(TaxReturnParty.Kind), Document = true)] string Name,
    [PersonalData(TaxReturnParty.DefaultKind, nameof(TaxReturnParty.SubjectId), KindMember = nameof(TaxReturnParty.Kind), Document = true)] string? RegistrationNumber,
    [PersonalData(TaxReturnParty.DefaultKind, nameof(TaxReturnParty.SubjectId), KindMember = nameof(TaxReturnParty.Kind), Document = true)] string? VatNumber,
    PartyVatTreatment? PostedTreatment,
    bool? NaturalPerson = null)
{
    /// <summary>The usual subject kind of a party (a customer); <see cref="Kind"/> decides.</summary>
    public const string DefaultKind = "customer";

    /// <summary>The party's id as a personal-data subject id; null when it is not one.</summary>
    [Label("en", "Subject"), Label("et", "Andmesubjekt")]
    public Guid? SubjectId => Guid.TryParse(Id, out var id) && id != Guid.Empty ? id : null;
}

/// <summary>
/// One posted tax line of a posted document, as returns read it (spec slice-3/tax-returns, "Tax lines"). Amounts are in
/// the accounting currency and negative on credit memos.
/// </summary>
/// <param name="DocumentKind">One of <see cref="TaxDocumentKinds"/>.</param>
/// <param name="DocumentNo">Our document number.</param>
/// <param name="DocumentDate">The document date (for purchases: the vendor's document date).</param>
/// <param name="PartyDocumentNo">
/// The number the document is listed by outside: the vendor's invoice or credit memo number for purchases, the number a
/// sales document was issued under elsewhere (<c>issuedNo</c>, spec issued-numbers-and-annex-warnings IN20); null when none.
/// </param>
/// <param name="Direction">Sales or purchase.</param>
/// <param name="TaxDate">The tax date the posting recorded; decides the period.</param>
/// <param name="Category">The tax category code.</param>
/// <param name="Treatment">The category's treatment.</param>
/// <param name="Rate">The rate in percent.</param>
/// <param name="Base">The taxable amount (signed).</param>
/// <param name="Tax">The tax (signed): charged on sales; charged or self-assessed on purchases.</param>
/// <param name="DocumentNet">The document's net amount excluding tax (signed): the sum of all its tax lines' bases.</param>
/// <param name="DocumentTotal">The document's total including the tax charged (signed): what the party owes or is owed.</param>
/// <param name="Party">The document's party, or null.</param>
/// <param name="DocumentTaxDates">
/// The distinct tax dates of all the document's lines when they are not all one date (a document whose lines fall in
/// two periods, spec K3), so a return that reads only its own months still sees that the document has lines elsewhere;
/// null when every line of the document has the same tax date.
/// </param>
/// <param name="PostingDate">
/// The document's posting date (for a credit memo or a reversal, its own); null on a row folded before #495, which counts
/// as not late (spec vat-returns-history decision 16).
/// </param>
public sealed record TaxReturnLine(
    string DocumentKind,
    string DocumentNo,
    DateOnly DocumentDate,
    string? PartyDocumentNo,
    TaxDirection Direction,
    DateOnly TaxDate,
    string Category,
    TaxTreatment Treatment,
    decimal Rate,
    decimal Base,
    decimal Tax,
    decimal DocumentNet,
    decimal DocumentTotal,
    TaxReturnParty? Party,
    IReadOnlyList<DateOnly>? DocumentTaxDates = null,
    DateOnly? PostingDate = null);

/// <summary>
/// Tax a posted document booked on one tax account for one of its tax lines, in the accounting currency (spec
/// slice-4/vat-settlement): what a settlement clears.
/// </summary>
/// <param name="DocumentKind">One of <see cref="TaxDocumentKinds"/>.</param>
/// <param name="DocumentNo">Our document number.</param>
/// <param name="TaxDate">The tax date of the tax line; decides the period.</param>
/// <param name="Line">The index of the tax line in the document.</param>
/// <param name="Account">The tax account.</param>
/// <param name="Amount">The ledger amount on the account: debit positive, credit negative; never 0.</param>
/// <param name="DocumentLines">
/// The document lines with tax behind the tax line: each rounds its own tax before the tax line sums them, so each can
/// put up to a cent between the booked tax and a box computed from the bases (the settlement's rounding allowance).
/// </param>
/// <param name="ForeignCurrency">True when the document is in another currency than the accounting one (its tax is also converted, so a line may round twice).</param>
public sealed record TaxBookedAmount(string DocumentKind, string DocumentNo, DateOnly TaxDate, int Line, string Account, decimal Amount, int DocumentLines = 1, bool ForeignCurrency = false);

/// <summary>Extracts return lines from posted document events. Pure.</summary>
public static class TaxReturnLines
{
    /// <summary>
    /// The return lines of one event: one per posted tax line of a sales or purchase invoice or credit memo (credit
    /// memos negative); none for any other event.
    /// </summary>
    /// <param name="stream">The stream the event was appended to.</param>
    /// <param name="event">The event.</param>
    public static IReadOnlyList<TaxReturnLine> From(StreamId stream, Event @event) =>
        PostingDateOf(@event) is { } posted && Of(@event) is { Length: > 0 } lines
            ? [.. lines.Select(l => l with { PostingDate = posted })]
            : [];

    /// <summary>The posting date of a posted document event (for a credit memo or a reversal, its own); null for any other event.</summary>
    /// <param name="event">The event.</param>
    public static DateOnly? PostingDateOf(Event @event) => @event switch
    {
        SalesInvoicePosted i => i.PostingDate,
        SalesCreditMemoPosted m => m.PostingDate,
        PurchaseInvoicePosted i => i.PostingDate,
        PurchaseCreditMemoPosted m => m.PostingDate,
        SalesCreditMemoReversed r => r.PostingDate,
        PurchaseCreditMemoReversed r => r.PostingDate,
        BankEntryPostedToAccount p => p.PostingDate,
        BankEntryPostingReversed r => r.PostingDate,
        _ => null,
    };

    private static TaxReturnLine[] Of(Event @event) => @event switch
    {
        SalesInvoicePosted i => Lines(
            TaxDocumentKinds.SalesInvoice, i.No, i.DocumentDate, i.IssuedNo, TaxDirection.Sales, 1m, i.TotalAccounting,
            Party("customer", i.CustomerId, i.CustomerName, i.Customer, i.Lines.Select(l => l.TaxDefault)),
            i.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.AmountAccounting))),
        SalesCreditMemoPosted m => Lines(
            TaxDocumentKinds.SalesCreditMemo, m.No, m.DocumentDate, m.IssuedNo, TaxDirection.Sales, -1m, m.TotalAccounting,
            Party("customer", m.CustomerId, m.CustomerName, m.Customer, m.Lines.Select(l => l.TaxDefault)),
            m.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.AmountAccounting))),
        PurchaseInvoicePosted i => Lines(
            TaxDocumentKinds.PurchaseInvoice, i.No, i.DocumentDate, i.VendorInvoiceNo, TaxDirection.Purchase, 1m, i.TotalAccounting,
            Party("vendor", i.VendorId, i.VendorName, i.Vendor, i.Lines.Select(l => l.TaxDefault)),
            i.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.AmountAccounting))),
        PurchaseCreditMemoPosted m => Lines(
            TaxDocumentKinds.PurchaseCreditMemo, m.No, m.DocumentDate, m.VendorCreditMemoNo, TaxDirection.Purchase, -1m, m.TotalAccounting,
            Party("vendor", m.VendorId, m.VendorName, m.Vendor, m.Lines.Select(l => l.TaxDefault)),
            m.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.AmountAccounting))),

        // The reversal of a standalone credit memo (docs/specs/standalone-credit-memos.md SCM56): a document of its own,
        // positive, listed on its own date, under the credit memo's issued number when it has one (spec
        // issued-numbers-and-annex-warnings S5).
        SalesCreditMemoReversed r => Lines(
            TaxDocumentKinds.SalesCreditMemoReversal, r.No, r.PostingDate, r.IssuedNo, TaxDirection.Sales, 1m, r.TotalAccounting,
            Party("customer", r.CustomerId, r.CustomerName, r.Customer, r.Lines.Select(l => l.TaxDefault)),
            r.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.AmountAccounting))),
        PurchaseCreditMemoReversed r => Lines(
            TaxDocumentKinds.PurchaseCreditMemoReversal, r.No, r.PostingDate, r.VendorCreditMemoNo, TaxDirection.Purchase, 1m, r.TotalAccounting,
            Party("vendor", r.VendorId, r.VendorName, r.Vendor, r.Lines.Select(l => l.TaxDefault)),
            r.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.AmountAccounting))),

        // A bank entry posted to accounts with VAT (spec bank-web BW75-BW78): a purchase without a party or a vendor's
        // number; its tax lines are in the purchase sense already, and its reversal counts them negative on its own date.
        BankEntryPostedToAccount p => Lines(
            TaxDocumentKinds.BankPosting, p.PostingNo, p.PostingDate, p.VendorDocumentNo, TaxDirection.Purchase, 1m, BankPostingTotal(p.TaxLines),
            BankPostingParty(p.VendorId, p.Vendor, p.VendorVatTreatment), p.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.TaxAccounting))),
        BankEntryPostingReversed r => Lines(
            TaxDocumentKinds.BankPostingReversal, r.PostingNo, r.PostingDate, r.VendorDocumentNo, TaxDirection.Purchase, -1m, BankPostingTotal(r.TaxLines),
            BankPostingParty(r.VendorId, r.Vendor, r.VendorVatTreatment), r.TaxLines.Select(t => (t.Category, t.Treatment, t.Rate, t.TaxDate, t.BaseAccounting, t.TaxAccounting))),
        _ => [],
    };

    /// <summary>
    /// A bank posting's party: the vendor it named, as at posting (spec bank-web BW79), so an EU vendor's reverse-charged
    /// card purchase counts where an EU purchase invoice does; null without a vendor (or with a customer).
    /// </summary>
    private static TaxReturnParty? BankPostingParty(Guid? vendorId, PartySnapshot? vendor, PartyVatTreatment? treatment) =>
        vendorId is { } id && vendor is not null
            ? new TaxReturnParty("vendor", id.ToString("D"), vendor.Name, vendor.RegistrationNumber, vendor.VatNumber, treatment)
            : null;

    /// <summary>A bank posting's total as a document's: its bases and the VAT the amounts included (normal treatment); reverse charge adds nothing.</summary>
    private static decimal BankPostingTotal(IReadOnlyList<PostedBankEntryTaxLine> taxLines) =>
        taxLines.Sum(t => t.BaseAccounting + (t.Treatment == TaxTreatment.Normal ? t.TaxAccounting : 0m));

    /// <summary>
    /// The tax one event booked on tax accounts (spec slice-4/vat-settlement): per posted tax line, the ledger amount
    /// (debit positive) on each account it posted to: a sales line's tax account (credit; debit on a credit memo), a
    /// purchase line's deductible account (debit) and its self-assessed account (credit), credit memos the other way
    /// round; each with the number of taxed document lines behind the tax line and whether the document is in a foreign
    /// currency. Amounts that posted nothing are left out; none for any other event.
    /// </summary>
    /// <param name="event">The event.</param>
    public static IReadOnlyList<TaxBookedAmount> Booked(Event @event)
    {
        var booked = new List<TaxBookedAmount>();
        switch (@event)
        {
            case SalesInvoicePosted i:
                AddSales(booked, TaxDocumentKinds.SalesInvoice, i.No, i.ExchangeRate, i.Lines, i.TaxLines, -1m, creditMemo: false);
                break;
            case SalesCreditMemoPosted m:
                AddSales(booked, TaxDocumentKinds.SalesCreditMemo, m.No, m.ExchangeRate, m.Lines, m.TaxLines, 1m, creditMemo: true);
                break;
            case PurchaseInvoicePosted i:
                AddPurchase(booked, TaxDocumentKinds.PurchaseInvoice, i.No, i.ExchangeRate, i.Lines, i.TaxLines, 1m, creditMemo: false);
                break;
            case PurchaseCreditMemoPosted m:
                AddPurchase(booked, TaxDocumentKinds.PurchaseCreditMemo, m.No, m.ExchangeRate, m.Lines, m.TaxLines, -1m, creditMemo: true);
                break;
            case SalesCreditMemoReversed r:
                AddSales(booked, TaxDocumentKinds.SalesCreditMemoReversal, r.No, r.ExchangeRate, r.Lines, r.TaxLines, -1m, creditMemo: true);
                break;
            case PurchaseCreditMemoReversed r:
                AddPurchase(booked, TaxDocumentKinds.PurchaseCreditMemoReversal, r.No, r.ExchangeRate, r.Lines, r.TaxLines, 1m, creditMemo: true);
                break;
            case BankEntryPostedToAccount p:
                AddBankPosting(booked, TaxDocumentKinds.BankPosting, p.PostingNo, p.ExchangeRate, p.Lines, p.TaxLines, 1m);
                break;
            case BankEntryPostingReversed r:
                AddBankPosting(booked, TaxDocumentKinds.BankPostingReversal, r.PostingNo, r.ExchangeRate, r.Lines ?? [], r.TaxLines, -1m);
                break;
        }

        return booked;
    }

    // A credit memo's document lines keep the credited invoice's tax date while its tax lines carry the memo's own, so
    // its lines are matched to a tax line by category and rate only.
    private static void AddSales(List<TaxBookedAmount> booked, string kind, string no, decimal rate, IReadOnlyList<PostedSalesLine> lines, IReadOnlyList<PostedTaxLine> taxLines, decimal sign, bool creditMemo)
    {
        for (var k = 0; k < taxLines.Count; k++)
        {
            var t = taxLines[k];
            if (t.Account is null || t.AmountAccounting == 0m)
            {
                continue;
            }

            var count = lines.Count(l => l.TaxAmount != 0m && l.TaxCategory == t.Category && l.TaxRate == t.Rate && (creditMemo || l.TaxDate == t.TaxDate));
            booked.Add(new TaxBookedAmount(kind, no, t.TaxDate, k, t.Account, sign * t.AmountAccounting, Math.Max(1, count), rate != 1m));
        }
    }

    private static void AddPurchase(List<TaxBookedAmount> booked, string kind, string no, decimal rate, IReadOnlyList<PostedPurchaseLine> lines, IReadOnlyList<PostedPurchaseTaxLine> taxLines, decimal sign, bool creditMemo)
    {
        for (var k = 0; k < taxLines.Count; k++)
        {
            var t = taxLines[k];
            if (t.AmountAccounting == 0m)
            {
                continue;
            }

            var count = Math.Max(1, lines.Count(l => l.ChargedTax + l.SelfAssessedTax != 0m && l.TaxCategory == t.Category && l.TaxRate == t.Rate && (creditMemo || l.TaxDate == t.TaxDate)));
            if (t.DeductibleAccount is { } deductible)
            {
                booked.Add(new TaxBookedAmount(kind, no, t.TaxDate, k, deductible, sign * t.AmountAccounting, count, rate != 1m));
            }

            if (t.ReverseChargeAccount is { } selfAssessed)
            {
                booked.Add(new TaxBookedAmount(kind, no, t.TaxDate, k, selfAssessed, -sign * t.AmountAccounting, count, rate != 1m));
            }
        }
    }

    // A bank posting's deductible account is debited with its tax lines' tax and the self-assessed account credited
    // (spec bank-web BW75, BW77); its reversal the other way round.
    private static void AddBankPosting(List<TaxBookedAmount> booked, string kind, string no, decimal rate, IReadOnlyList<PostedBankEntryLine> lines, IReadOnlyList<PostedBankEntryTaxLine> taxLines, decimal sign)
    {
        for (var k = 0; k < taxLines.Count; k++)
        {
            var t = taxLines[k];
            if (t.TaxAccounting == 0m)
            {
                continue;
            }

            var count = Math.Max(1, lines.Count(l => l.Tax != 0m && l.TaxCategory == t.Category && l.TaxRate == t.Rate));
            if (t.DeductibleAccount is { } deductible)
            {
                booked.Add(new TaxBookedAmount(kind, no, t.TaxDate, k, deductible, sign * t.TaxAccounting, count, rate != 1m));
            }

            if (t.ReverseChargeAccount is { } selfAssessed)
            {
                booked.Add(new TaxBookedAmount(kind, no, t.TaxDate, k, selfAssessed, -sign * t.TaxAccounting, count, rate != 1m));
            }
        }
    }

    /// <summary>The document a posted document event is, or null for any other event.</summary>
    /// <param name="event">The event.</param>
    public static TaxDocumentRef? DocumentOf(Event @event) => @event switch
    {
        SalesInvoicePosted i => new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, i.No),
        SalesCreditMemoPosted m => new TaxDocumentRef(TaxDocumentKinds.SalesCreditMemo, m.No),
        PurchaseInvoicePosted i => new TaxDocumentRef(TaxDocumentKinds.PurchaseInvoice, i.No),
        PurchaseCreditMemoPosted m => new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, m.No),
        SalesCreditMemoReversed r => new TaxDocumentRef(TaxDocumentKinds.SalesCreditMemoReversal, r.No),
        PurchaseCreditMemoReversed r => new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemoReversal, r.No),
        BankEntryPostedToAccount p => new TaxDocumentRef(TaxDocumentKinds.BankPosting, p.PostingNo),
        BankEntryPostingReversed r => new TaxDocumentRef(TaxDocumentKinds.BankPostingReversal, r.PostingNo),
        _ => null,
    };

    private static TaxReturnParty Party(string kind, Guid id, string name, PartySnapshot? snapshot, IEnumerable<TaxCategoryDefault?> defaults) =>
        new(kind, id.ToString("D"), snapshot?.Name ?? name, snapshot?.RegistrationNumber, snapshot?.VatNumber, defaults.FirstOrDefault(d => d is not null)?.Treatment, snapshot?.NaturalPerson);

    private static TaxReturnLine[] Lines(
        string kind,
        string no,
        DateOnly documentDate,
        string? partyDocumentNo,
        TaxDirection direction,
        decimal sign,
        decimal totalAccounting,
        TaxReturnParty? party,
        IEnumerable<(string Category, TaxTreatment Treatment, decimal Rate, DateOnly TaxDate, decimal Base, decimal Tax)> taxLines)
    {
        // Posted documents carry positive amounts, credit memos too; a return counts a credit memo negative.
        var all = taxLines.ToArray();
        var net = sign * all.Sum(t => t.Base);
        var total = sign * totalAccounting;
        IReadOnlyList<DateOnly>? dates = all.Select(t => t.TaxDate).Distinct().Order().ToArray() is { Length: > 1 } several ? several : null;
        return
        [
            .. all.Select(t => new TaxReturnLine(
                kind, no, documentDate, partyDocumentNo, direction, t.TaxDate, t.Category, t.Treatment, t.Rate, sign * t.Base, sign * t.Tax, net, total, party, dates)),
        ];
    }
}

/// <summary>One document's contribution to a box: explain of the box (spec K2).</summary>
/// <param name="DocumentKind">One of <see cref="TaxDocumentKinds"/>.</param>
/// <param name="DocumentNo">Our document number.</param>
/// <param name="Amount">The document's signed contribution.</param>
public sealed record TaxReturnSource(
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentKind,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount);

/// <summary>The value of one box with its sources (empty for a formula box).</summary>
/// <param name="Code">The box code.</param>
/// <param name="Amount">The amount in the accounting currency.</param>
/// <param name="Sources">One per document, ordered by document kind then number (ordinal); they sum to <paramref name="Amount"/>.</param>
public sealed record TaxReturnBoxValue(
    [Label("en", "Box"), Label("et", "Lahter")] string Code,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount,
    [Label("en", "Documents"), Label("et", "Dokumendid")] IReadOnlyList<TaxReturnSource> Sources);

/// <summary>One row of an annex.</summary>
/// <param name="DocumentKind">One of <see cref="TaxDocumentKinds"/>.</param>
/// <param name="DocumentNo">Our document number.</param>
/// <param name="ListedNo">The number the annex lists: for sales the issued number, else ours (spec issued-numbers-and-annex-warnings IN20); the vendor's for purchases.</param>
/// <param name="DocumentDate">The document date the annex lists (the vendor's for purchases).</param>
/// <param name="PartyRegistrationNumber">The party's registration number.</param>
/// <param name="PartyName">The party's name.</param>
/// <param name="DocumentNet">The document's net amount excluding tax (signed).</param>
/// <param name="DocumentTotal">The document's total including the tax charged (signed).</param>
/// <param name="Rate">The rate of the row when the annex has one row per rate; null otherwise.</param>
/// <param name="Base">The base of the covered lines in the period (at the row's rate).</param>
/// <param name="Tax">The tax of the covered lines in the period (at the row's rate).</param>
/// <param name="Codes">The row's codes (e.g. the mixed-document code); empty for none.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxReturnAnnexRow(
    string DocumentKind,
    string DocumentNo,
    string ListedNo,
    DateOnly DocumentDate,
    [AgentVisible("master data of the company's customer or vendor")] [UnattributedPersonalData("a tax return's copy of a party, filed with the authority; listed, sealed in a later increment")] string? PartyRegistrationNumber,
    [AgentVisible("master data of the company's customer or vendor")] [UnattributedPersonalData("a tax return's copy of a party, filed with the authority; listed, sealed in a later increment")] string PartyName,
    decimal DocumentNet,
    decimal DocumentTotal,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal? Rate,
    decimal Base,
    decimal Tax,
    IReadOnlyList<string> Codes);

/// <summary>An annex's rows, ordered by party registration number, document date, document number (ordinal), then rate descending.</summary>
/// <param name="Code">The annex code.</param>
/// <param name="Rows">The rows of a per-document annex; empty for a per-party annex.</param>
/// <param name="PartyRows">The rows of a per-party annex, ordered by VAT number (ordinal, none first); null for a per-document annex.</param>
/// <param name="Omitted">
/// The documents the annex left out of <paramref name="Rows"/> although its rules cover them, each group with the rule
/// that left it out (spec annex-internal-pairs decision 6), in the order of the groups' first document (party
/// registration number, document date, number); null when the annex left nothing out.
/// </param>
public sealed record TaxReturnAnnex(
    string Code,
    IReadOnlyList<TaxReturnAnnexRow> Rows,
    IReadOnlyList<TaxReturnPartyRow>? PartyRows = null,
    IReadOnlyList<TaxReturnAnnexOmission>? Omitted = null);

/// <summary>Documents an annex left out together, and why (spec annex-internal-pairs decision 6).</summary>
/// <param name="Rule">Why: one of <see cref="TaxReturnOmissionRules"/>.</param>
/// <param name="Documents">The documents left out together; for <see cref="TaxReturnOmissionRules.InternalCorrection"/> the invoice, then the credit memo.</param>
/// <param name="Rows">
/// The rows the documents would have had, in the annex's row order, when the annex lists their partner; null when it
/// does not (then the omission keeps document references only, no party's name or number).
/// </param>
public sealed record TaxReturnAnnexOmission(
    string Rule,
    IReadOnlyList<TaxDocumentRef> Documents,
    IReadOnlyList<TaxReturnAnnexRow>? Rows);

/// <summary>The rules by which an annex leaves documents out (<see cref="TaxReturnAnnexOmission.Rule"/>).</summary>
public static class TaxReturnOmissionRules
{
    /// <summary>
    /// An invoice and the credit memo that credits it in full, both wholly in the period, the credit memo marked an
    /// internal correction (<c>sales.mark-internal-correction</c>, <c>purchase.mark-internal-correction</c>; spec
    /// annex-internal-pairs decision 2).
    /// </summary>
    public const string InternalCorrection = "internal-correction";
}

/// <summary>
/// An invoice and the credit memo that credits it in full, the credit memo marked an internal correction (spec
/// annex-internal-pairs decision 2): what an annex with <see cref="TaxReturnInternalPairs.Omit"/> leaves out when both
/// fall wholly in the return's period.
/// </summary>
/// <param name="Invoice">The invoice.</param>
/// <param name="CreditMemo">The credit memo.</param>
public sealed record TaxReturnInternalCorrection(TaxDocumentRef Invoice, TaxDocumentRef CreditMemo);

/// <summary>A computed return of one period: every box of the definition in its order, and every annex.</summary>
/// <param name="ReturnCode">The definition's code.</param>
/// <param name="Start">The period's first day.</param>
/// <param name="End">The period's last day.</param>
/// <param name="Boxes">One value per box of the definition, in the definition's order.</param>
/// <param name="Annexes">One per annex of the definition, in its order.</param>
public sealed record TaxReturn(
    string ReturnCode,
    DateOnly Start,
    DateOnly End,
    IReadOnlyList<TaxReturnBoxValue> Boxes,
    IReadOnlyList<TaxReturnAnnex> Annexes);

/// <summary>How one box changed between the last counting filing and an amendment.</summary>
/// <param name="Code">The box code.</param>
/// <param name="Before">The amount filed before.</param>
/// <param name="After">The amount now.</param>
/// <param name="Change">After minus before; never 0.</param>
public sealed record TaxReturnBoxChange(string Code, decimal Before, decimal After, decimal Change);

/// <summary>How one annex changed: rows now listed that were not, and rows no longer listed.</summary>
/// <param name="Code">The annex code.</param>
/// <param name="Added">Rows in the new return and not in the old one.</param>
/// <param name="Removed">Rows in the old return and not in the new one.</param>
/// <param name="PartyAdded">Per-party rows in the new return and not in the old one (a changed row: the new row); null for a per-document annex.</param>
/// <param name="PartyRemoved">Per-party rows in the old return and not in the new one (a changed row: the old row); null for a per-document annex.</param>
public sealed record TaxReturnAnnexChange(
    string Code,
    IReadOnlyList<TaxReturnAnnexRow> Added,
    IReadOnlyList<TaxReturnAnnexRow> Removed,
    IReadOnlyList<TaxReturnPartyRow>? PartyAdded = null,
    IReadOnlyList<TaxReturnPartyRow>? PartyRemoved = null);

/// <summary>The difference an amendment files: only boxes whose amount changed, only annexes whose rows changed; both empty means none.</summary>
/// <param name="Boxes">The changed boxes, in the definition's order.</param>
/// <param name="Annexes">The changed annexes, in the definition's order.</param>
public sealed record TaxReturnDifference(IReadOnlyList<TaxReturnBoxChange> Boxes, IReadOnlyList<TaxReturnAnnexChange> Annexes);

/// <summary>The company as a filed return names it (from its record at filing).</summary>
/// <param name="Name">The company name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="Country">The country code.</param>
/// <param name="Currency">The accounting currency.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxReturnFiler([Label("en", "Name"), Label("et", "Nimi")] string Name, string? RegistrationNumber, string Country, string Currency);

/// <summary>A file a format wrote: the exact bytes filed (UTF-8 text) and their hash.</summary>
/// <param name="FileName">The file name, e.g. <c>VAT-12345678-2026-11.xml</c>.</param>
/// <param name="MediaType">The media type, e.g. <c>application/xml</c>.</param>
/// <param name="Content">The text content.</param>
/// <param name="Hash"><c>sha256:</c> and the lowercase hex SHA-256 of the UTF-8 bytes of <paramref name="Content"/> (no BOM).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxReturnFile(
    [Label("en", "File name"), Label("et", "Faili nimi")] string FileName,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType,
    [Label("en", "Content"), Label("et", "Sisu")] string Content,
    [Label("en", "Hash"), Label("et", "Räsi")] string Hash)
{
    /// <summary>A file with its hash computed.</summary>
    /// <param name="fileName">The file name.</param>
    /// <param name="mediaType">The media type.</param>
    /// <param name="content">The text content.</param>
    public static TaxReturnFile Of(string fileName, string mediaType, string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new(fileName, mediaType, content, HashOf(content));
    }

    /// <summary><c>sha256:</c> and the lowercase hex SHA-256 of the UTF-8 bytes (no BOM) of <paramref name="content"/>.</summary>
    /// <param name="content">The text.</param>
    public static string HashOf(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }
}

/// <summary>Computes returns and differences. Pure.</summary>
public static class TaxReturnCalculator
{
    /// <summary>The last day of the period of <paramref name="definition"/> starting on <paramref name="periodStart"/>.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="periodStart">The period's first day.</param>
    public static DateOnly PeriodEnd(TaxReturnDefinition definition, DateOnly periodStart)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return periodStart.AddMonths(definition.PeriodMonths).AddDays(-1);
    }

    /// <summary>
    /// True when <paramref name="periodStart"/> is the first day of a period of the definition: the first of a month
    /// that is January or a multiple of the period length after it.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="periodStart">The candidate.</param>
    public static bool IsPeriodStart(TaxReturnDefinition definition, DateOnly periodStart)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return periodStart.Day == 1 && definition.PeriodMonths > 0 && (periodStart.Month - 1) % definition.PeriodMonths == 0;
    }

    /// <summary>The first day of the period of the definition that contains <paramref name="date"/>.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="date">A day.</param>
    public static DateOnly PeriodStartOf(TaxReturnDefinition definition, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var months = Math.Max(1, definition.PeriodMonths);
        return new DateOnly(date.Year, ((date.Month - 1) / months * months) + 1, 1);
    }

    /// <summary>
    /// The return of the period starting on <paramref name="periodStart"/> from <paramref name="lines"/>: only lines
    /// whose tax date is in the period count; all of a document's lines decide its mixed-document code.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="periodStart">The period's first day.</param>
    /// <param name="lines">Tax lines; any period.</param>
    /// <param name="partyTreatment">The treatment of a party whose lines recorded none (the party-treatment slot); null for unknown.</param>
    /// <param name="decimals">The accounting currency's precision, for formula boxes.</param>
    /// <param name="internalCorrections">
    /// The marked internal correction pairs among the documents (spec annex-internal-pairs); an annex with
    /// <see cref="TaxReturnInternalPairs.Omit"/> leaves out those of its direction that fall wholly in the period. Null for none.
    /// </param>
    public static TaxReturn Calculate(
        TaxReturnDefinition definition,
        DateOnly periodStart,
        IEnumerable<TaxReturnLine> lines,
        Func<TaxReturnParty, PartyVatTreatment?> partyTreatment,
        int decimals = 2,
        IReadOnlyCollection<TaxReturnInternalCorrection>? internalCorrections = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(partyTreatment);
        var end = PeriodEnd(definition, periodStart);
        var all = lines.ToArray();
        var inPeriod = all.Where(l => l.TaxDate >= periodStart && l.TaxDate <= end).ToArray();
        var treatmentOf = Treatments(partyTreatment);

        var amounts = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var boxes = new List<TaxReturnBoxValue>(definition.Boxes.Count);
        foreach (var box in definition.Boxes)
        {
            TaxReturnBoxValue value;
            if (box.Rules is { Count: > 0 } rules)
            {
                // A line counts once per box: the first rule of the box it matches decides the measure.
                var contributions = inPeriod
                    .Select(l => (Line: l, Rule: rules.FirstOrDefault(r => Matches(r, l, treatmentOf))))
                    .Where(x => x.Rule is not null)
                    .Select(x => (x.Line.DocumentKind, x.Line.DocumentNo, Amount: x.Rule!.Measure == TaxReturnMeasure.Base ? x.Line.Base : x.Line.Tax))
                    .ToArray();
                var sources = contributions
                    .GroupBy(c => (c.DocumentKind, c.DocumentNo))
                    .Select(g => new TaxReturnSource(g.Key.DocumentKind, g.Key.DocumentNo, g.Sum(c => c.Amount)))
                    .Where(source => source.Amount != 0m)
                    .OrderBy(source => source.DocumentKind, StringComparer.Ordinal)
                    .ThenBy(source => source.DocumentNo, StringComparer.Ordinal)
                    .ToArray();
                value = new TaxReturnBoxValue(box.Code, contributions.Sum(c => c.Amount), sources);
            }
            else if (box.Formula is { Count: > 0 } terms)
            {
                // Summed, then rounded once, half away from zero (spec K5), then clamped.
                var sum = decimal.Round(terms.Sum(t => amounts.GetValueOrDefault(t.Box) * t.Factor), decimals, MidpointRounding.AwayFromZero);
                var clamped = box.Clamp switch
                {
                    TaxReturnClamp.PositivePart => Math.Max(sum, 0m),
                    TaxReturnClamp.NegativePart => Math.Max(-sum, 0m),
                    _ => sum,
                };
                value = new TaxReturnBoxValue(box.Code, clamped, []);
            }
            else
            {
                value = new TaxReturnBoxValue(box.Code, 0m, []);
            }

            amounts[box.Code] = value.Amount;
            boxes.Add(value);
        }

        var annexes = definition.Annexes
            .Select(a => a.Grouping == TaxReturnAnnexGrouping.PerParty
                ? PartyAnnex(a, inPeriod, treatmentOf)
                : Annex(a, all, inPeriod, periodStart, end, treatmentOf, Omissions(a, all, periodStart, end, internalCorrections)))
            .ToArray();
        return new TaxReturn(definition.Code, periodStart, end, boxes, annexes);
    }

    /// <summary>
    /// The <see cref="TaxReturnErrors.AnnexIdentifierMissing"/> warnings of the period (spec issued-numbers-and-annex-warnings
    /// decision 9): for each per-document annex whose <see cref="TaxReturnAnnexDefinition.MissingIdentifier"/> is
    /// <see cref="TaxReturnMissingIdentifier.Confirm"/> and that has a registration pattern, one warning per partner (the
    /// annex's grouping) whose covered documents in the period are left out for want of a registration number matching the
    /// pattern, whose net reaches the threshold and whose party is not a natural person. In the annexes' order, then by
    /// the partner's first document (document date, then number).
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="periodStart">The period's first day.</param>
    /// <param name="lines">Tax lines; any period.</param>
    /// <param name="partyTreatment">The treatment of a party whose lines recorded none; null for unknown.</param>
    /// <param name="decimals">The accounting currency's precision, for the amounts in the args.</param>
    /// <param name="internalCorrections">
    /// The marked internal correction pairs; an annex that leaves them out judges a partner by its other documents
    /// (spec annex-internal-pairs decision 7). Null for none.
    /// </param>
    public static IReadOnlyList<TypedError> AnnexWarnings(
        TaxReturnDefinition definition,
        DateOnly periodStart,
        IEnumerable<TaxReturnLine> lines,
        Func<TaxReturnParty, PartyVatTreatment?> partyTreatment,
        int decimals = 2,
        IReadOnlyCollection<TaxReturnInternalCorrection>? internalCorrections = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(partyTreatment);
        var end = PeriodEnd(definition, periodStart);
        var all = lines.ToArray();
        var inPeriod = all.Where(l => l.TaxDate >= periodStart && l.TaxDate <= end).ToArray();
        var treatmentOf = Treatments(partyTreatment);
        string Text(decimal amount) => amount.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

        var warnings = new List<TypedError>();
        foreach (var annex in definition.Annexes)
        {
            if (annex.MissingIdentifier != TaxReturnMissingIdentifier.Confirm
                || annex.Grouping != TaxReturnAnnexGrouping.PerDocument
                || annex.RegistrationPattern is not { } p)
            {
                continue;
            }

            var pattern = new Regex(p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            var omitted = Omissions(annex, all, periodStart, end, internalCorrections).Documents;
            var partners = inPeriod
                .Where(l => l.Direction == annex.Direction && l.Party is not null && annex.Rules.Any(r => Matches(r, l, treatmentOf)))
                .Where(l => !omitted.Contains(new TaxDocumentRef(l.DocumentKind, l.DocumentNo)))
                .GroupBy(l => (l.DocumentKind, l.DocumentNo))
                .Select(g => (Document: g.First(), Registration: Registration(annex, g.First())))
                .Where(d => !(d.Registration is { } number && pattern.IsMatch(number)) && d.Document.Party!.NaturalPerson != true)
                .GroupBy(d => PartnerKey(d.Document, d.Registration), d => d.Document, StringComparer.Ordinal)
                .Select(g => (Key: g.Key, Documents: g.OrderBy(d => d.DocumentDate).ThenBy(d => d.DocumentNo, StringComparer.Ordinal).ToArray()))
                .Where(g => g.Documents.Sum(d => d.DocumentNet) >= annex.Threshold)
                .OrderBy(g => g.Documents[0].DocumentDate)
                .ThenBy(g => g.Documents[0].DocumentNo, StringComparer.Ordinal);
            foreach (var (partnerKey, documents) in partners)
            {
                // The party of the partner's latest document, by kind and id, never by name (spec command-warnings section
                // 7): a stored warning outlives an erasure. Its record's number is added where the record can be read.
                var party = documents[^1].Party!;
                var amount = documents.Sum(d => d.DocumentNet);
                var numbers = string.Join(", ", documents.Select(d => d.DocumentNo));
                // The partner's own key, derived from the annex's grouping, so one confirmation names one partner
                // whatever its first document is (review of #409, m2) and never carries a registration number (decision 9).
                var key = annex.Code + ":" + ConfirmKey(partnerKey, documents);
                warnings.Add(AnnexWarning(annex.Code, party.Kind, party.Id, null, Text(amount), Text(annex.Threshold), numbers, key));
            }
        }

        return warnings;
    }

    /// <summary>
    /// A <see cref="TaxReturnErrors.AnnexIdentifierMissing"/> warning naming its party by kind, id and (when known) its
    /// record's number, never by name (spec docs/specs/command-warnings.md section 7).
    /// </summary>
    /// <param name="annex">The annex code.</param>
    /// <param name="partyKind">The party's kind (<c>customer</c> or <c>vendor</c>).</param>
    /// <param name="partyId">The party's id.</param>
    /// <param name="partyNumber">The party record's number, or null.</param>
    /// <param name="amount">The documents' net, as invariant text.</param>
    /// <param name="threshold">The annex's threshold, as invariant text.</param>
    /// <param name="documents">The document numbers, comma and space separated.</param>
    /// <param name="confirmKey">The partner's key.</param>
    public static TypedError AnnexWarning(
        string annex, string partyKind, string partyId, string? partyNumber, string amount, string threshold, string documents, string confirmKey) =>
        new(
            TaxReturnErrors.AnnexIdentifierMissing,
            $"A party{(partyNumber is null ? "" : $" ({partyNumber})")} reaches the {annex} threshold with {amount}, but has no registration number the annex can list, so its documents {documents} are left out.",
            "annexes",
            "annex-identifier",
            args: ErrorArgs.Of(
                ("annex", annex),
                ("partyKind", partyKind),
                ("partyId", partyId),
                ("partyNumber", partyNumber),
                ("amount", amount),
                ("threshold", threshold),
                ("documents", documents),
                ("confirmKey", confirmKey)));

    /// <summary>The treatment of a line's party: as its lines recorded it, else from the slot (asked once per party).</summary>
    private static Func<TaxReturnLine, PartyVatTreatment?> Treatments(Func<TaxReturnParty, PartyVatTreatment?> partyTreatment)
    {
        var treatments = new Dictionary<TaxReturnParty, PartyVatTreatment?>();
        return line =>
        {
            if (line.Party is not { } party)
            {
                return null;
            }

            if (party.PostedTreatment is { } posted)
            {
                return posted;
            }

            if (!treatments.TryGetValue(party, out var resolved))
            {
                resolved = partyTreatment(party);
                treatments[party] = resolved;
            }

            return resolved;
        };
    }

    /// <summary>What changed from <paramref name="before"/> to <paramref name="after"/> (spec K23).</summary>
    /// <param name="before">The return last filed.</param>
    /// <param name="after">The return now.</param>
    public static TaxReturnDifference Difference(TaxReturn before, TaxReturn after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var earlier = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var box in before.Boxes)
        {
            earlier.TryAdd(box.Code, box.Amount);
        }

        var later = after.Boxes.Select(b => b.Code).ToHashSet(StringComparer.Ordinal);
        var boxes = after.Boxes
            .Select(b => new TaxReturnBoxChange(b.Code, earlier.GetValueOrDefault(b.Code), b.Amount, b.Amount - earlier.GetValueOrDefault(b.Code)))
            .Concat(before.Boxes.Where(b => !later.Contains(b.Code)).Select(b => new TaxReturnBoxChange(b.Code, b.Amount, 0m, -b.Amount)))
            .Where(c => c.Change != 0m)
            .ToArray();

        var annexes = new List<TaxReturnAnnexChange>();
        foreach (var code in after.Annexes.Select(a => a.Code).Concat(before.Annexes.Select(a => a.Code)).Distinct(StringComparer.Ordinal))
        {
            var earlierAnnex = before.Annexes.FirstOrDefault(a => a.Code == code);
            var laterAnnex = after.Annexes.FirstOrDefault(a => a.Code == code);
            if (earlierAnnex?.PartyRows is not null || laterAnnex?.PartyRows is not null)
            {
                // Per-party rows compare by VAT number and amounts only: a changed row is the old one removed and the new one added.
                var oldParties = earlierAnnex?.PartyRows ?? [];
                var newParties = laterAnnex?.PartyRows ?? [];
                var partyAdded = ExceptParties(newParties, oldParties);
                var partyRemoved = ExceptParties(oldParties, newParties);
                if (partyAdded.Length > 0 || partyRemoved.Length > 0)
                {
                    annexes.Add(new TaxReturnAnnexChange(code, [], [], partyAdded, partyRemoved));
                }

                continue;
            }

            var old = earlierAnnex?.Rows ?? [];
            var now = laterAnnex?.Rows ?? [];
            var added = Except(now, old);
            var removed = Except(old, now);
            if (added.Length > 0 || removed.Length > 0)
            {
                annexes.Add(new TaxReturnAnnexChange(code, added, removed));
            }
        }

        return new TaxReturnDifference(boxes, annexes);
    }

    /// <summary>
    /// True when the difference needs an amended return: a box or an annex row changed. The annex is part of the return
    /// (KMS §27(1²)), so late documents that net to nothing in the boxes but add or remove annex rows are filed too
    /// (spec K25a, K53a, open question 13; #194 item 84, 82a). Only when neither changes is no amendment needed (K25).
    /// </summary>
    /// <param name="difference">The difference.</param>
    public static bool NeedsAmendment(TaxReturnDifference difference)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return difference.Boxes.Count > 0 || difference.Annexes.Count > 0;
    }

    /// <summary>The rows of <paramref name="rows"/> that <paramref name="other"/> does not have (as a multiset, compared by value).</summary>
    private static TaxReturnAnnexRow[] Except(IReadOnlyList<TaxReturnAnnexRow> rows, IReadOnlyList<TaxReturnAnnexRow> other)
    {
        var left = other.ToList();
        var result = new List<TaxReturnAnnexRow>();
        foreach (var row in rows)
        {
            var match = left.FindIndex(o => SameRow(o, row));
            if (match < 0)
            {
                result.Add(row);
            }
            else
            {
                left.RemoveAt(match);
            }
        }

        return [.. result];
    }

    /// <summary>
    /// True when the definition selects <paramref name="line"/>: a rule of a box, of an annex or of a per-party annex
    /// column matches it (spec vat-returns-web: a late document raises an amendment only where it is selected).
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="line">A tax line.</param>
    /// <param name="partyTreatment">The treatment of a party whose lines recorded none; null for unknown.</param>
    public static bool Selects(TaxReturnDefinition definition, TaxReturnLine line, Func<TaxReturnParty, PartyVatTreatment?> partyTreatment)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(partyTreatment);
        PartyVatTreatment? TreatmentOf(TaxReturnLine l) => l.Party is not { } party ? null : party.PostedTreatment ?? partyTreatment(party);
        return definition.Boxes.Any(b => b.Rules?.Any(r => Matches(r, line, TreatmentOf)) == true)
            || definition.Annexes.Any(a => a.Direction == line.Direction
                && (a.Rules.Any(r => Matches(r, line, TreatmentOf)) || (a.Columns ?? []).Any(c => c.Rules.Any(r => Matches(r, line, TreatmentOf)))));
    }

    /// <summary>
    /// True when the definition selects <paramref name="line"/> at any rate: as <see cref="Selects"/> with a rule's rate
    /// taken as the line's own (the late-lines index keeps no rate; spec vat-returns-history decision 16).
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="line">A tax line.</param>
    /// <param name="partyTreatment">The treatment of a party whose lines recorded none; null for unknown.</param>
    internal static bool SelectsAtAnyRate(TaxReturnDefinition definition, TaxReturnLine line, Func<TaxReturnParty, PartyVatTreatment?> partyTreatment)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(partyTreatment);
        PartyVatTreatment? TreatmentOf(TaxReturnLine l) => l.Party is not { } party ? null : party.PostedTreatment ?? partyTreatment(party);
        bool Any(TaxReturnLineRule r) => Matches(r, line with { Rate = r.Rate ?? line.Rate }, TreatmentOf);
        return definition.Boxes.Any(b => b.Rules?.Any(Any) == true)
            || definition.Annexes.Any(a => a.Direction == line.Direction
                && (a.Rules.Any(Any) || (a.Columns ?? []).Any(c => c.Rules.Any(Any))));
    }

    /// <summary>
    /// True when the return declares something: a box that is not 0 or an annex row (spec vat-returns-web: a period of a
    /// definition without nil returns that declares nothing needs no return).
    /// </summary>
    /// <param name="taxReturn">The return.</param>
    public static bool Declares(TaxReturn taxReturn)
    {
        ArgumentNullException.ThrowIfNull(taxReturn);
        return taxReturn.Boxes.Any(b => b.Amount != 0m) || taxReturn.Annexes.Any(a => a.Rows.Count > 0 || a.PartyRows is { Count: > 0 });
    }

    /// <summary>The VAT number as a per-party annex groups it: without white space, upper case; null when empty.</summary>
    /// <param name="vatNumber">The VAT number as posted.</param>
    public static string? NormalizeVatNumber(string? vatNumber)
    {
        if (vatNumber is null)
        {
            return null;
        }

        var text = new string([.. vatNumber.Where(c => !char.IsWhiteSpace(c))]).ToUpperInvariant();
        return text.Length == 0 ? null : text;
    }

    /// <summary>The per-party rows of <paramref name="rows"/> that <paramref name="other"/> does not have, compared by VAT number and amounts.</summary>
    private static TaxReturnPartyRow[] ExceptParties(IReadOnlyList<TaxReturnPartyRow> rows, IReadOnlyList<TaxReturnPartyRow> other)
    {
        var left = other.ToList();
        var result = new List<TaxReturnPartyRow>();
        foreach (var row in rows)
        {
            var match = left.FindIndex(o => SameParty(o, row));
            if (match < 0)
            {
                result.Add(row);
            }
            else
            {
                left.RemoveAt(match);
            }
        }

        return [.. result];
    }

    private static bool SameParty(TaxReturnPartyRow a, TaxReturnPartyRow b) =>
        string.Equals(a.VatNumber, b.VatNumber, StringComparison.Ordinal)
        && a.Amounts.Select(x => (x.Column, x.Amount)).SequenceEqual(b.Amounts.Select(x => (x.Column, x.Amount)));

    /// <summary>
    /// A per-party annex (spec vat-returns-web, VD): one row per normalized party VAT number (null for parties without
    /// one), an amount per column from the lines its rules match (each line counted once per column), with the
    /// documents behind it; named after the row's latest document; rows whose amounts are all 0 left out; ordered by
    /// VAT number (ordinal, none first). The annex's threshold and registration pattern do not apply.
    /// </summary>
    private static TaxReturnAnnex PartyAnnex(TaxReturnAnnexDefinition annex, IReadOnlyList<TaxReturnLine> inPeriod, Func<TaxReturnLine, PartyVatTreatment?> treatment)
    {
        var columns = annex.Columns ?? [];
        var contributions = new List<(string? VatNumber, TaxReturnLine Line, string Column, decimal Amount)>();
        foreach (var line in inPeriod.Where(l => l.Direction == annex.Direction))
        {
            foreach (var column in columns)
            {
                if (column.Rules.FirstOrDefault(r => Matches(r, line, treatment)) is { } rule)
                {
                    contributions.Add((NormalizeVatNumber(line.Party?.VatNumber), line, column.Code, rule.Measure == TaxReturnMeasure.Base ? line.Base : line.Tax));
                }
            }
        }

        var rows = new List<TaxReturnPartyRow>();
        foreach (var party in contributions.GroupBy(c => c.VatNumber, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var amounts = columns.Select(column =>
            {
                var own = party.Where(c => c.Column == column.Code).ToArray();
                var sources = own
                    .GroupBy(c => (c.Line.DocumentKind, c.Line.DocumentNo))
                    .Select(g => new TaxReturnSource(g.Key.DocumentKind, g.Key.DocumentNo, g.Sum(c => c.Amount)))
                    .Where(source => source.Amount != 0m)
                    .OrderBy(source => source.DocumentKind, StringComparer.Ordinal)
                    .ThenBy(source => source.DocumentNo, StringComparer.Ordinal)
                    .ToArray();
                return new TaxReturnPartyAmount(column.Code, own.Sum(c => c.Amount), sources);
            }).ToArray();
            if (amounts.All(a => a.Amount == 0m))
            {
                continue;
            }

            var latest = party
                .Select(c => c.Line)
                .OrderByDescending(l => l.DocumentDate)
                .ThenByDescending(l => l.DocumentNo, StringComparer.Ordinal)
                .First();
            rows.Add(new TaxReturnPartyRow(party.Key, latest.Party?.Name ?? string.Empty, amounts));
        }

        return new TaxReturnAnnex(annex.Code, [], rows);
    }

    /// <summary>
    /// True when the per-document annex covers <paramref name="line"/>: the annex's direction, one of its rules, and a
    /// party whose registration number, in the annex's form (<see cref="TaxReturnAnnexDefinition.RegistrationForm"/>),
    /// matches its pattern (a natural person or a party without a number is never
    /// listed).
    /// </summary>
    /// <param name="annex">The annex.</param>
    /// <param name="line">The tax line.</param>
    /// <param name="partyTreatment">The treatment of a party whose lines recorded none; null for unknown.</param>
    public static bool Covers(TaxReturnAnnexDefinition annex, TaxReturnLine line, Func<TaxReturnParty, PartyVatTreatment?> partyTreatment)
    {
        ArgumentNullException.ThrowIfNull(annex);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(partyTreatment);
        var treatment = Treatments(partyTreatment);
        return line.Direction == annex.Direction
            && line.Party is { NaturalPerson: not true } party
            && annex.Rules.Any(r => Matches(r, line, treatment))
            && (annex.RegistrationPattern is not { } p
                || (Registration(annex, line) is { } number && Regex.IsMatch(number, p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))));
    }

    private static bool SameRow(TaxReturnAnnexRow a, TaxReturnAnnexRow b) =>
        a with { Codes = [] } == b with { Codes = [] } && a.Codes.SequenceEqual(b.Codes, StringComparer.Ordinal);

    private static bool Matches(TaxReturnLineRule rule, TaxReturnLine line, Func<TaxReturnLine, PartyVatTreatment?> treatment)
    {
        if (rule.Direction != line.Direction
            || (rule.Treatments is { } treatments && !treatments.Contains(line.Treatment))
            || (rule.Categories is { } categories && !categories.Contains(line.Category, StringComparer.Ordinal))
            || (rule.Rate is { } rate && rate != line.Rate))
        {
            return false;
        }

        if (rule.PartyTreatments is { } only && !(treatment(line) is { } party && only.Contains(party)))
        {
            return false;
        }

        return rule.ExceptPartyTreatments is not { } except || !(treatment(line) is { } excluded && except.Contains(excluded));
    }

    /// <summary>
    /// The key a confirmation names for a partner grouped under <paramref name="partnerKey"/>: for a registration number
    /// group <c>r:{kind}:{id}</c> of the lowest party id (ordinal) among its documents' parties, whatever the document
    /// order; otherwise the party key itself (<c>p:{kind}:{id}</c>). Never the registration number nor anything derived
    /// from it (spec decision 9).
    /// </summary>
    private static string ConfirmKey(string partnerKey, IReadOnlyList<TaxReturnLine> documents)
    {
        if (!partnerKey.StartsWith("r:", StringComparison.Ordinal))
        {
            return partnerKey;
        }

        var party = documents
            .Select(d => d.Party!)
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ThenBy(p => p.Kind, StringComparer.Ordinal)
            .First();
        return "r:" + party.Kind + ":" + party.Id;
    }

    /// <summary>A partner of an annex: its registration number in the annex's form, or the party itself when it has none.</summary>
    /// <param name="line">The partner's document.</param>
    /// <param name="registration">The document's registration number as the annex reads it (<see cref="Registration"/>).</param>
    private static string PartnerKey(TaxReturnLine line, string? registration) => registration is { Length: > 0 }
        ? "r:" + registration
        : "p:" + line.Party?.Kind + ":" + line.Party?.Id;

    /// <summary>
    /// The registration number of a line's party as the annex reads it (spec registration-normalisation decision 4): as
    /// posted, or its compact form when the annex declares <see cref="TaxReturnRegistrationForm.Compact"/>. The posted
    /// snapshot itself never changes (decision 5).
    /// </summary>
    private static string? Registration(TaxReturnAnnexDefinition annex, TaxReturnLine line) => annex.RegistrationForm == TaxReturnRegistrationForm.Compact
        ? RegistrationNumbers.Compact(line.Party?.RegistrationNumber)
        : line.Party?.RegistrationNumber;

    /// <summary>
    /// The pairs a per-document annex with <see cref="TaxReturnInternalPairs.Omit"/> leaves out (spec annex-internal-pairs
    /// decision 6): the marked pairs of its direction whose two documents have every tax line in the period, and the
    /// documents of those pairs. Nothing for any other annex.
    /// </summary>
    private static (IReadOnlyList<TaxReturnInternalCorrection> Pairs, HashSet<TaxDocumentRef> Documents) Omissions(
        TaxReturnAnnexDefinition annex,
        IReadOnlyList<TaxReturnLine> all,
        DateOnly start,
        DateOnly end,
        IReadOnlyCollection<TaxReturnInternalCorrection>? internalCorrections)
    {
        if (annex.InternalPairs != TaxReturnInternalPairs.Omit
            || annex.Grouping != TaxReturnAnnexGrouping.PerDocument
            || internalCorrections is not { Count: > 0 })
        {
            return ([], []);
        }

        var invoiceKind = annex.Direction == TaxDirection.Sales ? TaxDocumentKinds.SalesInvoice : TaxDocumentKinds.PurchaseInvoice;
        var creditMemoKind = annex.Direction == TaxDirection.Sales ? TaxDocumentKinds.SalesCreditMemo : TaxDocumentKinds.PurchaseCreditMemo;
        var byDocument = all.ToLookup(l => new TaxDocumentRef(l.DocumentKind, l.DocumentNo));
        bool InPeriod(DateOnly date) => date >= start && date <= end;

        // Every tax line in the period: the lines this return read, and the dates of the lines it did not read.
        bool Wholly(TaxDocumentRef document) =>
            byDocument[document].ToArray() is { Length: > 0 } own
            && own.All(l => l.Direction == annex.Direction && InPeriod(l.TaxDate) && (l.DocumentTaxDates ?? []).All(InPeriod));

        var pairs = internalCorrections
            .Where(p => p.Invoice.Kind == invoiceKind && p.CreditMemo.Kind == creditMemoKind)
            .Distinct()
            .Where(p => Wholly(p.Invoice) && Wholly(p.CreditMemo))
            .ToArray();
        return (pairs, [.. pairs.SelectMany(p => new[] { p.Invoice, p.CreditMemo })]);
    }

    private static TaxReturnAnnex Annex(
        TaxReturnAnnexDefinition annex,
        IReadOnlyList<TaxReturnLine> all,
        IReadOnlyList<TaxReturnLine> inPeriod,
        DateOnly start,
        DateOnly end,
        Func<TaxReturnLine, PartyVatTreatment?> treatment,
        (IReadOnlyList<TaxReturnInternalCorrection> Pairs, HashSet<TaxDocumentRef> Documents) omissions)
    {
        bool Covered(TaxReturnLine line) => line.Direction == annex.Direction && annex.Rules.Any(r => Matches(r, line, treatment));
        var pattern = annex.RegistrationPattern is { } p ? new Regex(p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) : null;

        var candidates = inPeriod
            .Where(Covered)
            .Where(l => l.Party is not null) // an annex lists the documents of parties; a bank posting has none (spec bank-web open question 5)
            .GroupBy(l => new TaxDocumentRef(l.DocumentKind, l.DocumentNo))
            .Select(g => (Document: g.Key, Covered: g.ToArray(), First: g.First(), Registration: Registration(annex, g.First())))
            .ToArray();
        bool Matching((TaxDocumentRef Document, TaxReturnLine[] Covered, TaxReturnLine First, string? Registration) d) =>
            pattern is null || (d.Registration is { } number && pattern.IsMatch(number));

        // The omitted pairs leave before the annex groups partners, applies the threshold and judges an identifier.
        var documents = candidates.Where(d => !omissions.Documents.Contains(d.Document)).Where(Matching).ToArray();
        var listedPartners = documents
            .GroupBy(d => PartnerKey(d.First, d.Registration), StringComparer.Ordinal)
            .Where(g => g.Sum(d => d.First.DocumentNet) >= annex.Threshold)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

        IEnumerable<TaxReturnAnnexRow> RowsOf((TaxDocumentRef Document, TaxReturnLine[] Covered, TaxReturnLine First, string? Registration) document)
        {
            // Mixed: lines the annex does not cover, covered lines at two or more rates, or lines in another period
            // (which this return does not read, so only the line's DocumentTaxDates tell).
            var own = all.Where(l => l.DocumentKind == document.Document.Kind && l.DocumentNo == document.Document.No).ToArray();
            var mixed = own.Any(l => !Covered(l))
                || own.Where(Covered).Select(l => l.Rate).Distinct().Count() > 1
                || document.First.DocumentTaxDates?.Any(d => d < start || d > end) == true;
            IReadOnlyList<string> codes = mixed && annex.MixedDocumentCode is { } code ? [code] : [];
            var first = document.First;
            TaxReturnAnnexRow Row(decimal? rate, IEnumerable<TaxReturnLine> covered) => new(
                first.DocumentKind,
                first.DocumentNo,
                first.PartyDocumentNo ?? first.DocumentNo,
                first.DocumentDate,
                document.Registration,
                first.Party?.Name ?? string.Empty,
                first.DocumentNet,
                first.DocumentTotal,
                rate,
                covered.Sum(l => l.Base),
                covered.Sum(l => l.Tax),
                codes);
            return annex.RowPerRate
                ? document.Covered.GroupBy(l => l.Rate).Select(g => Row(g.Key, g))
                : [Row(null, document.Covered)];
        }

        static IEnumerable<TaxReturnAnnexRow> Ordered(IEnumerable<TaxReturnAnnexRow> rows) => rows
            .OrderBy(r => r.PartyRegistrationNumber, StringComparer.Ordinal)
            .ThenBy(r => r.DocumentDate)
            .ThenBy(r => r.DocumentNo, StringComparer.Ordinal)
            .ThenByDescending(r => r.Rate);

        var rows = documents.Where(d => listedPartners.Contains(PartnerKey(d.First, d.Registration))).SelectMany(RowsOf);

        // What was left out: the rows the pair would have had when its partner is listed after the omission; otherwise
        // document references only, never a party's name or number (decision 8).
        var omitted = new List<(TaxReturnLine First, string? Registration, TaxReturnAnnexOmission Omission)>();
        foreach (var pair in omissions.Pairs)
        {
            var pairDocuments = new[] { pair.Invoice, pair.CreditMemo }
                .Select(r => candidates.FirstOrDefault(c => c.Document == r))
                .Where(c => c.Document is not null)
                .ToArray();
            if (pairDocuments.Length == 0)
            {
                continue; // the annex covers neither document
            }

            var listed = pairDocuments.Where(d => Matching(d) && listedPartners.Contains(PartnerKey(d.First, d.Registration))).ToArray();
            IReadOnlyList<TaxReturnAnnexRow>? pairRows = listed.Length == 0 ? null : [.. listed.SelectMany(d => Ordered(RowsOf(d)))];
            omitted.Add((pairDocuments[0].First, pairDocuments[0].Registration, new TaxReturnAnnexOmission(TaxReturnOmissionRules.InternalCorrection, [pair.Invoice, pair.CreditMemo], pairRows)));
        }

        return new TaxReturnAnnex(
            annex.Code,
            [.. Ordered(rows)],
            Omitted: omitted.Count == 0
                ? null
                :
                [
                    .. omitted
                        .OrderBy(o => o.Registration, StringComparer.Ordinal)
                        .ThenBy(o => o.First.DocumentDate)
                        .ThenBy(o => o.First.DocumentNo, StringComparer.Ordinal)
                        .Select(o => o.Omission),
                ]);
    }
}
