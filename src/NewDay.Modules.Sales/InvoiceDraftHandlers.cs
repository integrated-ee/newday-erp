using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Sales invoice drafts (docs/specs/sales-invoice-drafts.md, #350): saving and discarding a draft, the draft check that
/// <c>sales.post-invoice</c> runs when it names one, and the projection of the draft stream. A draft stores what was
/// typed; tax, exchange rate, due date and number are decided at posting (decision 1). Pure, like every handler.
/// </summary>
internal static partial class InvoiceHandlers
{
    /// <summary>The draft statuses as the record, the errors and the actions spell them.</summary>
    internal static class DraftStatus
    {
        internal const string Draft = "draft";
        internal const string Posted = "posted";
        internal const string Discarded = "discarded";

        internal static string Of(SalesInvoiceDraftStatus status) => status switch
        {
            SalesInvoiceDraftStatus.Posted => Posted,
            SalesInvoiceDraftStatus.Discarded => Discarded,
            _ => Draft,
        };
    }

    /// <summary>
    /// Saves a draft (decision 5): without a draft id a new one whose id is the command's own, with it the whole new content
    /// of that open draft (custom field values excepted: a key left out keeps its value, decision 9). In this order: the
    /// company; the draft check, alone; then together the customer, each line's given quantity and price, and the currency
    /// (decision 7). Nothing else is checked until posting. A save whose content equals the stored one emits nothing
    /// (decision 14).
    /// </summary>
    public static Decision SaveDraft(SaveSalesInvoiceDraft c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        SalesInvoiceDraftSaved? stored = null;
        if (c.DraftId is { } changed)
        {
            // DR13: a stale or closed draft is reported alone, also when the content is wrong too.
            var (draft, refusal) = OpenDraft(company, changed, c.DraftVersion, reads);
            if (refusal is not null)
            {
                return Decision.Refuse(refusal);
            }

            stored = draft!.Content;
        }

        var errors = new List<TypedError>();
        var customer = reads.Get<CustomerState>(SalesStreams.Customer(company, c.CustomerId));
        if (customer is null)
        {
            errors.Add(SalesRules.CustomerNotFound(c.CustomerId, "customerId"));
        }

        var given = c.Lines ?? [];
        for (var i = 0; i < given.Count; i++)
        {
            CheckDraftLine(given[i], i, errors);
        }

        // Null means "decided at posting" (decision 17): the net is then rounded in the base currency, which needs no rate.
        var code = TextOrNull(c.Currency);
        var currency = DraftCurrency(company, code, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        SalesInvoiceDraftLine[] lines = [.. given.Select(l => l! with
        {
            Description = TextOrNull(l.Description),
            ProductGroup = TextOrNull(l.ProductGroup),
            TaxCategory = TextOrNull(l.TaxCategory),
            ShipmentNo = TextOrNull(l.ShipmentNo),
        })];
        decimal net;
        try
        {
            net = DraftNet(lines, currency!.Value.Decimals);
        }
        catch (OverflowException)
        {
            return Decision.Refuse(new TypedError(SalesErrors.InvoiceAmountTooLarge, "The draft's amounts are too large to add up.", "lines", "amount-in-range"));
        }

        var draftId = c.DraftId ?? c.CommandId;
        var saved = new SalesInvoiceDraftSaved(
            draftId,
            c.CustomerId,
            customer!.Name,
            c.On ?? throw new InvalidOperationException("sales.save-invoice-draft runs with the kernel's clock date."),
            lines,
            c.PostingDate,
            c.DocumentDate,
            c.SupplyDate,
            c.DueDate,
            code,
            TextOrNull(c.Reference),
            c.QuoteId,

            // As the kernel checked them against the partial slot: a key given as null clears the stored value.
            CustomFields.Apply(stored?.Custom, c.Custom),
            TextOrNull(c.IssuedNo),
            net,
            currency.Value.Code);
        return stored is not null && SameContent(stored, saved)
            ? Decision.None
            : Decision.Emit(SalesStreams.InvoiceDraft(company, draftId), saved);
    }

    /// <summary>Discards an open draft for good (decision 10): the company, the draft check, one event.</summary>
    public static Decision DiscardDraft(DiscardSalesInvoiceDraft c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var (_, refusal) = OpenDraft(company, c.DraftId, c.DraftVersion, reads);
        return refusal is not null
            ? Decision.Refuse(refusal)
            : Decision.Emit(SalesStreams.InvoiceDraft(company, c.DraftId), new SalesInvoiceDraftDiscarded(c.DraftId));
    }

    /// <summary>The draft's state after an event; a closed draft keeps its last content.</summary>
    public static SalesInvoiceDraftState? ApplyDraft(SalesInvoiceDraftState? state, Event e) => e switch
    {
        SalesInvoiceDraftSaved saved => new SalesInvoiceDraftState(saved, SalesInvoiceDraftStatus.Draft, null),
        SalesInvoiceDraftDiscarded when state is not null => state with { Status = SalesInvoiceDraftStatus.Discarded },
        SalesInvoiceDraftPosted posted when state is not null => state with { Status = SalesInvoiceDraftStatus.Posted, InvoiceNo = posted.InvoiceNo },
        _ => state,
    };

    /// <summary>
    /// The draft check, first failure only: the draft exists in the company, it is open, a version is given and it is the
    /// stream's current one (spec "Draft check", decision 6). The read is in the step's read set
    /// (<see cref="IReadContext.GetWithVersion{TState}"/>), so a draft that changes before the commit makes the command
    /// decide again (K7): of two postings of one draft only one commits.
    /// </summary>
    private static (SalesInvoiceDraftState? Draft, TypedError? Refusal) OpenDraft(CompanyId company, Guid draftId, long? version, IReadContext reads)
    {
        var (draft, current) = reads.GetWithVersion<SalesInvoiceDraftState>(SalesStreams.InvoiceDraft(company, draftId));
        if (draft is null)
        {
            return (null, new TypedError(SalesErrors.InvoiceDraftNotFound, $"The company has no invoice draft {draftId:D}.", "draftId", "draft-exists"));
        }

        if (draft.Status != SalesInvoiceDraftStatus.Draft)
        {
            return (null, new TypedError(
                SalesErrors.InvoiceDraftClosed,
                draft.InvoiceNo is { } invoiceNo ? $"The draft is closed: it was posted as {invoiceNo}." : "The draft is closed.",
                "draftId",
                "draft-open",
                new SuggestedCommand(SalesRules.Name<SaveSalesInvoiceDraft>(), "Save a new draft if you need one."),
                ErrorArgs.Of(("status", DraftStatus.Of(draft.Status)), ("invoiceNo", draft.InvoiceNo))));
        }

        if (version is null)
        {
            return (null, new TypedError(SalesErrors.InvoiceDraftVersionRequired, "Name the version of the draft you worked on (draftVersion).", "draftVersion", "draft-version-given"));
        }

        if (version != current)
        {
            var at = current.ToString(CultureInfo.InvariantCulture);
            return (null, new TypedError(
                SalesErrors.InvoiceDraftVersionConflict,
                $"The draft is at version {at}; reload it and try again.",
                "draftVersion",
                "draft-version-current",
                args: ErrorArgs.Of(("version", at))));
        }

        return (draft, null);
    }

    /// <summary>A draft line's given values, with the posting's limits (decision 7); what is missing is not an error.</summary>
    private static void CheckDraftLine(SalesInvoiceDraftLine? line, int index, List<TypedError> errors)
    {
        var at = string.Create(CultureInfo.InvariantCulture, $"lines[{index}]");
        if (line is null)
        {
            errors.Add(new TypedError(InvoiceLineCodes.LineRequired, "A line is missing.", at, "line-required"));
            return;
        }

        if (line.Quantity is { } quantity)
        {
            CheckQuantity(quantity, at, InvoiceLineCodes, errors);
        }

        if (line.UnitPrice is { } unitPrice)
        {
            CheckUnitPrice(unitPrice, at, InvoiceLineCodes, errors);
        }
    }

    /// <summary>
    /// The currency the net is rounded in: the given one, which must exist (no exchange rate is needed), or the company's
    /// base currency when none is given; null after adding the refusal.
    /// </summary>
    private static Currency? DraftCurrency(CompanyId company, string? code, IReadContext reads, List<TypedError> errors)
    {
        var accounting = AccountingCurrency(company, reads);
        if (code is null)
        {
            return accounting;
        }

        var currency = CurrencyCode().IsMatch(code) ? DocumentCurrency(company, code, accounting, reads) : null;
        if (currency is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.CurrencyNotFound,
                $"Currency '{code}' does not exist.",
                "currency",
                "currency-exists",
                new SuggestedCommand(SalesRules.Name<CreateCurrency>(), $"Create currency {code} first."),
                ErrorArgs.Of(("currency", code))));
        }

        return currency;
    }

    /// <summary>
    /// The sum, over the lines with both a quantity and a unit price, of quantity × price rounded half away from zero to
    /// the currency's decimals, line by line: the invoice's own rule, so a complete draft posted unchanged has this net.
    /// </summary>
    /// <exception cref="OverflowException">The sum does not fit a decimal.</exception>
    private static decimal DraftNet(IEnumerable<SalesInvoiceDraftLine> lines, int decimals) =>
        lines.Sum(l => l.Quantity is { } quantity && l.UnitPrice is { } unitPrice ? DraftAmount(quantity, unitPrice, decimals) : 0m);

    /// <summary>A draft line's amount: quantity × unit price, rounded as the invoice rounds it.</summary>
    internal static decimal DraftAmount(decimal quantity, decimal unitPrice, int decimals) =>
        decimal.Round(quantity * unitPrice, decimals, MidpointRounding.AwayFromZero);

    /// <summary>True when the two saves store the same content: the saving date and the customer's name are not content (decision 14).</summary>
    private static bool SameContent(SalesInvoiceDraftSaved stored, SalesInvoiceDraftSaved next) =>
        stored.CustomerId == next.CustomerId
        && stored.PostingDate == next.PostingDate
        && stored.DocumentDate == next.DocumentDate
        && stored.SupplyDate == next.SupplyDate
        && stored.DueDate == next.DueDate
        && string.Equals(stored.Currency, next.Currency, StringComparison.Ordinal)
        && string.Equals(stored.Reference, next.Reference, StringComparison.Ordinal)
        && stored.QuoteId == next.QuoteId
        && Equals(stored.Custom, next.Custom)
        && string.Equals(stored.IssuedNo, next.IssuedNo, StringComparison.Ordinal)
        && stored.Net == next.Net
        && string.Equals(stored.NetCurrency, next.NetCurrency, StringComparison.Ordinal)
        && stored.Lines.Count == next.Lines.Count
        && stored.Lines.Zip(next.Lines).All(pair => SameLine(pair.First, pair.Second));

    /// <summary>Two draft lines are the same when every member is; amounts compare by value (3.00 is 3), no dimensions and an empty list alike.</summary>
    private static bool SameLine(SalesInvoiceDraftLine a, SalesInvoiceDraftLine b) =>
        string.Equals(a.Description, b.Description, StringComparison.Ordinal)
        && a.Quantity == b.Quantity
        && a.UnitPrice == b.UnitPrice
        && string.Equals(a.ProductGroup, b.ProductGroup, StringComparison.Ordinal)
        && string.Equals(a.TaxCategory, b.TaxCategory, StringComparison.Ordinal)
        && (a.Dimensions ?? []).SequenceEqual(b.Dimensions ?? [])
        && string.Equals(a.ShipmentNo, b.ShipmentNo, StringComparison.Ordinal)
        && a.ShipmentLineNo == b.ShipmentLineNo
        && a.SupplyDate == b.SupplyDate;

    /// <summary>A blank text is stored as none; any other as typed (spec "Save").</summary>
    private static string? TextOrNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    [GeneratedRegex("^[A-Z]{3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyCode();
}
