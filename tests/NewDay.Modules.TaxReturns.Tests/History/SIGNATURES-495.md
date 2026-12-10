# Public signatures the #495 tests compile against

Spec: `docs/specs/vat-returns-history.md`. Every member below is a stub added by the test author: the bodies throw
`NotImplementedException` (constants, slot declarations and the `KmdReturn.Kmd5From`/`Kmd6From` dates are real
values). The implementer fills them in and registers them; the names, shapes and contract names are what the tests use.

## Core (`src/NewDay.Modules.TaxReturns/TaxReturnHistory.cs`)

```csharp
public static class TaxReturnVersions
{
    // Decision 1: the version with the greatest ValidFrom on or before periodStart; ties: the later in slot order; null before the first.
    public static TaxReturnDefinition? For(IReadOnlyList<TaxReturnDefinition> definitions, string code, DateOnly periodStart);
    // One entry per return code, versions oldest first, FirstPeriod = the oldest ValidFrom.
    public static IReadOnlyList<TaxReturnVersionSet> Returns(IReadOnlyList<TaxReturnDefinition> definitions);
    // Decision 2 (VH8): what makes a set of versions non-conforming; empty when it conforms.
    public static IReadOnlyList<TaxReturnVersionProblem> Problems(IReadOnlyList<TaxReturnDefinition> definitions);
}
public sealed record TaxReturnVersionSet(string Code, DateOnly FirstPeriod, IReadOnlyList<TaxReturnDefinition> Versions);
public sealed record TaxReturnVersionProblem(string Code, string Text);

public static class TaxReturnStarts
{
    // Decision 13/14: last vat.first-period-set, else the legacy slot, else the return's first period; never earlier than it.
    public static DateOnly Effective(IReadContext reads, CompanyId company, string returnCode);
}

public sealed record TaxReturnLegacyFirstPeriodRequest(CompanyId Company, string Country, string ReturnCode);
public static partial class TaxReturnSlots
{
    public static readonly ProviderSlot<TaxReturnLegacyFirstPeriodRequest, DateOnly?> LegacyFirstPeriod; // "tax-returns.legacy-first-period", chained, default null
}

public static class TaxFirstPeriodSources { public const string Person = "person"; public const string CompanyCreated = "company-created"; }
public static class TaxReturnStartSources { public const string Recorded = "recorded"; public const string Legacy = "legacy"; public const string Definition = "definition"; }

[ContractName("vat.set-first-period")] // en "Set first VAT period", et "Määra esimene deklareerimisperiood"; scope vat.file; person only
public sealed record SetTaxFirstPeriod(Guid CommandId, string ReturnCode, DateOnly FirstPeriod) : Command(CommandId);

[ContractName("vat.first-period-set")] // stream tax-return-start/{company:D}:{returnCode}
public sealed record TaxFirstPeriodSet(string ReturnCode, DateOnly FirstPeriod, DateOnly? Previous, string Source) : Event;

public sealed record TaxReturnStartChange(DateOnly FirstPeriod, DateOnly? Previous, string Source);
// Record read "tax-return-start" (TaxReturnReadNames.Start), id = return code.
public sealed record TaxReturnStartView(string Id, string ReturnCode, DateOnly FirstPeriod, string Source, IReadOnlyList<TaxReturnStartChange> Changes);

public sealed record TaxFirstPeriodChange(string ReturnCode, DateOnly Current, string CurrentSource, DateOnly Proposed, IReadOnlyList<DateOnly> Hidden, IReadOnlyList<DateOnly> Due);
public sealed partial class TaxReturnReader
{
    // Decision 17 / VH79: the command's guards except the person check (throws TaxReturnReadException); writes nothing.
    public Task<TaxFirstPeriodChange> FirstPeriodChangeAsync(string returnCode, DateOnly firstPeriod, CancellationToken cancellationToken = default);
}
public static partial class TaxReturnReadNames { public const string Start = "tax-return-start"; }

public static class TaxLateLineKinds { public const string Sale = "sale"; public const string ReverseCharge = "reverse-charge"; public const string Purchase = "purchase"; }
public sealed record TaxLateLine(string Kind, string DocumentKind, string DocumentNo, TaxReturnParty? Party, DateOnly TaxDate, DateOnly PostingDate,
    string Category, TaxTreatment Treatment, decimal Base, decimal Tax, TaxDocumentRef? Reverses = null);
public sealed record TaxLateLinesRow(IReadOnlyList<TaxLateLine> Lines); // state of tax-returns.late-lines/{company:D}:{yyyy-MM} (posting month)

public static partial class TaxReturnStreams
{
    public const string StartCategory = "tax-return-start";
    public const string LateLinesCategory = "tax-returns.late-lines";
    public static StreamId Start(CompanyId company, string returnCode);
    public static StreamId LateLines(CompanyId company, DateOnly month);
}

public static partial class TaxReturnErrors
{
    public const string BeforeFirstPeriod = "vat.before-first-period";        // warning, field "lines"; args returnCode, documentNo, taxDate, firstPeriod[, reverses]
    public const string FirstPeriodHidesPeriods = "vat.first-period-hides-periods"; // warning, field "firstPeriod"; args returnCode, periods
}
```

Existing record changed: `TaxReturnLine` gains a last optional parameter `DateOnly? PostingDate = null` (decision 16).

Made `partial` (declaration only): `TaxReturnStreams`, `TaxReturnErrors`, `TaxReturnSlots`, `TaxReturnReader`,
`TaxReturnReadNames`, `KmdReturn`, `EstonianVatReturnErrors`.

## Estonia (`src/NewDay.Localization.EE/EstonianVatReturnHistory.cs`)

```csharp
public static partial class KmdReturn
{
    public static readonly DateOnly Kmd5From = new(2025, 1, 1);
    public static readonly DateOnly Kmd6From = new(2025, 7, 1);
    public static TaxReturnDefinition Kmd4Definition { get; }                 // 26 rows, ValidFrom 2024-01-01, format kmd4
    public static TaxReturnDefinition Kmd5Definition { get; }                 // 27 rows, ValidFrom 2025-01-01, format kmd5
    public static IReadOnlyList<TaxReturnDefinition> Definitions { get; }     // [KMD4, KMD5, Definition (KMD6)]
    // Existing: ValidFrom becomes 2024-01-01 (VH13); Definition stays KMD6 from Kmd6From.
}
public sealed class Kmd4Format : ITaxReturnFormat { public const string FormatCode = "kmd4"; public const string Version = "KMD4";
    public static IReadOnlyList<(string Box, string Element)> BodyElements { get; } public string Code { get; } public TaxReturnFormatResult Write(TaxReturnFormatInput input); }
public sealed class Kmd5Format : ITaxReturnFormat { public const string FormatCode = "kmd5"; public const string Version = "KMD5";
    public static IReadOnlyList<(string Box, string Element)> BodyElements { get; } public string Code { get; } public TaxReturnFormatResult Write(TaxReturnFormatInput input); }
public static partial class EstonianVatReturnErrors
{
    public const string KmdRateNotInVersion = "localization.ee.kmd-rate-not-in-version"; // field "annexes", rule "inf-tax-rate"; args rate, documentNo, version
}
```

`VdReturn.ValidFrom` becomes 2024-01-01 (decision 9). The tests expect `Kmd6Format.BodyElements` to exist with the same
shape (it is read in VH14).
