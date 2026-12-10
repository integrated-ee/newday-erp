# Public surface for #71 increment B (year-end close: close, reopen, reverse-closing, hard close)

The test author added these members so the tests compile (docs/specs/year-end-close.md, Model "Setup" and "Commands
(increment B)", and errata YEE11–YEE24). Every member is a stub: the records are the contract; nothing is registered
with a module, and `FiscalYears.Containing` throws `NotImplementedException`. The implementer replaces the stubs, adds
`[Text]` / `[NextStep]` to every error code, registers the commands, events, state, validators, reactors, the
`fiscal-year.list` query and the `fiscal-year` record, and regenerates `contracts/`.

## NewDay.Modules.Ledger

| File | Member | State |
| --- | --- | --- |
| `YearEnd.cs` | `CloseFiscalYear(Guid CommandId, DateOnly Start)` — `year-end.close` | stub (not registered) |
| `YearEnd.cs` | `ReopenFiscalYear(Guid CommandId, DateOnly Start, string? Reason = null)` — `year-end.reopen`, `[RequiresReason(Member = nameof(Reason))]` | stub |
| `YearEnd.cs` | `ReverseYearEndClosing(Guid CommandId, DateOnly Start)` — `year-end.reverse-closing`, `[InternalCommand]` | stub |
| `YearEnd.cs` | `HardCloseFiscalYear(Guid CommandId, DateOnly Start, string? Reason = null)` — `year-end.hard-close`, `[RequiresReason(Member = nameof(Reason))]`, `[RequiresRecentSignIn]` | stub |
| `YearEnd.cs` | events `YearClosed(Start, End, string? DocumentNo, string ResultAccount, decimal Result, int Accounts, int Close)`, `YearReopened(Start, End, string? DocumentNo, string Reason)`, `YearClosingReversed(Start, string DocumentNo)`, `YearHardClosed(Start, End, string Reason)` | stub |
| `YearEnd.cs` | `enum YearEndStatus { Open, Closed, HardClosed }` (wire `open`, `closed`, `hard-closed`) | stub |
| `YearEnd.cs` | `record YearEndState(DateOnly Start, DateOnly End, YearEndStatus Status, int Closes, string? DocumentNo, bool PendingReversal)` | stub |
| `YearEnd.cs` | `static class YearEndErrors` — the 16 codes of the spec's Errors table (without `kernel.closing-entry-not-allowed`) | stub (no `[Text]` / `[NextStep]` yet) |
| `LedgerStreams.cs` | `YearEndCategory = "ledger.year-end"`; `YearEnd(CompanyId company, DateOnly start)` → key `{company}:{yyyy-MM-dd}` | stub |
| `Revaluation.cs` | `SetLedgerSetup(..., string? YearEndResultAccount = null)` (last; labels, hint, `[Reference("posting-account")]`) | stub (field only; no rule) |
| `Revaluation.cs` | `LedgerSetupState(..., string? YearEndResultAccount = null)`; `LedgerSetupDefaults(..., string? YearEndResultAccount = null)` | stub |

## NewDay.Modules.Finance

| File | Member | State |
| --- | --- | --- |
| `Company.cs` | `FiscalYears.Containing(IReadContext reads, CompanyId company, DateOnly date)` → `FiscalYearState?` | stub (throws) |

## Not stubbed (the tests read them through the generated contracts only)

- The query `fiscal-year.list` (row members `start`, `end`, `status`, `documentNo`, `result`, `closedAt`, `closedBy`;
  filter `status`; oldest first) and the record `fiscal-year` (stream `ledger.year-end`, id the year's start date,
  actions close / reopen / hard-close by status).
- The "person only" text of the `year_end_reopen` and `year_end_hard_close` MCP tool descriptions (YEE22).
- The EE pack step that sets 2990 for existing companies (YEE20) and the pack version 19 it needs.
