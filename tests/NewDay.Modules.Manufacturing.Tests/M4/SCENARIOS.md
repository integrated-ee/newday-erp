# M4 scenarios (#523): coverage and choices

Spec: `docs/specs/manufacturing.md`, section 14 (MF140–MF149), MF169 (section 16), the M4 rows of MF192 and MF193, and
errata E43–E52. Every test file is in this folder, except the contract tests in
`tests/NewDay.Contracts.Tests/ManufacturingM4ContractTests.cs`. The kit is `M4TestData.cs` (`M4Data`, G-SUB on top of
M2's `NewHarness` and `GMo1`), `M4PendingMembers.cs` and `Stubs/`; M2's `ManufacturingHarness` runs both workers to
quiescence after every step and checks MF165 on every audit record (a subcontract `purchase.post-receipt` may not read
or write the cost streams). Proposed signatures: `SIGNATURES.md`.

Before the implementation every M4 test fails with `NotImplementedException` from a pending member (most givens build
PO-6 with `SubcontractLine`), `No query production.subcontract-proposals`, or (contracts) a missing field, event, read
or text.

## Scenario map

| Row | Tests |
| --- | --- |
| MF140 | `SubcontractReceiptTests.MF140_the_receipt_moves_no_stock_…` (no stock event or stock-referenced line; 1520 +62.50 with MO-6's reference and no party, 2110 −62.50 V3; the event on MO-6's stream; op 10 done 5; the cost stream's charged and subcontracting pool; simulated); `MF140_received_not_invoiced_lists_GR6_line_1_at_62_50` (with E52's item, location, order and operation; nulls on item lines) |
| MF141 | `SubcontractCostTests.MF141_the_output_goes_in_at_standard_397_35_…` (output entry, standard credit by element, attributed, the eight variance types, nothing posted); `MF141_Novembers_settlement_posts_4058_plus_2_50_…` (simulated, 30 Nov, production reference, the event's types) |
| MF142 | `SubcontractCostTests.MF142_the_invoice_at_13_00_…` (2110 +62.50 V3; 4020 +2.50 and −2.50 both V3 (E50); 1520 +2.50 MO-6; simulated; variance 5.00); `MF142_Novembers_settlement_posts_4058_plus_5_00` |
| MF143 | `SubcontractCostTests.MF143_the_close_settles_November_at_once_…` (4058 +2.50 on 30 Nov at the close; PI-6 1520 +2.50 on 3 Dec; 4058 +2.50 and 1520 −2.50 on 31 Dec; total 5.00; WIP 0) |
| MF144 | `SubcontractLineTests.MF144_*` (the line itself and its four refusals with fields and args) |
| MF145 | `SubcontractReceiptTests.MF145_a_closed_order_refuses_…` (E46), `MF145_after_reopening_…` |
| MF146 | `SubcontractReceiptTests.MF146_reversing_GR6_…` (simulated; E48's event), `MF146_after_the_reversal_…` |
| MF147 | `SubcontractReceiptTests.MF147_a_return_shipment_naming_…` (no PRT number drawn) |
| MF148 | `SubcontractProposalTests.MF148_*`, and E49's partial, cancelled, draft, closed and prefill cases |
| MF149 | `SubcontractCostTests.MF149_subcontracting_named_for_lot_TP2_…` (direct, shared, attributed, standard credit, variances by type, the `production.unit-costs` rows), `MF149_Novembers_settlement_posts_the_net_2_50` |
| MF169 | `ManufacturingM4PostgresTests.MF169_*` (three rounds on two kernels; either order checked by the event order on the log, op done, GRNI, the close's variance posting and WIP 0) |
| MF192, MF193 | `ManufacturingM4ContractTests` |

## Beyond the rows (the section's text and the errata)

- `purchase.subcontract-unavailable` without Manufacturing (`lines[i].kind`); an item line still works for a reseller.
- E44: `purchase.change-order` checks added lines and a vendor change; a closed order is not released; errors name the
  offending line index.
- E45: an operation the order does not have.
- E47: receipts and reversals dated before the order's last row are `production.backdated`.
- E43: `forUnit` reaches the unit's pool before the unit is output; a unit that is not an output of the order with that
  tracking is `production.unit-invalid`.
- E51: lines without their references (the field, and a typed `purchase.*` code).
- The by-nature pair of subcontract services on the receipt, its reversal and the invoice difference, with a
  capitalisation account set (decision 73).
- Credit memos of the invoice, open and after the close; invoices at, below and partly at the receipt price.
- Retries of the PO and the receipt are duplicates that draw no second number and post nothing twice.

## Properties (`M4PropertyTests`)

Generated histories of MO-6 (receipts of 1–2 with or without `forUnit`, reversals, invoices at 11.50–13.00, credit
memos, outputs, close and reopen, refusals while closed, the workers stopped and started), with a scripted history that
commits every kind first so coverage does not depend on the seed (R9, E6):
- every entry balances; GRNI = receipts not invoiced; WIP on the ledger = charged − standard credits − settled
  variances at every commit; op done = live receipts; the cost stream's charged = the model when caught up;
- after the close: WIP 0, Σ variance and loss postings = charged − standard credits, subcontracting variance =
  subcontract cost − 12.00 × output, the types add up per line, the subcontract cost is fully attributed;
- simulate equals execute for every receipt, reversal, invoice and credit memo; refusals change nothing; rerunning the
  workers changes nothing; replay rebuilds identical state; the values do not depend on when the workers ran;
- `purchase.received-not-invoiced` sums to the model and to GRNI.

## Not covered

- `production.posting-before-order` on a receipt (E47 names it; a receipt before the order's start date cannot be
  reached once the PO line needs a released order, unless the release is backdated).
- Reversal of a credit memo of a subcontract invoice (the text says "and their reversals"; only standalone credit memos
  are reversible on main, and they carry no receipt match).
