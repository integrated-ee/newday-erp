# Report export and scheduled delivery: Excel, CSV and Parquet files of any report or list, and report packs e-mailed on a schedule

**Goal.** An accountant downloads any report or list as a real Excel workbook, as RFC 4180 CSV, or as Parquet for BI
tools. In the workbook, numbers are numbers, the header is frozen and every number links to its explanation in New Day.
She also has reports made and e-mailed on a schedule, for example the aged receivables every Monday at 08:00, to the
people in the company who may read them. The files of every e-mailed pack are kept by hash for 400 days, and their
links explain each number as the file has it, after later corrections too. Everything a person does here, an agent can
do over REST and MCP in the same way, except that only a person sends.

**Status.** Draft for approval, 22 Dec 2026, written by the orchestrator's spec agent and revised the same day after
the code-reviewer's review of PR #838 (one blocker, eight majors and 22 minors, each settled by the orchestrator), and
again after its second review (three majors and ten minors). Tags such as (B1), (M2) and (m11) name the first review's
findings, and (R2-M1) or (R2-m4) the second's; the PR's description lists them. The decisions below are the
orchestrator's, under Villem's delegation (5 Nov), and are logged on #194 with this spec's PR. Three questions for
Villem are at the end, each with a recommendation; the spec is written to the recommendations. Questions 1 and 2 are
decided as recommended (22 Dec 2026). Question 3 waits for Villem. It holds back increment S9 and turning report
sending on in live (decision 17).

**Issues.** #96. Builds on #88 (reporting framework) and #38 (scheduler). Mail goes out through the e-mail sending of
`docs/specs/slice-4/email.md` (Mailpit locally). #93 (sender-domain verification and a production mail service) is not
needed and is no longer listed under #96's *Depends on*. Increments S1 and S2 wait for #854: a plugin's follow-ups must
be decoded with `CommandReader`'s rules, so no plugin can issue the internal `email.send-files`. The reads #95 adds
(journal listing, VAT reconciliation, project profitability, balance confirmation) export and go into packs through the
adapters of section 2, in increment E9; this spec does not specify those reports. #95's cash flow statement is a
statement definition and exports like any statement.

**Design doc.** `docs/design/documents-reporting-migration.md`, sections *Excel export*, *CSV and Parquet for BI* and
*Scheduling and distribution*, and the content store's "report snapshots". This spec builds:

- Excel and CSV exports of every report and list, and Parquet as a download format;
- scheduled delivery by e-mail to company members, run with the saver's permissions;
- a snapshot by hash of every delivered file, with its journal position, kept for 400 days.

It leaves out the Parquet feed to customer-owned storage, the inbox and blob-drop channels, external recipients and the
month-end pack on soft close (see *Not in this change*). It departs from the design doc in two points:

- **The Excel library.** Every workbook is written with the Open XML SDK, which the design doc names for very large
  G/L details, and none with ClosedXML (decision 2).
- **Keeping and erasing report snapshots** (R2-M3). The design doc keeps every stored file under WORM retention for
  seven years, and encrypts evidence that holds personal data with the person's key, so that erasure deletes the key
  (`documents-reporting-migration.md`, *Attachment and evidence storage*). This spec keeps delivered report files 400
  days and then deletes them, and encrypts none per person: a file that names several parties is not reached by an
  erasure until it expires (decision 16). Question 3 asks Villem.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** values,
files, events or a typed error (`code`, field, rule). Ids **EX** (export) and **RS** (report sending). Labels are given
en / et; every new label exists in both. Amounts in EUR, debit positive. All test data is fictitious (`.test`
addresses).

## What exists today

- **Reports.** `ReportService` (`src/NewDay.Modules.Reporting/ReportService.cs`) runs a statement to a `ReportResult`
  (`ReportResults.cs`):
  - rows (`ReportResultRow`: code, label, type, account, parent; an expanded account row's code is `{row}:{account}`,
    and expanded account rows come before their row);
  - columns, and one `ReportCell` per column with its `CellQuery` (a null amount where a formula divides by zero);
  - `KnownAt`, `JournalPosition` and `DefinitionVersion` (0 for TB, BS, IS and previews).

  A formula's result is rounded by the report itself to the base currency's decimals, half away from zero
  (`DefinitionCompiler.Round`). A saved definition is a record saved by version, and its history keeps every version
  (`IExplainService.GetHistoryAsync`), but a run always uses the current one. The G/L detail (`GlDetail.cs`) reads
  pages of 1–5000 lines. Its cursor carries the first page's read instant, but `GlDetailPage` does not state that
  instant. Aged reports (`Aged.cs`) read open items as they are now, with no known-at axis and no journal position
  (`IExplainService.JournalPositionAsync` gives one for any instant). A `knownAt` less than 5 seconds old is refused
  (`report.known-at-too-recent`, R48).
- **Report catalogue and routes.** The catalogue `GET /reports` (`ReportCatalog.cs`) has kinds `statement`,
  `gl-detail`, `aged-receivables` and `aged-payables`, with `period` or `as-of` parameters. The routes
  (`ReportingEndpoints.cs`, `ReportingServer.cs`) run under the operation `reporting.read`, with MCP tools such as
  `run_report`, `get_gl_detail`, `get_aged_report` and `explain_report_cell`. The only file answer is the annual report
  download. MCP answers a file as an embedded resource with structured content `{fileName, mediaType, length, sha256}`
  (`src/NewDay.Contracts/Surface/RouteToolCalls.cs`); a file an MCP client uploads is at most
  `McpUploads.MaxFileBytes` (10,485,760 bytes).
- **Lists.** `GET /queries/{name}` (`src/NewDay.Contracts/Surface/ReadEndpoints.cs`) reads pages of at most 500 rows
  (`QueryDefinition.MaxLimit`). It takes equality filters, `q`, `sort` and `{field}From` / `{field}To` ranges, and a
  filter can be required (LV80). Grid views (`"kind": "grid"`, `web/src/views/viewDefinition.ts`) name their query and
  columns. The contract catalogue's `queries[]` gives each column's type, scale, currency field, options and labels,
  and the record a row opens (`entity`, `OpenField`). Members may read lists. Readers who do not see untrusted text
  (agents, MCP) get `[UntrustedText]` members nulled, with their paths in `X-Redacted-Fields`. Lists have no export,
  and list reads are not audited.
- **CSV today** is built in the browser by `web/src/reports/csv.ts` (RN51): UTF-8 with a byte order mark, CRLF, en `,`
  and `.`, et `;` and `,`, and formula neutralisation of text (`csv.test.ts`, `csv.injection.test.ts`). The report
  pages (`web/src/reports/StatementReport.tsx`, `GlDetailReport.tsx`, `AgedReport.tsx`) pass `knownAt` and `dimension`
  through from the address (RN19). Record files download through `DownloadClient` (`web/src/api/downloads.ts`).
- **Explain.** `POST /reports/explain` explains a report cell's query. The kernel explains a balance, an entry
  (sequence), a line (sequence and index) or a document. The web's explain panel opens these inside pages, but no web
  address opens an explanation. No address names a company: the company is session state, sent as `X-Company-Id`.
- **Schedules.** The kernel scheduler (`src/NewDay.Kernel.Abstractions/Schedules.cs`, `src/NewDay.Kernel/Scheduling/`)
  keeps the record `schedule/{company}:{code}`: steps (command and JSON arguments) and a cron in an IANA zone. Each
  `schedule.create`, `update`, `pause` and `resume` (scope `setup.admin`) saves a new version.
  - An occurrence runs as the principal who saved last, within the scopes that principal's token had
    (`ScheduleState.Scopes`).
  - Before a step, the runner authorises the principal again (`ISchedulePrincipals.AuthorizeAsync`, implemented by the
    host's `IdentitySchedulePrincipals.cs`), for any contract name the scope catalogue knows.
  - It then calls the command's `IScheduledInput`, which may do I/O. Five are registered in
    `src/NewDay.Server/ServerApp.cs` (lines 52–81): `ExchangeRateImportInput`, `RecurringJournalInput`,
    `ContractBillingInput`, `PlanningProposalsInput` and `FollowUpRecordInput`. The last two read through
    `PlanningReadScope`: committed state, read models and the company's decision rules (`ReadSideRules.For`).
  - A refused occurrence is stored as codes and shown as a queue item (currencies §8). A transient result, or an
    exception from the input, records nothing: the occurrence stays due and the next tick runs it again under the same
    plan id (`ScheduleRunner`, `ExecutionResult.IsTransient`).
- **Files.** `ContentStore` (`src/NewDay.Modules.Documents/ContentStore.cs`) stores a company's bytes once by SHA-256
  (`PutAsync`). `PinAsync` names content write-once and returns the `ContentRef` of whichever pin won, so a retry
  repeats exactly what an earlier try made. Nothing is ever deleted from the store today; `IBlobStore` has a plain
  delete and no listing.
- **E-mail** (`docs/specs/slice-4/email.md`). The documents module (`src/NewDay.Modules.Documents/Email/`) sends one
  posted document's PDF to one address per message (`email.send`, scope `email.send`). A message lives on
  `email.message/{company}:{messageId}`.
  - Only a person sends: an agent's `email.send` is refused `email.person-only` (E45) until the autonomy ladder (#32).
  - A hard bounce, complaint or suppression flags the address for the company (`email.address/{company}:{address}`);
    sending to a flagged address is refused `email.address-suppressed` until a person clears the flag (E10).
  - `DocumentEmailWorker` sends through `IEmailTransport` from `Email:From`, named after the company. It sends at most
    `EmailLimits.SendsPerCompanyPerDay` (200) messages a company a UTC day and holds the rest (E47). `OutgoingEmail`
    already takes several attachments. `email.list` lists the messages by document type and number.
- **Identity.** Scopes are in `src/NewDay.Host/Identity/ScopeCatalog.cs`: `reporting.read` (given to the seeded
  Bookkeeping set, R86), `reporting.admin`, `email.send`, `setup.admin`. Scopes list exact command names, not
  `reporting.*`, so they never overlap.
  - A membership (`identity.membership/{person}`) holds the person's sign-in e-mail, status and roles; a role
    (`identity.role/{name}`) lists permission sets (`identity.permission-set/{name}`), which list operations.
  - The person picker `GET /lookup/person` lists the company's active members (id = the person's actor id, detail =
    e-mail). `KernelSlots.CompanyMember` (`company.member`) tells a handler, through version reads, whether a person is
    an active member, but not what the member may do or which address they sign in with.
- **Web origin.** The host knows the web app's address only from `Identity:WebRedirectUris`; infra sets
  `${webOrigin}/signin-callback` (`infra/dev/apps.bicep`, `infra/live/apps.bicep`).
- **The server's size.** The live server container has 0.5 CPU and 1 GiB of memory (`infra/live/apps.bicep`, app
  `server`).
- **Dependencies.** No spreadsheet or Parquet library yet. `Directory.Packages.props` pins transitive versions centrally
  (`CentralPackageTransitivePinningEnabled`). `python3 tools/third-party-notices.py generate` writes
  `THIRD-PARTY-NOTICES.md` and `src/NewDay.Server/THIRD-PARTY-LICENSES.txt`; its `check` fails on a licence that is not
  allowed, and on a licence a package names only by a URL the script does not know (`LICENCE_BY_URL`, lines 55–70).
  Fonts under OFL-1.1 are not allowed in shipped code (`docs/specs/slice-2/documents.md`, lines 287–289).

## Decisions (the orchestrator's, logged on #194)

1. **Exports are made on the server.** One implementation serves the web, REST and MCP. The browser builds no file, and
   `web/src/reports/csv.ts` goes, with its approved tests (*Tests that change*).
2. **One table, three writers, all streaming.** A report or list becomes an `ExportTable`: a head (title, typed
   columns, links) and rows read page by page. It is written as `xlsx`, `csv` or `parquet`, and every format holds the
   same rows.
   - `xlsx` is written with the Open XML SDK's `OpenXmlWriter` (`DocumentFormat.OpenXml`, MIT), row by row, into a
     package the writer assembles itself with `ZipArchive` (R2-M2). The design doc names two libraries for Excel:
     ClosedXML, and the Open XML SDK for large G/L details. ClosedXML is not used, because its assembly embeds the
     Carlito fonts, which are OFL-1.1, a licence `documents.md` already rejected (lines 287–289). Without a font
     engine, column widths come from character counts.
   - `parquet` is written with Parquet.Net (MIT).
3. **CSV is RFC 4180 with `,` and `.` in every language**, as the design doc says: UTF-8 with a byte order mark (as
   today), CRLF and ISO dates. The language changes captions only.
   - This reverses the orchestrator's choice of 2 Dec (#194, archive item 98): RN51's et variant, `;` and a decimal
     comma (RN open question 7).
   - Excel in an Estonian locale opens a comma-separated file in one column. People who want Estonian number formats
     open the `.xlsx`, whose numbers Excel shows in their own locale; BI tools read CSV and Parquet as they are.
4. **Excel layout.** Rows 1–3 are a title block (name, company, basis), row 4 the header, and data starts in row 5.
   Rows 1–4 and column A are frozen. Cells hold values, never formulas.
   - The design doc's "euro formats" are number formats at the currency's precision, with thousands grouping.
   - The currency is named once in the title block, and in a currency column where rows differ in currency. Sums and
     pivots then work, and the core stays currency-neutral.
5. **Caps, memory and one export at a time.** The server holds at most one export's working set at a time.
   - An `xlsx` holds at most 100,000 data rows; a `csv` or `parquet` file at most 500,000 (lowered from the draft's
     1,000,000, see *Memory budget* in section 1). The caps are injectable (`ExportLimits`).
   - Rows stream from the reads into the writer and from the writer into a temporary file, which the HTTP answer
     streams. An adapter stops reading at the cap + 1st row.
   - A per-process gate lets one export run at a time; a route finding it taken answers `503 export.busy` with
     `Retry-After`. A pack takes it for each item, not for the whole pack. MCP answers files of at most
     `McpUploads.MaxFileBytes`.
   - An e-mail is at most 10 MB encoded (about 7 MiB of files), and a pack has at most 10 reports and 20 recipients.
6. **Explain links.** Links are absolute, under the web app's origin (a new setting, `Web:Origin`, `https` except a
   loopback origin in Development and Testing), and name the company.
   - A statement cell links to its report page, rerun with the export's definition version and as known at the
     export's instant, with the cell's explanation open.
   - G/L detail and aged cells link to journal lines, documents, parties and the trial balance.
   - A list row links to its record.
7. **An export without `knownAt` reads as known at now − 5 seconds** (R48's margin). That instant is the file's: its
   title block, its links, its Parquet metadata and a pack's `Prepared` carry it, so a link reruns exactly the file's
   numbers even when postings commit during the export.
8. **Delivery runs on the kernel scheduler.** A report schedule is a kernel schedule whose one step is
   `reporting.send-report-pack`.
   - The step's `IScheduledInput` authorises the sender and the recipients, runs the reports and stores the files by
     hash, all before the plan runs. A refused report therefore refuses the occurrence like any step.
   - An `IScheduledInput` still writes no kernel state, but may store and pin content by hash (ADR 0062).
   - One manifest per delivery is pinned after its files: a retry that finds it sends exactly what the first try made
     and runs no report.
   - A pack waits for the export gate before its first item at most 60 seconds; only that wait is transient. Its
     items then have 60 seconds in all; past them the pack is refused, once, and never tried again (R2-M1).
9. **E-mail goes through the documents module.** A new internal command, `email.send-files`, sends stored files to one
   member's sign-in address. Reporting's sync reactor issues one per recipient, so the delivery and its messages
   commit in one plan. Report mail has its own daily budget (50 a company), apart from document mail's 200.
10. **Recipients are company members who may read reports, checked twice.** The preparation authorises the sender and
    every recipient with the scheduler's own call (`AuthorizeAsync`) and refuses a blocked address. The handler checks
    them again at commit through a new host-filled slot, `company.member-access` (status, sign-in e-mail, and whether
    an operation is allowed), read with version reads. A change racing the command reruns it, and an approval granted
    later checks them again. If any check fails, nothing is sent.
11. **Agents never send.** `reporting.send-report-pack` and `reporting.schedule-report` refuse an agent with
    `report-pack.person-only`, as `email.send` does (E45), until the autonomy ladder (#32). Agents may simulate both.
12. **Lists export, but are not scheduled.** A list's rows can depend on who reads it (the follow-up list shows each
    reader their own), so a pack could show recipients rows they may not see.
13. **`reporting.schedule-report`**, the design doc's command, saves a report schedule under a new scope,
    `reporting.send`, without `setup.admin`. It saves the kernel schedule through follow-ups (question 1).
14. **Relative periods are a decision rule** (`reporting.report-period`, #549) with a calendar built-in.
15. **Scheduled statements and G/L details read as known at the occurrence instant**, so a late tick or a retry gives
    the same numbers. Aged reports have no known-at axis: they read open items when they run, record the journal
    position at that read, and the file says both.
16. **Delivered files are kept 400 days** (`Reporting:DeliveryRetentionDays`), then deleted. Each file records the
    parties it names. Erasure does not reach a delivered file that names several parties; it expires with the
    delivery (a known limit, with an erratum in `docs/specs/slice-4/personal-data.md`). Both depart from the design
    doc, so question 3 asks Villem. Until he answers, the files are kept and nothing deletes them: the deletion is
    increment S9, which waits for the answer.
17. **Sending is a preview feature, off by default** (decision lead, 22 Dec 2026, open to Villem's review;
    [amendment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7949219863)).
    `reporting.send-report-pack` and `reporting.schedule-report` carry `[Feature("reporting.report-mail")]`
    (`docs/specs/slice-4/feature-flags.md`). S2 and S6 each add it to the command they introduce. Without it the next
    release would turn sending on, because existing databases get the `reporting.send` scope too (section 8).
    - **While it is off**, *send now* and a scheduled run are refused before any report is prepared or any file is
      stored. The route and the scheduled input check it themselves, because the kernel checks it only when the
      command runs, and by then the files are made (section 5).
    - **In live it stays off until Villem has answered question 3.** The switch is the organisation's: an
      administrator turns it on with `feature.enable`, so nothing in the system enforces this. Whoever runs the live
      server keeps to it.
    - The web shows neither *Send by email* nor *Schedule…* while it is off: `GET /me/commands` lists no command of a
      feature that is off. Exports, the delivery list and the downloads do not belong to the feature.

## How it fits together

```
report page, list or agent ─GET …/export?format=xlsx|csv|parquet─▶ export gate (one at a time, else 503 export.busy)
   ─▶ report adapter or list export ─rows, page by page─▶ ExportWriter ─▶ temporary file ─▶ streamed answer
      (links under Web:Origin; known at now − 5 s unless given)
schedule tick ─▶ ReportPackScheduledInput ─┐
POST /reports/send (now) ──────────────────┴▶ ReportPackPreparer: authorise sender and recipients (AuthorizeAsync)
   → manifest pinned already? use it whole : periods (rule slot) → run reports one by one, each holding the export
     gate (items 60 s in all) → store files → pin manifest
one plan: reporting.send-report-pack (member-access checks) ─▶ reporting.report-pack-made
   ─sync reactor─▶ email.send-files, one per recipient (member check) ─▶ email.files-requested ─▶ DocumentEmailWorker
reporting.schedule-report ─▶ reporting.report-schedule-saved ─sync reactor─▶ schedule.create / update / pause / resume
daily retention ─▶ reporting.expire-delivery-files; then blobs of the report-deliveries area older than 400 days that
   nothing younger names are deleted
```

## Model (public surface)

### 1. Export tables and writers (`src/NewDay.Contracts/Export/`)

```csharp
namespace NewDay.Contracts.Export;

public enum ExportFormat { Xlsx, Csv, Parquet }                     // wire: xlsx, csv, parquet
public enum ExportValueType { Text, Integer, Decimal, Date, Timestamp, Boolean }
public enum ExportRowStyle { Normal, Bold, Heading }

/// <param name="Key">The machine name: the Parquet field's name.</param>
/// <param name="Caption">The header in the export language.</param>
/// <param name="Scale">
/// A Decimal column's decimals, declared before any row is read, and Parquet's DECIMAL scale: the currency's precision
/// for amounts (the largest precision of the company's currencies when rows differ in currency), 6 for unit costs, and
/// for a statement the base currency's decimals, to which the report itself rounds formula results.
/// </param>
/// <param name="Visible">False: in Parquet only (ids, codes, row types), never in xlsx or CSV.</param>
public sealed record ExportColumn(string Key, string Caption, ExportValueType Type, int Scale = 0, bool Visible = true);

public sealed record ExportLink(string Address, string Tip);

/// <param name="Value">string, int, long, decimal, DateOnly, DateTimeOffset (UTC), bool or null; anything else throws ArgumentException.</param>
/// <param name="Scale">This cell's decimals where they are fewer than the column's (an amount in a currency of lower precision).</param>
public sealed record ExportCell(object? Value, ExportLink? Link = null, int? Scale = null);

/// <param name="Level">1: a detail row grouped under the nearest Level 0 row above it (Excel outline, summary above).</param>
public sealed record ExportRow(IReadOnlyList<ExportCell> Cells, ExportRowStyle Style = ExportRowStyle.Normal, int Level = 0);

/// <param name="Name">A1: the report's or list's name.</param>
/// <param name="Company">A2: the company's name.</param>
/// <param name="Basis">A3: period, instant, journal position, currency and filters, joined by " · ".</param>
/// <param name="Link">A link on A3 (a list's address in New Day), or null.</param>
public sealed record ExportTitle(string Name, string Company, string Basis, ExportLink? Link = null);

/// Everything but the rows, known before the first row is read, so the writers can stream.
/// <param name="FileStem">The file name without its extension, e.g. TB-2026-03-01-2026-03-31.</param>
/// <param name="ReadAt">
/// The instant the numbers are as at: a statement's or G/L detail's knownAt, an aged report's or a list's read instant.
/// The workbook's created and modified times, and Parquet's newday.read-at.
/// </param>
/// <param name="Grouped">True when rows have levels (an Excel outline with summary rows above their details).</param>
/// <param name="Metadata">More Parquet key-value metadata, e.g. newday.journal-position.</param>
public sealed record ExportHead(
    string FileStem,
    ExportTitle Title,
    IReadOnlyList<ExportColumn> Columns,
    DateTimeOffset ReadAt,
    bool AutoFilter = false,
    bool Grouped = false,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <param name="Rows">Read lazily, page by page, and enumerated once; disposing the enumerator stops the read.</param>
public sealed record ExportTable(ExportHead Head, IAsyncEnumerable<ExportRow> Rows);

/// The caps, bound from the configuration section Export; tests set small ones (m11).
public sealed record ExportLimits
{
    public int XlsxMaxRows { get; init; } = 100_000;
    public int MaxRows { get; init; } = 500_000;                // csv and parquet
    public int XlsxMaxLinksPerSheet { get; init; } = 65_530;    // Excel's limit
    public int MaxLinkLength { get; init; } = 2_000;            // longer addresses are left out
    public int ParquetRowGroup { get; init; } = 50_000;
    public int MaxRowsFor(ExportFormat format);                 // XlsxMaxRows for xlsx, else MaxRows
}

/// <param name="Rows">The data rows written.</param>
public sealed record ExportResult(string FileName, string MediaType, long Length, string Sha256, int Rows);

public sealed class ExportWriter(ExportLimits limits)
{
    public static string Extension(ExportFormat format);   // xlsx, csv, parquet
    public static string MediaType(ExportFormat format);
    /// <summary>
    /// Writes the table to output, reading its rows as it writes. Pure apart from writing output: no other I/O, no clock.
    /// Reading the (cap + 1)st row stops it with ExportRefusedException (export.too-many-rows); the caller discards what
    /// was written. A decimal value that is not a whole multiple of 10^-scale of its cell throws InvalidOperationException
    /// (an adapter's bug, never rounded away).
    /// </summary>
    /// <param name="output">A writable stream that the writer never reads back; the routes and the packs give a
    /// temporary file.</param>
    /// <param name="language">The UI language (en or et) of the writer's own words: the link note.</param>
    public Task<ExportResult> WriteAsync(ExportTable table, ExportFormat format, string language, Stream output,
        CancellationToken cancellationToken = default);
}

/// One export at a time per server process. A route, a tool or a pack's simulation takes it with TryEnter for one
/// export or item, and answers 503 export.busy when it is taken. A pack's preparation takes it with EnterAsync for each
/// item and releases it between items. A released gate goes to the preparation that has waited longest, before any
/// TryEnter succeeds.
public sealed class ExportGate
{
    public bool TryEnter([NotNullWhen(true)] out IDisposable? lease);
    public Task<IDisposable> EnterAsync(CancellationToken cancellationToken);
}

public sealed class ExportRefusedException(TypedError error) : Exception(error.Message)
{
    public TypedError Error { get; } = error;
}

public static class ExportErrorCodes
{
    public const string FormatInvalid = "export.format-invalid";
    public const string LanguageInvalid = "export.language-invalid";
    public const string TooManyRows = "export.too-many-rows";
    public const string ViewNotFound = "export.view-not-found";
    public const string ViewNotAList = "export.view-not-a-list";
    public const string FilterRequired = "export.filter-required";
    public const string Busy = "export.busy";
    public const string TooLargeForMcp = "export.too-large-for-mcp";
}
```

The media types are `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`, `text/csv` (an HTTP answer
says `text/csv; charset=utf-8`) and `application/vnd.apache.parquet`. The file name is `{FileStem}.{extension}`.

**xlsx** (R2-M2). One worksheet, in a package the writer assembles itself: a `ZipArchive` in create mode over the
output, one entry per part, each written once and straight into its entry. The writer does not use the SDK's package
classes (`SpreadsheetDocument`, built on `System.IO.Packaging`): they keep every part in memory until the package
closes, about 100 MB at 100,000 rows against 8 MB written this way (the review's measurement).

- **Parts,** in this order: `[Content_Types].xml`; `_rels/.rels`; `docProps/core.xml` (the core properties);
  `xl/workbook.xml` (the sheet, and the print titles as the defined name `_xlnm.Print_Titles`); its relationships;
  `xl/styles.xml`; `xl/worksheets/sheet1.xml`; and the sheet's relationships (its hyperlinks), when it has links.
  Everything but the sheet and its relationships is known from the head, before the first row is read.
- **Writing.** The SpreadsheetML parts (workbook, styles, sheet) are written with `OpenXmlWriter.Create(entryStream)`.
  The package parts (content types, relationships, core properties), which the SDK has no element classes for, are
  written with an `XmlWriter`. Entries are compressed at `CompressionLevel.Fastest` and dated `ReadAt`.
- **Styles** are a fixed set made from the head: the normal, bold and 14-point bold fonts, a thin bottom border, the
  number formats of the scales from 0 to the largest declared one, the date and timestamp formats, and the cell
  formats that combine them with bold, indent 1 and right alignment.
- Text cells are inline strings (no shared string table), so nothing grows with the rows except the sheet's links:
  at most 65,530, kept until the data ends, because the sheet's `hyperlinks` element and its relationships part come
  after the data.

- **Sheet.** Its name is the file stem's first 31 characters, with `[ ] : * ? / \` replaced by `-`.
- **Title block and header.** A1 is the name (bold, 14 pt), A2 the company, A3 the basis (with its link). Row 4 holds
  the visible columns' captions (bold, thin bottom border). Data starts in row 5. Panes are frozen below row 4 and right
  of column A.
- **Cells by type.**
  - *Text:* a text cell holding exactly the text, never a formula and never prefixed. Text longer than Excel's 32,767
    characters is cut to 32,766 characters plus `…`.
  - *Integer:* a number with format `0`.
  - *Decimal* of scale s: a number with format `#,##0` (s = 0) or `#,##0.` followed by s zeros (`#,##0.00`). A value
    with more than 15 significant digits, which Excel cannot hold, becomes a right-aligned text cell with its exact
    digits.
  - *Date:* a date with format `yyyy-mm-dd`.
  - *Timestamp:* a UTC date-time with format `yyyy-mm-dd hh:mm:ss`, and the column's caption gains ` (UTC)`.
  - *Boolean:* a boolean cell. *Null:* a blank cell.
- **Rows.** Bold and heading rows are bold, and a heading row has no values. When the head is `Grouped`, the sheet's
  outline puts summary rows above their details, and a level 1 row has outline level 1 and indent 1 in column A.
- **Links.** A linked cell is a hyperlink, with the link's tip as its screen tip, in the row's own font (not blue, not
  underlined). Counting row by row from A3, links past 65,530 on a sheet are left out. Two rows below the last data
  row, column A then says `Explain links stop at row {r}.` / `Selgituse lingid lõpevad real {r}.`, where r is the last
  linked row (A3 is written before the rows are read, so the note cannot be there).
- **Lists** get an AutoFilter over the header and data, its range set when the sheet ends.
- **Column widths** come from character counts, never from measuring fonts: the server has no font engine. The writer
  reads the first 500 rows ahead, before it writes the sheet's columns, or fewer once the rows read hold 2,000,000
  characters of text, so long texts cannot grow the sample. A text column fits the longest of its caption and those
  values, up to 60 characters; number columns are 16 wide, dates 12, timestamps 20 and booleans 8.
- **Print.** Row 4 repeats on every page. A sheet with more than six visible columns is landscape, and all columns fit
  one page wide.
- **Properties** (`docProps/core.xml`). Title = the name, creator `New Day`, created and modified = `ReadAt`. Two
  writes of one table give the same cells, styles, links, settings and properties (EX14).

**CSV (RFC 4180).** The file starts with the UTF-8 byte order mark (EF BB BF), then the header (the visible columns'
captions), then one line per row, written as the rows are read. Hidden columns are left out, and there is no title
block.

- Fields are separated by `,`, and every line ends with CRLF, the last one too.
- A field holding `,`, `"`, CR or LF is quoted, with its quotes doubled.
- A text field that begins with `=`, `+`, `-`, `@`, TAB or CR gets a leading `'`, before any quoting (spreadsheet
  formula injection). Numbers, dates and booleans never do.
- **Values.**
  - *Decimal:* invariant digits, `-` for a negative and no thousands separators, padded with zeros to the cell's
    scale.
  - *Integer:* invariant digits. *Date:* `yyyy-MM-dd`.
  - *Timestamp:* `yyyy-MM-ddTHH:mm:ss`, then the fraction of seconds when there is one (trailing zeros dropped), then
    `Z`.
  - *Boolean:* `true` or `false`. *Null:* an empty field.

**Parquet.** One optional (nullable) field per column, visible or not, named by `Key`. A row group holds at most
`ParquetRowGroup` (50,000) rows, so at most one row group is in memory; compression is Snappy.

- **Types.**
  - *Text:* a UTF8 string. *Integer:* INT64. *Boolean:* BOOLEAN. *Date:* DATE.
  - *Decimal:* DECIMAL(28, s), where s is the column's declared `Scale`, never the values': amounts at the currency's
    precision, unit costs at 6, a statement's formula results at the base currency's decimals (the report rounded them
    already, half away from zero, `DefinitionCompiler.Round`). The writer never rounds; a value with more decimals
    than its scale is refused as above (EX19, EX65).
  - *Timestamp:* TIMESTAMP(MICROS, adjusted to UTC); ticks below a microsecond are dropped.
- **Metadata** (key-value, in the footer): `newday.title`, `newday.company`, `newday.basis`, `newday.read-at`
  (ISO 8601 UTC), `newday.rows`, and the head's `Metadata`.

**Memory budget.** The live server container has 1 GiB (`infra/live/apps.bicep`, app `server`). One export at a time
(the gate) may add at most 256 MiB to the server's managed heap; the rest stays with the kernel, the scheduler and
requests.
- What an export holds: one page of rows (at most 5,000); for xlsx the width sample (at most 500 rows and 2,000,000
  characters), the links (at most 65,530, with their addresses) and the open entry's compression buffers; for Parquet
  one row group (50,000 rows).
- The xlsx package is never held whole. Through the SDK's package classes it would be, until it closes: about 100 MB
  at 100,000 rows, measured. That is why the writer assembles the package itself.
- Its temporary file is on the container's disk: about 100 MB for a 500,000-line G/L detail as CSV.
- The measurement scenarios EX16–EX18 run each format at its cap with the widest table, outside fast CI, and measure
  the peak until the file is closed. An increment whose measurement is over budget lowers its cap in `ExportLimits`
  and says so in its PR.

### 2. Report exports (`NewDay.Modules.Reporting`)

| Operation id | Method and path | Query | Operation | MCP tool |
| --- | --- | --- | --- | --- |
| `ExportReport` | `GET /reports/run/{code}/export` | `format`, `from?`, `to`, `knownAt?`, `dimension*`, `version?`, `language?` | `reporting.read` | `export_report` |
| `ExportGlDetail` | `GET /reports/gl-detail/export` | `format`, `from`, `to`, `accounts?`, `knownAt?`, `dimension*`, `language?` | `reporting.read` | `export_gl_detail` |
| `ExportAgedReport` | `GET /reports/aged/{kind}/export` | `format`, `asOf`, `buckets?`, `language?` | `reporting.read` | `export_aged_report` |

- **Parameters.** They mean what they mean on `GET /reports/run/{code}`, `/reports/gl-detail` and
  `/reports/aged/{kind}`, with the same errors (R28, R82, R84). `format` is required: `xlsx`, `csv` or `parquet`.
  `language` is a UI language: `en` (the default) or `et`.
- **Known at.** Without `knownAt`, a statement or G/L detail export reads as known at now − 5 seconds (R48's margin,
  decision 7). That instant is the export's `knownAt`: A3, every link, the Parquet metadata `newday.known-at` and a
  pack's `PreparedReportFile.KnownAt` carry it. A posting that commits within those 5 seconds, or while the export
  reads, is in neither the file nor any report its links rerun (EX28).
- **Version** (m17). `GET /reports/run/{code}` and its export, and MCP `run_report` and `export_report`, take
  `version`: that version of a saved definition, read from the definition record's history
  (`IExplainService.GetHistoryAsync`). Without it, the current version runs. A version the history does not have is
  refused `report.version-not-found` (`version`, rule `version-exists`, args `version`); TB, BS and IS take only 0.
- **How an answer is made.**
  1. The route takes the export gate. When another export holds it, the answer is `503 export.busy` (no field, rule
     `one-export-at-a-time`) with `Retry-After: 10`.
  2. The adapter reads the rows page by page, and the writer writes them to a temporary file (deleted when closed).
     An adapter asks for no more rows than the format's cap + 1, and the cap + 1st row refuses the export
     (`export.too-many-rows`, field `format`, rule `xlsx-row-limit` or `row-limit`, args `limit`).
  3. The gate is released when the file is written or the export fails or is cancelled (a client that disconnects
     cancels it).
  4. The file streams as the answer, with `Content-Length`. Every refusal is therefore a plain 4xx or 5xx answer,
     sent before any byte of a file.
- **Headers.** A file answer carries:
  - `Content-Disposition` as `DocumentsHosting.AttachmentDisposition` makes it for the file name;
  - `X-Content-Type-Options: nosniff`;
  - `Content-Security-Policy: sandbox; default-src 'none'` (as the payment file download);
  - `Cache-Control: no-store`.
- **MCP.** Each route is an `EndpointContract` with a binary answer of the three media types, so its tool answers an
  embedded resource with `{fileName, mediaType, length, sha256}`, as the annual report download does. The tools take
  the same gate. A file larger than `McpUploads.MaxFileBytes` (10,485,760 bytes) is refused
  `export.too-large-for-mcp` (no field, rule `mcp-file-size`, args `max` and `route`); its text names the REST route
  that gives the same file.

```csharp
public sealed record ExportContext(CompanyId Company, string CompanyName, string Language, string? WebOrigin);

/// The resolved parameters of one report: Code (and Version) for statements, Accounts for the G/L detail, Buckets for
/// aged reports. To is the aged reports' asOf. KnownAt is null only for aged reports, which have no known-at axis.
public sealed record ReportExportRequest(ReportCatalogKind Kind, string? Code, DateOnly? From, DateOnly To,
    DateTimeOffset? KnownAt, IReadOnlyList<DimensionFilter> Dimensions, string? Accounts, IReadOnlyList<int>? Buckets,
    long? Version = null);

/// What an adapter made besides the file: the facts a pack records about it.
public sealed record ReportExportFacts(DateTimeOffset ReadAt, DateTimeOffset? KnownAt, long JournalPosition,
    long? DefinitionVersion, IReadOnlyList<PartyRef> Parties);

/// One adapter per catalogue kind. The export routes and the packs of section 5 both use them.
public interface IReportExportAdapter
{
    ReportCatalogKind Kind { get; }
    /// The head is known when this returns; the rows stream as the writer reads them, at most maxRows + 1 of them.
    /// Facts are complete once the rows have been read to the end.
    Task<(ExportTable Table, Func<ReportExportFacts> Facts)> ExportAsync(ReportExportRequest request, ExportContext context,
        int maxRows, CancellationToken cancellationToken = default);
}

public static class ReportExports
{
    /// The catalogue kinds without an adapter yet: #95's kinds until increment E9, then none.
    public static IReadOnlySet<ReportCatalogKind> Pending { get; }
}
```

- **Reads.** `GlDetailPage` gains `KnownAt` (`DateTimeOffset`): the instant its pages read at, which is the request's
  or else the first page's. The G/L detail export reads every page (5000 lines each) at the export's one `knownAt`.
  A statement export runs the requested version, or else the definition's current one.
- **Aged reports** read open items as they are now. `AgedReport` gains `JournalPosition` (m9): the highest journal
  entry sequence committed when the read began (`IExplainService.JournalPositionAsync` with no known-at, read before
  the open items), so an aged file says which entries had committed when it was read.
- **Parties.** An adapter collects the parties its rows name (`PartyRef`: an aged report's parties, the G/L detail
  lines' parties; statements name none), distinct, in first-seen order.

**Statements** (`statement`). File stem `{code}-{from}-{to}`, or `{code}-{to}` for an as-of statement (the catalogue's
`as-of` parameters).

- **Columns.** Visible: *Description* / *Nimetus*, then one Decimal column per result column (its caption in the
  language, scale = the base currency's decimals). Hidden: `row` (the row code), `account`, `parent` and `type`
  (`heading`, `accounts`, `total`, `formula`). The keys, in table order: `row`, `account`, `parent`, `type`,
  `description`, then each result column's code (`OPENING`, `DEBIT`, ...).
- **Rows** follow the result's order. An account row's description is `{account} {name}`, never translated; any other
  row's is its label in the language. A null amount is a blank cell.
- **Bold**, as the page shows it (RN13): heading rows (which have no values), `total` and `formula` rows, and any row
  that other rows name as their parent. Account rows are normal.

The basis (A3) is made of these parts, joined by ` · `:

| Part | en | et |
| --- | --- | --- |
| Period statement | `Period {from} – {to}` | `Periood {from} – {to}` |
| As-of statement | `At {to}` | `Seisuga {to}` |
| Instant | `As known at {yyyy-MM-dd HH:mm:ss} UTC` | `Teadaolev seis {yyyy-MM-dd HH:mm:ss} UTC` |
| Journal position | `Up to entry {n}` | `Kuni kandeni nr {n}` |
| Currency | `Amounts in {currency}` | `Summad valuutas {currency}` |
| Dimensions, when given | `Filter: {DIM} = {VALUE}, …` | `Filter: {DIM} = {VALUE}, …` |
| A saved definition (version > 0) | `Definition version {v}` | `Definitsiooni versioon {v}` |

Parquet metadata: `newday.report` (the code), `newday.known-at`, `newday.journal-position`, `newday.definition-version`
and `newday.currency`.

**G/L detail** (`gl-detail`). File stem `gl-detail-{from}-{to}`.

- **Columns.** Visible: *Account* / *Konto* (`{account} {name}`), *Date* / *Kuupäev*, *Document* / *Dokument*,
  *Description* / *Selgitus*, *Debit* / *Deebet*, *Credit* / *Kreedit*, *Balance* / *Saldo*. Hidden: `account` (the
  code), `rowType` (`opening`, `line`, `closing`), `sequence`, `line`, `partyKind`, `partyId`, `closingEntry`. The
  keys, in table order: `account`, `accountLabel` (*Account*), `rowType`, `sequence`, `line`, `postingDate`,
  `documentNo`, `description`, `debit`, `credit`, `balance`, `partyKind`, `partyId`, `closingEntry`.
- **Rows**, per account, as RN51's CSV has them today:
  - an opening row: bold, description *Opening balance* / *Algsaldo*, the balance only;
  - its lines: a debit amount under *Debit*, a credit as a positive number under *Credit*, and the running balance;
  - a closing row: bold, description *Closing balance* / *Lõppsaldo*, the period's debit and credit totals and the
    closing balance.
- **Basis:** period, instant, journal position and currency, then `Accounts {selector}` / `Kontod {selector}`, and the
  dimensions when given.

**Aged reports** (`aged-receivables`, `aged-payables`). File stem `aged-receivables-{asOf}` or `aged-payables-{asOf}`.
The head is `Grouped`.

- **Visible columns:**
  - *Customer* / *Klient* (payables: *Vendor* / *Hankija*);
  - *Document* / *Dokument*, *Due date* / *Maksetähtaeg*, *Days overdue* / *Päevi üle tähtaja* (Integer);
  - one Decimal column per bucket, captioned as on the page (RN40: *Not due* / *Tähtaeg saabumata*, `1–30`, ...,
    *Over 90* / *Üle 90*);
  - *Total* / *Kokku*, *Currency* / *Valuuta*, *In currency* / *Valuutas*.
- **Hidden columns:** `rowType` (`party`, `item`, `total`), `partyKind`, `partyId`, `itemKind`, `account`,
  `postingDate`.
- **Keys**, in table order: `partyKind`, `partyId`, `partyName` (*Customer* or *Vendor*), `rowType`, `documentNo`,
  `itemKind`, `account`, `postingDate`, `dueDate`, `daysOverdue`, one per bucket named by its code, `total`,
  `currency`, `inCurrency`. Base amounts have the base currency's scale; *In currency* the largest precision of the
  company's currencies, each cell its own currency's.
- **Rows.**
  - Each party has a bold party row: its name, its bucket amounts and its total.
  - Its items follow at level 1. An item row repeats the party's name, then its document, due date and days overdue.
    Its base amount is in its bucket's column and in *Total*. Then its currency, and what is open of it in that
    currency, at the currency's decimals.
  - A bold *Total* row ends the table.
- **Basis:** `As of {asOf}` / `Seisuga {asOf}`, `Read at {instant} UTC` / `Loetud {instant} UTC`, the journal position
  (`Up to entry {n}`), and the currency. Then one part per control account: `Control {account}: ledger {l}, aged {a},
  difference {d}` / `Kontroll {account}: pearaamat {l}, vanuseline {a}, vahe {d}`, with invariant numbers.
- **Parquet metadata:** `newday.report` (`aged-receivables` or `aged-payables`), `newday.read-at`,
  `newday.journal-position` and `newday.currency`.

### 3. List exports (contracts surface, `src/NewDay.Contracts/Surface/`)

`GET /views/{id}/export?format=…&language=…&{the list's own parameters}` exports the grid view `{id}`. The list's own
parameters are its filters, `q`, `sort`, and `{field}From` / `{field}To`. Its MCP tool is `export_list`, with `view`,
`format`, `language`, and `filters` (an object of the same parameters).

- **The same read.** An export is the list's read in another format:
  - it makes the same read check as `GET /queries/{name}`, validates the parameters the same way and gives the same
    errors;
  - it returns the same rows in the same order, read in pages of 500 one after another, as they come;
  - it reads no more than the cap + 1 rows, and the cap + 1st refuses `export.too-many-rows`.
- **The same answer path** as section 2: the gate (`503 export.busy`), the temporary file, the streamed answer, the
  headers, and the MCP size limit (`export.too-large-for-mcp`, naming `GET /views/{id}/export`).
- **The same redaction.** A reader who does not see untrusted text gets those cells empty (null in Parquet). The answer
  carries `X-Redacted-Fields` (MCP: `redacted`) with the same paths as the JSON read.
- **Columns.**
  - The visible columns are the view's columns, captioned by their labels and typed by the contract catalogue's
    metadata, partner columns included.
  - An enum value is written as its option's label in the language; Parquet gets the code.
  - A decimal column's scale comes from its row member's `[Money]` or `[Scale(n)]` (R2-m6). A money column's cells
    take the decimals of the row's currency (2 when the currency is unknown); its declared scale, Parquet's, is the
    largest precision of the company's currencies, read before the first row. Any other decimal column has its
    `[Scale(n)]` (6 for unit costs). Increment E4a gives every decimal member of a shipped list row one of the two
    (the review counted 42 that lack both), and an architecture test keeps it so (EX92). A partner column whose
    schema declares neither is written with 6 decimals.
  - A list value is written as its items joined by `, `.
  - Parquet holds every member of the row type, hidden ones too, by JSON name.
- **Title.**
  - File stem: `{view id, with . replaced by -}-{the read date in the company's time zone}`.
  - A1 is the view's title. A2 is the company (empty for a tenant-wide list).
  - A3 starts `Read at {instant} UTC` / `Loetud {instant} UTC`, the first page's read instant. (It does not count the
    rows: A3 is written before they are read. Parquet's `newday.rows` and Excel's own status bar give the count.)
  - It continues with the filters as `Filter: {caption} = {value}, …`, where a value is an enum's option label or a
    lookup's option label. A range is `{caption} {from} – {to}`, `{caption} from {from}` / `alates`, or
    `{caption} to {to}` / `kuni`.
  - Then `Search: {q}` / `Otsing: {q}`.
  - A3 links to the same list in New Day. The AutoFilter is on.
- **Refusals.**
  - `404 export.view-not-found` (`id`) when no installed view has the id.
  - `400 export.view-not-a-list` (`id`) for a form or page view.
  - `400 export.filter-required` (field: the filter) when a required filter (LV80) is not given: such a list reads
    nothing without it, and an empty file would mislead.
- **Not audited** (m22). A list export is a read, like `GET /queries/{name}`, and reads are not audited in release 1.
  A bulk export of a list therefore leaves no record of who took which rows (*Known limits*).

### 4. Explain links

- **The origin.** The setting `Web:Origin` is the web app's origin: an absolute `https` URI with no path, query or
  fragment (m15). `http` is allowed only for a loopback host (`localhost`, `127.0.0.1`, `[::1]`) when the environment
  is Development or Testing, where the local fakes run.
  - When it is absent, the origin of `Identity:WebRedirectUris:0` is used, under the same rule; with neither there are
    no links, and the files are otherwise the same.
  - Any other value stops the host at start: `Web:Origin must be an https origin without a path (http only for a
    loopback host in Development and Testing).`
  - The AppHost sets it to the web app's address. `infra/dev/apps.bicep` and `infra/live/apps.bicep` set `Web__Origin`
    to their `webOrigin`.
- **Addresses.** Every address starts with the origin, and its first parameter is `company={companyId}`.
  - Parameters are encoded with `Uri.EscapeDataString`, so `:` becomes `%3A`.
  - An instant is written in UTC as `yyyy-MM-ddTHH:mm:ss`, then the fraction of seconds with trailing zeros dropped,
    then `Z`.
- **Tips.** *Open the explanation in New Day* / *Ava selgitus New Day's*; on record links *Open in New Day* / *Ava New
  Day's*.

| Export | Cell | Address |
| --- | --- | --- |
| Statement | every amount cell | `/reports/run/{code}?company=…&from=…&to=…&knownAt={the export's knownAt}&dimension=…&version={definitionVersion}&explainRow={row}&explainColumn={column}` (no `from` for an as-of statement; one `dimension` per filter, in the result's order) |
| G/L detail | a line's *Debit* or *Credit* | `/explain?company=…&entry={sequence}&line={index}` |
| G/L detail | a line's *Document* | `/explain?company=…&document={documentNo}` |
| G/L detail | the opening *Balance*; the closing *Debit*, *Credit* and *Balance* | the statement address of `TB` for the same period, `knownAt` and dimensions, with `explainRow=ACCOUNTS:{account}` and `explainColumn` `OPENING`, `DEBIT`, `CREDIT` or `CLOSING` (these are equal by R94) |
| Aged | a party row's name and amounts | `/records/{customer\|vendor}/{party id}?company=…` |
| Aged | an item row's document and amounts | `/explain?company=…&document={documentNo}` |
| List | the first visible column | the record the row opens, as the grid opens it: `/records/{entity}/{id}?company=…` (the query's entity and the row's id, or its `OpenField` and link) |
| List | A3 | `/views/{id}?company=…&{the export's list parameters}` |

No other cell has a link: not the header or title cells (except a list's A3), not descriptions, not a line's running
balance (the lines above it explain it), not the aged *Total* row. The web app opens these addresses (section 9).

### 5. Report packs (`NewDay.Modules.Reporting`)

```csharp
/// Wire: today, yesterday, last-week, last-month, month-to-date, last-quarter, year-to-date, last-closed-period.
public enum RelativePeriod { Today, Yesterday, LastWeek, LastMonth, MonthToDate, LastQuarter, YearToDate, LastClosedPeriod }

/// One report of a pack: a catalogue kind (and a code, for a statement), a relative period or dates, its parameters, a format.
public sealed record ReportPackItem(
    ReportCatalogKind Report,
    string? Code = null,
    RelativePeriod? Period = null,
    DateOnly? From = null,
    DateOnly? To = null,
    DateTimeOffset? KnownAt = null,                        // only with dates (sent now from a page that had one)
    IReadOnlyList<DimensionFilter>? Dimensions = null,     // statements and the G/L detail
    string? Accounts = null,                               // the G/L detail's account selector
    IReadOnlyList<int>? Buckets = null,                    // aged reports' bucket bounds
    ExportFormat Format = ExportFormat.Xlsx);

/// Makes a pack's files and e-mails them, one message per recipient. The server prepares it: on a schedule its
/// IScheduledInput, now POST /reports/send. Submitted any other way, it is refused report-pack.not-prepared. Only a
/// person sends: an agent is refused report-pack.person-only (agents may simulate). Never [RequiresSignedInPerson]
/// (ADR 0063): schedules run it, with nobody signed in.
[ContractName("reporting.send-report-pack")]
[Feature("reporting.report-mail")]                       // a preview feature, off by default (decision 17)
[Label("en", "Send reports")]
[Label("et", "Saada aruanded")]
public sealed record SendReportPack(
    Guid CommandId,                                                          // = the delivery id
    [AgentVisible(TrustReasons.CompanyText)] [MaxTextLength(100)] string Name,
    IReadOnlyList<ReportPackItem> Items,                                     // 1 to 10
    [Reference(KernelSlots.PersonLookup)] IReadOnlyList<string> Recipients,  // 1 to 20 person ids, distinct
    string Language = "en",                                                  // a UI language: captions and the e-mail's text
    [AgentVisible(TrustReasons.CompanyText)] [MaxTextLength(1000)]
    [UnattributedPersonalData("free text of whoever sends or schedules the reports")] string? Note = null,
    [ServerFilled] PreparedReportPack? Prepared = null) : Command(CommandId);

/// <param name="Date">The occurrence's date in the schedule's zone; sent now, today in the company's zone.</param>
/// <param name="ReadAt">When the pack was made: the occurrence instant; sent now, when the preparation began.</param>
/// <param name="Manifest">The pinned manifest the files come from: the ContentRef PinAsync returned.</param>
public sealed record PreparedReportPack(
    DateOnly Date,
    DateTimeOffset ReadAt,
    string? Schedule,                                      // null when sent now
    DateTimeOffset? Occurrence,                            // null when sent now
    [AgentVisible(TrustReasons.CompanyText)] string CompanyName,
    string? WebOrigin,
    IReadOnlyList<PreparedReportFile> Files,               // one per item, in item order
    IReadOnlyList<PreparedRecipient> Recipients,           // in the order of Recipients
    PreparedSender SentBy,
    PreparedManifest Manifest);

public sealed record PreparedManifest(string Sha256, long Length);

/// <param name="KnownAt">The instant a statement or G/L detail was read as known at; null for an aged report.</param>
/// <param name="ReadAt">The instant this file's numbers are as at: its KnownAt, or an aged report's read instant.</param>
/// <param name="JournalPosition">The highest journal entry sequence the file reflects (an aged report's: at its read).</param>
/// <param name="Parties">The parties the file names, distinct, in first-seen order; none for statements.</param>
public sealed record PreparedReportFile(int Item, string FileName, string MediaType, string Sha256, long Length,
    DateOnly? From, DateOnly To, DateTimeOffset? KnownAt, DateTimeOffset ReadAt, long JournalPosition,
    long? DefinitionVersion, IReadOnlyList<PartyRef> Parties);

public sealed record PreparedRecipient(
    string Person,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("a member's display name, copied for the messages of one delivery (workforce data)")] string Name,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("a member's sign-in address, copied for the messages of one delivery (workforce data)")] string Email);

/// The person who sent the pack or saved the schedule; replies go to them.
public sealed record PreparedSender(
    string Person,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("the sender's display name (workforce data)")] string Name,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("the sender's sign-in address, the reply-to of a delivery (workforce data)")] string Email);

/// A pack's files were made and stored, and one e-mail per recipient was requested in the same plan.
[ContractName("reporting.report-pack-made")]
[Label("en", "Reports sent")]
[Label("et", "Aruanded saadetud")]
public sealed record ReportPackMade(
    Guid DeliveryId,
    [AgentVisible(TrustReasons.CompanyText)] string Name,
    IReadOnlyList<ReportPackItem> Items,
    [Reference(KernelSlots.PersonLookup)] IReadOnlyList<string> Recipients,
    string Language,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("free text of whoever sends or schedules the reports")] string? Note,
    PreparedReportPack Prepared) : Event;

public static class ReportDeliveries
{
    /// Recipient j's message id: a UUID version 8 over the tenant, the company, the delivery id and j, derived as the
    /// scheduler's step ids are (clients cannot send such ids, X28).
    public static Guid MessageId(TenantId tenant, CompanyId company, Guid deliveryId, int recipient);

    /// The manifest's pin: report-delivery-{deliveryId:N}-{request}, where {request} is the first 16 hex digits of the
    /// SHA-256 of the items' and the language's contract JSON.
    public static string ManifestPin(Guid deliveryId, IReadOnlyList<ReportPackItem> items, string language);
}
```

**Stream** `reporting.delivery/{company}:{deliveryId}` (record entity `report-delivery`); its state is the event, and
later `reporting.delivery-files-expired` (section 11).

**Handler** (pure). It refuses with every error it finds:

1. **Persons only** (M1). An actor of kind Agent is refused `report-pack.person-only` (no field, rule `person-only`,
   suggesting nothing), as `email.send` is (E45), until the autonomy ladder (#32).
2. It checks the request (RS4).
3. `Prepared` must be there (`report-pack.not-prepared`, rule `prepared-by-server`; its text names
   `POST /reports/send`) and must match the request (rule `prepared-matches-request`): one file per item, with the
   item's index, and one prepared recipient per recipient, in order, and the sender is the actor.
4. A statement's `Code` must be `TB`, `BS`, `IS` or one of the company's saved definitions (`report.not-found`,
   `items[i].code`).
5. **Members, again at commit** (M2). Through `KernelSlots.CompanyMemberAccess` (section 10) with the operation
   `reporting.read`:
   - the sender must be an active member allowed it, and the context's scopes, when known, must hold `reporting.read`:
     `report-pack.reader-not-permitted` (no field, rule `sender-reads-reports`);
   - every recipient must be an active member allowed it: `report-pack.recipient-not-permitted` (`recipients[j]`,
     rule `recipient-reads-reports`, args `person`);
   - each member's sign-in address must be exactly the prepared one: `report-pack.member-changed` (`recipients[j]`, or
     no field for the sender; rule `as-prepared`, args `person`).

   The slot reads the membership, role and permission-set records with version reads, so a change racing the command
   reruns it, and a command that commits later (after an approval) is checked against the records as they are then.
6. Then it emits `ReportPackMade`.

**Not `[RequiresSignedInPerson]`** (ADR 0063, R2-m8). `reporting.send-report-pack` never carries that attribute:
schedules run it as the person who saved them, with nobody signed in, and `schedule.create` would refuse it as a step
(`schedule.command-not-schedulable`). Its person check is the handler's own (step 1): the actor is a person, whether
signed in now or not.

**Sync reactor** on `reporting.report-pack-made`. For recipient j it issues `email.send-files` with id
`ReportDeliveries.MessageId(tenant, company, deliveryId, j)` (m6). The message:

- goes to the recipient (`ToPerson`) at the prepared sign-in address, with reply-to = the sender's address;
- comes from the company's name, in the pack's language;
- has the subject and body of the templates below, the prepared files, and source `report-delivery` / the delivery id.

**Preparation** (`ReportPackPreparer`, server side, I/O allowed). The scheduled input and the send route both use it, in
this order. A field is named relative to the command (`recipients[1]`); on a schedule the input puts
`steps[{i}].arguments.` before it (the scheduler's convention, X75).

**The preview feature comes first** (decision 17). Before step 0, the scheduled input checks it for an occurrence and
the send route for a pack sent now. While it is off, both refuse with the kernel's own error
(`FeatureFlags.NotEnabledError`): `feature.not-enabled`, no field, rule `feature-enabled`, args `feature` and
`command`, suggesting `feature.enable`. No report runs, the gate is not taken, and nothing is stored or pinned. Both
read the tenant's feature set from committed state, as the command gateway does, and a server that cannot read state
treats the feature as off.

0. **The gate and the time** (m14, R2-M1). Each item takes the export gate for its own run and releases it when its
   file is stored, so other exports run between the items of a pack.
   - **Before the first item** the preparation waits for the gate at most `Reporting:PackPreparationSeconds` (60).
     Not getting it is the one transient outcome. Sent now, the answer is `503 export.busy` with `Retry-After: 10`. On
     a schedule, the input throws `TransientResultException`: the scheduler records nothing, and the occurrence stays
     due for the next tick.
   - **The items** then have the same 60 seconds in all, counting only the time they hold the gate. An item still
     running when they are used up is cancelled (its reads take the token), and the gate is released as soon as it
     stops. The preparation is refused `report-pack.timed-out` (`items`, rule `prepared-in-time`, args `seconds` 60),
     whose next step is *Send CSV, or fewer or smaller reports.* Sent now, that is a 400. On a schedule it refuses the
     occurrence, recorded once and shown in the queue like the errors of step 1, and the occurrence is never tried
     again. Files stored by then stay unreferenced, and no manifest is pinned.
   - **Between items** the preparation waits for the gate again, behind the preparations that waited first, and that
     wait does not count. None of them holds the gate for more than 60 seconds in all, so the wait ends.
   - **A simulation** never waits: it takes the gate for each item with `TryEnter`, and answers `503 export.busy` when
     it is taken (R2-m7).
1. **Authorise, before anything is read or written** (m7, m21). All errors of this step are collected; if there are
   any, the preparation stops here.
   - The sender is the schedule's principal, or the caller. An agent is refused `report-pack.person-only` (sent now,
     the route has refused it already).
   - One call authorises the sender and every recipient for `reporting.read`:
     `ISchedulePrincipals.AuthorizeAsync(tenant, company, actor, onBehalfOf, "reporting.read")`, with the sender as
     itself and each recipient as `Actor(person, Person)` with no on-behalf-of. It applies the membership, role and
     company rules a step command gets. The sender's refusal keeps its error (`auth.not-permitted`, rule `role`, or
     `auth.no-membership`). A recipient's becomes `report-pack.recipient-not-permitted` (`recipients[j]`, rule
     `recipient-reads-reports`, args `person`).
   - On a schedule, the stored scopes must hold `reporting.read`. Otherwise it is refused `schedule.scope-not-granted`
     (field `steps[{i}].command`, rule `reporting.read`, suggestion `reporting.schedule-report`), as the kernel does
     for a step's own scope. Null scopes are an in-process save with no ceiling. Sent now, the route has checked the
     token's scopes (403).
   - Each recipient must be a person (`report-pack.recipient-not-a-person`) with a sign-in address
     (`report-pack.recipient-without-email`, args `person`).
   - **A blocked address** (M7). The address must not be flagged in the company (`email.address/{company}:{address}`,
     E10). Otherwise: `report-pack.recipient-address-blocked` (`recipients[j]`, rule `address-not-flagged`, args
     `person`; on a schedule suggesting `reporting.schedule-report`). A person removes the recipient, or clears the
     flag with `email.clear-address-flag`; a pack is never sent to the others around a blocked address.
2. **The manifest** (M4). When `ReportDeliveries.ManifestPin(deliveryId, items, language)` is pinned
   (`ContentStore.PinnedAsync`), the manifest it names is read and used whole: no period is resolved, no report runs
   and no file is written. The preparation goes on at step 6.
3. **Periods.** `Date` is the occurrence's date, or today in the company's time zone when sent now.
   - Each relative period is resolved through the rule slot (*Replaceable rules*), on a read of committed state.
   - `last-closed-period` with no soft-closed or closed period ending on or before `Date` is refused
     `report-pack.no-closed-period` (`items[i].period`).
4. **Reports, one item at a time.** Every item runs as the sender, through its kind's adapter (section 2), and is
   written to a temporary file.
   - On a schedule, statements and the G/L detail read as known at the occurrence instant. When that is less than 5
     seconds ago, the preparation first waits until it is not (at most 5 seconds, R48).
   - Sent now, they read as known at the item's `knownAt`, or else at now − 5 seconds (decision 7).
   - Aged reports read as now, and record the journal position at their read.
   - A report's refusal keeps its code and rule, and its field becomes `items[i].{field}`. A `from` or `to` that came
     from a relative period becomes `items[i].period`; for example `report.no-fiscal-year` (field `to`) becomes
     `items[0].period`.
   - A cap is refused `export.too-many-rows` on `items[i].format`.
   - Duplicate file names within a pack get `-2`, `-3`, ... before the extension, in item order.
   - **Size, after each item** (M6, m12). A file of n bytes takes ⌈4·⌈n/3⌉ / 76⌉ · 78 bytes as base64 in lines of 76
     characters plus CRLF. The pack's encoded size is the sum over its files so far plus 65,536 bytes for the
     headers, the text and the MIME parts. It must stay at most `Reporting:PackMaxEncodedBytes`: 10,000,000 bytes
     (10 MB encoded, about 7 MiB of files); tests set their own. When an item takes it over, the preparation stops at
     once with `report-pack.too-large` (`items`, rule `message-at-most-10-mb-encoded`, args `bytes` = the encoded size
     so far), and later items do not run.
5. **Store and pin.** Each file is stored in the content store's area `ContentArea.ReportDeliveries`
   (`ContentStore.PutAsync` with the area, section 11) as soon as it is written. After the last item, the manifest is
   stored in the same area and pinned there under the manifest pin.
   - The manifest is the canonical JSON of the `PreparedReportFile` list: the contract serializer's camelCase JSON,
     members in declaration order, no white space, UTF-8.
   - The preparation goes on with the `ContentRef` that `PinAsync` returns. When another try pinned first, that try's
     manifest wins, and it is read and used.
   - Files and pins of a try that was refused or failed stay in the area, referenced by no event, until the
     retention pass deletes them (section 11).
   - A simulation stores and pins nothing. It reads a manifest that is already pinned.
6. **The command.** `Prepared` carries the date, read-at, schedule and occurrence, the company's name, the web origin,
   the manifest's files and its ref, and the sender and recipients (person, name, sign-in address) as step 1 found
   them.

**The scheduled input.** `ReportPackScheduledInput : IScheduledInput` (`Command` = `reporting.send-report-pack`)
prepares the occurrence's command, replacing any `prepared` that the step's arguments gave. It checks the preview
feature first (decision 17). It returns the prepared command, or the errors. The module declares
`ScheduledInput<SendReportPack>(nameof(SendReportPack.Prepared))`, and the server registers the input in `ServerApp`
beside the five that exist (lines 52–81). It writes no kernel state; it stores content by hash (ADR 0062).

**Send now.** `POST /reports/send` takes the command's members except `prepared`, and goes in this order:

1. The token: 401 without one; 403 `auth.missing-scope` without `reporting.send` and `reporting.read`. Then the preview
   feature: 403 `feature.not-enabled` while it is off (decision 17).
2. An agent: 403 `report-pack.person-only`, before anything is prepared.
3. A command id whose delivery has committed (`reporting.delivery/{company}:{commandId}` exists): the route submits
   the command with the delivery's stored `Prepared`, and the kernel answers the original result (`Duplicate`). No
   report runs and nothing is stored (m7).
4. The preparation, as the caller. Its errors answer 400, `report-pack.timed-out` among them; a gate it could not get
   within 60 seconds before its first item answers `503 export.busy`.
5. The command is submitted and authorised like any submission (scope `reporting.send`); its result is the answer.

`POST /reports/send/simulate` does the same without step 2, stores nothing, never waits for the gate (503 `export.busy`
when it is taken), and simulates. An agent may call it: the answer is the simulation, refused `report-pack.person-only`
together with every other error the handler finds, with the prepared files' names, media types, lengths and hashes. An
agent checks a pack; a person sends it. MCP: `send_report_pack` and `simulate_report_pack`.

**Policy.** A company policy may require approval for `reporting.send-report-pack` like any command. The approval runs
the prepared command later, whose files are already stored. Its handler checks the sender and every recipient again
through the member-access slot, so an approval granted after a recipient lost `reporting.read` is refused (RS49).

**The e-mail.** Plain text; lines are joined by LF and paragraphs by a blank line. The subject is
`{name}: {company}, {date}` in both languages. Each file line states that file's own instant (m5). The en body:

```
{name} for {company}, {date}.

Files:
- {file name} (as known at {knownAt} UTC)

In an Excel file every number links to its explanation in New Day.
See it in New Day: {origin}/records/report-delivery/{deliveryId}?company={companyId}

{note}

Scheduled by {sender}. To stop these e-mails, ask them or an administrator.
```

The et body:

```
{name} – {company}, {date}.

Failid:
- {file name} (teadaolev seis {knownAt} UTC)

Exceli failis viib iga number selle selgituseni New Day's.
Vaata New Day's: {origin}/records/report-delivery/{deliveryId}?company={companyId}

{note}

Ajakava koostaja: {sender}. Kirjade lõpetamiseks pöördu tema või administraatori poole.
```

- There is one line per file, in item order. A statement or G/L detail says `(as known at {knownAt} UTC)` /
  `(teadaolev seis {knownAt} UTC)`; an aged report `(read at {readAt} UTC)` / `(loetud {readAt} UTC)`. Instants are
  written `yyyy-MM-dd HH:mm:ss`.
- The *Excel* sentence appears only when an `xlsx` file has links. The *See it* line appears only with a web origin,
  and the note paragraph only with a note.
- Sent now, the last paragraph is `Sent by {sender}.` / `Saatja: {sender}.`.
- `{sender}` is the sending person's name.

### 6. Report schedules (`NewDay.Modules.Reporting`)

```csharp
/// Creates or changes a report schedule: a kernel schedule whose one step is reporting.send-report-pack. It runs as
/// whoever saved it last. Enabled false pauses it; true resumes it. Only a person saves one (agents may simulate).
[ContractName("reporting.schedule-report")]
[Feature("reporting.report-mail")]                       // a preview feature, off by default (decision 17)
[Label("en", "Schedule reports")]
[Label("et", "Ajasta aruanded")]
public sealed record ScheduleReport(
    Guid CommandId,
    string Code,                                                             // the kernel schedule's code rules
    [AgentVisible(TrustReasons.CompanyText)] [MaxTextLength(100)] string Name,
    IReadOnlyList<ReportPackItem> Items,
    [Reference(KernelSlots.PersonLookup)] IReadOnlyList<string> Recipients,
    Recurrence Recurrence,
    string Language = "en",
    [AgentVisible(TrustReasons.CompanyText)] [MaxTextLength(1000)]
    [UnattributedPersonalData("free text of whoever schedules the reports")] string? Note = null,
    bool Enabled = true) : Command(CommandId);

[ContractName("reporting.report-schedule-saved")]
[Label("en", "Report schedule saved")]
[Label("et", "Aruannete ajakava salvestatud")]
public sealed record ReportScheduleSaved(
    string Code,
    [AgentVisible(TrustReasons.CompanyText)] string Name,
    IReadOnlyList<ReportPackItem> Items,
    [Reference(KernelSlots.PersonLookup)] IReadOnlyList<string> Recipients,
    Recurrence Recurrence,
    string Language,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("free text of whoever schedules the reports")] string? Note,
    bool Enabled,
    bool Created) : Event;
```

- **Stream** `reporting.report-schedule/{company}:{code}`: the history of what reporting saved. The kernel schedule is
  what runs.
- **Handler** (pure). It refuses with every error it finds.
  - An actor of kind Agent is refused `report-pack.person-only` (M1). This is the handler's own check, not
    `[RequiresSignedInPerson]` (ADR 0063, R2-m8): the kernel's check would refuse the step before the handler runs,
    and a simulation would then show that one error instead of every error.
  - It checks the pack as RS4 does.
  - When the context's scopes are known and lack `reporting.read`, it refuses `report-pack.reader-not-permitted`
    (`items`, rule `saver-reads-reports`).
  - It reads the kernel record `schedule/{company}:{code}`. When that exists and its steps are not exactly one
    `reporting.send-report-pack`, it refuses `report-schedule.not-a-report-schedule` (`code`).
  - Otherwise it emits `ReportScheduleSaved`, with `Created` when there was no kernel schedule.
- **Recipients are checked when the schedule runs**, not when it is saved: every occurrence authorises them again
  (section 5). *Save* in the web dialog simulates a send first, so a recipient who may not read reports shows at once.
- **Sync reactor** on `reporting.report-schedule-saved`, with ids derived from the event.
  - Created: it issues `schedule.create` with the same code and name, one step `reporting.send-report-pack` (arguments
    `name`, `items`, `recipients`, `language`, `note`), the recurrence, and `enabled`.
  - Changed: it issues `schedule.update` with the same name, step and recurrence. Then `schedule.pause` when `enabled`
    is false and the schedule runs, or `schedule.resume` when it is true and the schedule is paused.
  - The kernel decides these as for any caller: the run-as principal becomes the issuer, and the stored scopes become
    the issuer's token's. Its errors (`schedule.code-invalid`, `schedule.invalid-recurrence`,
    `schedule.invalid-time-zone`, ...) refuse the plan.
- **Record** `report-schedule` (id = code): the reporting stream's last save, with the kernel schedule's run-as, last
  run and outcome. It has an action *Change* / *Muuda*: the form of `reporting.schedule-report`, prefilled from the
  record (`code`, `name`, `items`, `recipients`, `recurrence`, `language`, `note`, `enabled`).
- **List** `report-schedule.list`. Its rows are the codes saved through `reporting.schedule-report`. Each row's values
  are read from the kernel record and its run state: `code`, `name`, `cron`, `timeZone`, `reports` (the items' report
  names joined by `, `), `recipients` (a count), `enabled`, `runAs` (a name), `lastRunAt` and `lastOutcome`. A code
  whose kernel schedule no longer has exactly one `reporting.send-report-pack` step is left out.
  - View `report-schedule.list`: *Report schedules* / *Aruannete ajakavad*, section Finance, `navOrder` 43, scope
    `reporting.send`.
  - A row opens the record.
- **Administrators** can still make the same kernel schedule with `schedule.create`. It runs the same way, but is listed
  only in `schedule.list` until someone saves it through `reporting.schedule-report`. One made by an agent never sends:
  each occurrence is refused `report-pack.person-only`. While the preview feature is off, saving one is not refused
  (feature-flags FF41), but each occurrence is (RS39c).

### 7. E-mail with files (`NewDay.Modules.Documents`)

```csharp
public sealed record EmailFile(string Sha256, long Length, string FileName, string MediaType,
    string? Area = null);                     // a ContentArea's name (section 11); null: the shared content
public sealed record EmailSource(string Kind, string Id);            // e.g. report-delivery / {delivery id}

/// Sends stored files to one member's sign-in address. Only other modules' reactors issue it.
[InternalCommand]
[ContractName("email.send-files")]
public sealed record SendFilesEmail(
    Guid CommandId,                                                  // = the message id
    [Reference(KernelSlots.PersonLookup)] string ToPerson,           // the member the message is for
    [UnattributedPersonalData("as on email.requested")] string To,  // that member's sign-in address
    [UnattributedPersonalData("as on email.requested")] string? ReplyTo,
    [AgentVisible(TrustReasons.CompanyText)] string FromName,
    string Language,
    [AgentVisible(TrustReasons.CompanyText)] string Subject,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("built by the system; holds the sender's note and name")] string Body,
    IReadOnlyList<EmailFile> Files, EmailSource Source) : Command(CommandId);

[ContractName("email.files-requested")]
public sealed record FilesEmailRequested(
    Guid MessageId,
    [Reference(KernelSlots.PersonLookup)] string ToPerson,
    [UnattributedPersonalData("as on email.requested")] string To,
    [UnattributedPersonalData("as on email.requested")] string? ReplyTo,
    [AgentVisible(TrustReasons.CompanyText)] string FromName,
    string Language,
    [AgentVisible(TrustReasons.CompanyText)] string Subject,
    [AgentVisible(TrustReasons.CompanyText)]
    [UnattributedPersonalData("built by the system; holds the sender's note and name")] string Body,
    IReadOnlyList<EmailFile> Files,
    EmailSource Source) : Event;
```

- **Waits for #854** (M3). Until plugin follow-ups are decoded with `CommandReader`'s rules, a partner plugin's reactor
  could issue this internal command. Increments S1 and S2 start after #854 merges.
- **The handler** (pure) refuses with every error it finds:
  - **Members only** (M3). Through `KernelSlots.CompanyMemberAccess` (section 10, no operation), `ToPerson` must be an
    active member whose sign-in address is exactly `To` (after the address rules of `email.send`: trimmed, lower-case
    ASCII). Otherwise `email.recipient-not-member` (`to`, rule `recipient-is-member`). The command can never mail
    anyone outside the company, whoever issues it.
  - A flagged address is refused `email.address-suppressed` (`to`), as `email.send` is (E10).
  - A file's `area` must name a `ContentArea`; otherwise `contract.invalid-payload` (`files[i].area`, rule
    `content-area-known`).
- **The message** lives on `email.message/{company}:{messageId}`, as document mail does. Its state gains the files
  request; the document request stays as it is.
- **Sending.** `DocumentEmailWorker` sends it like a document message: the same sender, Message-ID, statuses, held
  messages, bounce flags and queue items. It reads each file from the content store by hash, in its area, checks its
  length and SHA-256, and attaches it with its name and media type.
- **Its own daily budget** (m13). Files messages count against `EmailLimits.FileSendsPerCompanyPerDay` = 50 a company
  a UTC day, apart from document mail's `SendsPerCompanyPerDay` (200): report mail cannot use up the invoices' budget,
  nor invoices the reports'. Over it, a message is held and sent from the next UTC day on, as E47; its queue item says
  `Email "{subject}" to … held: daily sending limit reached`.
- **A missing file.** A file that is not in the store, or fails its hash, fails the message with `email.file-missing`
  (rule `file-stored`, args `sha256`), shown like other failures.
- **List.** In `email.list`, such a message's `documentType` is the source's kind and its `documentNo` the source's id.

### 8. Scope, routes and MCP tools

The new scope `reporting.send`:
- description *Send reports by e-mail and schedule them*, label *Send reports* / *Aruannete saatmine*;
- the exact patterns `reporting.send-report-pack` and `reporting.schedule-report`.

The seeded Bookkeeping set gains it, and the dev seed adds it to existing databases (as R86 did for `reporting.read`).
Sending also needs `reporting.read` (preparation step 1). Report mail goes only to members who may read the reports, so
it does not need `email.send`. Only persons send or schedule; an agent's token may hold the scope, but its commands
are refused `report-pack.person-only`, and it may simulate. While the preview feature is off (decision 17), holding the
scope sends and schedules nothing.

| What | REST | MCP | Needs |
| --- | --- | --- | --- |
| Export a statement, G/L detail or aged report | `GET /reports/run/{code}/export`, `/reports/gl-detail/export`, `/reports/aged/{kind}/export` | `export_report`, `export_gl_detail`, `export_aged_report` (files up to 10,485,760 bytes) | `reporting.read` |
| Export a list | `GET /views/{id}/export` | `export_list` (files up to 10,485,760 bytes) | the list's read check |
| Send reports now | `POST /reports/send` | `send_report_pack` | `reporting.send` and `reporting.read`; a person |
| Check a pack (simulate) | `POST /reports/send/simulate` | `simulate_report_pack` | `reporting.send` and `reporting.read`; an agent too |
| Schedule, change, pause or resume | `POST /commands/reporting.schedule-report` (and `/simulate`) | the generated command tool, `simulate` | `reporting.send`, with `reporting.read` in the same token (RS44); a person to commit |
| Report schedules | `GET /queries/report-schedule.list`, `GET /records/report-schedule/{code}` | the query and record tools | membership |
| Deliveries | `GET /queries/report-delivery.list`, `GET /records/report-delivery/{id}` | the query and record tools | membership |
| A delivery's files | `GET /reports/deliveries/{id}/files` (ZIP) | `download_report_delivery` | `reporting.read` |
| What a link opens | `GET /reports/run/{code}` (now with `version`), `POST /reports/explain`, the kernel's explain | `run_report`, `explain_report_cell`, the explain tool | as today |

`email.send-files` and `reporting.expire-delivery-files` are internal: no route, no tool. `reporting.send-report-pack`
has the generated command route and tool, like every command. They refuse it unprepared (RS5), and it can be a
schedule step. The generated tool's description says so and points to `send_report_pack` (m18): *Use send_report_pack:
this command runs only when the server has prepared its files; sent directly it is refused report-pack.not-prepared.*

**Deliveries.** The list `report-delivery.list` has one row per `reporting.delivery` record.

- **Columns:** `date` (the prepared date), `name`, `schedule`, `reports` (names joined by `, `), `files` (a count),
  `recipients` (names joined by `, `), `sentBy` and `filesExpired` (a date, or empty). Newest first, then by id.
  Filters: `schedule`, and a `date` range.
- **View:** *Report deliveries* / *Aruannete saatmised*, section Finance, `navOrder` 42, scope `reporting.read`.
- **Record** `report-delivery`: the name, date, read-at, schedule, occurrence, sender and note; the items (report,
  period, format, file name, length, SHA-256, instant, journal position); the recipients; and, once expired, *Files
  expired on {date}* / *Failid kustutati {date}*.
- **Download.** The record's one download, *Files (.zip)* / *Failid (.zip)*, is `GET /reports/deliveries/{id}/files`:
  `application/zip`, named `{schedule code, or else the first report's file stem}-{date}.zip`. It holds each file under
  its name, with its stored bytes, and every entry is dated `ReadAt`. After the files expired, it answers
  `410 report-delivery.files-expired` (no field, rule `within-retention`, args `days`).

### 9. Web

- **Download menu.** On the statement, G/L detail and aged pages, the *Download CSV* button (RN51) becomes a menu
  button, *Download* / *Laadi alla*, with *Excel (.xlsx)*, *CSV (.csv)* and *Parquet (.parquet)*.
  - An item fetches the export route with the page's parameters (`from`, `to`, `asOf`, `accounts`, `buckets`, plus
    `knownAt`, `dimension` and `version` when the address has them), and `format` and `language` (the UI language).
  - It fetches through `DownloadClient` and saves under the `Content-Disposition` name. The button is busy meanwhile.
  - A refusal shows the typed error's message in the page's error area; `export.busy` says to try again in a few
    seconds.
- **Lists.** Grid views (`GridViewRenderer.tsx`) get the same menu in the list toolbar; it exports all rows with the
  address's filters, search, sort and ranges. `web/src/reports/csv.ts` and its tests go (*Tests that change*).
- **Company in links.** On any address with `company={id}`:
  - when the person may open that company (`GET /companies`), it becomes the current company, and `company` leaves the
    address (replace, not push). When that changed the current company, the page says *Switched to {company}.* /
    *Ettevõte vahetatud: {company}.* (m16); when it was already current, nothing is said;
  - otherwise the page shows *This link is for a company you cannot open.* / *See link on ettevõtte kohta, mida sa
    avada ei saa.* and runs nothing.
- **A report page from a link.** `/reports/run/{code}` with `explainRow` and `explainColumn` runs as usual, then opens
  the explain dialog of that cell. Its query carries the link's `knownAt` and `version`, so it equals the file's
  number.
  - With a `version` that is not the current one, the page runs that version (m17) and says *This is version {then} of
    the report's definition; the current version is {now}.* / *See on aruande definitsiooni versioon {then}; kehtiv
    versioon on {now}.*, with a button *Show the current version* / *Näita kehtivat versiooni*, which runs it without
    `version`.
  - A cell that is not in the result shows *This cell is not in the report any more.* / *Seda lahtrit aruandes enam ei
    ole.*
- **`/explain`.** A new page, *Explanation* / *Selgitus*, showing the explain panel full page. `entry` (with `line`)
  opens a journal entry or line, and `document` a document.
- **Send by e-mail** (*Send by email* / *Saada e-postiga*). On a report page, when `/me/commands` permits
  `reporting.send-report-pack`, a dialog *Send report* / *Saada aruanne* asks for:
  - recipients: a person picker over `GET /lookup/person`, at most 20;
  - the format (Excel by default) and the language (the UI language by default);
  - a note.

  *Send* / *Saada* posts `POST /reports/send` with the page's report as one item with explicit dates. Success shows
  *Sent to {n} people* / *Saadetud {n} inimesele* (*Sent to 1 person* / *Saadetud 1 inimesele*); errors show on their
  fields.
- **Schedule…** (*Schedule…* / *Ajasta…*). On a report page, when `reporting.schedule-report` is permitted, a dialog
  asks for:
  - a name, and a code filled from the name (lower-case; õ→o ä→a ö→o ü→u š→s ž→z; other characters `-`; at most 50;
    editable);
  - the repeat: *Daily* / *Iga päev*, *Weekly on {weekday}* / *Igal nädalal: {weekday}*, or *Monthly on day {n}* /
    *Igal kuul kuupäeval {n}* (1–28);
  - a time (08:00 by default) in the company's time zone;
  - the period, with the choices of the report's parameter kind (labels below);
  - the format, recipients, language, note, and *Enabled* / *Lubatud*.

  The repeat becomes the cron: weekly on Monday at 08:00 is `0 8 * * 1`, daily at 07:30 `30 7 * * *`, monthly on day 1
  at 07:00 `0 7 1 * *`. *Save* / *Salvesta* first simulates a send (`POST /reports/send/simulate`), so recipients who
  may not read reports, or whose address is blocked, show on their chips. It then submits `reporting.schedule-report`.
  When the code already exists, the dialog says *This changes the schedule {name}.* / *See muudab ajakava {name}.*
- **Menu.** Finance gains *Report deliveries* (42, `reporting.read`) and *Report schedules* (43, `reporting.send`). The
  delivery record shows its files, recipients and *Files (.zip)*; the schedule record its *Change* action.
- **Mock server** (`web/mock`). The export routes answer small fixture files, `POST /reports/send` answers a command
  result, and the two lists answer rows.

### 10. Member access (a kernel slot the host fills)

```csharp
namespace NewDay.Kernel;

/// <param name="Operation">An operation as permission sets name it (e.g. reporting.read), or null to ask only for the
/// membership and its address.</param>
public sealed record MemberAccessRequest(CompanyId Company, string PersonId, string? Operation);

/// <param name="SignInEmail">The membership's e-mail (the invitation's, normalised); null when there is none.</param>
/// <param name="Allowed">True when the member is active and, for an operation, one of its roles in the company has a
/// permission set that covers it.</param>
public sealed record MemberAccess(string PersonId, MembershipStatus Status, string? SignInEmail, bool Allowed);

public static partial class KernelSlots
{
    /// What a member may do, read with version reads: chained, starting from null (not a member).
    public static readonly ProviderSlot<MemberAccessRequest, MemberAccess?> CompanyMemberAccess =
        ProviderSlot.Chained<MemberAccessRequest, MemberAccess?>("company.member-access", _ => null);
}
```

- **The host fills it** (`IdentityMemberAccess`, beside `IdentityCompanyMembers`). It reads, with version reads
  (`IReadContext.Get`), the membership `identity.membership/{person}`, each role (`identity.role/{name}`) of the
  member's roles that applies to the company, and each permission set (`identity.permission-set/{name}`) of those
  roles. A change to any of them while a command runs reruns the command.
  - It reuses the identity handlers' own reads, `IdentityHandlers.RoleDefined` and `PatternsOf` (made internal), so a
    role or permission set that another tenant owns is skipped, as the handlers skip it (R2-m1). A pattern covers the
    operation by `CommandPattern.Covers`, wildcards included, within the role grant's companies (null: every
    company).
  - Membership is decided as `IdentityCompanyMembers` decides it.
  - **It answers with authority** (R2-m2). For an id that is not a person of the tenant, or another tenant's record,
    it answers null itself; it never passes a previous provider's answer through.
  - `Allowed` follows the same coverage rules as the principal check of `AuthorizeAsync`, so the preparation's check
    and the commit's check agree (RS-I6).
- **Host only** (R2-m2). The extension verifier (`ExtensionPackageVerifier`) refuses a manifest with a `Provider` hook
  on `company.member-access`: `extensions.invalid-manifest` (field `hooks`, rule `slot-host-only`, args `slot`), so no
  partner plugin answers who may read reports (EX93).
- **The in-memory kernel of a test** registers a provider over a fixed member list, as for `company.member`. RS-I6 and
  RS49 build their state through the identity commands instead, on PostgreSQL (Testcontainers).
- **Users.** The pack handler (operation `reporting.read`) and the `email.send-files` handler (no operation).

### 11. Delivery retention (`NewDay.Modules.Reporting`, `NewDay.Modules.Documents`)

- **Content areas** (R2-m3). The content store gains a closed type of areas:

  ```csharp
  /// Where the content store keeps content: a closed set, so no module can make another area.
  public sealed class ContentArea
  {
      public static readonly ContentArea Shared;             // today's content: never deleted, never unpinned
      public static readonly ContentArea ReportDeliveries;   // "report-deliveries"
      public string? Name { get; }                           // null for Shared; otherwise matches [a-z][a-z0-9-]*
      public static bool IsValidName(string? name);          // so ".", "..", "a/b", "A" and "" are refused
      public static ContentArea? FromName(string? name);     // null name: Shared; an unknown name: null
  }
  ```

  - `PutAsync`, `ReadAsync`, `ExistsAsync`, `PinAsync` and `PinnedAsync` take an area (`Shared` when not given). An
    area other than `Shared` is kept under `c-{company}/{name}/`, with its own `sha256/` and `pins/`, apart from the
    shared content.
  - New: `ListAsync(tenant, company, area)`, which gives each blob and pin of the area with the time it was last
    written and its version, and `DeleteAsync` and `UnpinAsync`, which remove one of them only while it is still at
    the listed version. Delete and unpin throw `ArgumentException` for `Shared`. An architecture test keeps
    `ReportDeliveryRetention` the only caller of delete and unpin (EX92).
  - `IBlobStore` gains the two primitives: `ListAsync(BlobKey prefix)`, giving each blob's key, last write time and
    version, and `DeleteAsync(BlobKey key, string version)`, true when it deleted. The local folder store's version is
    the file's write time; it moves the file aside before comparing, so a write in between is never lost. An Azure
    Blob store must use the ETag, and delete with `If-Match`, as it must put with `If-None-Match: *` today.
  - In an area other than `Shared`, `PutAsync` writes the blob even when it is stored already, so its time is that of
    its last use.
- **Their own area.** Delivered files and manifests are stored in `ReportDeliveries`. Content is stored by hash, so a
  delivered file forwarded to the company's inbox has the same hash as the inbox's attachment; in its own area,
  deleting the delivery's copy never touches the inbox's. The area's blobs are written without WORM retention
  (question 3).
- **How long.** `Reporting:DeliveryRetentionDays`: 400 days, about 13 months. The delivery's event and record stay;
  they hold names, hashes and party references, never file bytes. Until question 3 is answered nothing deletes the
  files: the pass below is increment S9.
- **The pass.** A daily maintenance pass of the host (`ReportDeliveryRetention`) runs on date D:
  1. For each delivery dated more than the retention before D and not yet expired, it issues the internal command
     `reporting.expire-delivery-files`: `ExpireDeliveryFiles(Guid CommandId, Guid DeliveryId, DateOnly Date)`, with the
     id derived from the delivery id, and D as the date (R2-m5). The handler appends `reporting.delivery-files-expired`
     (`DeliveryFilesExpired(DeliveryId, DateOnly Date)`) to the delivery's stream. It refuses an unknown delivery with
     `report-delivery.not-found` (`deliveryId`, rule `delivery-exists`); a repeat returns the first result
     (`Duplicate`).
  2. Then it deletes by age (R2-m4). It lists the area and deletes every blob written more than the retention before
     D, unless a delivery dated within the retention names it (a file or its manifest), or a pin written within the
     retention points to a manifest that names it (or to it). A pin written more than the retention before D goes
     too, unless the manifest it points to stays.

  - **Shared bytes.** A blob that an old and a young delivery share stays while the young one is within the retention:
    the young one names it, and its preparation wrote it again.
  - **Leftovers.** The files and manifests of refused, failed or timed-out tries go once they are older than the
    retention, as nothing names them.
  - **No race with a preparation.** A preparation that stores an old blob again while the pass runs makes it young:
    the pass's delete finds it written since the listing and leaves it (RS77).
  - A crash leaves work for the next pass, which repeats nothing that is done.
- **After expiry** the record shows *Files expired on {date}*, the ZIP answers `410 report-delivery.files-expired`, and
  the links in the e-mailed files still work: they rerun reports.
- **Erasure.** A delivered file can name several parties (an aged report names every customer with an open item).
  Erasing one of them does not change or delete such a file; it is deleted with its delivery when the retention ends.
  In release 1 the same holds for a file that names one person (*Personal data*, *Known limits*, question 3).

## Scenarios

The preview feature `reporting.report-mail` (decision 17) is on in every scenario that sends or schedules reports,
except where the scenario says it is off (RS29a, RS39c).

### A. Writers (`tests/NewDay.Contracts.Tests`; statement tables from `tests/NewDay.Modules.Reporting.Tests`)

The test data is the **framework chart** of `docs/specs/slice-4/reporting.md`: company Demo, EUR, and entries E1–E5,
committed on 1 May 2026 at 09:01–09:05 UTC as the journal's first entries (E5's sequence is 5). *TB March* is `TB` for
1–31 Mar 2026, known at 2026-05-01T10:00:00Z (R40, R20's values).

| # | Given | When | Then |
| --- | --- | --- | --- |
| EX1 | TB March; no web origin | `Write(table, Xlsx, "en")` | One sheet, `TB-2026-03-01-2026-03-31`. A1 `Trial balance` (bold, 14 pt); A2 `Demo`; A3 `Period 2026-03-01 – 2026-03-31 · As known at 2026-05-01 10:00:00 UTC · Up to entry 5 · Amounts in EUR`. Row 4 (bold, bottom border): `Description`, `Opening balance`, `Debit`, `Credit`, `Net change`, `Closing balance`. Rows 5–11, in the normal font: `1000 Bank` 2500, 0, 0, 0, 2500; `1200 Receivables` 0, 1240, 0, 1240, 1240; `2100 Payables` 0, 0, 300, −300, −300; `2410 VAT payable` 0, 0, 240, −240, −240; `2900 Share capital` −2500, 0, 0, 0, −2500; `3000 Revenue` 0, 0, 1000, −1000, −1000; `4000 Purchases` 0, 300, 0, 300, 300. Row 12, bold: `Total` 0, 1540, 1540, 0, 0. Every amount is a number cell with format `#,##0.00`, and no cell holds a formula. Panes frozen at B5; no AutoFilter; no hyperlinks; portrait; row 4 repeats when printed. Properties: title `Trial balance`, creator `New Day`, created and modified 2026-05-01T10:00:00Z |
| EX2 | The same | Language `et` | A1 `Proovibilanss`; A3 `Periood 2026-03-01 – 2026-03-31 · Teadaolev seis 2026-05-01 10:00:00 UTC · Kuni kandeni nr 5 · Summad valuutas EUR`; row 4 `Nimetus`, `Algsaldo`, `Deebet`, `Kreedit`, `Muutus`, `Lõppsaldo`; the account rows as in EX1 (account names are not translated); row 12 `Kokku`. Every number cell and format equals EX1's |
| EX3 | The same | `Write(table, Csv, "en")` | Exactly block A below |
| EX4 | The same | `Write(table, Csv, "et")` | Block A with the header `Nimetus,Algsaldo,Deebet,Kreedit,Muutus,Lõppsaldo` and the last line `Kokku,0.00,1540.00,1540.00,0.00,0.00`; separators and numbers unchanged |
| EX5 | A table with the texts `Acme, "Best" OÜ`, `=SUM(A1)`, `=1+1`, `+cmd`, `-2+3`, `-5% off`, `@SUM(A1)`, TAB `=A1,x`, CR `x` and `a` LF `b`; the decimals −300 and 300.000 (scale 2), 1.5 and 1.234568 (scale 6); the integer 11; the date 2026-03-10; the timestamps 2026-05-01T10:00:00Z and 2026-05-01T10:00:00.1234567Z; `true`; null; and a hidden column | `Write(…, Csv)`, in en and in et | The same bytes in both languages, with the fields `"Acme, ""Best"" OÜ"`, `'=SUM(A1)`, `'=1+1`, `'+cmd`, `'-2+3`, `'-5% off`, `'@SUM(A1)`, `"'` TAB `=A1,x"`, `"'` CR `x"`, `"a` LF `b"`, `-300.00`, `300.00`, `1.500000`, `1.234568`, `11`, `2026-03-10`, `2026-05-01T10:00:00Z`, `2026-05-01T10:00:00.1234567Z`, `true` and an empty field. The hidden column is in neither the header nor the lines. These are the cases of the approved `csv.injection.test.ts`, which goes with `csv.ts` |
| EX6 | EX5's table | `Write(…, Xlsx)` | The texts are text cells exactly as given: `=SUM(A1)` is text, with no formula and no apostrophe. −300 is a number with `#,##0.00`, 1.5 a number with `#,##0.000000`, 11 a number with `0`, the date a date with `yyyy-mm-dd`. The timestamps are date-times with `yyyy-mm-dd hh:mm:ss`, under the caption `{caption} (UTC)`. `true` is a boolean cell and null a blank cell |
| EX7 | The decimals 1234567890123.45 (15 significant digits) and 12345678901234.56 (16); a text of 40,000 characters | `Write(…, Xlsx)` | The first is a number cell; the second a right-aligned text cell `12345678901234.56`; the text is cut to its first 32,766 characters plus `…`. CSV and Parquet keep all three whole |
| EX8 | A Decimal column of scale 2, with one cell of scale 0 (a JPY amount, 1240) | `Xlsx`; `Csv` | That cell has format `#,##0` and the CSV field `1240`; the others `#,##0.00` and `1240.00` |
| EX9 | Rows of styles Bold and Heading; a Level 1 row under a Level 0 row | `Xlsx` | Bold rows are bold. The heading row is bold, with blank value cells. The level 1 row has outline level 1 and indent 1 in column A, and its summary row is above it |
| EX10 | A cell linked to `http://localhost:5173/x?company=c` with the tip `Open the explanation in New Day`; a title link; a link of 2,001 characters | `Xlsx` | The cell is a hyperlink to that address with that screen tip, in the row's font (not blue, not underlined). A3 links to the title link. The long link is left out: its cell has its value and no link |
| EX11 | 65,531 linked cells on one sheet, the title link included | `Xlsx` | Counting row by row from A3, the first 65,530 are links and the last is not. Two rows below the last data row, column A says `Explain links stop at row {r}.` (et `Selgituse lingid lõpevad real {r}.`); A3 is as without the limit |
| EX12 | `ExportLimits` with `XlsxMaxRows` 10 and `MaxRows` 20 (m11); tables of 10, 11, 20 and 21 data rows that count how many rows were read | `Xlsx`; `Csv`; `Parquet` | 10 rows are written as xlsx. 11 are refused for xlsx, `export.too-many-rows` (rule `xlsx-row-limit`, args `limit` 10), after exactly 11 rows were read; the caller discards the partial file. CSV and Parquet write 20; 21 are refused in every format (rule `row-limit`, args `limit` 20) after exactly 21 were read. The defaults are 100,000 and 500,000 |
| EX13 | The stems `gl-detail-2026-03-01-2026-04-30` (31 characters), one of 40 characters, and `a:b/c` | `Xlsx` | Sheet names `gl-detail-2026-03-01-2026-04-30`, the first 31 characters, and `a-b-c`; file names `{stem}.xlsx`; the media types of section 1 |
| EX14 | Any table | Written twice | Identical CSV bytes and identical Parquet bytes. The two xlsx have identical cells, formats, styles, links, panes, print setup and properties |
| EX15 | A table with no rows | Each format | xlsx: the title block and the header only, A3 as given; CSV: the byte order mark and the header line; Parquet: the schema and no rows |
| EX16 | 500,000 rows shaped as the G/L detail's (14 columns, 7 visible), made on the fly | `Csv` into a temporary file, measured (a `Measurement` test, outside fast CI) | It completes; the managed heap's peak grows by less than 256 MiB over the write (`GC.GetGCMemoryInfo`); the file is about 100 MB. The PR records the numbers |
| EX17 | The same rows | `Parquet`, measured | It completes in row groups of 50,000, under the same 256 MiB; `newday.rows` is `500000` |
| EX18 | The installed grid list with the most visible columns: 100,000 rows of it, every text at the longest its source allows (the `[MaxTextLength]` of the command member it comes from, or 1,000 characters where none is declared), 65,530 cells linked | `Xlsx`, measured until the file is closed (the ZIP's central directory written) | The managed heap's peak grows by less than 256 MiB over the whole write, close included; the width sample stops at 2,000,000 characters when that comes before 500 rows. A measurement over budget lowers that format's cap, or the sample's, in the increment's PR (decision 5) |
| EX19 | A Decimal column of scale 2 with the values 300.000 and 1.234 | Each format | 300.000 is written as 300.00. 1.234 throws `InvalidOperationException` naming the column and the row: an adapter that declares a scale gives values that fit it, and no writer rounds |

Block A (each line ends with CRLF; `<BOM>` is EF BB BF):

```
<BOM>Description,Opening balance,Debit,Credit,Net change,Closing balance
1000 Bank,2500.00,0.00,0.00,0.00,2500.00
1200 Receivables,0.00,1240.00,0.00,1240.00,1240.00
2100 Payables,0.00,0.00,300.00,-300.00,-300.00
2410 VAT payable,0.00,0.00,240.00,-240.00,-240.00
2900 Share capital,-2500.00,0.00,0.00,0.00,-2500.00
3000 Revenue,0.00,0.00,1000.00,-1000.00,-1000.00
4000 Purchases,0.00,300.00,0.00,300.00,300.00
Total,0.00,1540.00,1540.00,0.00,0.00
```

### B. Report exports (`tests/NewDay.Modules.Reporting.Tests`, `tests/NewDay.Host.Tests`)

The aged data is the reporting spec's section 6 (test data only): customers C *Acme OÜ* and D *Beta AS*, and vendor V
*Tarnija AS*. SI-1 (C, 434.00, due 19 Nov 2026) has PR-1 (200.00) applied. SI-2 (D, 124.00) is due 15 Sep, SI-3 (C,
124.00) is due 9 Dec, and PI-1 (V, 1000.00, due 19 Nov) has PM-1 (400.00) applied. The accountant's token grants
`reporting.read`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| EX20 | E1–E5; no web origin | `GET /reports/run/TB/export?format=xlsx&from=2026-03-01&to=2026-03-31&knownAt=2026-05-01T10:00:00Z` | 200, `Content-Type: application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`, `Content-Disposition` as `DocumentsHosting.AttachmentDisposition("TB-2026-03-01-2026-03-31.xlsx")`, `X-Content-Type-Options: nosniff`, `Content-Security-Policy: sandbox; default-src 'none'`, `Cache-Control: no-store`. The body is EX1's workbook, streamed from a temporary file with `Content-Length`; the temporary file is gone after the answer |
| EX21 | E1–E5; the server's clock at 2026-05-01T10:00:07Z | The same without `knownAt` | The export reads as known at 2026-05-01T10:00:02Z, now − 5 s (decision 7): A3 says `As known at 2026-05-01 10:00:02 UTC`, the links carry `knownAt=2026-05-01T10%3A00%3A02Z`, and Parquet's `newday.known-at` is `2026-05-01T10:00:02Z`. It is never refused `report.known-at-too-recent` |
| EX22 | E1–E5 | `format=csv`; then `format=csv&language=et` | `text/csv; charset=utf-8`, `TB-2026-03-01-2026-03-31.csv`, block A; then EX4's bytes |
| EX23 | E1–E5 | `GET /reports/run/BS/export?format=xlsx&to=2026-04-30&knownAt=2026-05-01T10:00:00Z` | `BS-2026-04-30.xlsx`. A3 `At 2026-04-30 · As known at 2026-05-01 10:00:00 UTC · Up to entry 5 · Amounts in EUR`. Header `Description`, `Balance`, `Prior year`. Rows (R22, prior year all 0): `1000 Bank` 2940; `Assets` 2940 (bold); `2100 Payables` 300; `2410 VAT payable` 240; `Liabilities` 540 (bold); `2900 Share capital` 2500; `Equity` 2500 (bold); `Result` −100 (normal: an account row with no rows under it); `Liabilities and equity` 2940 (bold) |
| EX24 | E1–E5 | TB March with `dimension=DEPT:ADMIN` | A3 ends ` · Filter: DEPT = ADMIN`; rows `4000 Purchases` 0, 300, 0, 300, 300 and `Total` 0, 300, 0, 300, 300 (R26) |
| EX25 | R25's definition `OPT`, saved (version 1); R24's `CMP` | Export `OPT` for March; export `CMP` for 1–30 Jun 2026 | `OPT`: A3 ends ` · Definition version 1`; rows `H1` (bold, no values), `SAL` 1000, `EXP` 300, `NET` 700, `ABSNET` 700, `SUMALL` 1300, `HALF` 350, `RND` 8.33 in the result's order; no `OTH` row; `H1` and the formula rows bold, `SAL` and `EXP` normal. `CMP`: the `RAW` cell of `INC:3000` (null) is blank in xlsx, an empty field in CSV and null in Parquet. With `OPT` saved again as version 2, `version=1` exports version 1's rows and A3 says `Definition version 1`; `version=3` is refused `report.version-not-found` (`version`) |
| EX26 | E1–E5 | `GET /reports/gl-detail/export?format=xlsx&from=2026-03-01&to=2026-04-30&accounts=1000..1999&knownAt=2026-05-01T10:00:00Z` | `gl-detail-2026-03-01-2026-04-30.xlsx`. A1 `G/L detail`; A3 `Period 2026-03-01 – 2026-04-30 · As known at 2026-05-01 10:00:00 UTC · Up to entry 5 · Amounts in EUR · Accounts 1000..1999`. Rows: `1000 Bank` opening (balance 2500, bold); `1000 Bank` 2026-04-02 `PAY-1` debit 1240, balance 3740; `1000 Bank` 2026-04-15 `SAL-1` credit 800, balance 2940; `1000 Bank` closing (debit 1240, credit 800, balance 2940, bold); `1200 Receivables` opening 0; 2026-03-10 `INV-1` debit 1240, balance 1240; 2026-04-02 `PAY-1` credit 1240, balance 0; closing (1240, 1240, 0) (R60). Dates are date cells; descriptions are the lines' own |
| EX27 | E1–E5 | The same with `format=csv` | The lines of RN51's G/L detail CSV with `,` and `.`: `1000 Bank,,,Opening balance,,,2500.00`, then `1000 Bank,2026-04-02,PAY-1,{description},1240.00,,3740.00`, ..., `1000 Bank,,,Closing balance,1240.00,800.00,2940.00`, ... |
| EX28 | 12,000 lines on 1000 in March; the server's clock at T; a posting dated 15 Mar committed at T − 2 s, and another committed while the export reads | Export March as xlsx, without `knownAt` | Every line known at T − 5 s is in the file, read in pages of 5000 at that one instant. Neither late posting is in it, and the closing equals TB's closing known at T − 5 s (R94). Each of the file's links reruns its number exactly, without either posting (EX-I4) |
| EX29 | The aged data | `GET /reports/aged/receivables/export?format=xlsx&asOf=2026-11-30` | `aged-receivables-2026-11-30.xlsx`. A1 `Aged receivables`; A3 `As of 2026-11-30 · Read at {instant} UTC · Up to entry {n} · Amounts in EUR · Control 1200: ledger 482.00, aged 482.00, difference 0.00`, where n is the highest journal entry sequence committed when the read began (m9). Header `Customer`, `Document`, `Due date`, `Days overdue`, `Not due`, `1–30`, `31–60`, `61–90`, `Over 90`, `Total`, `Currency`, `In currency`. Rows: `Acme OÜ` (bold) 124, 234, 0, 0, 0, total 358; `Acme OÜ` `SI-1` 2026-11-19, 11 days, 234 under `1–30`, total 234, `EUR`, 234 (level 1); `Acme OÜ` `SI-3` 2026-12-09, 0 days, 124 under `Not due`, total 124, `EUR`, 124 (level 1); `Beta AS` (bold) 0, 0, 0, 124, 0, total 124; `Beta AS` `SI-2` 2026-09-15, 76 days, 124 under `61–90`, total 124, `EUR`, 124 (level 1); `Total` (bold) 124, 234, 0, 124, 0, 482 (R70) |
| EX30 | The aged data | The same with `format=csv` | Exactly block B |
| EX31 | R75 (SI-4, D, 124.00 USD, 62.00 open, 57.04 in EUR) | Aged receivables as of 30 Nov, xlsx | SI-4's row: currency `USD`, *In currency* 62 with format `#,##0.00`, and 57.04 in its bucket's column and in *Total* |
| EX32 | The aged data | `GET /reports/aged/payables/export?format=xlsx&asOf=2026-11-30` | `aged-payables-2026-11-30.xlsx`. The header starts `Vendor`; `Tarnija AS` has 600 under `1–30`, and its item `PI-1` is due 2026-11-19, 11 days overdue; A3's control part is `Control 2100: ledger 600.00, aged 600.00, difference 0.00` (R74) |
| EX33 | R77 (a test posting of 50.00 on 1200 without an open item) | Aged receivables as of 30 Nov | A3 ends `Control 1200: ledger 532.00, aged 482.00, difference 50.00` |
| EX34 | — | `format=pdf`; `format` left out; `language=fr`; TB with `from` after `to`; code `NOPE`; no token; a token without `reporting.read`; an export while another export holds the gate | 400 `export.format-invalid` (`format`, rule `format-known`), twice; 400 `export.language-invalid` (`language`, rule `language-supported`); 400 `report.period-invalid` (`from`); 404 `report.not-found` (`code`); 401; 403 `auth.missing-scope` naming `reporting.read`; 503 `export.busy` (rule `one-export-at-a-time`) with `Retry-After: 10`. None of them sends a byte of a file |
| EX35 | R87's companies A and B | TB March of B, as CSV | Only B's rows, with its total row at 12.00 in debit and credit; no row of A |
| EX36 | E1–E5; and 150,000 G/L lines in 2026 | MCP `export_report` (`code` TB, `format` xlsx, EX20's parameters); MCP `export_gl_detail` for 2026 as csv | An embedded resource whose bytes equal EX20's body, and the structured content `{fileName: "TB-2026-03-01-2026-03-31.xlsx", mediaType, length, sha256}`. The G/L file is over 10,485,760 bytes: refused `export.too-large-for-mcp` (rule `mcp-file-size`, args `max` 10485760 and `route` `GET /reports/gl-detail/export`); the same request over REST gives the file. `export_aged_report` answers as `export_report` |
| EX37 | #95's kinds installed before E9 | `ReportExports.Pending`; an export or pack item of such a kind | `Pending` holds exactly the kinds without an adapter. Their exports and pack items are refused `report-pack.report-invalid` (rule `report-exportable`) |
| EX38 | The installed catalogue | Every `ReportCatalogKind` | It has exactly one adapter, or it is in `Pending` (an architecture test) |
| EX39 | An agent token with `reporting.read` | Any report export | The same file as a person's, and no `X-Redacted-Fields`: reports hold no untrusted text |

Block B (each line ends with CRLF):

```
<BOM>Customer,Document,Due date,Days overdue,Not due,1–30,31–60,61–90,Over 90,Total,Currency,In currency
Acme OÜ,,,,124.00,234.00,0.00,0.00,0.00,358.00,,
Acme OÜ,SI-1,2026-11-19,11,,234.00,,,,234.00,EUR,234.00
Acme OÜ,SI-3,2026-12-09,0,124.00,,,,,124.00,EUR,124.00
Beta AS,,,,0.00,0.00,0.00,124.00,0.00,124.00,,
Beta AS,SI-2,2026-09-15,76,,,,124.00,,124.00,EUR,124.00
Total,,,,124.00,234.00,0.00,124.00,0.00,482.00,,
```

### C. List exports (`tests/NewDay.Host.Tests`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| EX40 | The aged data; now 2026-11-30T12:00:00Z (company zone Europe/Tallinn) | `GET /views/open-item.list/export?format=xlsx&partyKind=customer&status=open&sort=dueDate` | `open-item-list-2026-11-30.xlsx`. A1 `Open items`; A2 `Demo`; A3 `Read at 2026-11-30 12:00:00 UTC · Filter: Receivables / payables = Receivables, Status = Open`. Header `Number`, `Kind`, `Party`, `Posting date`, `Due date`, `Currency`, `Amount`, `Open`, `Payment reference`, `Status`. Rows: `SI-2`, `Sales invoice`, `Beta AS`, 2026-09-01, 2026-09-15, `EUR`, 124, 124, {its reference}, `Open`; `SI-1`, …, `Acme OÜ`, 2026-11-05, 2026-11-19, `EUR`, 434, 234, …, `Open`; `SI-3`, …, `Acme OÜ`, 2026-11-25, 2026-12-09, `EUR`, 124, 124, …, `Open`. Amounts with `#,##0.00`; dates are dates; AutoFilter A4:J7; panes frozen at B5; landscape |
| EX41 | The same | `format=csv`; then `format=csv&language=et` | Block C; in et the header is `Number,Liik,Osapool,Kande kuupäev,Maksetähtaeg,Valuuta,Summa,Avatud,Viitenumber,Olek`, with the values `Müügiarve` and `Avatud` |
| EX42 | 1,234 open items | An export with `q=Acme`, the range `dueDateFrom=2026-01-01&dueDateTo=2026-12-31` and `sort=-dueDate` | Exactly the rows of reading `GET /queries/open-item.list` with the same parameters page by page, in that order. A3 lists `Due date 2026-01-01 – 2026-12-31` and `Search: Acme` |
| EX43 | A bank entry on 2026-11-12, 100.00 EUR, counterparty `@Acme OÜ`, remittance text `=HYPERLINK("http://x.test/","Pay")`; another with counterparty `-2+3` and remittance text `+cmd`; a person reads | `bank-entry.list` exported as xlsx, and as csv in en and in et | xlsx: text cells holding exactly those texts, with no formula. CSV, the same in both languages: the fields `'@Acme OÜ`, `"'=HYPERLINK(""http://x.test/"",""Pay"")"`, `'-2+3` and `'+cmd`, and the amounts `100.00` unchanged (the list cases of `csv.injection.test.ts`) |
| EX44 | The same; an agent, or a person over MCP, reads | The same exports | The counterparty and remittance cells are empty (null in Parquet). `X-Redacted-Fields` holds the same paths as `GET /queries/bank-entry.list` gives that reader; MCP `export_list` answers them in `redacted` |
| EX45 | — | The views `nope.list` and a form view; the filter `nope=1`; `sort=nope`; a list with a required filter (LV80), without it; a caller who is not a member | 404 `export.view-not-found` (`id`, rule `view-exists`); 400 `export.view-not-a-list` (`id`, rule `view-is-grid`); `query.unknown-filter`; `query.invalid-sort`; 400 `export.filter-required` (the filter, rule `required-filter-given`); the list read's own refusal |
| EX46 | 100,001 rows | `format=xlsx`; `format=csv` | 400 `export.too-many-rows` (`format`, rule `xlsx-row-limit`, args `limit` 100000), answered before any byte of a file; the CSV has every row |
| EX47 | Follow-ups of Mari and of Olev (the follow-up list shows each reader their own) | Mari exports `follow-up.list` | Exactly the rows her JSON read of the list returns, never Olev's |
| EX48 | As in EX40 | MCP `export_list` (`view` `open-item.list`, `format` xlsx, `filters` `{partyKind: customer, status: open, sort: dueDate}`) | The same workbook as EX40 (apart from the instant); `McpParity.Check` counts the route as covered |
| EX49 | An open item in JPY (precision 0), 1240 | The open items exported | Its *Amount* cell has format `#,##0`; in CSV it is `1240` |

Block C (each line ends with CRLF; `{ref}` is each item's payment reference as the list shows it):

```
<BOM>Number,Kind,Party,Posting date,Due date,Currency,Amount,Open,Payment reference,Status
SI-2,Sales invoice,Beta AS,2026-09-01,2026-09-15,EUR,124.00,124.00,{ref},Open
SI-1,Sales invoice,Acme OÜ,2026-11-05,2026-11-19,EUR,434.00,234.00,{ref},Open
SI-3,Sales invoice,Acme OÜ,2026-11-25,2026-12-09,EUR,124.00,124.00,{ref},Open
```

### D. Explain links (`tests/NewDay.Modules.Reporting.Tests`, `tests/NewDay.Host.Tests`)

`Web:Origin` is `http://localhost:5173`; `{companyId}` is Demo's id in "D" format.

| # | Given | When | Then |
| --- | --- | --- | --- |
| EX50 | E1–E5 | EX20's export | B5 links to `http://localhost:5173/reports/run/TB?company={companyId}&from=2026-03-01&to=2026-03-31&knownAt=2026-05-01T10%3A00%3A00Z&version=0&explainRow=ACCOUNTS%3A1000&explainColumn=OPENING`, tip `Open the explanation in New Day` (et `Ava selgitus New Day's`). F12 links to the same address ending `explainRow=ACCOUNTS&explainColumn=CLOSING`. All 40 amount cells have links; A1–A3, row 4 and column A have none |
| EX51 | E1–E5 | EX24's export | The links hold `…&knownAt=2026-05-01T10%3A00%3A00Z&dimension=DEPT%3AADMIN&version=0&explainRow=…` |
| EX52 | E1–E5; the server's clock at 2026-12-22T09:15:07.4831207Z | An export without `knownAt` | Each link's `knownAt` is the export's, now − 5 s with all its digits: `2026-12-22T09%3A15%3A02.4831207Z` |
| EX53 | E1–E5 | EX26's export | `PAY-1`'s debit cell (sequence 4, line 0) links to `http://localhost:5173/explain?company={companyId}&entry=4&line=0`, and its document cell to `…/explain?company={companyId}&document=PAY-1`. 1000's opening balance cell links to `…/reports/run/TB?company={companyId}&from=2026-03-01&to=2026-04-30&knownAt=2026-05-01T10%3A00%3A00Z&version=0&explainRow=ACCOUNTS%3A1000&explainColumn=OPENING`, and its closing row's debit, credit and balance to the same with `DEBIT`, `CREDIT` and `CLOSING`. Running balance cells have no link |
| EX54 | The aged data | EX29's export | `Acme OÜ`'s party row (name and amounts) links to `…/records/customer/{C's id}?company={companyId}`, tip `Open in New Day`; `SI-1`'s row to `…/explain?company={companyId}&document=SI-1`. The `Total` row has no link |
| EX55 | The same | EX40's export | Each *Number* cell links to the record the row opens, `…/records/open-item/{id}?company={companyId}`; A3 to `…/views/open-item.list?company={companyId}&partyKind=customer&status=open&sort=dueDate` |
| EX56 | `Web:Origin` absent and `Identity:WebRedirectUris:0` = `https://app.example.test/signin-callback`; then neither; then `Web:Origin` = `ftp://x.test`, `https://x.test/app`, or `http://app.example.test`; then `http://localhost:5173` | Exports; host start | Links under `https://app.example.test`; then no links and otherwise the same files; then the host does not start: `Web:Origin must be an https origin without a path (http only for a loopback host in Development and Testing).` `http://localhost:5173` starts in Development and Testing and stops the host in Production (m15) |
| EX57 | E1–E5; the saved definition `PL` changed to version 2 after an export of version 1 | Open the version 1 file's link (EX86) | The link carries `version=1`. The page runs version 1 (`GET /reports/run/PL?…&version=1`), so the cell equals the file's, and shows the version notice (m17) |

### E. Parquet (`tests/NewDay.Contracts.Tests`, `tests/NewDay.Modules.Reporting.Tests`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| EX60 | TB March | `format=parquet` | `TB-2026-03-01-2026-03-31.parquet`, `application/vnd.apache.parquet`. Fields: `row`, `account`, `parent`, `type`, `description` (strings); `OPENING`, `DEBIT`, `CREDIT`, `NET`, `CLOSING` (DECIMAL(28,2)). 8 rows in the result's order: (`ACCOUNTS:1000`, `1000`, `ACCOUNTS`, `accounts`, `1000 Bank`, 2500.00, 0.00, 0.00, 0.00, 2500.00), ..., (`ACCOUNTS`, null, null, `accounts`, `Total`, 0.00, 1540.00, 1540.00, 0.00, 0.00). Metadata: `newday.report` = `TB`, `newday.known-at` = `2026-05-01T10:00:00Z`, `newday.journal-position` = `5`, `newday.definition-version` = `0`, `newday.currency` = `EUR`, `newday.rows` = `8`, and the title fields |
| EX61 | E1–E5 | EX26 as Parquet | Fields, in this order: `account`, `accountLabel`, `rowType`, `sequence` (INT64), `line` (INT64), `postingDate` (DATE), `documentNo`, `description`, `debit`, `credit`, `balance` (DECIMAL(28,2)), `partyKind`, `partyId`, `closingEntry` (BOOLEAN); EX26's rows, with `rowType` `opening`, `line` or `closing` |
| EX62 | The aged data | EX29 as Parquet | Fields, in this order: `partyKind`, `partyId`, `partyName`, `rowType`, `documentNo`, `itemKind`, `account`, `postingDate`, `dueDate`, `daysOverdue`, one DECIMAL per bucket named by its code (`not-due`, `1-30`, `31-60`, `61-90`, `over-90`), `total`, `currency`, `inCurrency`; EX29's rows |
| EX63 | The aged data | EX40 as Parquet | Every member of `OpenItemListRow` by JSON name, the hidden ones too (`id`, `partyKind`, `partyId`). `kind` = `sales-invoice` and `status` = `open` (codes); dates as DATE; `amount` and `remaining` as DECIMAL(28,2) |
| EX64 | Any of EX60–EX63 | Read back with Parquet.Net | Every value equals its source (timestamps to the microsecond) |
| EX65 | R25's `OPT` saved with two more formula rows: `THIRD` divides `SAL` by 3, `MID` divides it by 8000; a company with EUR (2) and JPY (0); a list column the catalogue gives scale 6 (a unit cost, 12.345678) | Export `OPT` for March as Parquet; the list as Parquet | `THIRD` is 333.33 and `MID` 0.13, in the report and in DECIMAL(28,2): the report rounds formula results half away from zero (`DefinitionCompiler.Round`), and no writer rounds again (half-even would give 0.12). The unit cost is DECIMAL(28,6) 12.345678. A money column is DECIMAL(28,2), and a JPY amount of 1240 is 1240.00 there (m10) |

### F. Packs: periods and checks (`tests/NewDay.Modules.Reporting.Tests`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RS1 | No rule binding; fiscal year 2026 from 1 Jan; Jan–Oct 2026 soft-closed or closed, Nov open | The built-in `reporting.report-period` for D = Mon 2026-11-30, period kind | `today` 2026-11-30 – 2026-11-30; `yesterday` 11-29 – 11-29; `last-week` 11-23 – 11-29; `last-month` 10-01 – 10-31; `month-to-date` 11-01 – 11-30; `last-quarter` 07-01 – 09-30; `year-to-date` 2026-01-01 – 11-30; `last-closed-period` 10-01 – 10-31 |
| RS2 | The same | D = Sun 2026-03-01; D = Fri 2027-01-01 (no fiscal year 2027) | For 2026-03-01, `last-week` is 2026-02-16 – 02-22: D's ISO week is Mon 02-23 – Sun 03-01. For 2027-01-01: `last-week` 2026-12-21 – 12-27; `last-month` 2026-12-01 – 12-31; `last-quarter` 2026-10-01 – 12-31; `year-to-date` from null (no fiscal year) to 2027-01-01 |
| RS3 | The same | The as-of kind (aged, BS) for D = 2026-11-30 | `today`, `month-to-date` and `year-to-date` give 11-30; `yesterday` 11-29; `last-week` 11-29; `last-month` 10-31; `last-quarter` 09-30; `last-closed-period` 10-31. `from` is always null |
| RS4 | — | A prepared `reporting.send-report-pack` with every fault at once: a blank name; 11 items; item 0 a statement without a code; item 1 a G/L detail with code `TB`; item 2 code `NOPE`; item 3 a period and a `to`; item 4 neither; item 5 `from` after `to`; item 6 an aged report with a `from`; item 7 a `knownAt` with a period; item 8 `accounts` on a statement; item 9 `buckets` on a G/L detail; item 10 `dimensions` on an aged report; a repeated recipient; language `fr` | One refusal with all of these: `report-pack.name-required` (`name`, rule `name-required`); `report-pack.too-many-items` (`items`, `at-most-10-items`); `report-pack.report-invalid` (`items[0].code`, `statement-has-code`) and (`items[1].code`, `code-only-for-statements`); `report.not-found` (`items[2].code`); `report-pack.period-invalid` (`items[3].period`, `period-or-dates`), (`items[4].period`, `period-or-dates`), (`items[5].from`, `from-not-after-to`), (`items[6].from`, `as-of-takes-one-date`) and (`items[7].knownAt`, `known-at-with-dates`); `report-pack.item-invalid` (`items[8].accounts`, `accounts-only-for-gl-detail`), (`items[9].buckets`, `buckets-only-for-aged`) and (`items[10].dimensions`, `dimensions-not-for-aged`); `report-pack.recipient-repeated` (`recipients[1]`, `recipients-distinct`); `export.language-invalid` (`language`, `language-supported`). No items: `report-pack.no-items` (`items`, `at-least-one-item`). No recipients: `report-pack.no-recipients` (`recipients`, `at-least-one-recipient`). 21 recipients: `report-pack.too-many-recipients` (`recipients`, `at-most-20-recipients`) |
| RS5 | — | `POST /commands/reporting.send-report-pack` with a valid body; then with a body naming `prepared` | Refused `report-pack.not-prepared` (no field, rule `prepared-by-server`; its text points to `POST /reports/send`); then refused `contract.invalid-payload` (`prepared`, rule `server-filled`) |
| RS6 | Demo. A prepared command (id P) by Mari: name `Weekly receivables`, the item aged receivables `today` xlsx, recipients Mari and Olev, language en, note `Please check the overdue ones.`, prepared as in RS30 | Execute; simulate | `reporting.report-pack-made` on `reporting.delivery/{company}:P` with the command's members and `Prepared`. Two `email.files-requested`, on `email.message/{company}:{MessageId(tenant, company, P, 0)}` and `{MessageId(tenant, company, P, 1)}`: `toPerson` Mari, `to` `mari@demo.test`, and `toPerson` Olev, `to` `olev@demo.test`; reply-to `mari@demo.test`, from name `Demo`, language `en`, subject `Weekly receivables: Demo, 2026-11-30`, block D's body, the xlsx as the files, source `report-delivery` / P. Simulating gives the same events and writes nothing. Company B's delivery with the same id gets other message ids (m6) |
| RS7 | RS6 committed | The same command again | The original result; still one delivery and two messages |
| RS8 | — | Prepared with one file for two items; with the recipients in another order | `report-pack.not-prepared` (rule `prepared-matches-request`) |
| RS9 | A bound test provider for `reporting.report-period` whose weeks start on Sunday; one that answers a `from` after the `to` | `last-week` for D = 2026-11-30 | 2026-11-22 – 11-28; the second is refused `kernel.rule-result-invalid`. Unbound, the built-in answers |
| RS10 | RS6's command prepared | Before it commits: Olev's membership is revoked; or his role loses `reporting.read`; or his sign-in address changes; or Mari's role loses `reporting.read` | Refused by the handler's member check (section 10): `report-pack.recipient-not-permitted` (`recipients[1]`, rule `recipient-reads-reports`, args `person` = Olev's id) for the first two; `report-pack.member-changed` (`recipients[1]`, rule `as-prepared`); `report-pack.reader-not-permitted` (rule `sender-reads-reports`). Nothing commits. A change that commits while the command runs makes the kernel rerun it (version reads), and the rerun is refused the same way |
| RS11 | Agent A acting for Mari | A's `reporting.send-report-pack`, prepared as RS6's; A simulates it | Refused `report-pack.person-only` (no field, rule `person-only`, suggesting nothing), together with every other error the handler finds; nothing written. The simulation answers the same refusal. Mari's own command commits (M1) |
| RS12 | Mari (Bookkeeping, with `reporting.read`), Siim (without it), a revoked member, an id no one has; and a test provider registered before the host's that answers (Active, `x@demo.test`, true) for every id | The slot `company.member-access` with the operation `reporting.read`; then with no operation | (Active, `mari@demo.test`, true); (Active, `siim@demo.test`, false); (Revoked, its address, false); null. With no operation, Siim is (Active, `siim@demo.test`, true). The earlier provider changes none of these answers: the host's answers with authority (R2-m2) |
| RS13 | Delivery D1; no delivery U | `reporting.expire-delivery-files` for U; for D1 with date 2026-12-22; the same command again; simulated | Refused `report-delivery.not-found` (`deliveryId`, rule `delivery-exists`); `reporting.delivery-files-expired` (D1, 2026-12-22) on D1's stream; the original result (`Duplicate`), still one event; the simulation gives the same event and writes nothing (R2-m5) |

### G. Sending now (`tests/NewDay.Host.Tests`)

The people are fictitious, and all are active members of Demo (zone Europe/Tallinn):

- *Olev Omanik* (`olev@demo.test`), the owner, with every scope.
- *Mari Maasikas* (`mari@demo.test`), the bookkeeper: the Bookkeeping set, with tokens carrying `reporting.read` and
  `reporting.send`.
- *Siim Sepp* (`siim@demo.test`), in sales, without `reporting.read`.
- *Kati Kask* (`kati@demo.test`), a board member, whose role *Board* grants `reporting.read` through the permission
  set *Board reports*.

`Email:From` is `invoices@newday.test`, and the transport is the email spec's fake (E12). `Web:Origin` is
`http://localhost:5173`, and today is 2026-12-22.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RS20 | E1–E5; the server's clock at 2026-12-22T09:00:05Z | Mari: `POST /reports/send` {commandId S, name `Trial balance March`, items [{report `statement`, code `TB`, from 2026-03-01, to 2026-03-31, format `xlsx`}], recipients [Olev], language `en`, note `For the board meeting.`} | 200 with the command's result. `reporting.report-pack-made`: date 2026-12-22, `readAt` 09:00:05Z, schedule null, files [`TB-2026-03-01-2026-03-31.xlsx`, the xlsx media type, its SHA-256 and length, from 03-01, to 03-31, `knownAt` 2026-12-22T09:00:00Z (now − 5 s), journal position 5, definition version 0, no parties], recipients [Olev, `olev@demo.test`], sent by Mari (`mari@demo.test`), and the manifest's ref. One `email.files-requested`: to Olev at `olev@demo.test`, reply-to `mari@demo.test`, subject `Trial balance March: Demo, 2026-12-22`, the file line `- TB-2026-03-01-2026-03-31.xlsx (as known at 2026-12-22 09:00:00 UTC)`, and the last paragraph `Sent by Mari Maasikas.`. The content store holds the file under its hash, and the manifest (the canonical JSON of the one `PreparedReportFile`) pinned as `report-delivery-{S:N}-{request}`. The worker sends it from `invoices@newday.test`, named `Demo`, with exactly those bytes; then `email.sent` |
| RS21 | E1–E5 | Mari: `POST /reports/send/simulate` with RS20's body | 200 with events of the same shape as RS20's (m4): the same types, streams and members, and a file with the same name and media type (its bytes, and so its hash, carry the simulation's own instant). No content stored, no pin, no delivery, no message, nothing sent |
| RS22 | E1–E5 | RS20 with the item's `knownAt` 2026-05-01T10:00:00Z | The file is EX20's workbook, with links; the prepared file's `knownAt` is that instant |
| RS23 | E1–E5 | RS20 to [Olev, Siim] | 400 `report-pack.recipient-not-permitted` (`recipients[1]`, rule `recipient-reads-reports`, args `person` = Siim's id). Nothing stored, nothing sent |
| RS24 | E1–E5 | Mari with a token of `reporting.send` only; then of `reporting.read` only | 403 `auth.missing-scope` naming `reporting.read`; then 403 `auth.missing-scope` naming `reporting.send` |
| RS25 | 2,000 lines in 2026; `Reporting:PackMaxEncodedBytes` one byte below the encoded size of a pack holding only the 2026 G/L detail as xlsx (that file's ⌈4·⌈n/3⌉/76⌉·78 + 65,536 bytes) | RS20 with two items: the G/L detail for 2026 as xlsx, then as csv | 400 `report-pack.too-large` (`items`, rule `message-at-most-10-mb-encoded`, args `bytes` = that encoded size), after the first item: the csv item never runs. No manifest is pinned and nothing is sent. With the limit at exactly that size and the xlsx as the only item, the pack is sent (m11) |
| RS26 | E1–E5; agent A acting for Mari, ceiling [`reporting.read`, `reporting.send`] | MCP `send_report_pack` with RS20's arguments; then `simulate_report_pack` | 403 `report-pack.person-only` before anything is prepared; nothing stored, nothing sent. The simulation answers RS21's events, refused `report-pack.person-only`, with the prepared file's name, media type, length and hash (M1, E45) |
| RS27 | E1–E5 | RS20 to Olev and an agent principal; to a member without an e-mail address | 400 `report-pack.recipient-not-a-person` (`recipients[1]`, rule `recipient-is-person`); 400 `report-pack.recipient-without-email` (`recipients[j]`, rule `recipient-has-email`, args `person`) |
| RS28 | E1–E5 | RS20 with two items: TB March as xlsx, and TB March with `DEPT:ADMIN` as xlsx | The files `TB-2026-03-01-2026-03-31.xlsx` and `TB-2026-03-01-2026-03-31-2.xlsx` |
| RS29 | RS20 committed; separately, a test's report that always runs past 60 seconds; separately, a test export that holds the gate | The same `POST /reports/send` with id S again. RS20 with that slow report. RS20 while the test export holds the gate for 61 seconds. `POST /reports/send/simulate` while it holds the gate | The original result (`Duplicate`) at once: no report runs and nothing is stored (m7). The slow one answers 400 `report-pack.timed-out` (`items`, rule `prepared-in-time`, args `seconds` 60) once its item has run 60 seconds; nothing commits, and the gate is free as soon as the item stops. The third waits 60 seconds, then answers 503 `export.busy` with `Retry-After: 10`; no report ran. The simulation answers 503 `export.busy` at once (R2-M1, R2-m7) |
| RS29a | E1–E5; the preview feature is off | Mari: RS20's `POST /reports/send`; the same to `/reports/send/simulate`; MCP `send_report_pack` | Each is refused 403 `feature.not-enabled` (no field, rule `feature-enabled`, args `feature` = `reporting.report-mail` and `command` = `reporting.send-report-pack`, suggestion `feature.enable`). Nothing is prepared or stored: no report runs, the gate is not taken, and there is no content, pin, delivery or message. After `feature.enable`, RS20 sends (decision 17) |

### H. Scheduled delivery (`tests/NewDay.Host.Tests`; #96's *Done when*)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RS30 | The aged data and the people of G. Mari saved, through `reporting.schedule-report`: code `weekly-receivables`, name `Weekly receivables`, recurrence `0 8 * * 1` `Europe/Tallinn`, items [{report `aged-receivables`, period `today`, format `xlsx`}], recipients [Mari, Olev], language `en`, note `Please check the overdue ones.` | The scheduler ticks at 2026-11-30T06:00:30Z (Monday 08:00:30 in Tallinn) | One plan commits. `reporting.report-pack-made` on `reporting.delivery/{company}:{step id}` (`Schedules.StepId(tenant, company, "weekly-receivables", 2026-11-30T06:00:00Z, 0)`), prepared with: date 2026-11-30; `readAt` 2026-11-30T06:00:00Z; schedule `weekly-receivables`; occurrence 06:00:00Z; files [`aged-receivables-2026-11-30.xlsx`, to 2026-11-30, no `knownAt`, `readAt` 2026-11-30T06:00:30Z (its read), the journal position at that read, parties [customer C, customer D]]; recipients [Mari `mari@demo.test`, Olev `olev@demo.test`]; sent by Mari (`mari@demo.test`); the manifest pinned as `report-delivery-{step id:N}-{request}`. Two `email.files-requested`, to Mari and to Olev, with the ids `MessageId(tenant, company, step id, 0)` and `(…, 1)`: reply-to `mari@demo.test`, subject `Weekly receivables: Demo, 2026-11-30`, block D's body. `schedule.run-recorded` Succeeded. The file is EX29's workbook with EX54's links. The worker sends both messages from `invoices@newday.test`, named `Demo`, each with the xlsx's exact bytes |
| RS31 | RS30 | The tick at 2026-12-07T06:00:30Z | A second delivery, as of 2026-12-07; the first delivery and its file are unchanged |
| RS32 | RS30 | The body of each message | Exactly block D |
| RS33 | Mari's schedule `monthly-tb`, `0 7 1 * *` `Europe/Tallinn`, items TB `last-month` as xlsx and as csv, recipients [Olev]; a posting dated 15 Nov committed at 2026-12-01T05:00:02Z | The tick at 2026-12-01T05:00:01Z, one second after the occurrence | The preparation waits until 05:00:05Z, then runs TB for 2026-11-01 – 11-30 known at 2026-12-01T05:00:00Z, so the 05:00:02 posting is not in the files. The files are `TB-2026-11-01-2026-11-30.xlsx` and `TB-2026-11-01-2026-11-30.csv`, each with the prepared `knownAt` = the occurrence instant |
| RS34 | Fiscal year 2026 only. Mari's schedule `ytd-income`, named `Income this year`: `0 7 1 * *` `Europe/Tallinn`, item `IS` `year-to-date` xlsx, recipients [Olev] | The tick for 2027-01-01T05:00:00Z | The occurrence is refused: `schedule.run-recorded` Refused with the errors [{`report.no-fiscal-year`, `steps[0].arguments.items[0].period`, rule `fiscal-year-exists`, args `date` 2027-01-01}]. Nothing else commits, nothing is stored or pinned for it, and no message goes. The queue shows *Schedule Income this year did not run: No fiscal year contains 2027-01-01.* (currencies §8). After fiscal year 2027 is created, the 1 Feb occurrence succeeds and the queue item closes; the January occurrence is not run again |
| RS35 | RS30's schedule. The 30 Nov occurrence's first try stored its file and pinned the manifest, then its plan failed transiently (`kernel.locks-exhausted`); meanwhile SI-3 was paid | The next tick | The occurrence runs again under the same plan id. The preparation authorises Mari and the recipients again, finds the manifest and uses it whole: no report runs and no file is written. The e-mail carries the first try's file (the same SHA-256, with SI-3 still open in it). There is one delivery |
| RS36 | RS30's schedule, paused by Mari (`reporting.schedule-report` with `enabled` false), then resumed by Olev | Ticks over two Mondays | While it is paused nothing runs (the kernel's X16). After the resume it runs as Olev: `sentBy` Olev, reply-to `olev@demo.test` |
| RS37 | Demo's worker has sent 49 report messages and 150 invoice messages on its UTC day | RS30's occurrence; then an invoice e-mail | The delivery commits. One report message is sent; the other is held (E47, with the files budget of 50): it stays `requested`, is the queue item `Email "Weekly receivables: Demo, 2026-11-30" to … held: daily sending limit reached` while held, and is sent from the next UTC day on. The invoice is sent: document mail's 200 is its own budget (m13) |
| RS38 | `olev@demo.test` flagged by a hard bounce | RS31's occurrence | Refused [{`report-pack.recipient-address-blocked`, `steps[0].arguments.recipients[1]`, rule `address-not-flagged`, args `person` = Olev's id, suggestion `reporting.schedule-report`}]. No report runs and nobody gets mail, Mari included. The queue shows *Schedule Weekly receivables did not run: This person's e-mail address is blocked after a bounce or complaint.* After Mari removes Olev, or a person clears the flag (`email.clear-address-flag`), the next occurrence sends (M7) |
| RS39 | RS30's schedule; a test export holds the gate from before the tick until 61 seconds after it | The tick; the next tick after the gate is free | The first try waits 60 seconds for the gate before its first item, then the input throws `TransientResultException`: nothing is recorded, no report ran, and the occurrence stays due. The next tick prepares it and commits one delivery (m14, R2-M1) |
| RS39a | RS30's schedule; a test's aged report that always runs past 60 seconds | The tick; then the scheduler's ticks for the next hour; a route export started right after the tick's item stops | The item is cancelled when its 60 seconds are used up, and the gate is released as soon as it stops: the route export gets it and answers its file. The occurrence is refused once: `schedule.run-recorded` Refused with [{`report-pack.timed-out`, `steps[0].arguments.items`, rule `prepared-in-time`, args `seconds` 60}], and the queue shows *Schedule Weekly receivables did not run: The reports took longer than 60 seconds to prepare.* No later tick tries that occurrence again, and no report runs until the next Monday's occurrence (R2-M1) |
| RS39b | The largest pack: 10 G/L detail items as xlsx over 2026, with enough lines that the pack's encoded size is just under `Reporting:PackMaxEncodedBytes`; the server in a container limited to 0.5 CPU and 1 GiB (`--cpus 0.5`), as the live server runs (`infra/live/apps.bicep`) | The preparation, measured (a `Measurement` test, outside fast CI) | It finishes within 45 seconds, three quarters of its 60; the PR records the time. Over that, the increment lowers `Reporting:PackMaxEncodedBytes` until the largest pack fits, and says so (R2-M1) |
| RS39c | RS30's schedule, saved while the preview feature was on; then the feature is turned off (`feature.disable`) | The tick at 2026-11-30T06:00:30Z; the next Monday's tick, after `feature.enable` | The occurrence is refused once: `schedule.run-recorded` Refused with [`feature.not-enabled` (no field, rule `feature-enabled`, args `feature` = `reporting.report-mail` and `command` = `reporting.send-report-pack`, suggestion `feature.enable`)], as feature-flags FF41. Nothing is prepared or stored: no report runs, the gate is not taken, and there is no content, pin, delivery or message. The next Monday's occurrence sends (decision 17) |

Block D (RS30's en body; each line ends with LF):

```
Weekly receivables for Demo, 2026-11-30.

Files:
- aged-receivables-2026-11-30.xlsx (read at 2026-11-30 06:00:30 UTC)

In an Excel file every number links to its explanation in New Day.
See it in New Day: http://localhost:5173/records/report-delivery/{delivery id}?company={companyId}

Please check the overdue ones.

Scheduled by Mari Maasikas. To stop these e-mails, ask them or an administrator.
```

### I. Permissions: the saver's rights, never wider (`tests/NewDay.Host.Tests`)

Reports have no row-level security today: every holder of `reporting.read` in a company sees the same numbers.
Checking the saver and every recipient when each run is prepared, and again when it commits, is therefore the whole of
"runs use the owner's permissions". A later row-level security must run each item as the saver and refuse recipients
who would see less.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RS40 | RS30's schedule; before 30 Nov the Bookkeeping set loses `reporting.read` | The tick | Refused [{`auth.not-permitted`, rule `role`}], from authorising Mari for `reporting.read`; nothing is sent. Had it lost `reporting.send` instead, the scheduler would refuse the step itself (X15) |
| RS41 | RS30's schedule; Mari adds Siim as a third recipient | The tick | Refused [{`report-pack.recipient-not-permitted`, `steps[0].arguments.recipients[2]`, args `person` = Siim's id}]. Nobody gets mail, Mari and Olev included: all or nothing |
| RS42 | RS30's schedule; Olev's membership revoked | The tick | Refused [{`report-pack.recipient-not-permitted`, `steps[0].arguments.recipients[1]`}]: he is not an active member |
| RS43 | RS30's schedule; Mari's membership revoked | The tick | The scheduler refuses the step `auth.no-membership` (X15); the input never runs |
| RS44 | Mari, with a token of `reporting.send` only | `reporting.schedule-report` as in RS30 | Refused `report-pack.reader-not-permitted` (`items`, rule `saver-reads-reports`); nothing saved |
| RS45 | Agent A acting for Mari, ceiling [`reporting.send`, `reporting.read`]; Olev's agent B, whose ceiling holds `setup.admin` | A: `reporting.schedule-report` as in RS30, simulated and executed. B: `schedule.create` of a schedule whose step is `reporting.send-report-pack`, then its tick | A is refused `report-pack.person-only` both times; nothing is saved (M1). B's schedule is saved, but its occurrence is refused [{`report-pack.person-only`}]: it runs as the agent, and agents never send (until #32) |
| RS46 | A schedule with the step `reporting.send-report-pack`, saved with the stored scopes [`reporting.send`] | The tick | Refused [{`schedule.scope-not-granted`, `steps[0].command`, rule `reporting.read`, suggestion `reporting.schedule-report`}] |
| RS47 | Olev changes Mari's `weekly-receivables` through `reporting.schedule-report`, making himself the only recipient | The next tick | It runs as Olev, the kernel's "whoever saved it last"; `report-schedule.list` shows run as *Olev Omanik* |
| RS48 | — | `reporting.schedule-report` with an item whose `report` is a list's id (`open-item.list`) | Refused `contract.invalid-payload` (`items[0].report`). Only catalogue reports can be items (decision 12) |
| RS49 | On PostgreSQL (Testcontainers), with every membership, role and permission set made through the identity commands: a company policy requires approval for `reporting.send-report-pack`; Kati is a recipient | Mari sends RS20's pack to Kati (`POST /reports/send`), and the plan waits for approval. The *Board reports* permission set then drops `reporting.read` (`identity.define-permission-set`). Then Olev approves | The approval runs the prepared command, and its handler refuses it: `report-pack.recipient-not-permitted` (`recipients[0]`, args `person` = Kati's id), because the member-access slot reads the role and the permission set as they are at commit (M2, R2-m1). No delivery, no message. Approved before the change, it commits and Kati gets the mail |

### J. Report schedules (`tests/NewDay.Modules.Reporting.Tests`, `tests/NewDay.Host.Tests`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RS50 | Demo; no schedule `weekly-receivables` | Mari: RS30's `reporting.schedule-report`, simulated first | Simulated: `reporting.report-schedule-saved` (`created` true) and the follow-up `schedule.create` decided; nothing is written. Executed: the event on `reporting.report-schedule/{company}:weekly-receivables`, and version 1 of the kernel record `schedule/{company}:weekly-receivables`: name `Weekly receivables`, one step `reporting.send-report-pack` with the arguments `{name, items, recipients, language, note}`, recurrence `0 8 * * 1` `Europe/Tallinn`, enabled, run as Mari, scopes = her token's |
| RS51 | RS50 | Mari: the same with the recurrence `0 7 * * 1` | Kernel record version 2, through `schedule.update`; the reporting stream has two events |
| RS52 | RS50 | `enabled` false; then `enabled` true | A `schedule.pause` follow-up after the update, so the kernel schedule is paused; then `schedule.resume`, after which it runs as the issuer. Saving `enabled` false on a paused schedule issues `schedule.update` only |
| RS53 | The administrator's `ecb-rates` schedule (step `currency.import-rates`) | Mari: `reporting.schedule-report` with code `ecb-rates` | Refused `report-schedule.not-a-report-schedule` (`code`, rule `schedule-sends-reports`, args `code`); nothing saved |
| RS54 | — | Code `Bad Code`; recurrence `* * *`; zone `Mars/Base` | The kernel's errors in the follow-up refuse the plan: `schedule.code-invalid`, `schedule.invalid-recurrence`, `schedule.invalid-time-zone` (with the kernel's fields) |
| RS55 | RS50, run as in RS30; the administrator's `ecb-rates` | `GET /queries/report-schedule.list` | One row: `weekly-receivables`, `Weekly receivables`, `0 8 * * 1`, `Europe/Tallinn`, reports `Aged receivables`, recipients 2, enabled, run as `Mari Maasikas`, last run 2026-11-30T06:00:00Z, outcome Succeeded. `ecb-rates` is not listed |
| RS56 | Olev (`setup.admin`, a token with `reporting.send`) | `schedule.create` of `board-pack` with the step `reporting.send-report-pack`, directly | It runs as RS30 does. `schedule.list` lists it; `report-schedule.list` does not, until it is saved through `reporting.schedule-report` |
| RS57 | Mari without `reporting.send` | `reporting.schedule-report` | 403 `auth.missing-scope` naming `reporting.send` |
| RS58 | RS50 | `GET /records/report-schedule/weekly-receivables` | The record's fields as section 6 lists them, and the action *Change* / *Muuda*: `reporting.schedule-report` prefilled from the record |

### K. E-mail with files (`tests/NewDay.Modules.Documents.Tests`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RS60 | Content X (an xlsx; SHA-256 h, length n) stored for Demo | A reactor's `email.send-files` (id M) to `toPerson` Olev, `to` `" Olev@Demo.test "`, with the files [h] | `email.files-requested` on `email.message/{company}:M`, to `olev@demo.test` (normalised, and equal to Olev's sign-in address); state `requested`. Posted over REST it is refused 403 `auth.internal-command`; there is no MCP tool |
| RS61 | RS60 | The worker handles it | The transport got Message-ID `{M in "D" format}@newday.test`, from `invoices@newday.test` named as the request's from name, the reply-to, to [`olev@demo.test`], the subject and body, and one attachment with X's name, media type and exact bytes. Then `email.sent`, state `sent`, actor `documents.email` |
| RS62 | A message whose file is not in the store, or fails its hash | The worker | `email.failed` with `email.file-missing` (rule `file-stored`, args `sha256`); its queue item as for other failures; nothing sent |
| RS63 | RS60, with source `report-delivery` / D | `GET /queries/email.list?documentType=report-delivery` | The message's row: `documentType` `report-delivery`, `documentNo` D, the status as the state |
| RS64 | — | Every command of RS60–RS62 | Simulate equals commit; replaying the message stream rebuilds the same state |
| RS65 | — | `email.send-files` to `toPerson` Olev with `to` `someone@else.test`; to an id that is no member; to a revoked member at their old address; to Olev at his address while it is flagged | Refused `email.recipient-not-member` (`to`, rule `recipient-is-member`) for the first three, and `email.address-suppressed` (`to`) for the last (M3). Nothing is written |
| RS66 | Demo's worker has sent 50 messages requested by `email.files-requested` and 199 requested by `email.requested` on its UTC day | One more of each | The files message is held (E47, against `EmailLimits.FileSendsPerCompanyPerDay` = 50): it stays `requested`, is a queue item while held, and is sent from the next UTC day on. The document message is sent, the 200th of its own budget (m13) |
| RS67 | — | `ContentArea.IsValidName` for `report-deliveries`, `a` and `a-1`; for `.`, `..`, `a/b`, `A`, `-a` and the empty name. The same bytes stored in `Shared` and in `ReportDeliveries`, then read from each | True for the first three, false for the rest. Each area keeps its own copy, and both read back whole (R2-m3). Deleting from an area is RS78 |

### L. Deliveries (`tests/NewDay.Host.Tests`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RS70 | RS30, RS31 and RS20 committed | `GET /queries/report-delivery.list` | Three rows, newest first: 2026-12-22 `Trial balance March` (no schedule; `Trial balance`; 1 file; `Olev Omanik`; sent by `Mari Maasikas`); then 2026-12-07 and 2026-11-30 `Weekly receivables` (`weekly-receivables`; `Aged receivables`; 1 file; `Mari Maasikas, Olev Omanik`). The filter `schedule=weekly-receivables` keeps two |
| RS71 | RS30 | `GET /records/report-delivery/{id}`; *Files (.zip)*: `GET /reports/deliveries/{id}/files` | The record's fields as section 8 lists them. An `application/zip` named `weekly-receivables-2026-11-30.zip`, holding `aged-receivables-2026-11-30.xlsx` whose SHA-256 equals the event's |
| RS72 | RS30 | The ZIP without `reporting.read`; then from company B | 403 `auth.missing-scope` naming `reporting.read`; then 404, as another company's delivery is not found |
| RS73 | RS30 | MCP `download_report_delivery` | The same ZIP bytes, as an embedded resource |
| RS74 | RS33 committed; then a posting backdated to 10 Nov | Download the delivery, and open a cell's link in its xlsx | The file is unchanged: it is the snapshot. Its links rerun TB known at 2026-12-01T05:00:00Z and explain the delivered numbers, without the backdated posting |
| RS75 | Today 2026-12-22, the retention 400 days (so the cutoff is 2025-11-17). Deliveries D1, dated 2025-11-01, and D2, dated 2026-12-01, hold the same CSV bytes (hash h; D1's preparation wrote h on 2025-11-01 and D2's wrote it again on 2026-12-01). D1's xlsx (hash x, written 2025-11-01) is also attached to an inbox document of Demo, in the shared content | The daily retention pass, twice | D1 is past its retention (2025-11-01 + 400 days = 2026-12-06): `reporting.delivery-files-expired` (date 2026-12-22) on D1's stream. D1's manifest, its pin and x are deleted from the `report-deliveries` area. h stays: D2 names it. The inbox's x stays and still opens. D1's record shows *Files expired on 2026-12-22*, and its ZIP answers 410 `report-delivery.files-expired` (args `days` 400). The second pass changes nothing (R2-m4) |
| RS76 | Today 2026-12-22, the retention 400 days. In the `report-deliveries` area: f1, written 2025-11-10 by a try that was refused, named by nothing; f2, written 2026-12-20 by a refused try; f3 and its manifest m3, written 2025-11-15 and pinned that day, named by delivery D3, dated 2025-11-20 (a send-now retried with its command id five days after its first try pinned m3) | The daily retention pass | f1 is deleted: older than the retention, and named by no delivery and no pin within it. f2 stays: it is younger. f3, m3 and m3's pin stay while D3 is within the retention, although written before it; they go in the pass of 2026-12-26, when D3 is 401 days old and expires (R2-m4) |
| RS77 | Today 2026-12-22. Blob h in the area, last written 2025-11-01, named by nothing within the retention | The retention pass lists h. Before it deletes h, a preparation stores the same bytes and pins a manifest that names h. The pass then deletes h with the listed version | The delete finds h written since the listing and leaves it. The delivery commits, and its message carries h. The same holds for `LocalFolderBlobStore` on its own: a delete with a version older than the file leaves the file, and a delete with the file's version removes it (R2-m4) |
| RS78 | The same bytes stored in `Shared` and in `ReportDeliveries` (RS67) | `DeleteAsync` and `UnpinAsync` with `ContentArea.Shared`; then the bytes are deleted from `ReportDeliveries` | With `Shared`, delete and unpin throw `ArgumentException`, and nothing is deleted. After the delete from `ReportDeliveries`, the shared copy stays and reads back whole (R2-m3) |

### M. Web (`web/src`: vitest, and Playwright on the mock)

| # | Given | When | Then |
| --- | --- | --- | --- |
| EX80 | TB March shown (en), the address with `knownAt` | *Download* → *Excel (.xlsx)* | `GET /reports/run/TB/export?format=xlsx&from=2026-03-01&to=2026-03-31&knownAt=…&language=en` with the company header; saved as `TB-2026-03-01-2026-03-31.xlsx` (the `Content-Disposition` name); the button is busy meanwhile. In the et UI: `language=et`, and the menu reads *Laadi alla* |
| EX81 | The G/L detail and aged pages | *Download* → each item | Their export routes, with `from`, `to`, `accounts` and `dimension`, or `asOf` and `buckets`, and `format` `xlsx`, `csv` or `parquet` |
| EX82 | `/views/open-item.list?partyKind=customer&status=open&sort=dueDate&q=Acme` | The toolbar's *Download* → *CSV (.csv)* | `GET /views/open-item.list/export?format=csv&language=en&partyKind=customer&status=open&sort=dueDate&q=Acme`. A form view has no *Download* |
| EX83 | — | Build the web app; refuse an export | `web/src/reports/csv.ts` is gone with its tests (*Tests that change*), and no file is built in the browser. A refused export (`export.too-many-rows`) shows its message in the page's error area |
| EX84 | The menu | Keyboard | The button has `aria-haspopup="menu"` and the items `role="menuitem"`. Arrows move, Enter picks, and Escape closes the menu and returns focus to the button |
| EX85 | Mari in companies Demo and Demo 2, with Demo 2 current; a company Other without her | Open `/reports/run/TB?company={Demo's id}&…`; then the same while Demo is current; then `?company={Other's id}` | Demo becomes current, `company` leaves the address (replace), and the page says *Switched to Demo.* (m16). Then no notice. Then *This link is for a company you cannot open.*, and nothing runs |
| EX86 | E1–E5 | Open EX50's B5 link; then a link with `version=1` to a definition now at version 2; then one with `explainRow=NOPE` | TB runs known at 2026-05-01T10:00:00Z, and the explain dialog of (`ACCOUNTS:1000`, `OPENING`) opens with 2500.00 and E1's line. The version 1 link runs version 1 (`version=1` in the request) and shows the version notice with *Show the current version*, which runs it without `version` (m17). `explainRow=NOPE` shows the missing-cell notice |
| EX87 | E1–E5 | Open `/explain?entry=4&line=0`; then `/explain?document=PAY-1` | The explain panel, full page, for the journal line; then for the document. An unknown entry shows the explain read's error message |
| RS80 | Mari on TB March (`reporting.send-report-pack` permitted) | *Send by email*: pick Olev, Excel, a note → *Send* | `POST /reports/send` with one item {`statement`, `TB`, from, to, `xlsx`}, and the page's `knownAt` when the address has one. *Sent to 1 person*; in et *Saadetud 1 inimesele* |
| RS81 | The same | Pick Siim and Olev → *Send* | The 400's `recipients[0]` error shows on Siim's chip: *This person may not read reports in this company.* |
| RS82 | Siim | The TB page | No *Send by email* and no *Schedule…* |
| RS83 | Mari on aged receivables | *Schedule…*: name `Nõuded iganädalaselt`, weekly on Monday at 08:00, period *Today*, Excel, Olev and Mari → *Save* | The code becomes `nouded-iganadalaselt`. First `POST /reports/send/simulate`, then `reporting.schedule-report` with the recurrence `0 8 * * 1` in the company's zone and the item {`aged-receivables`, `today`, `xlsx`} |
| RS84 | The period choices | Open *Schedule…* on a period report; on an as-of report | Period kind: *Today*, *Yesterday*, *Last week*, *Last month*, *This month so far*, *Last quarter*, *This year so far*, *Last closed period*. As-of kind: *Today*, *Yesterday*, *End of last week*, *End of last month*, *End of last quarter*, *End of the last closed period*. In et as the labels table says |
| RS85 | RS50 | *Report schedules* → `weekly-receivables` → *Change* | The form of `reporting.schedule-report`, filled from the record. Unticking *Enabled* and saving pauses the schedule |
| RS86 | Mari (`reporting.read`, `reporting.send`); Siim | The Finance menu | Mari sees *Report deliveries* and *Report schedules*; Siim sees neither |
| RS87 | RS30 | Open the delivery | Its files and recipients, and the *Files (.zip)* button |

### N. Contracts (`tests/NewDay.Contracts.Tests`, `tests/NewDay.Architecture.Tests`, `tests/NewDay.Plugins.Tests`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| EX90 | The shipped distribution | Generate the contracts | `reporting.send-report-pack`, `reporting.schedule-report`, their events, `reporting.delivery-files-expired`, `email.files-requested`, the two list rows and the `reporting.report-period` slot's request and result are in `contracts/` and in `docs/system/reference/` (generated). `prepared` is in no input schema. Both commands carry `x-feature` `reporting.report-mail` (decision 17). `email.send-files` and `reporting.expire-delivery-files` have no route and no tool. The generated `reporting.send-report-pack` tool's description points to `send_report_pack` (m18) |
| EX91 | The same | `McpParity.Check` | Every new route has its tool, with no new allow-list entry |
| EX92 | The same | The architecture tests | The new code names no country code, authority or format; `ExportWriter` and the reporting handlers and reactors do no I/O. Only `ReportDeliveryRetention` calls `ContentStore.DeleteAsync` and `UnpinAsync` (R2-m3). Every decimal member of a shipped list row (the row type of an installed grid view) carries `[Money]` or `[Scale(n)]` (R2-m6) |
| EX93 | A signed partner package whose manifest declares a `Provider` hook on `company.member-access` | `ExtensionPackageVerifier.Verify` | Refused `extensions.invalid-manifest` (`hooks`, rule `slot-host-only`, args `slot` `company.member-access`). The same package with its hook on another slot verifies (R2-m2) |

## Invariants (property tests)

| # | Property |
| --- | --- |
| EX-I1 | **Export values equal the report's, to the cent.** Over random balanced journals, definitions, dimension filters and open items (EUR and USD), in every format: the file's data rows, read back, equal the result's rows in order and count. Labels are equal; every amount equals its decimal (xlsx number cells read as decimals of 15 significant digits, numbers written as text parse exactly); every date is equal. No writer rounds: a value that does not fit its declared scale is refused, never changed |
| EX-I2 | CSV round trip: parsing any file the writer made as RFC 4180 gives back the visible cells. A text cell has the leading `'` exactly when it starts with `=`, `+`, `-`, `@`, TAB or CR |
| EX-I3 | Parquet round trip: every field's values equal the cells, hidden columns included (timestamps to the microsecond) |
| EX-I4 | Links reproduce cells: for every statement amount cell, running the report with its link's parameters and taking (`explainRow`, `explainColumn`) gives the cell's amount, and its explanation's lines total it (R93). This holds with postings committing during the export and within the 5 seconds before it (EX28): the link's `knownAt` is the instant the file was read as known at |
| EX-I5 | A G/L detail file's opening, debit, credit and closing per account equal TB's at the same instant (R94), and each account's last running balance equals its closing |
| EX-I6 | Caps: for any cap c (`ExportLimits`) and any table of n rows, a format writes the file when n ≤ c and refuses `export.too-many-rows` when n > c, having read at most c + 1 rows |
| RS-I1 | Relative periods: for every date D from 2000 to 2100 and every period, `to ≤ D`, and `from ≤ to` when there is a `from`. `last-week` is the 7 days, Monday to Sunday, before D's ISO week, so the `last-week` periods of consecutive weekly occurrences tile the calendar with no gap or overlap. `last-month` and `last-quarter` are whole calendar months and quarters; `month-to-date` starts on the 1st |
| RS-I2 | **Never wider.** Over random roles, permission sets, stored scopes, memberships, address flags and recipients, changed at random points between preparation and commit: an occurrence or a send commits a delivery only when the sender is a person who may read reports (now, and within the stored scopes) and every recipient is an active member person with `reporting.read`, the prepared sign-in address and no flag on it. Otherwise it is refused, and no delivery or message of it exists. (Content and pins of refused or failed tries may remain in the store, referenced by no event.) |
| RS-I3 | One message per recipient per delivery, with ids derived from the tenant, company, delivery and recipient. A repeated command or occurrence adds nothing, and replay rebuilds identical delivery and message states |
| RS-I4 | Simulate equals commit for `email.send-files` (S1), `reporting.send-report-pack` (S2), `reporting.schedule-report` with its follow-ups (S6) and `reporting.expire-delivery-files` (S9). Each increment checks it for the commands it adds |
| RS-I5 | A delivery's CSV and Parquet files equal the export routes' bytes for the same resolved item at the prepared `knownAt` (statements and the G/L detail). A retry that finds a manifest sends exactly the manifest's files |
| RS-I6 | The two checks agree. On PostgreSQL (Testcontainers), with memberships, roles and permission sets made through the identity commands and generated to include role and set names another tenant owns, revoked members, wildcard patterns and roles limited to other companies: the slot `company.member-access` answers `Allowed` for a person and an operation exactly when `AuthorizeAsync` allows that person the operation in the company (R2-m1) |

## Simulate

- Exports are reads, and write nothing (their temporary files are deleted).
- `reporting.send-report-pack`, `reporting.schedule-report` (with its kernel follow-ups), `email.send-files` and
  `reporting.expire-delivery-files` simulate like any command, through the same handlers: the same events and
  follow-ups, nothing written. The worker sees only committed events, so nothing is sent.
- `POST /reports/send/simulate` (MCP `simulate_report_pack`) runs the whole preparation but stores and pins nothing,
  then simulates. It answers the events and the files' names, media types, lengths and hashes. It never waits for the
  export gate: it takes it for each item with `TryEnter`, and answers `503 export.busy` when it is taken (R2-m7). The
  *Schedule…* dialog uses it to check a pack before saving.
- **Agents may simulate** (M1). An agent's simulation of a send or a schedule answers the refusal
  `report-pack.person-only` together with every other error and the prepared files, so an agent can check a pack and
  leave the sending to a person.
- An occurrence is not simulated; the kernel's `schedule.record-run` simulates as before.

## Replaceable rules (#549, ADR 0041)

| Slot | Request → result | Built-in | Check |
| --- | --- | --- | --- |
| `reporting.report-period` (a decision rule) | `ReportPeriodRequest(CompanyId Company, RelativePeriod Period, ReportParameterKind Parameters, DateOnly Date, DateOnly? FiscalYearStart, DateOnly? LastClosedPeriodStart, DateOnly? LastClosedPeriodEnd)` → `ReportPeriod(DateOnly? From, DateOnly To)` | The calendar of RS1–RS3: ISO weeks from Monday; calendar months and quarters; `year-to-date` from the fiscal year's start; `last-closed-period` from the request's facts; for `as-of`, the period's last day and no `from`. Pure, no reads | `from ≤ to`, and no `from` for `as-of`; otherwise `kernel.rule-result-invalid` |

- **How the preparation asks.** It gathers the facts: the fiscal year containing D, and the latest soft-closed or
  closed period ending on or before D. It then asks through a read-side rule session over committed state, built as
  `PlanningReadScope` in `ServerApp.cs` builds one for the planning and follow-up inputs (`ReadSideRules.For`, the
  occurrence's date as today), and as `AnnualReportReads` asks `annual-report.line`.
- **Bindings.** A company can bind another provider, for example weeks from Sunday or a 4-4-5 calendar.
- **Not decision rules**, so not replaceable: who may send or receive (security semantics); formats, captions, layouts
  and e-mail text (presentation); the caps, budgets and retention (operating limits).
- **`company.member-access`** (section 10) is a host-filled seam, not a decision rule: like `company.member`, it
  reports identity facts and is not offered for binding.

## API and MCP parity

Every action in the web app has its REST route and MCP tool (the table in section 8):

- the downloads are `export_*` tools, which answer files of up to 10,485,760 bytes as embedded resources and point to
  the REST route for larger ones;
- *Send by email* is `send_report_pack`, and its check is `simulate_report_pack`;
- *Save* in the schedule dialog, and *Change* on the record, are the generated `reporting.schedule-report` tool;
  pausing is the same tool with `enabled` false;
- the lists and records are the generic query and record tools, and a delivery's files are `download_report_delivery`;
- a link's target is `run_report` (with `version`), `explain_report_cell` or the kernel's explain tool.

A person over MCP can do all of it. An agent gets the same files as a person, except that untrusted list text is
redacted (EX44); it may simulate sends and schedules but not commit them (`report-pack.person-only`, as `email.send`,
until #32). `McpParity.Check` passes with no new allow-list entry (EX91).

## Personal data

Every member this spec adds, classified (m8). Each event carries the same attributes as its command (R2-m10). *Workforce
data* is the personal data of members and users, which the personal-data spec leaves to its increment 3 and marks
`[UnattributedPersonalData]`. No member holds text from outside the company, so none is `[UntrustedText]`; *company
text* is `[AgentVisible(TrustReasons.CompanyText)]`.

| Record | Members | Personal data | Trust (what an agent sees) |
| --- | --- | --- | --- |
| `SendReportPack`, `ReportPackMade`, `ScheduleReport`, `ReportScheduleSaved` | `CommandId`, `DeliveryId`, `Code`, `Items` (kinds, codes, periods, dates, instants, dimension filters, account selectors, buckets, formats), `Language`, `Recurrence`, `Enabled`, `Created` | none | trusted: codes, numbers, dates |
| the same | `Name` | none: a name a person gives the pack | company text |
| the same | `Recipients` | person ids: references to members, not marked, as inventory's `CountedBy` | trusted ids |
| the same | `Note` | `[UnattributedPersonalData]`: free text of the sender | company text |
| `PreparedReportPack` | `Date`, `ReadAt`, `Schedule`, `Occurrence`, `WebOrigin`, `Manifest` | none | trusted |
| the same | `CompanyName` | none: the company's own name | company text |
| `PreparedReportFile` | `Item`, `FileName` (built from codes and dates), `MediaType`, `Sha256`, `Length`, `From`, `To`, `KnownAt`, `ReadAt`, `JournalPosition`, `DefinitionVersion` | none | trusted |
| the same | `Parties` | references (`PartyRef`) to parties, who may be natural persons: not personal data themselves, as a journal line's party is not; they let an erasure find the delivered files that name a subject | trusted references |
| `PreparedRecipient`, `PreparedSender` | `Person` | a member id, as `Recipients` | trusted id |
| the same | `Name`, `Email` | `[UnattributedPersonalData]`: workforce data copied for one delivery | company text |
| `SendFilesEmail`, `FilesEmailRequested` | `CommandId`, `MessageId`, `Language`, `Files` (hash, length, file name, media type), `Source` (kind and id) | none | trusted |
| the same | `ToPerson` | a member id | trusted id |
| the same | `To`, `ReplyTo` | `[UnattributedPersonalData]`, as on `email.requested` | trusted (addresses of members) |
| the same | `FromName`, `Subject` | none: the company's name; a subject built from the pack's name, the company and the date | company text |
| the same | `Body` | `[UnattributedPersonalData]`: holds the note and the sender's name | company text |
| `ExpireDeliveryFiles`, `DeliveryFilesExpired` | `CommandId`, `DeliveryId`, `Date` | none | trusted |
| `MemberAccessRequest`, `MemberAccess` (a slot's answer, never stored) | `Company`, `PersonId`, `Operation`, `Status`, `Allowed` | none stored | read inside handlers only |
| the same | `SignInEmail` | workforce data, never stored by the slot; the pack copies it into `PreparedRecipient.Email` and `PreparedSender.Email`, marked there | read inside handlers only |
| `report-delivery.list`, `report-schedule.list` rows | `recipients`, `sentBy`, `runAs` (names) | workforce data, rendered from the marked members and identity at read time | company text |
| the same | every other column | none | trusted |

- **Error args** never hold a name (currencies §8.1, decision 1), so recipient errors carry only the person's id.
- **Delivered files** may hold party names (customers who are persons) and line descriptions, as the report on screen
  does. They are renders of the books, stored by hash. Each file records the parties it names (`Parties`).
- **Erasure does not reach a delivered file that names several parties** (M8). The personal-data spec's increment 2
  deletes the renders of a subject's own documents at erasure; a report snapshot is not one subject's document, and it
  is neither changed nor deleted when one of its parties is erased. It is deleted with its delivery when the
  retention ends (section 11, 400 days). This is a known limit, recorded as an erratum in
  `docs/specs/slice-4/personal-data.md` (*Known limits*) in this change. The design doc instead encrypts such evidence
  with the person's key, so that erasure deletes the key: question 3 asks Villem, and the erratum follows his
  answer (R2-M3).
- **Exports on demand** are not stored: their temporary files are deleted when the answer ends.

## Errors

| Code | Field | Rule | Args |
| --- | --- | --- | --- |
| `export.format-invalid` | `format` | `format-known` | — |
| `export.language-invalid` | `language` | `language-supported` | — |
| `export.too-many-rows` | `format` (in a pack, `items[i].format`) | `xlsx-row-limit`, `row-limit` | `limit` |
| `export.view-not-found` | `id` | `view-exists` | — |
| `export.view-not-a-list` | `id` | `view-is-grid` | — |
| `export.filter-required` | the filter | `required-filter-given` | — |
| `export.busy` (503, `Retry-After: 10`) | — | `one-export-at-a-time` | — |
| `export.too-large-for-mcp` | — | `mcp-file-size` | `max`, `route` |
| `report.version-not-found` | `version` | `version-exists` | `version` |
| `report-pack.person-only` (403 at `POST /reports/send`) | — | `person-only` | — |
| `report-pack.name-required` | `name` | `name-required` | — |
| `report-pack.no-items` / `too-many-items` | `items` | `at-least-one-item` / `at-most-10-items` | — |
| `report-pack.report-invalid` | `items[i].code`, `items[i].report` | `statement-has-code`, `code-only-for-statements`, `report-exportable` | — |
| `report-pack.period-invalid` | `items[i].period`, `.from`, `.knownAt` | `period-or-dates`, `from-not-after-to`, `as-of-takes-one-date`, `known-at-with-dates` | — |
| `report-pack.item-invalid` | `items[i].accounts`, `.buckets`, `.dimensions` | `accounts-only-for-gl-detail`, `buckets-only-for-aged`, `dimensions-not-for-aged` | — |
| `report-pack.no-recipients` / `too-many-recipients` | `recipients` | `at-least-one-recipient` / `at-most-20-recipients` | — |
| `report-pack.recipient-repeated` | `recipients[j]` | `recipients-distinct` | — |
| `report-pack.recipient-not-permitted` | `recipients[j]` | `recipient-reads-reports` | `person`; on a schedule the suggestion `reporting.schedule-report` |
| `report-pack.recipient-not-a-person` | `recipients[j]` | `recipient-is-person` | — |
| `report-pack.recipient-without-email` | `recipients[j]` | `recipient-has-email` | `person` |
| `report-pack.recipient-address-blocked` | `recipients[j]` | `address-not-flagged` | `person`; on a schedule the suggestion `reporting.schedule-report` |
| `report-pack.member-changed` | `recipients[j]`, or none for the sender | `as-prepared` | `person` |
| `report-pack.reader-not-permitted` | `items` (`reporting.schedule-report`); none (the pack) | `saver-reads-reports`, `sender-reads-reports` | — |
| `report-pack.no-closed-period` | `items[i].period` | `closed-period-exists` | — |
| `report-pack.too-large` | `items` | `message-at-most-10-mb-encoded` | `bytes` |
| `report-pack.timed-out` | `items` | `prepared-in-time` | `seconds` |
| `report-pack.not-prepared` | — | `prepared-by-server`, `prepared-matches-request` | — |
| `report-schedule.not-a-report-schedule` | `code` | `schedule-sends-reports` | `code` |
| `report-delivery.files-expired` (410) | — | `within-retention` | `days` |
| `report-delivery.not-found` | `deliveryId` | `delivery-exists` | — |
| `email.recipient-not-member` | `to` | `recipient-is-member` | — |
| `email.file-missing` | — | `file-stored` | `sha256` |

Reused codes: `report.*` (field mapped into the item), `auth.not-permitted`, `auth.no-membership`, `auth.missing-scope`,
`feature.not-enabled` (403 at `POST /reports/send` and `/simulate`), `schedule.scope-not-granted`, `query.*`,
`contract.invalid-payload` (new rule `content-area-known`),
`kernel.rule-result-invalid`, `email.address-suppressed`, and `extensions.invalid-manifest` (new rule `slot-host-only`,
args `slot`).

| Code | Text (en) | Text (et) | Next step (en / et) |
| --- | --- | --- | --- |
| `export.format-invalid` | Choose Excel (xlsx), CSV or Parquet. | Vali Excel (xlsx), CSV või Parquet. | — |
| `export.language-invalid` | Choose English or Estonian. | Vali inglise või eesti keel. | — |
| `export.too-many-rows` | The file would have more than {limit} rows. | Failis oleks üle {limit} rea. | Narrow the period or the filters, or choose CSV or Parquet, which take more rows. / Kitsenda perioodi või filtreid või vali CSV või Parquet, mis mahutavad rohkem ridu. |
| `export.view-not-found` | There is no such list. | Sellist loetelu ei ole. | — |
| `export.view-not-a-list` | This view is not a list. | See vaade ei ole loetelu. | — |
| `export.filter-required` | This list needs this filter. | See loetelu vajab seda filtrit. | Give the filter a value. / Anna filtrile väärtus. |
| `export.busy` | Another export is being made. | Teist eksporti tehakse parajasti. | Try again in a few seconds. / Proovi mõne sekundi pärast uuesti. |
| `export.too-large-for-mcp` | The file is larger than MCP can carry ({max} bytes). | Fail on suurem, kui MCP edastada saab ({max} baiti). | Download it with {route}. / Laadi see alla päringuga {route}. |
| `report.version-not-found` | The report's definition has no version {version}. | Aruande definitsioonil pole versiooni {version}. | — |
| `report-pack.person-only` | Only a person can send or schedule reports. | Aruandeid saab saata või ajastada ainult inimene. | An agent can check them with a simulation. / Agent saab neid simulatsiooniga kontrollida. |
| `report-pack.name-required` | Name the reports you send. | Anna saadetavatele aruannetele nimi. | — |
| `report-pack.no-items` | Choose at least one report. | Vali vähemalt üks aruanne. | — |
| `report-pack.too-many-items` | Send at most 10 reports at a time. | Korraga saab saata kuni 10 aruannet. | — |
| `report-pack.report-invalid` | Choose a report from the list of reports. | Vali aruanne aruannete loetelust. | — |
| `report-pack.period-invalid` | Give either a period (such as last month) or dates. | Anna kas periood (näiteks eelmine kuu) või kuupäevad. | — |
| `report-pack.item-invalid` | This report does not take this setting. | Sellel aruandel seda valikut ei ole. | — |
| `report-pack.no-recipients` | Choose at least one recipient. | Vali vähemalt üks saaja. | — |
| `report-pack.too-many-recipients` | Send to at most 20 people at a time. | Korraga saab saata kuni 20 inimesele. | — |
| `report-pack.recipient-repeated` | This person is already a recipient. | See inimene on juba saajate seas. | — |
| `report-pack.recipient-not-permitted` | This person may not read reports in this company. | See inimene ei tohi selle ettevõtte aruandeid vaadata. | Remove the recipient, or give them the right to read reports. / Eemalda saaja või anna talle aruannete vaatamise õigus. |
| `report-pack.recipient-not-a-person` | Reports can only be sent to people. | Aruandeid saab saata ainult inimestele. | — |
| `report-pack.recipient-without-email` | This person has no e-mail address. | Sellel inimesel pole e-posti aadressi. | — |
| `report-pack.recipient-address-blocked` | This person's e-mail address is blocked after a bounce or complaint. | Selle inimese e-posti aadress on pärast tagastust või kaebust blokeeritud. | Remove the recipient, or have the address's flag cleared. / Eemalda saaja või lase aadressi märge eemaldada. |
| `report-pack.member-changed` | This person's access or e-mail address changed while the reports were being prepared. | Selle inimese õigused või e-posti aadress muutusid aruannete koostamise ajal. | Send again. / Saada uuesti. |
| `report-pack.reader-not-permitted` | You may not read reports, so you cannot send them. | Sa ei tohi aruandeid vaadata, seega ei saa sa neid ka saata. | — |
| `report-pack.no-closed-period` | No period is closed yet. | Ühtegi perioodi pole veel suletud. | Choose another period, or close one. / Vali muu periood või sulge periood. |
| `report-pack.too-large` | The files are larger than 10 MB together, as an e-mail. | Failid on e-kirjana kokku suuremad kui 10 MB. | Send CSV, or fewer or smaller reports. / Saada CSV või vähem või väiksemaid aruandeid. |
| `report-pack.timed-out` | The reports took longer than {seconds} seconds to prepare. | Aruannete koostamine võttis üle {seconds} sekundi. | Send CSV, or fewer or smaller reports. / Saada CSV või vähem või väiksemaid aruandeid. |
| `report-pack.not-prepared` | Reports are sent with POST /reports/send or on a schedule. | Aruanded saadetakse päringuga POST /reports/send või ajakavaga. | — |
| `report-schedule.not-a-report-schedule` | Schedule {code} does other work than sending reports. | Ajakava {code} teeb muud tööd kui aruannete saatmine. | Choose another code. / Vali teine kood. |
| `report-delivery.files-expired` | The files of this delivery were deleted after {days} days. | Selle saatmise failid kustutati {days} päeva järel. | Send the reports again. / Saada aruanded uuesti. |
| `report-delivery.not-found` | There is no such delivery. | Sellist saatmist ei ole. | — |
| `email.recipient-not-member` | This address is not the sign-in address of a member of the company. | See aadress ei ole ettevõtte liikme sisselogimisaadress. | — |
| `email.file-missing` | A file of this message is missing from the store. | Selle kirja fail on hoidlast puudu. | — |

## Web labels (en / et)

| Key | en | et |
| --- | --- | --- |
| Download menu | Download | Laadi alla |
| Its items | Excel (.xlsx) · CSV (.csv) · Parquet (.parquet) | Excel (.xlsx) · CSV (.csv) · Parquet (.parquet) |
| Send button / dialog | Send by email / Send report | Saada e-postiga / Saada aruanne |
| Fields | Recipients · Format · Language · Note | Saajad · Vorming · Keel · Märkus |
| Buttons | Send · Save · Cancel | Saada · Salvesta · Loobu |
| Sent | Sent to 1 person / Sent to {n} people | Saadetud 1 inimesele / Saadetud {n} inimesele |
| Schedule button | Schedule… | Ajasta… |
| Schedule fields | Name · Code · Repeat · Time · Period · Enabled | Nimi · Kood · Kordus · Kellaaeg · Periood · Lubatud |
| Repeat | Daily · Weekly on {weekday} · Monthly on day {n} | Iga päev · Igal nädalal: {weekday} · Igal kuul kuupäeval {n} |
| Periods (period kind) | Today · Yesterday · Last week · Last month · This month so far · Last quarter · This year so far · Last closed period | Täna · Eile · Eelmine nädal · Eelmine kuu · Selle kuu algusest · Eelmine kvartal · Aasta algusest · Viimane suletud periood |
| Periods (as-of kind) | Today · Yesterday · End of last week · End of last month · End of last quarter · End of the last closed period | Täna · Eile · Eelmise nädala lõpp · Eelmise kuu lõpp · Eelmise kvartali lõpp · Viimase suletud perioodi lõpp |
| Code exists | This changes the schedule {name}. | See muudab ajakava {name}. |
| Lists | Report deliveries · Report schedules | Aruannete saatmised · Aruannete ajakavad |
| Record action | Change | Muuda |
| Delivery download | Files (.zip) | Failid (.zip) |
| Files expired | Files expired on {date} | Failid kustutati {date} |
| Link tips | Open the explanation in New Day · Open in New Day | Ava selgitus New Day's · Ava New Day's |
| Explain page | Explanation | Selgitus |
| Company switched | Switched to {company}. | Ettevõte vahetatud: {company}. |
| Company not open | This link is for a company you cannot open. | See link on ettevõtte kohta, mida sa avada ei saa. |
| Version notice | This is version {then} of the report's definition; the current version is {now}. | See on aruande definitsiooni versioon {then}; kehtiv versioon on {now}. |
| Version button | Show the current version | Näita kehtivat versiooni |
| Missing cell | This cell is not in the report any more. | Seda lahtrit aruandes enam ei ole. |
| New column captions | Days overdue · In currency | Päevi üle tähtaja · Valuutas |

## Dependencies

| Package | Licence | Why | Notes |
| --- | --- | --- | --- |
| DocumentFormat.OpenXml 3.x | MIT | Excel files: the Open XML SDK, one of the two libraries the design doc names | Brings DocumentFormat.OpenXml.Framework (MIT), which brings the NuGet package System.IO.Packaging 8.0.x (MIT). The writer does not use System.IO.Packaging (section 1), but it ships with the SDK, so the notices list it (R2-m9). No fonts, so nothing outside the allowed licences ships |
| Parquet.Net 6.x | MIT | Parquet files (the design doc names it) | Brings CommunityToolkit.HighPerformance (MIT), K4os.Compression.LZ4 (MIT), Microsoft.IO.RecyclableMemoryStream (MIT), Snappier (BSD-3-Clause) and ZstdSharp.Port (MIT) |

- **Not used: ClosedXML** (B1). It is MIT, but its assembly embeds the Carlito fonts, which are OFL-1.1, and
  `documents.md` (lines 287–289) already kept OFL out of shipped code. SixLabors.Fonts, which came with it, goes too:
  the Open XML SDK needs no font engine.
- **K4os.Compression.LZ4.** If its package names its licence only by a URL that `tools/third-party-notices.py` does not
  know, as the review expects, the script's `check` fails on it. Increment E8 then has a person read the licence (MIT)
  and adds it to the script (`LICENCE_BY_URL`, or `REVIEWED_LICENCE_FILES` by the file's hash, lines 55–70) in the
  same PR (m3).
- ZIP files, and the xlsx package, use `System.IO.Compression`, which is part of .NET.
- Increments E2 and E8 regenerate `THIRD-PARTY-NOTICES.md` and `src/NewDay.Server/THIRD-PARTY-LICENSES.txt`.
- Each PR lists its new packages with their licences and reasons, and adds them to the licence comment in
  `Directory.Packages.props`.

## Changes to other specs and documents

- **The design doc** (`docs/design/documents-reporting-migration.md`). This PR does not change it: a change to it is
  Villem's. This spec departs from it twice:
  - *Excel export* names ClosedXML for formatted workbooks and the Open XML SDK for very large G/L details. This spec
    writes every workbook with the Open XML SDK (decision 2, B1).
  - *Attachment and evidence storage* keeps stored files under WORM retention for seven years, with personal data
    encrypted by the person's key. This spec keeps delivered report files 400 days, without per-person keys (decision
    16, R2-M3). Question 3 asks Villem; his answer settles the design doc's text.
- **`reports-and-navigation-ui.md`.**
  - RN51: *Download CSV* becomes the *Download* menu (EX80), and the server makes the file.
  - The et CSV uses `,` and `.` like en (decision 3), reversing the orchestrator's choice of 2 Dec (#194, archive
    item 98) on open question 7.
  - The aged CSV gains item rows and the *Document*, *Due date*, *Days overdue*, *Currency* and *In currency* columns
    (block B).
  - The file names stay.
  - Its *Not in this change* loses "scheduling and e-mailing reports" and "Excel files".
- **`slice-4/reporting.md`.**
  - *Not in this slice*: the Excel, CSV and Parquet exports, scheduling and distribution (`reporting.schedule-report`)
    and report snapshots are done here; XBRL is the annual report's.
  - `GlDetailPage` gains `KnownAt`, `AgedReport` gains `JournalPosition` (m9), and `GET /reports/run/{code}` and
    `run_report` take `version` (m17).
- **`slice-4/email.md`.** *Not in this slice*: "scheduled report mail" is done here, through `email.send-files`, which
  mails only a member's sign-in address and has its own daily budget of 50 (m13). One recipient per message and
  plain-text bodies stay.
- **`slice-4/feature-flags.md`.** *Test data* says that no shipped command is flagged yet; with S2 one is (decision 17).
- **`slice-4/personal-data.md`.** An erratum under *Known limits*, made in this change: erasure does not reach delivered
  report files that name several parties; they expire with the delivery (M8). It follows Villem's answer to question 3,
  and changes with it.
- **ADR 0062** (`docs/adr/0062-scheduled-inputs-store-content.md`, new in this change): an `IScheduledInput` may store
  and pin content by hash, never kernel state, and only waiting for a shared resource before its work starts is
  transient. `Schedules.cs`'s doc comment on `IScheduledInput` says so when increment S3a lands.
- **ADR 0063** (person-only commands, on its own branch for #813): `reporting.send-report-pack` and
  `reporting.schedule-report` do not carry `[RequiresSignedInPerson]` (sections 5 and 6, R2-m8).
- **`docs/system/`.** Each increment updates the pages it changes:
  - `components/Contracts.md`: the export writers, the gate and the list export route;
  - `Modules.Reporting.md`: the export routes, packs, schedules, deliveries, retention, the slot and the scope;
  - `Modules.Documents.md`: `email.send-files`, its budget, and the content store's areas, listing and deletion;
  - `Host.md`: `Web:Origin`, `reporting.send`, the `company.member-access` provider, and the local folder store's
    listing and conditional delete;
  - `Kernel.Abstractions.md`: `IBlobStore`'s listing and conditional delete;
  - `Kernel.md`: the slot and the input note;
  - `Plugins.md`: the verifier keeps `company.member-access` for the host;
  - `Web.md`.

  `reference/` is regenerated.

### Tests that change

These approved tests test code this change removes or reverses (m1). They are removed or changed in the increment
named, and their cases live on in this spec's scenarios.

| Test | Increment | What happens |
| --- | --- | --- |
| `web/src/reports/csv.test.ts` | E6 | Removed with `csv.ts`. Its en cases are EX3, EX5, EX27 and EX30 on the server; its et cases (`;`, a decimal comma) are reversed by decision 3; `csvFileName` is the server's file names (EX20, EX26, EX29) |
| `web/src/reports/csv.injection.test.ts` | E6 | Removed with `csv.ts`. Its four cases (a label `=1+1`, a party `@SUM(A1)`, a description `+cmd` and a document `-2+3`, a leading TAB with quoting) are ported to EX5 (the writer) and EX43 (a list), in en and et alike |
| `web/src/reports/StatementReportPage.test.tsx`, *RN50, RN51 print and CSV* | E6 | The *Download CSV* button test becomes the *Download* menu's (EX80) |
| `web/src/reports/reportPages.review.test.tsx`, *M2 the G/L detail CSV and printout are never silently partial* | E6 | The CSV half goes: the server's export reads every line (EX26, EX28). The printout half stays |

## Increments

Each increment is one PR with its scenarios, its `docs/system` pages, fast CI green, and the code reviewer's findings
resolved. Every one regenerates the contracts and keeps EX90–EX92 green for what it adds. The split of E3, E4 and S3
follows the review (m20). Only S9 waits for Villem's answer to question 3. The others go ahead: S3a stores the files
and nothing deletes them until the answer, and sending stays behind a preview feature that is off by default
(decision 17). In live it is not turned on before the answer.

| # | Increment | Scenarios | Size | After |
| --- | --- | --- | --- | --- |
| E1 | The export model, `ExportLimits`, the gate, and the streaming CSV writer (`src/NewDay.Contracts/Export/`) | EX3–EX5, EX8, EX12, EX14–EX16, EX19 (CSV), EX-I2, EX-I6 | 2 h | — |
| E2 | The Excel writer: the package written part by part with `ZipArchive` and `OpenXmlWriter` (inline strings, fixed styles, widths by character count); notices, with System.IO.Packaging | EX1, EX2, EX6–EX15 (xlsx), EX18 | 2–3 h | E1 |
| E3a | Statement exports: the adapter, the route and `export_report`, the temporary-file answer, `Pending` and its coverage test | EX20–EX25, EX34, EX35, EX37–EX39 | 2 h | E2 |
| E3b | G/L detail and aged exports: `GlDetailPage.KnownAt`, `AgedReport.JournalPosition`, their adapters, routes and tools, the MCP size limit | EX26–EX33, EX36, EX-I1, EX-I5 | 2–3 h | E3a |
| E4a | List exports: `GET /views/{id}/export`, the read, columns, title and refusals; `[Money]` or `[Scale(n)]` on every decimal list-row member, with its architecture test | EX40–EX42, EX45–EX47, EX49, EX92 (scales) | 2–3 h | E2 |
| E4b | List exports over MCP and for agents: `export_list`, redaction, the MCP size limit | EX43, EX44, EX48 | 1–2 h | E4a |
| E5 | Explain links on the server: `Web:Origin` (https), the link builders and limits, `version` on runs | EX50–EX57, EX-I4 | 2–3 h | E3b, E4a |
| E6 | Web downloads: the *Download* menus on report pages and lists; `csv.ts` and its tests removed (*Tests that change*); mock routes | EX80–EX84 | 1–2 h | E3b, E4a |
| E7 | Web link landing: `?company=` with its notice, `/explain`, and `explainRow` / `explainColumn` / `version` on the report page | EX85–EX87 | 2 h | E5 |
| E8 | The Parquet writer and `format=parquet` everywhere; the K4os licence mapping; notices | EX17, EX60–EX65, EX-I3 | 2 h | E3b, E4a |
| S0 | The member-access slot: `MemberAccessRequest`, `MemberAccess`, `KernelSlots.CompanyMemberAccess`, the host's `IdentityMemberAccess` (answering with authority, on the identity handlers' reads), the verifier's refusal, the test kernel's provider | RS12, RS-I6, EX93 | 2 h | — |
| S1 | E-mail with files (documents): `ContentArea` and the content store's areas; `email.send-files` with its member check, `email.files-requested`, the worker, the files budget, list rows | RS60–RS67, RS-I4 (its command) | 2–3 h | S0, #854 |
| S2 | Packs: the model, the `reporting.report-period` slot, the `reporting.send-report-pack` handler (persons only, member checks), the delivery record, the e-mail reactor and texts; the command's preview feature (decision 17) | RS1–RS11, RS-I1, RS-I3, RS-I4 (its command) | 2–3 h | E1, S0, S1, #854 |
| S3a | The preparation and the scheduled input: the preview feature checked first (decision 17), authorise, blocked addresses, periods, reports one by one, the running size, the manifest pin, the gate per item and the time limit; ADR 0062's doc comment; scheduled delivery end to end (#96's *Done when*). The files are kept: nothing deletes them until question 3 is answered | RS30–RS35, RS38, RS39, RS39a, RS39b, RS39c, RS-I5 | 2–3 h | E3b, S2 |
| S3b | The `reporting.send` scope and seed; the saver's rights end to end; report mail's daily budget in a delivery | RS37, RS40–RS48, RS-I2 | 2 h | S3a |
| S4 | Send now: `POST /reports/send` and `/simulate` (the preview feature checked first, persons only, the committed-id answer, the time limit) and their MCP tools; the approval race | RS20–RS29, RS29a, RS49 | 2–3 h | S3a |
| S5 | Deliveries: the list, the record, the ZIP download, MCP | RS70–RS74 | 2 h | S3b |
| S6 | `reporting.schedule-report` with its preview feature (decision 17), its reactor, the `report-schedule` record and `report-schedule.list` (question 1) | RS36, RS50–RS58, RS-I4 (its command) | 2–3 h | S3b |
| S7 | Web: the *Send by email* dialog | RS80–RS82 | 1–2 h | S4, E6 |
| S8 | Web: the *Schedule…* dialog, the two lists in the menu, and the delivery and schedule record pages | RS83–RS87 | 2–3 h | S5, S6, S7 |
| S9 | Delivery retention: `reporting.expire-delivery-files`, the daily pass by age, `IBlobStore`'s listing and conditional delete (and the local folder store's), `ContentStore.ListAsync`, `UnpinAsync` and `DeleteAsync` in the area, the expired record and the 410 | RS13, RS75–RS78, RS-I4 (its command) | 2–3 h | S5, question 3 |
| E9 | Export adapters and pack parameters for #95's reads; `Pending` emptied | EX37, EX38 with #95's kinds | 1–2 h | E3b, #95 |

## Tests

| Project | Scenarios |
| --- | --- |
| `tests/NewDay.Contracts.Tests` | EX1–EX19 on tables (the statement tables come from the reporting adapters once E3a lands; EX16–EX18 are `Measurement` tests, outside fast CI), EX60–EX65, EX90, EX91, EX-I2, EX-I3, EX-I6 |
| `tests/NewDay.Modules.Reporting.Tests` | Adapters and tables: EX1–EX4, EX23–EX33, EX37, EX38, EX50–EX54, EX57, EX60–EX62, EX65, EX-I1, EX-I4, EX-I5. Packs, schedules and deliveries: RS1–RS11, RS13, RS50–RS55, RS-I1, RS-I3, RS-I4 |
| `tests/NewDay.Modules.Documents.Tests` | RS60–RS67, RS-I4 for `email.send-files` |
| `tests/NewDay.Kernel.Tests` | RS12 (the test kernel's provider) |
| `tests/NewDay.Host.Tests` | EX20–EX22, EX34–EX36, EX39–EX49, EX55, EX56; RS12, RS20–RS49 with RS29a, RS39a, RS39b (a `Measurement` test, outside fast CI) and RS39c, RS56–RS58, RS70–RS78, RS-I2, RS-I5, RS-I6 (identity, scheduler, content store and the fake transport; PostgreSQL through Testcontainers where a scenario says so) |
| `tests/NewDay.Architecture.Tests` | EX38, EX92 |
| `tests/NewDay.Plugins.Tests` | EX93 |
| `web/src` (vitest), and Playwright on the mock | EX80–EX87, RS80–RS87 |

The test author writes these from this spec and the public signatures above. Fixture files (the expected CSV bytes and
the expected cell lists) are part of the tests. An xlsx is compared by its cells, formats, styles, links and settings,
never by its bytes. Tests set the caps, budgets, time limits and clocks they need (`ExportLimits`,
`Reporting:PackMaxEncodedBytes`, `Reporting:PackPreparationSeconds`, a fake `TimeProvider`) and test exactly at each
limit (m11). Before S6, a given that says a schedule was *saved through `reporting.schedule-report`* is set up with
the `schedule.create` that command issues (RS50).

## Not in this change

- **Agents sending or scheduling report mail** (M1). Agents may simulate; sending waits for the autonomy ladder (#32),
  as `email.send` does.
- **Scheduled lists.** Lists export on demand, but are not pack items (decision 12).
- **The Parquet feed** of the journal, dimension sets, accounts, parties and projects to storage the customer owns (the
  design doc). It needs storage credentials per company, a security choice for a later issue. Parquet downloads over
  REST and MCP serve BI tools now.
- **Channels other than e-mail:** the New Day inbox (the queue) and blob drop.
- **Recipients outside the company** (question 2).
- **The month-end pack on the period soft-close event** (the design doc). Schedules run on time only; event triggers are
  a kernel change for a later issue.
- **Aged reports as known at an instant.** They have no known-at axis, so a late occurrence reads open items as they
  are when it runs, and the file says when and up to which entry. The manifest makes a retry repeat its first try.
- **Exports over the caps:** xlsx past 100,000 rows, CSV and Parquet past 500,000. Narrower filters, or several
  periods, take more.
- PDF and XBRL exports (printing to PDF exists; XBRL is the annual report's).
- Formulas, charts and pivot tables in workbooks.
- List summaries (`X-Query-Summary`) as a total row, and a row count in A3.
- HTML e-mail, several recipients per message, a language per recipient.
- Sending a past delivery again (send it now instead).
- Deleting schedules (pause them; there is no `schedule.delete`).
- Per-person saved report parameters.
- A consistent snapshot across a list's pages: the export pages as a person does.
- Exports of #95's reads, until E9.

## Known limits

- **Erasure and delivered files** (M8). A delivered file that names several parties is not changed or deleted when one
  of them is erased; it is deleted when its delivery's retention ends (400 days). Each file records the parties it
  names, so a later increment can find them. Erratum in `docs/specs/slice-4/personal-data.md`, which follows Villem's
  answer to question 3.
- **Nothing is deleted until question 3 is answered.** The retention pass is increment S9. Until it is built, delivered
  files, their manifests and leftover content stay in the area `report-deliveries`.
- **Bulk list exports are not audited in release 1** (m22). A list export is a read, and reads are not audited; nothing
  records who exported which rows. Report deliveries are recorded (their events).
- **Leftover content.** Files and manifests of a preparation that was refused, failed or timed out stay in the content
  store's `report-deliveries` area, referenced by no event, until they are older than the retention (400 days); then
  the retention pass deletes them (R2-m4).
- **The aged journal position** says which journal entries had committed when the open items were read. An open-item
  change without an entry (an application undone) is not counted by it; the read instant is the complete reference.
- **One export at a time per server process.** A route or tool export, or a simulation, that finds the gate taken
  answers `503 export.busy`. A pack's preparation waits for the gate before each item, at most 60 seconds before its
  first; its items then share the gate with other exports, item by item.

## Questions for Villem

1. **Who may schedule and send report e-mail?** Today every schedule needs `setup.admin`, because a schedule runs
   commands as the person who saved it.
   - *Recommendation:* a new scope, `reporting.send`, given to the Bookkeeping set. With it, a person schedules report
     packs through `reporting.schedule-report` (the design doc's command) without administrator rights. Mail can go
     only to members who may read the reports, checked when each pack is prepared and again when it commits (the
     member-access slot), and such a schedule can only run `reporting.send-report-pack`. Agents never send.
   - *Alternative:* administrators only, through `schedule.create`. S6 is then dropped, and the *Schedule…* dialog is
     shown to administrators only; *Send by email* stays under `reporting.send`.
   - **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
     as recommended. A new scope, `reporting.send`, given to Bookkeeping. Agents never send. Sending a report should not
     need administrator rights.
2. **Recipients outside the company**, such as an external accountant, a bank or a board member without access. Mail
   to them leaves the company's access control, and the design doc asks for a policy approval.
   - *Recommendation:* not in release 1: members only. An external accountant is invited as a member with the reports
     right, which also lets the explain links work for them.
   - Later, external addresses per schedule, behind a policy approval, as the design doc says.
   - **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
     members only in release 1. Mail to outsiders leaves the company's access control.
3. **How long delivered report files are kept, and how erasure reaches them** (R2-M3). The design doc (*Attachment and
   evidence storage*) keeps every stored file under WORM retention, by default seven years from the end of the
   financial year, and encrypts evidence that holds personal data with the person's key, so that erasure deletes the
   key. It lists report snapshots among what the store holds.
   - *Recommendation:* delivered report files are kept 400 days (`Reporting:DeliveryRetentionDays`), in their own
     content area without WORM retention, and then deleted (section 11). A file that names several parties is exempt
     from erasure until it expires, and in release 1 so is a file that names one person; each file records the parties
     it names, so a later increment can find them. The books, the delivery's events and its record stay: the links in
     the files rerun the reports, and a pack can be sent again. A snapshot is a copy that went out by e-mail, not the
     books of record.
   - *Alternative:* encrypt each delivered file that names a single person with that person's key, so that erasure
     deletes the key, as the design doc says; such files then need no deletion to be erased. Files that name several
     persons still need either the exemption above or a key per person.
   - The erratum in `slice-4/personal-data.md` follows the answer. With the alternative, a later increment
     adds the encryption for files that name one person, and deals with such files stored before then. It changes what
     S1 (the e-mail worker reads each file and checks its hash), part of S3a (which stores the files) and S5 (the ZIP
     download reads them) built, and S9. The erratum then shrinks to files that name several persons.
   - **Waiting for Villem** (left open by the decision lead, 22 Dec 2026; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507), changed by its [amendment](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7949219863)):
     the recommendation departs from the design doc's retention and erasure rules. It holds back only increment S9 and
     turning the preview feature on in live (decision 17). S3a, S3b and S4–S8 go ahead, and the files are kept
     until the answer. Each file records the parties it names, so either answer stays possible.
