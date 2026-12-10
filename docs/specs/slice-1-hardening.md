# Slice 1 hardening — correctness fixes from exploratory QA

**Goal.** Fix four defects found by exploratory QA on 10 Nov 2026 before a pilot: a cleared field that
is not cleared (#231), lists that stop at 100 rows (#232), an Edit form that can switch to another
customer and a History without versions or restore (#233), and a decimal comma read as a thousands
separator in the English UI (#234).

**Status.** Decided by the orchestrator, 10 Nov 2026 (delegation of 5 Nov; logged on #194). Amends
ADR 0007 item 2 (on `customer.update`, null keeps a field) and the list order of ADR 0008 item 6.

Notation as in `slice-1.md`: **Given** state or events · **When** command or action · **Then** events,
state or a typed error (`code`, field). "en" and "et" are the UI languages.

## 1. Number input follows the UI language and is safe (#234)

A decimal the person typed is never read 1000 times too large. Both languages accept both separators;
grouping is a space, a no-break space or an apostrophe, or a separator repeated with groups of three.

| # | Given | When | Then |
| --- | --- | --- | --- |
| H1 | UI in en | Type `0,125` in a unit price and leave the field | Read as 0.125 (a single comma followed by digits is a decimal separator); never 125 |
| H2 | UI in en or et | Type `2,5`, `1,5`, `1,50`, `0.125`, `1.5`, `1 500,5`, `-0,04` | 2.5, 1.5, 1.50, 0.125, 1.5, 1500.5, -0.04: a single `,` or `.` followed by digits is the decimal separator in both languages (decimals kept as typed). Exception: in et a single `.` followed by exactly three digits (`1.500`) is ambiguous and refused (decision 3) |
| H3 | UI in en or et | Type a value with both `.` and `,`: `1,500.25`, `1.500,25`, `1,234,567.25`, `1.234.567,25` | The last of them is the decimal separator, the other groups: 1500.25, 1500.25, 1234567.25, 1234567.25. Groups after the first must have three digits (`1,50.25` is not a number) |
| H4 | UI in en | Type `1,500`, `12,345`, `-1,500` or `999,999` (one comma, 1–3 digits before it, not `0`, exactly 3 after) | Refused on the field: an ambiguous number; the message names both readings (`1,500`: "1.5" or "1500") and asks for an unambiguous form; the form does not post and the value is never sent. In et the same input is a decimal (`1,500` → 1.5): et groups with spaces |
| H5 | UI in en or et | Type the same separator more than once with groups of three: `1,234,567`, `1.234.567` | Grouping: 1234567. Other repeats (`1,2,3,4`, `1.2.3`) are not a number |
| H6 | Any decimal at currency precision (2) or unit-cost precision (6) | Format it for one UI language, then parse the text in either UI language | The original value, exactly (property test) |
| H7 | A field holding 1500, shown as `1,500` in en | Focus and leave it without typing | Value stays 1500; no error (a value the app displayed is never refused) |

Displays (fields, lists, records) use the UI language's format, as before (`formatDecimal`). A company or
user number-format setting is not part of this change.

## 2. Clearing a customer field clears it (#231)

| # | Given | When | Then |
| --- | --- | --- | --- |
| H8 | Customer v1 with registration number, VAT number and address | `customer.update` with `registrationNumber`, `vatNumber` and `address` given as JSON `null` | v2 with all three empty; History's change shows `{field}: {old} →` for each |
| H9 | Customer v2 on 30 days | `customer.update` with `paymentTermsDays: null` | 14 days (`SalesDefaults.PaymentTermsDays`, the create rule of ADR 0009 item 6) |
| H10 | Customer v1 | `customer.update` that leaves a member out (only `name`) | The members left out keep their values (agents send partial changes); an empty text still clears, as before |
| H11 | A customer's Edit form | Empty *VAT number* and *Payment terms*, then **Change customer** | The command carries `vatNumber: null` and `paymentTermsDays: null` explicitly; "Done" shows only after the server committed; the record shows "—" for the VAT number and 14 days, and History shows `VAT number: {old} →` |

## 3. Lists show every row, newest documents first (#232)

| # | Given | When | Then |
| --- | --- | --- | --- |
| H12 | Invoices and credit memos on several dates | Read `sales.invoice-list`, `sales.credit-memo-list` (also filtered by customer), and the purchase document lists likewise | Newest first: posting date descending, then number descending in number order (SI-10 before SI-9). Master data (`customer.list`, the vendor list) stays by name, ignoring case |
| H13 | 101 customers and 106 invoices, 101 of them to one customer | Read each list without `limit` | The first page has 100 rows and `X-Next-After`; following pages with `after` return every row exactly once, in list order, the last page without the header. The invoice posted last (latest date) is the first row of page 1 |
| H14 | A list or a record's related list whose first page has a next cursor | Open it; choose **Show more** | The next page is read with `after` = the cursor (and the same filter) and appended; **Show more** disappears after the last page |

## 4. Record actions change only their record; History restores (#233)

| # | Given | When | Then |
| --- | --- | --- | --- |
| H15 | A customer record | **Edit** (`customer.update`) | The *Customer* field is read-only (no picker) and shows the customer's name; the command is sent with that customer's id. The same holds for any record action's `$self` field |
| H16 | A customer with versions 1 and 2 | Open History | Each row shows its version number (the version the change made) |
| H17 | A customer record type that offers restore (`customer.restore-version`) | **Restore this version** on the row of version 1 | Opens `customer.restore-version` with the customer (read-only), `version` 1 (read-only) and `expectedVersion` = the current version. The current version's row offers no restore. Record types without a restore command (posted documents) offer none. The kernel's generic `record.restore-version` stays refused for customers (`customer.restore-through-customer-command`) |
| H18 | Customer v1 with a VAT number; v2 cleared it (H8) | `customer.restore-version` 1, expected version 2 | v3 with v1's data; History shows `VAT number: → {v1 value}` under "Restore customer version" |

## Decisions on the open questions

Answered by the orchestrator, 10 Nov 2026 (delegation of 5 Nov; logged on #194):

1. **`customer.update`: left out keeps, JSON null clears (H8–H10).** Presence is tracked at the contract
   boundary: the optional members are `Optional<T>` (given or left out), read by its JSON converter, so the
   handler stays pure and the C# record stays the one contract source. The generated JSON Schema, MCP tool
   and OpenAPI say "nullable, not required" as before. ADR 0007 item 2 is amended (reversed).
2. **History restore issues `customer.restore-version`,** named by the record's `restore` metadata (H17).
3. **Numbers (H4).** A comma is always a decimal separator in et. In en a comma groups, and a single comma
   followed by exactly three digits with a non-zero integer part (`1,500`) is refused as ambiguous. Mirrored
   in et: a single dot followed by exactly three digits with a non-zero integer part (`1.500`) is refused as
   ambiguous. `0,125` and `0.125` are never ambiguous. The refusal is in the parser itself in both
   languages: `parseDecimalInput('1.500', 'et')` returns the same as `parseDecimalInput('1,500', 'en')`
   (no value), so no caller can read either as 1.5 or 1500 (orchestrator, 10 Nov).
4. The items under "Not in this change" stay out.

## Not in this change

Hiding *Expected version* on forms, the empty simulation panel on master-data commands, returning to the
record after a save, Ctrl+K-opened change forms that load nothing, and a form for the History *Reason*
(all from #233); a company or user number-format setting (#234). They stay on their issues.
