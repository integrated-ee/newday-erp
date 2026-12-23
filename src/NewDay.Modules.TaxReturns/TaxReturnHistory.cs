using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

// Spec docs/specs/vat-returns-history.md (#495, increment H1): definition versions, the per-company first period of each
// return and the posting-month index of late tax lines. Country-neutral.

/// <summary>
/// The definition versions of a return (spec vat-returns-history decisions 1 and 3): several definitions in the
/// definitions slot with one <see cref="TaxReturnDefinition.Code"/> are the versions of that return.
/// </summary>
public static class TaxReturnVersions
{
    /// <summary>
    /// The version of <paramref name="code"/> that applies to the period starting <paramref name="periodStart"/>: the one
    /// with the greatest <see cref="TaxReturnDefinition.ValidFrom"/> on or before it (on a tie, the later in the slot's
    /// order); null when no definition has the code or the period starts before the return's first period.
    /// </summary>
    /// <param name="definitions">The definitions slot's answer, in its order.</param>
    /// <param name="code">The return code.</param>
    /// <param name="periodStart">The period's first day.</param>
    public static TaxReturnDefinition? For(IReadOnlyList<TaxReturnDefinition> definitions, string code, DateOnly periodStart)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        TaxReturnDefinition? chosen = null;
        foreach (var definition in definitions)
        {
            if (string.Equals(definition.Code, code, StringComparison.Ordinal)
                && definition.ValidFrom <= periodStart
                && (chosen is null || definition.ValidFrom >= chosen.ValidFrom))
            {
                chosen = definition;
            }
        }

        return chosen;
    }

    /// <summary>Each return once, in the order of its first appearance in the slot, with its first period and its versions oldest first.</summary>
    /// <param name="definitions">The definitions slot's answer, in its order.</param>
    public static IReadOnlyList<TaxReturnVersionSet> Returns(IReadOnlyList<TaxReturnDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        return
        [
            .. definitions
                .Select(d => d.Code)
                .Distinct(StringComparer.Ordinal)
                .Select(code =>
                {
                    // Oldest first; a stable sort keeps the slot's order between versions with one first period.
                    TaxReturnDefinition[] versions = [.. definitions.Where(d => string.Equals(d.Code, code, StringComparison.Ordinal)).OrderBy(d => d.ValidFrom)];
                    return new TaxReturnVersionSet(code, versions[0].ValidFrom, versions);
                }),
        ];
    }

    /// <summary>The version of a period of <paramref name="set"/>, or its first version for a date before the return's first period.</summary>
    internal static TaxReturnDefinition At(TaxReturnVersionSet set, DateOnly date) => For(set.Versions, set.Code, date) ?? set.Versions[0];

    /// <summary>
    /// The periods of <paramref name="set"/>, oldest first and as far as the reader goes: the one answer to which periods a
    /// return has (spec standard-reports SRE10, vat-returns-history errata #908 and #991). They are counted from the return's
    /// first period, and the day after a period ends starts the next one, so every day from then on is in exactly one. A
    /// period has the length of the version in force on its first day when that version has a period starting then; otherwise
    /// the old length goes on: it is as long as the period that just ended. Either way it is read with the version in force on
    /// its first day, to its end. A version with no length (0 months) ends the return: the running period ends, and none begins
    /// while that version is in force. A period that ends on the calendar's last day (31 December 9999) is left out: its end
    /// is counted back from a day that does not exist.
    /// </summary>
    internal static IEnumerable<TaxReturnPeriod> Periods(TaxReturnVersionSet set)
    {
        var start = new DateOnly(set.FirstPeriod.Year, set.FirstPeriod.Month, 1);

        // The length of the period that just ended; 0 before the first one and while the return has ended.
        var length = 0;
        while (true)
        {
            var version = At(set, start);
            if (start >= set.FirstPeriod && TaxReturnCalculator.IsPeriodStart(version, start))
            {
                length = version.PeriodMonths;
            }
            else if (version.PeriodMonths <= 0)
            {
                length = 0;
            }

            // No period can follow: the calendar ends, or the last version has no length.
            var step = Math.Max(1, length);
            if (start > DateOnly.MaxValue.AddMonths(-step) || (version.PeriodMonths <= 0 && ReferenceEquals(version, set.Versions[^1])))
            {
                yield break;
            }

            if (length > 0)
            {
                var read = version.PeriodMonths == length ? version : version with { PeriodMonths = length };
                yield return new TaxReturnPeriod(start, TaxReturnCalculator.PeriodEnd(read, start), read);
            }

            start = start.AddMonths(step);
        }
    }

    /// <summary>
    /// The period of a company's return that contains <paramref name="date"/>: for a localization's rule that starts from a
    /// day, for example to ask <see cref="TaxReturnSlots.PeriodStatus"/>, which takes a period's first day. Never work it out
    /// from a version's length: an earlier period may still be running, or an old length going on (erratum #991). It
    /// also gives the periods before the company's own first period, so ask <see cref="TaxReturnStarts.Effective"/> too. Null
    /// when the return is not offered to the company, the day is before the return's first period, or the return has ended.
    /// </summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    /// <param name="returnCode">The return code.</param>
    /// <param name="date">The day.</param>
    public static TaxReturnPeriod? PeriodOf(IReadContext reads, CompanyId company, string returnCode, DateOnly date) =>
        TaxReturnStarts.Resolve(reads, company, returnCode).Set is { } set ? PeriodOf(set, date) : null;

    /// <summary>The period of <paramref name="set"/> that contains <paramref name="date"/>; null for a day before the return's first period or after it has ended.</summary>
    internal static TaxReturnPeriod? PeriodOf(TaxReturnVersionSet set, DateOnly date) =>
        Periods(set).FirstOrDefault(p => p.End >= date) is { } period && period.Start <= date ? period : null;

    /// <summary>
    /// Why no period of <paramref name="set"/> may be asked for by <paramref name="start"/>: it is not the first day of one
    /// (<see cref="TaxReturnErrors.PeriodStartInvalid"/>), or it is before the return's first period
    /// (<see cref="TaxReturnErrors.PeriodBeforeDefinition"/>). Null when a period starts then.
    /// </summary>
    internal static TypedError? StartProblem(TaxReturnVersionSet set, DateOnly start, string field)
    {
        var period = PeriodOf(set, start);
        if (period?.Start == start)
        {
            return null;
        }

        var version = At(set, start);
        if (version.PeriodMonths > 0 && !TaxReturnCalculator.IsPeriodStart(version, start) && (period is null || period.Version.PeriodMonths == version.PeriodMonths))
        {
            return new TypedError(
                TaxReturnErrors.PeriodStartInvalid,
                string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd} is not the first day of a {set.Code} period ({version.PeriodMonths} month(s) from 1 January)."),
                field,
                "period-start");
        }

        if (start < set.FirstPeriod)
        {
            return new TypedError(
                TaxReturnErrors.PeriodBeforeDefinition,
                string.Create(CultureInfo.InvariantCulture, $"The {set.Code} return applies to periods from {set.FirstPeriod:yyyy-MM-dd}."),
                field,
                "period-in-definition");
        }

        // The length of the day's period is not that of the version in force on the day, so the message names the period.
        return new TypedError(
            TaxReturnErrors.PeriodStartInvalid,
            period is null
                ? string.Create(CultureInfo.InvariantCulture, $"No {set.Code} period starts on {start:yyyy-MM-dd}.")
                : string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd} is not the first day of a {set.Code} period: it is in the one from {period.Start:yyyy-MM-dd} to {period.End:yyyy-MM-dd}."),
            field,
            "period-start");
    }

    /// <summary>
    /// The conformance problems of a set of definitions (decision 3): the versions of one code with different
    /// <see cref="TaxReturnDefinition.PeriodMonths"/>, a <see cref="TaxReturnDefinition.ValidFrom"/> that is not the
    /// first day of a period of that length, or two versions with the same <see cref="TaxReturnDefinition.ValidFrom"/>.
    /// Empty when the set conforms. Pure; never throws on a malformed set.
    /// </summary>
    /// <param name="definitions">The definitions slot's answer.</param>
    public static IReadOnlyList<TaxReturnVersionProblem> Problems(IReadOnlyList<TaxReturnDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var problems = new List<TaxReturnVersionProblem>();
        foreach (var set in Returns(definitions))
        {
            var lengths = set.Versions.Select(v => v.PeriodMonths).Distinct().Order().ToArray();
            if (lengths.Length > 1)
            {
                problems.Add(new TaxReturnVersionProblem(set.Code, string.Create(
                    CultureInfo.InvariantCulture,
                    $"The versions of {set.Code} have periods of different lengths ({string.Join(", ", lengths)} months); every version must have the same.")));
            }

            foreach (var version in set.Versions.Where(v => !TaxReturnCalculator.IsPeriodStart(v, v.ValidFrom)))
            {
                problems.Add(new TaxReturnVersionProblem(set.Code, string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {set.Code} version in format {version.Format} starts on {version.ValidFrom:yyyy-MM-dd}, which is not the first day of a {version.PeriodMonths}-month period.")));
            }

            foreach (var group in set.Versions.GroupBy(v => v.ValidFrom).Where(g => g.Count() > 1))
            {
                problems.Add(new TaxReturnVersionProblem(set.Code, string.Create(
                    CultureInfo.InvariantCulture,
                    $"{group.Count()} versions of {set.Code} start on the same first period {group.Key:yyyy-MM-dd}; each version needs its own.")));
            }
        }

        return problems;
    }
}

/// <summary>A period of a return with the version it is read with, the one in force on its first day.</summary>
/// <param name="Start">Its first day.</param>
/// <param name="End">Its last day.</param>
/// <param name="Version">
/// Its definition: that version, with this period's length as its <see cref="TaxReturnDefinition.PeriodMonths"/> (the version's
/// own length differs while an old length goes on, #991), so whatever reads the period with it gets the period's days.
/// </param>
public sealed record TaxReturnPeriod(DateOnly Start, DateOnly End, TaxReturnDefinition Version);

/// <summary>One return of the definitions slot: its code, first period and versions oldest first.</summary>
/// <param name="Code">The return code.</param>
/// <param name="FirstPeriod">The earliest <see cref="TaxReturnDefinition.ValidFrom"/> of its versions.</param>
/// <param name="Versions">Its versions, oldest first.</param>
public sealed record TaxReturnVersionSet(string Code, DateOnly FirstPeriod, IReadOnlyList<TaxReturnDefinition> Versions);

/// <summary>The first and the last day of a period.</summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
internal readonly record struct TaxPeriodDates(DateOnly Start, DateOnly End);

/// <summary>A conformance problem of a return's versions (decision 3).</summary>
/// <param name="Code">The return code.</param>
/// <param name="Text">What is wrong, in English.</param>
public sealed record TaxReturnVersionProblem(string Code, string Text);

/// <summary>
/// The effective first period of a return for a company (decisions 13 and 14): the last
/// <see cref="TaxFirstPeriodSet"/>; with none, the <see cref="TaxReturnSlots.LegacyFirstPeriod"/> answer; with none,
/// the return's first period; never earlier than the return's first period.
/// </summary>
public static class TaxReturnStarts
{
    /// <summary>The effective first period of <paramref name="returnCode"/> for <paramref name="company"/>.</summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    /// <param name="returnCode">The return code.</param>
    public static DateOnly Effective(IReadContext reads, CompanyId company, string returnCode) => Resolve(reads, company, returnCode).FirstPeriod;

    /// <summary>
    /// The effective first period of <paramref name="returnCode"/> for <paramref name="company"/>, where it comes from
    /// (<see cref="TaxReturnStartSources"/>), the return's versions (null when the company has no such return; then
    /// the first period is <see cref="DateOnly.MinValue"/>: nothing is before it) and the recorded changes.
    /// </summary>
    internal static (DateOnly FirstPeriod, string Source, TaxReturnVersionSet? Set, IReadOnlyList<TaxReturnStartChange> Changes) Resolve(IReadContext reads, CompanyId company, string returnCode)
    {
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(returnCode);

        // Only the country is used, so other changes to the company do not invalidate the read.
        var country = reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.Country);
        var set = country is null
            ? null
            : TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(company, country)))
                .FirstOrDefault(r => string.Equals(r.Code, returnCode, StringComparison.Ordinal));
        if (set is null)
        {
            return (DateOnly.MinValue, TaxReturnStartSources.Definition, null, []);
        }

        // The recorded changes come through a slot the tax returns module answers from its stream, so a localization's
        // rule that asks for the first period works in a kernel without that module: no change is recorded there.
        var changes = reads.Provide(TaxReturnSlots.FirstPeriodChanges, new TaxReturnStartRequest(company, returnCode));
        var (value, source) = changes.Count > 0
            ? (changes[^1].FirstPeriod, TaxReturnStartSources.Recorded)
            : reads.Provide(TaxReturnSlots.LegacyFirstPeriod, new TaxReturnLegacyFirstPeriodRequest(company, country!, returnCode)) is { } legacy
                ? (legacy, TaxReturnStartSources.Legacy)
                : (set.FirstPeriod, TaxReturnStartSources.Definition);
        return (value < set.FirstPeriod ? set.FirstPeriod : value, source, set, changes);
    }
}

/// <summary>The request of <see cref="TaxReturnSlots.FirstPeriodChanges"/>: a company's return.</summary>
/// <param name="Company">The company.</param>
/// <param name="ReturnCode">The return code.</param>
public sealed record TaxReturnStartRequest(CompanyId Company, string ReturnCode);

/// <summary>The request of <see cref="TaxReturnSlots.LegacyFirstPeriod"/>: a company that recorded no first period.</summary>
/// <param name="Company">The company.</param>
/// <param name="Country">The company's country.</param>
/// <param name="ReturnCode">The return code.</param>
public sealed record TaxReturnLegacyFirstPeriodRequest(CompanyId Company, string Country, string ReturnCode);

public static partial class TaxReturnSlots
{
    /// <summary>
    /// The first period a localization offered before a company could record one (decision 14): a date, or null when
    /// the localization states none. Asked only for a company with no <see cref="TaxFirstPeriodSet"/>.
    /// </summary>
    public static readonly ProviderSlot<TaxReturnLegacyFirstPeriodRequest, DateOnly?> LegacyFirstPeriod =
        ProviderSlot.Chained<TaxReturnLegacyFirstPeriodRequest, DateOnly?>("tax-returns.legacy-first-period", _ => null);

    /// <summary>
    /// The recorded first-period changes of a company's return, oldest first (decision 13): answered by the tax returns
    /// module from <see cref="TaxReturnStreams.Start"/>; none in a kernel without that module, so
    /// <see cref="TaxReturnStarts.Effective"/> falls back to the legacy answer or the return's first period.
    /// </summary>
    public static readonly ProviderSlot<TaxReturnStartRequest, IReadOnlyList<TaxReturnStartChange>> FirstPeriodChanges =
        ProviderSlot.Chained<TaxReturnStartRequest, IReadOnlyList<TaxReturnStartChange>>("tax-returns.first-period-changes", _ => []);
}

/// <summary>Where a <see cref="TaxFirstPeriodSet"/> came from.</summary>
public static class TaxFirstPeriodSources
{
    /// <summary>A person ran <c>vat.set-first-period</c>.</summary>
    public const string Person = "person";

    /// <summary>The company's <c>company.create</c> recorded it.</summary>
    public const string CompanyCreated = "company-created";

    /// <summary>The company's <c>company.set-country</c> recorded it for a return of the new country (spec parties P78).</summary>
    public const string CompanyCountryChanged = "company-country-changed";
}

/// <summary>Where the effective first period comes from (the record read <c>tax-return-start</c>).</summary>
public static class TaxReturnStartSources
{
    /// <summary>A <see cref="TaxFirstPeriodSet"/> of the company.</summary>
    public const string Recorded = "recorded";

    /// <summary>The <see cref="TaxReturnSlots.LegacyFirstPeriod"/> answer.</summary>
    public const string Legacy = "legacy";

    /// <summary>The return's first period.</summary>
    public const string Definition = "definition";
}

/// <summary>
/// Sets the first period of a return that New Day files for the company (spec vat-returns-history decisions 13 and 17).
/// Only a signed-in person sets it; setting the effective value again emits nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="FirstPeriod">The first day of the first period filed in New Day.</param>
[ContractName("vat.set-first-period")]
[Label("en", "Set first VAT period")]
[Label("et", "Määra esimene deklareerimisperiood")]
[RequiresSignedInPerson(TaxReturnErrors.PersonRequired, "file-by-person")]
public sealed record SetTaxFirstPeriod(
    Guid CommandId,
    [Label("en", "Return"), Label("et", "Deklaratsioon")] string ReturnCode,
    [Label("en", "First period"), Label("et", "Esimene periood")] DateOnly FirstPeriod) : Command(CommandId);

/// <summary>The first period of a return was set (decision 13), in <c>tax-return-start/{company}:{returnCode}</c>.</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="FirstPeriod">The new first period.</param>
/// <param name="Previous">The effective first period before; null when recorded by <c>company.create</c>.</param>
/// <param name="Source">One of <see cref="TaxFirstPeriodSources"/>.</param>
[ContractName("vat.first-period-set")]
[Label("en", "First VAT period set")]
[Label("et", "Esimene deklareerimisperiood määratud")]
public sealed record TaxFirstPeriodSet(string ReturnCode, DateOnly FirstPeriod, DateOnly? Previous, string Source) : Event;

/// <summary>One change of a return's first period, as the record read lists it.</summary>
/// <param name="FirstPeriod">The value set.</param>
/// <param name="Previous">The effective value before.</param>
/// <param name="Source">One of <see cref="TaxFirstPeriodSources"/>.</param>
public sealed record TaxReturnStartChange(
    [Label("en", "First period"), Label("et", "Esimene periood")] DateOnly FirstPeriod,
    [Label("en", "Previous"), Label("et", "Eelmine")] DateOnly? Previous,
    [Label("en", "Source"), Label("et", "Allikas")] string Source);

/// <summary>The record read <c>tax-return-start</c> (id the return code): the effective first period, its source and every change.</summary>
/// <param name="Id">The return code.</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="FirstPeriod">The effective first period.</param>
/// <param name="Source">One of <see cref="TaxReturnStartSources"/>.</param>
/// <param name="Changes">Every recorded change, oldest first.</param>
[Label("en", "First VAT period"), Label("et", "Esimene deklareerimisperiood")]
public sealed record TaxReturnStartView(
    [Label("en", "Id"), Label("et", "Id")] string Id,
    [Label("en", "Return"), Label("et", "Deklaratsioon")] string ReturnCode,
    [Label("en", "First period"), Label("et", "Esimene periood")] DateOnly FirstPeriod,
    [Label("en", "Source"), Label("et", "Allikas")] string Source,
    [Label("en", "Changes"), Label("et", "Muudatused")] IReadOnlyList<TaxReturnStartChange> Changes);

/// <summary>
/// What <c>vat.set-first-period</c> would change (decision 17, <see cref="TaxReturnReader.FirstPeriodChangeAsync"/>).
/// </summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="Current">The effective first period.</param>
/// <param name="CurrentSource">One of <see cref="TaxReturnStartSources"/>.</param>
/// <param name="Proposed">The proposed first period.</param>
/// <param name="Hidden">The periods that would stop being due or warned on close (no counting filing of their own), oldest first.</param>
/// <param name="Due">The periods that would become due by the period list's rules, oldest first.</param>
public sealed record TaxFirstPeriodChange(
    string ReturnCode,
    DateOnly Current,
    string CurrentSource,
    DateOnly Proposed,
    IReadOnlyList<DateOnly> Hidden,
    IReadOnlyList<DateOnly> Due);

public sealed partial class TaxReturnReader
{
    /// <summary>
    /// What setting <paramref name="firstPeriod"/> as the first period of <paramref name="returnCode"/> would change
    /// (decision 17, <c>GET /tax-returns/{returnCode}/first-period-change?firstPeriod=yyyy-MM-dd</c>). Writes nothing;
    /// refuses as the command does, except the person check, with <see cref="TaxReturnReadException"/>.
    /// </summary>
    /// <param name="returnCode">The return code.</param>
    /// <param name="firstPeriod">The proposed first period.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<TaxFirstPeriodChange> FirstPeriodChangeAsync(string returnCode, DateOnly firstPeriod, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(returnCode);
        await _view.LoadAsync(FinanceStreams.Company(_scope.Company), cancellationToken).ConfigureAwait(false);
        var (current, source, hidden, errors) = await ReadAsync(
            r =>
            {
                var (set, found) = TaxReturnStartHandlers.Guards(returnCode, firstPeriod, r);
                if (set is null)
                {
                    return (default, string.Empty, (IReadOnlyList<DateOnly>)[], found);
                }

                var effective = TaxReturnStarts.Resolve(r, r.Context.Company, returnCode);
                return (effective.FirstPeriod, effective.Source, TaxReturnStartHandlers.Hidden(set, r.Context.Company, effective.FirstPeriod, firstPeriod, r), found);
            },
            cancellationToken).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            throw new TaxReturnReadException(errors[0]);
        }

        IReadOnlyList<DateOnly> due = [];
        if (firstPeriod < current)
        {
            var proposed = await ListAsync(returnCode, firstPeriod, cancellationToken).ConfigureAwait(false);
            due =
            [
                .. proposed
                    .Where(p => string.Equals(p.ReturnCode, returnCode, StringComparison.Ordinal) && p.Start < current && p.Status == TaxPeriodStatus.Open)
                    .Select(p => p.Start)
                    .Order(),
            ];
        }

        return new TaxFirstPeriodChange(returnCode, current, source, firstPeriod, hidden, due);
    }
}

public static partial class TaxReturnReadNames
{
    /// <summary>The record read of a return's first period (id the return code).</summary>
    public const string Start = "tax-return-start";
}

/// <summary>The kind of a row of the posting-month index <c>tax-returns.late-lines</c> (decision 16).</summary>
public static class TaxLateLineKinds
{
    /// <summary>A sales line (invoice, credit memo or their reversal).</summary>
    public const string Sale = "sale";

    /// <summary>A reverse-charged purchase line.</summary>
    public const string ReverseCharge = "reverse-charge";

    /// <summary>Any other purchase line.</summary>
    public const string Purchase = "purchase";
}

/// <summary>
/// One row of the posting-month index (decisions 16 and 19): a tax line whose tax-date month is earlier than its
/// posting month, or the opposite-sign row of a reversal of such a document.
/// </summary>
/// <param name="Kind">One of <see cref="TaxLateLineKinds"/>.</param>
/// <param name="DocumentKind">The document's kind (<see cref="TaxDocumentKinds"/>); for a reversal row, the reversal's.</param>
/// <param name="DocumentNo">The document's number; for a reversal row, the reversal's.</param>
/// <param name="Party">The document's party, or null.</param>
/// <param name="TaxDate">The line's tax date; for a reversal row, the original document's.</param>
/// <param name="PostingDate">The posting date of the document (or of the reversal) the row is keyed by.</param>
/// <param name="Category">The tax category code.</param>
/// <param name="Treatment">The category's treatment.</param>
/// <param name="Base">The taxable amount (signed).</param>
/// <param name="Tax">The tax (signed).</param>
/// <param name="Reverses">For a reversal row, the original document; otherwise null.</param>
public sealed record TaxLateLine(
    string Kind,
    string DocumentKind,
    string DocumentNo,
    TaxReturnParty? Party,
    DateOnly TaxDate,
    DateOnly PostingDate,
    string Category,
    TaxTreatment Treatment,
    decimal Base,
    decimal Tax,
    TaxDocumentRef? Reverses = null);

/// <summary>The row of one company's posting month in <c>tax-returns.late-lines</c>.</summary>
/// <param name="Lines">The month's late lines, in commit order.</param>
public sealed record TaxLateLinesRow(IReadOnlyList<TaxLateLine> Lines);

public static partial class TaxReturnStreams
{
    /// <summary>The per-company first period of each return: <c>tax-return-start/{company}:{returnCode}</c> (decision 13).</summary>
    public const string StartCategory = "tax-return-start";

    /// <summary>The posting-month index of late tax lines: <c>tax-returns.late-lines/{company}:{yyyy-MM}</c> (decision 16).</summary>
    public const string LateLinesCategory = "tax-returns.late-lines";

    /// <summary>The stream of a return's first period for a company.</summary>
    /// <param name="company">The company.</param>
    /// <param name="returnCode">The return code.</param>
    public static StreamId Start(CompanyId company, string returnCode) =>
        StreamId.For(StartCategory, string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:{returnCode}"));

    /// <summary>The index row of a company's posting month.</summary>
    /// <param name="company">The company.</param>
    /// <param name="month">Any day of the posting month.</param>
    public static StreamId LateLines(CompanyId company, DateOnly month) => StreamId.For(LateLinesCategory, MonthKey(company, month));
}

public static partial class TaxReturnErrors
{
    /// <summary>
    /// Preview and close warning (decision 16): a document posted in the period's month is dated before the return's
    /// effective first period, so it is in no return here. Field <c>lines</c>; args <c>returnCode</c>, <c>documentNo</c>,
    /// <c>taxDate</c>, <c>firstPeriod</c> and, for a reversal, <c>reverses</c>.
    /// </summary>
    [Text("en", "Document {documentNo} is dated {taxDate:date}, before the first {returnCode} period filed in New Day ({firstPeriod:date}); it is in no return here.")]
    [Text("et", "Dokument {documentNo} on dateeritud {taxDate:date}, enne esimest New Day's esitatud {returnCode} perioodi ({firstPeriod:date}); see ei ole siin üheski deklaratsioonis.")]
    [NextStep("en", "Correct the return of that period where it was filed, or set an earlier first period. A reversal counts in its own period here; correct the earlier period elsewhere.")]
    [NextStep("et", "Paranda selle perioodi deklaratsiooni seal, kus see esitati, või määra varasem esimene periood. Tühistamine arvestatakse siin oma perioodis; paranda varasemat perioodi mujal.")]
    public const string BeforeFirstPeriod = "vat.before-first-period";

    /// <summary>
    /// Warning of <c>vat.set-first-period</c> (decision 13): moving the first period later hides periods without a
    /// filing. Field <c>firstPeriod</c>; args <c>returnCode</c>, <c>periods</c> (oldest first).
    /// </summary>
    [Text("en", "Periods {periods} of {returnCode} have no filing and will no longer be due here.")]
    [Text("et", "{returnCode} perioodidel {periods} pole esitamist ja need ei ole siin enam tähtajaga.")]
    [NextStep("en", "Make sure they were filed elsewhere.")]
    [NextStep("et", "Veendu, et need on mujal esitatud.")]
    public const string FirstPeriodHidesPeriods = "vat.first-period-hides-periods";
}
