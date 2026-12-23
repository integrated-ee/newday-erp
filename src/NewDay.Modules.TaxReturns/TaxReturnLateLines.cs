using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// The posting-month index <see cref="TaxReturnStreams.LateLinesCategory"/> (spec vat-returns-history decisions 16, 18
/// and 19) and the <see cref="TaxReturnErrors.BeforeFirstPeriod"/> warnings read from it. The index holds facts only:
/// every tax line whose tax-date month is earlier than its document's posting month, and the opposite-sign row of a
/// reversal of such a document, keyed by the posting month. Whether a row is before a return's first period is decided
/// when it is read. Pure.
/// </summary>
internal static class TaxLateLines
{
    /// <summary>The events the index folds: the posted documents with tax lines and the reversals of standalone credit memos.</summary>
    public static IReadOnlyCollection<Type> EventTypes { get; } =
    [
        typeof(SalesInvoicePosted),
        typeof(SalesCreditMemoPosted),
        typeof(PurchaseInvoicePosted),
        typeof(PurchaseCreditMemoPosted),
        typeof(BankEntryPostedToAccount),
        typeof(SalesCreditMemoReversed),
        typeof(PurchaseCreditMemoReversed),
    ];

    /// <summary>
    /// The row of an event: its company's posting month when a line of it is dated in an earlier month, or (for a
    /// reversal, whose original's tax date only the fold sees) whenever it has tax lines; null otherwise.
    /// </summary>
    public static string? Key(StreamId stream, Event e)
    {
        if (TaxReturnLines.PostingDateOf(e) is not { } posted || TaxReturnStreams.CompanyOfKey(stream.Key) is not { } company)
        {
            return null;
        }

        var lines = TaxReturnLines.From(stream, e);
        var reversal = e is SalesCreditMemoReversed or PurchaseCreditMemoReversed;
        return lines.Count > 0 && (reversal || lines.Any(l => Month(l.TaxDate) < Month(posted)))
            ? TaxReturnStreams.MonthKey(company, posted)
            : null;
    }

    /// <summary>Adds the event's late lines to its posting month's row; a row that would stay empty stays as it was.</summary>
    public static TaxLateLinesRow? Apply(TaxLateLinesRow? row, SyncFoldInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (TaxReturnLines.PostingDateOf(input.Event) is not { } posted)
        {
            return row;
        }

        var lines = TaxReturnLines.From(input.Stream, input.Event);
        var reverses = input.Event switch
        {
            SalesCreditMemoReversed => (input.Before as SalesCreditMemoState)?.CreditMemo as Event,
            PurchaseCreditMemoReversed => (input.Before as PurchaseCreditMemoState)?.CreditMemo,
            _ => null,
        };

        var added = new List<TaxLateLine>();
        if (input.Event is SalesCreditMemoReversed or PurchaseCreditMemoReversed)
        {
            // The reversal's own lines carry its posting date; the original's tax date comes from the credit memo as posted.
            var original = reverses is null ? [] : TaxReturnLines.From(input.Stream, reverses);
            var document = reverses is null ? null : TaxReturnLines.DocumentOf(reverses);
            foreach (var line in lines)
            {
                var match = original.FirstOrDefault(o => o.Category == line.Category && o.Rate == line.Rate) ?? (original.Count > 0 ? original[0] : null);
                if (match is not null && document is not null && Month(match.TaxDate) < Month(posted))
                {
                    added.Add(Of(line, match.TaxDate, posted, document));
                }
            }
        }
        else
        {
            added.AddRange(lines.Where(l => Month(l.TaxDate) < Month(posted)).Select(l => Of(l, l.TaxDate, posted, null)));
        }

        return added.Count == 0 ? row : new TaxLateLinesRow([.. row?.Lines ?? [], .. added]);
    }

    private static TaxLateLine Of(TaxReturnLine line, DateOnly taxDate, DateOnly posted, TaxDocumentRef? reverses) => new(
        KindOf(line),
        line.DocumentKind,
        line.DocumentNo,
        line.Party,
        taxDate,
        posted,
        line.Category,
        line.Treatment,
        line.Base,
        line.Tax,
        reverses);

    private static string KindOf(TaxReturnLine line) => line.Direction == TaxDirection.Sales
        ? TaxLateLineKinds.Sale
        : line.Treatment == TaxTreatment.ReverseCharge ? TaxLateLineKinds.ReverseCharge : TaxLateLineKinds.Purchase;

    private static DateOnly Month(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>
    /// The <see cref="TaxReturnErrors.BeforeFirstPeriod"/> warnings of <paramref name="set"/> for documents posted in
    /// the months from <paramref name="from"/> to <paramref name="to"/> (decision 16): reads only those months' index
    /// rows; nets the rows per original document (decision 19); warns once per document whose rows the return's version
    /// of their tax date reports (at any rate), whose tax date is before the effective first period and whose rows do
    /// not net to zero. A reversal that nets against nothing names itself and, in <c>reverses</c>, the original.
    /// </summary>
    public static IReadOnlyList<TypedError> BeforeFirstPeriod(TaxReturnVersionSet set, CompanyId company, string country, DateOnly from, DateOnly to, IReadContext reads) =>
        [.. Keyed(set, company, country, from, to, reads).Select(w => w.Warning)];

    /// <summary>As <see cref="BeforeFirstPeriod"/>, each warning with the kind of the document it names (the close key, review ruling).</summary>
    public static IReadOnlyList<(string DocumentKind, TypedError Warning)> Keyed(TaxReturnVersionSet set, CompanyId company, string country, DateOnly from, DateOnly to, IReadContext reads)
    {
        var rows = new List<TaxLateLine>();
        DateOnly? first = null;
        for (var month = Month(from); month <= to; month = month.AddMonths(1))
        {
            var lines = reads.Get<TaxLateLinesRow>(TaxReturnStreams.LateLines(company, month))?.Lines ?? [];
            if (lines.Count == 0)
            {
                continue;
            }

            // A migrated history (review ruling): the posting month's own period is before the first period and has no
            // filing in New Day, so there is nothing filed here for the warning to protect.
            first ??= TaxReturnStarts.Effective(reads, company, set.Code);
            var period = TaxReturnVersions.PeriodOf(set, month)?.Start ?? month;
            if (period < first && TaxReturnFolds.Counting(reads.Get<TaxPeriodState>(TaxReturnStreams.Period(company, set.Code, period))) is null)
            {
                continue;
            }

            rows.AddRange(lines);
        }

        if (rows.Count == 0 || first is not { } effective)
        {
            return [];
        }

        var firstPeriod = effective;
        var treatment = TaxReturnHandlers.PartyTreatment(country, reads);
        var reported = rows
            .Where(l => l.TaxDate < firstPeriod && TaxReturnCalculator.SelectsAtAnyRate(TaxReturnVersions.PeriodOf(set, l.TaxDate)?.Version ?? TaxReturnVersions.At(set, l.TaxDate), AsLine(l), treatment))
            .GroupBy(l => l.Reverses ?? new TaxDocumentRef(l.DocumentKind, l.DocumentNo));
        var warnings = new List<(string, TypedError)>();
        foreach (var document in reported)
        {
            if (document.Sum(l => l.Base) == 0m && document.Sum(l => l.Tax) == 0m)
            {
                continue;
            }

            var originals = document.Where(l => l.Reverses is null).ToArray();
            var shown = originals.Length > 0 ? originals[0] : document.First();
            var taxDate = (originals.Length > 0 ? originals : document.ToArray()).Min(l => l.TaxDate);
            var args = new List<(string, string)>
            {
                ("returnCode", set.Code),
                ("documentNo", shown.DocumentNo),
                ("taxDate", ErrorArgs.Date(taxDate)),
                ("firstPeriod", ErrorArgs.Date(firstPeriod)),
            };
            if (originals.Length == 0)
            {
                args.Add(("reverses", document.Key.No));
            }

            warnings.Add((shown.DocumentKind, new TypedError(
                TaxReturnErrors.BeforeFirstPeriod,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Document {shown.DocumentNo} is dated {taxDate:yyyy-MM-dd}, before the first {set.Code} period filed in New Day ({firstPeriod:yyyy-MM-dd}); it is in no return here."),
                "lines",
                "reported-in-first-period",
                args: ErrorArgs.Of([.. args]))));
        }

        return warnings;
    }

    /// <summary>
    /// The <see cref="TaxReturnErrors.BeforeFirstPeriod"/> warnings of the period of <paramref name="definition"/> from
    /// <paramref name="periodStart"/>: what its preview shows and what filing or amending it carries (review ruling).
    /// </summary>
    public static IReadOnlyList<TypedError> ForPeriod(CompanyState company, TaxReturnDefinition definition, DateOnly periodStart, IReadContext reads)
    {
        var set = TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(reads.Context.Company, company.Country)))
            .FirstOrDefault(r => string.Equals(r.Code, definition.Code, StringComparison.Ordinal));
        return set is null ? [] : BeforeFirstPeriod(set, reads.Context.Company, company.Country, periodStart, TaxReturnCalculator.PeriodEnd(definition, periodStart), reads);
    }

    /// <summary>An index row as a tax line, for the selection rules (its rate is not kept: <see cref="TaxReturnCalculator.SelectsAtAnyRate"/>).</summary>
    private static TaxReturnLine AsLine(TaxLateLine l) => new(
        l.DocumentKind,
        l.DocumentNo,
        l.TaxDate,
        null,
        l.Kind == TaxLateLineKinds.Sale ? TaxDirection.Sales : TaxDirection.Purchase,
        l.TaxDate,
        l.Category,
        l.Treatment,
        0m,
        l.Base,
        l.Tax,
        l.Base,
        l.Base + l.Tax,
        l.Party,
        PostingDate: l.PostingDate);
}
