# Public surface for #71 increment A (year-end close: closing entries in the kernel and reports)

The test author added these members so the tests compile (docs/specs/year-end-close.md, Model, increment A, and
errata YEE1–YEE10). Every member below is implemented: the kernel's in 9ffc437 ("feat: closing entries in the kernel"),
the reporting ones in b5b13b1 ("feat: closing entries in reports and key figures"). The members added after the code
review (YEE7–YEE10) are listed at the end.

## NewDay.Kernel.Abstractions

| File | Member | State |
| --- | --- | --- |
| `Posting.cs` | `JournalEntry(..., bool closing = false)` (last parameter); `bool Closing { get; }` | implemented (9ffc437) |
| `JournalReads.cs` | `enum ClosingEntries { Include, Exclude, Only }` | implemented (9ffc437) |
| `JournalReads.cs` | `JournalLineQuery(..., ClosingEntries ClosingEntries = ClosingEntries.Include)` (last) | implemented (9ffc437) |
| `JournalReads.cs` | `JournalLineRow(..., bool Closing = false)`; `PeriodBalance(..., bool Closing = false)` (rows of one key and month: `false` first) | implemented (9ffc437) |
| `Reads.cs` | `IReadContext.LedgerBalances(DateOnly from, DateOnly to, ClosingEntries closingEntries)` returning `LedgerBalanceRows` | implemented (9ffc437) |
| `LedgerBalances.cs` | `record LedgerBalanceRow(string Account, string? Global1..Global4, decimal Net)` | implemented (9ffc437) |
| `LedgerBalances.cs` | `class LedgerBalanceRows : IEquatable<LedgerBalanceRows>`: `Rows`, `Count`, `CanonicalText()`, `Sha256()`, `Equals`, `GetHashCode` | implemented (9ffc437) |
| `LedgerBalances.cs` | `class LedgerBalanceRead : RecordedRead` — `(CompanyId company, DateOnly from, DateOnly to, ClosingEntries mode, LedgerBalanceRows rows)`, stream `Periods.Calendar(company)`; `From`, `To`, `Mode`, `Rows`, `RowCount`, `Sha256` | implemented (9ffc437) |
| `Audit.cs` | `AuditReadKind.LedgerBalance` | implemented (9ffc437) |
| `Explain.cs` | `BalanceTarget(..., ClosingEntries ClosingEntries = ClosingEntries.Include)` (last); `ExplainedLine(..., bool Closing = false)`; `ExplainedEntry(..., bool Closing = false)` (last, YEE6) | implemented (9ffc437) |
| `Modules.cs` | `IModuleBuilder.ClosingEntries<TCommand>() where TCommand : Command` | implemented (9ffc437) |

Canonical rows (YEE2): one line per row in the read's order,
`{account}\t{global1}\t{global2}\t{global3}\t{global4}\t{net}\n`, null slot as empty, net
`ToString("0.############################", InvariantCulture)`; `Sha256()` is the lowercase hex SHA-256 of its UTF-8
bytes (empty rows: `e3b0c442…b855`). Row order: account ordinal, then slots 1–4 (null first, then ordinal).

Audit (YE90): an `AuditRead` of kind `LedgerBalance`, stream the period calendar, `Value` JSON
`{"from":"2026-01-01","to":"2026-12-31","mode":"include","rows":8,"sha256":"…"}`.

Error: `kernel.closing-entry-not-allowed`, rules `closing-command` and `closing-primary-ledger`, args `command` (the
command's contract name).

## NewDay.Modules.Reporting

| File | Member | State |
| --- | --- | --- |
| `ReportDefinitions.cs` | `enum ClosingEntriesColumn { Include, Exclude }` (YEE5; no `Only`) | implemented (b5b13b1) |
| `ReportDefinitions.cs` | `ReportColumnDefinition(..., ClosingEntriesColumn ClosingEntries = ClosingEntriesColumn.Include)` labelled "Closing entries" / "Sulgemiskanded" | implemented (b5b13b1) |
| `ReportResults.cs` | `CellQuery(..., ClosingEntries ClosingEntries = ClosingEntries.Include)`; `CellLine(..., bool Closing = false)` | implemented (b5b13b1) |
| `GlDetail.cs` | `GlDetailLine(..., bool Closing = false)` | implemented (b5b13b1) |

The column enum's options (contract test): exactly `include` (Include / Arvesta) and `exclude` (Exclude / Jäta välja).
`PostedEntry`'s closing is `PostedEntry.Entry.Closing` (no new member).

## Test modules (tests only)

- `tests/NewDay.Kernel.Postgres.Tests/Modules/ClosingTestModule.cs` (module `test`): `test.close` (registered closing
  command; posts the given entries marked closing, or their reversals), `test.post` (unregistered; may mark closing to
  be refused), `test.read-balances` (records a `LedgerBalances` read and emits its rows), `test.close-from-balances`
  (registered; reads `LedgerBalances` Include and closes the 3xxx/4xxx keys to a result account).
- `tests/NewDay.Modules.Reporting.Tests/YearEndTestData.cs`: `test.close` posting YE2026-12 (and its reversal).

## After the code review of PR #543 (YEE7–YEE10)

| File | Member | State |
| --- | --- | --- |
| `src/NewDay.Contracts/ExplainWire.cs` | `ExplainedEntryOutcome(..., bool Closing = false)`; `ExplainedLineOutcome(..., bool Closing = false)` (wire `closing`) | to implement (YEE7) |
| `src/NewDay.Contracts/Wire.cs` | `JournalEntryOutcome(..., bool Closing = false)`, filled by `From(entry, …)` from `JournalEntry.Closing` (wire `closing`) | to implement (YEE7) |
| `src/NewDay.Modules.Manufacturing/ProductionReads.cs` | `production.fixed-overhead-actual` reads with `ClosingEntries.Exclude` | to implement (YEE8) |
| `src/NewDay.Kernel/Postgres/KernelSchema.cs` | migration 7's refill groups by `journal_entry.closing` (a version set back re-runs it) | to implement (YEE9) |
| ui metadata | `kernel.closing-entry-not-allowed` gains `nextStep` (en, et) | to implement (YEE10) |

The tests use their own closing modules: `yewire.close` / `yewire.post` (`tests/NewDay.Contracts.Tests/YearEndAWireTests.cs`)
and `test.mfg-close` (`tests/NewDay.Modules.Manufacturing.Tests/YearEnd/FixedOverheadClosingTests.cs`).
