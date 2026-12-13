# Shop floor terminal and planning board (#154)

> Operator capture terminal and visual schedule planning board for Manufacturing (Release 3, issue #154).
> Both screens are dedicated `page` views registered by `NewDay.Modules.Manufacturing` under the **Manufacturing**
> navigation section and rendered by `web/` exclusively over existing server queries, records, and commands
> (`production.order-list`, `production-order`, `work-center.list`, `production.post-time`,
> `production.post-consumption`, `production.post-output`, `production.change-order`). The browser holds no business
> rules (ADR 0004): all validations, numbering, journal lines, and errors come from the server.

## 1. Navigation and views

| View id | Kind | Page | Route | Section | `navOrder` | Scope | En / Et |
|---|---|---|---|---|---:|---|---|
| `production.shop-floor` | `page` | `shop-floor` | `/manufacturing/shop-floor` | `manufacturing` | 15 | *(none)* | Shop floor terminal / Tootmistsehhi terminal |
| `production.planning-board` | `page` | `planning-board` | `/manufacturing/planning-board` | `manufacturing` | 25 | *(none)* | Planning board / Planeerimistahvel |

These two entries amend operations-web.md OW1/OW3 and production-web.md PW2: the Manufacturing section now reads
*Production orders* (10), *Shop floor terminal* (15), *Production postings* (20), *Planning board* (25), *Work in progress*
(30), ... (#734).

Both views are visible to every signed-in company member (no navigation scope). Individual actions inside each screen
are offered only when the session's `permitted(command)` allows them; the server remains the sole judge.

## 2. Shop floor terminal (`/manufacturing/shop-floor`)

Designed for fast operator capture on released production orders:

- **Order selector**: loads released orders via `production.order-list?status=released`, with a scan/search box that
  filters by order number, item number, or item description (pressing Enter selects an exact order match).
- **Order summary**: selecting an order reads `GET /records/production-order/{no}`, displaying order number, item,
  location, planned vs output quantity, component shortage warnings (`WarningList`), and a link to the full order
  record (`/records/production-order/{no}`).
- **Capture tabs**:
  1. **Time** (*Tööaeg*): lists the order's internal operations (`operationNo`, `workCenterCode`, actual / expected hours),
     lets the operator pick an operation, enter hours (with quick `+0.5`, `+1`, `+2` buttons), and submit
     `production.post-time`.
  2. **Consumption** (*Materjalikulu*): lists component lines (`lineNo`, `itemNo`, open / expected quantity, reserved,
     shortage), lets the operator pick a line, enter quantity (prefilled with remaining open quantity when positive) and
     optional lot or serial numbers, and submit `production.post-consumption`.
  3. **Output** (*Toodang*): lists output lines (`lineNo`, `itemNo`, output / planned quantity), lets the operator pick a
     line, enter quantity (prefilled with remaining planned quantity when positive) and optional lot or serial numbers,
     and submit `production.post-output`.
- **Posting date**: defaults to the company's today (`todayIn(company.timeZone)`), editable before posting.
- **Feedback**: every submission uses a fresh `commandId`. Refusals render via `ErrorDisplay`; accepted postings show
  the posted document number (`MP-n`), any returned warnings (`WarningList`), and immediately reload the order record.
- **Read-only mode**: when the user lacks the corresponding `production.post-*` permission, no submit button is rendered.

### Scenarios (Shop floor terminal)

| # | Given | When | Then |
|---|---|---|---|
| SF1 | Shipped views (`GET /views`) | Read Manufacturing navigation | `production.shop-floor` is a `page` view (`page: "shop-floor"`, `navOrder: 15`, no scope) with en/et titles and keywords |
| SF2 | Released orders `MO-1`, `MO-10` | Open `/manufacturing/shop-floor` | Both released orders appear in the order selector; the first order loads its record automatically |
| SF3 | SF2 | Type `MO-10` in the scan/search input and press Enter | `MO-10` is selected and its operations, components, and outputs are shown |
| SF4 | `MO-1` selected, user permitted `production.post-time` | Pick operation `10 · CNC`, click `+1 h`, click Post time | Executes `production.post-time` with `{ orderNo: "MO-1", postingDate, lines: [{ operationNo: 10, hours: 1 }] }`, shows posted document number, reloads order |
| SF5 | `MO-1` selected, user permitted `production.post-consumption` | Switch to Consumption tab, pick component line, enter quantity, click Post consumption | Executes `production.post-consumption` with line `componentLineNo` and numeric `quantity` (plus `lot` / `serials` when entered), shows posted number, reloads order |
| SF6 | `MO-1` selected, user permitted `production.post-output` | Switch to Output tab, enter quantity and lot `T-9`, click Post output | Executes `production.post-output` with `outputLineNo`, `quantity`, and `lot: "T-9"`, shows posted number, reloads order |
| SF7 | Server refuses a posting (e.g. `stock.insufficient`) | Submit capture | Error message renders via `ErrorDisplay`; no confirmation banner is shown |
| SF8 | `MO-86` with `reservation.short` warning | Select `MO-86` | Shortage warning renders via `WarningList` |
| SF9 | `accountant@dev` (no `production.post-*` permission) | Open `/manufacturing/shop-floor` | Released orders and their details are visible, with zero Post buttons offered |
| SF10 | Locale set to `et` | Open `/manufacturing/shop-floor` | Heading, tabs, labels, and buttons render in Estonian with no English prose |

## 3. Planning board (`/manufacturing/planning-board`)

Visual production schedule and work-center load widget over open production orders:

- **Orders & operations**: loads open (`draft` and `released`) orders from `production.order-list` and fetches each
  order's `production-order` record to read its routing operations, dates, progress, and warnings. Also loads
  `work-center.list` when available (gracefully deriving work-center lanes from order operations if the user lacks
  `manufacturing.setup`).
- **Filtering & grouping**:
  - Status filter: *All open* (draft + released), *Released*, or *Draft*.
  - Group mode: *By work center* (default: one swimlane per work center showing total remaining hours
    `Σ max(0, expectedHours - actualHours)`, plus *Unassigned* for orders without operations) or *By order*.
  - Timeline window: 14-day grid anchored to the earliest visible order start date (or company today when empty), with
    *Previous week*, *Today*, and *Next week* controls.
- **Schedule bars**: each order renders a bar spanning `startDate` through `dueDate` (or 1 day on `startDate` when
  `dueDate` is absent), styled distinctly for `draft` vs `released`, with a warning badge when the order has shortages.
- **Inspector & rescheduling**: clicking an order bar selects it in the inspector panel, displaying status, dates,
  planned/output quantity, operations with remaining hours, shortage warnings, links to `/records/production-order/{no}`
  and `/manufacturing/shop-floor?order={no}` (for released orders), and — when `permitted('production.change-order')` —
  a **Reschedule** form (`Start date`, `Due date`, quick `-1 day` / `+1 day` shift buttons) that executes
  `production.change-order` and reloads the board on commit.

### Scenarios (Planning board)

| # | Given | When | Then |
|---|---|---|---|
| PB1 | Shipped views (`GET /views`) | Read Manufacturing navigation | `production.planning-board` is a `page` view (`page: "planning-board"`, `navOrder: 25`, no scope) with en/et titles and keywords |
| PB2 | Open orders `MO-1` (CNC, ASSY) and `MO-10` (FIT) | Open `/manufacturing/planning-board` | Displays work center lanes (`CNC`, `ASSY`, `FIT`) with remaining load hours and order bars placed on the 14-day timeline |
| PB3 | PB2 | Switch status filter to *Draft* / *Released* / *All open* | Only matching orders appear on the board |
| PB4 | PB2 | Click *Next week* / *Previous week* / *Today* | Timeline shifts by 7 days or jumps to company today |
| PB5 | PB2 | Switch grouping to *By order* | Renders one swimlane per open production order |
| PB6 | `MO-1` bar clicked, user permitted `production.change-order` | Change `Start date` and `Due date` (or click `+1 day`) and click *Reschedule* | Executes `production.change-order` with `{ orderNo: "MO-1", postingDate, startDate, dueDate }`, shows confirmation, and refreshes the board |
| PB7 | Server refuses `production.change-order` | Submit reschedule | Refusal renders via `ErrorDisplay` |
| PB8 | `accountant@dev` (no `production.change-order` permission) | Open `/manufacturing/planning-board` and select `MO-1` | Schedule and order inspector are visible, with no Reschedule controls offered |
| PB9 | Locale set to `et` | Open `/manufacturing/planning-board` | Heading, filters, controls, and inspector render in Estonian |
