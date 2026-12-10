# ADR 0012: CRM — contacts, opportunities, interactions and quotes

Status: accepted for Slice 2 (issues #72, contacts of #60; spec `docs/specs/slice-2/crm.md`). Date: 2026-11-10.

Decisions made in code that the design doc and the CRM spec do not spell out. The spec's open questions 1–13
are followed as written; this records what building them needed besides.

1. **Contacts follow customers (ADR 0007 item 2).** `crm.contact` is a versioned record with the version in
   the state, its own `contact.restore-version`, and the generic `record.restore-version` refused. Because
   `ContactState.Parties` is a list, "a change that changes nothing saves nothing" compares the list by
   content, not by reference. The pipeline (`crm.pipeline`) has no version field, so the generic restore is its
   set-back (spec R10).
2. **An invoice from a quote uses the existing hooks.** The CRM module adds to `sales.post-invoice` a defaulter
   (lines, currency and reference from the quote where empty), a validator (R39) and a contributor
   (`sales.quote-invoiced` into the quote's stream after the number draw). The defaulter and validator read the
   quote with `Get`, so two invoices from one quote conflict on the quote's stream and the loser reruns into
   `quote.already-invoiced` (R43). The sales module only carries `quoteId` onto `sales.invoice-posted`.
3. **"Create invoice" on a quote prefills the quote's lines.** The web form needs its required lines to
   simulate, so the record action copies the quote's lines, currency and reference into the invoice form
   (`prefill` of a `lines` field keeps only the line fields the command declares). They are the quote's lines,
   so the result equals the defaulted one (R42); the person can edit them, and given lines win (R40). The API
   and MCP path still sends no lines and the defaulter fills them (R37).
4. **`RecordAction.UnlessField`.** A record action can be hidden while a field has a value. "Create invoice"
   is offered while the quote is `accepted` and has no `invoiceNo`, so a quote is invoiced once from the UI
   while its status stays `accepted` (R45). Additive: generated as `actions[].unless.field`.
5. **A contract's `module` is the module that registers it.** `ModuleCatalog.ModuleOf(type)` names the
   module of a command's handler or the module that registered an event; contracts use it before the old
   name-prefix rule. So `sales.issue-quote` belongs to `crm`, and in the generated metadata and OpenAPI tags
   the finance commands (`company.*`, `account.*`, …) now say `finance` and `customer.*` say `sales`. The
   kernel's built-ins keep the prefix rule. Nothing decides on it; it is metadata.
6. **Preview kind `totals`.** A form view may ask for `preview: "totals"`: the live simulation shows the
   view's totals and no journal table (open question 10). Only form views take it.
7. **Client-drawn record ids.** The web adapter treats `<entity>Id` as the new record's id (hidden, drawn
   per intent) in `<entity>.create`, and now also in `<area>.create-<entity>` and `<area>.log-<entity>`
   (`crm.create-opportunity`, `sales.create-quote`, `crm.log-interaction`), when it is a uuid without a
   reference. An explicit contract flag can replace the naming rule later.
8. **CRM currency fields are text, like the invoice's.** `currency` on quotes and opportunities is a plain
   ISO code field (no picker), so the form's money hint and currency default work as on the invoice.
9. **Dev seed is additive.** The dev permission set "Bookkeeping" gains `contact.*` and `crm.*` (with purchases'
   `vendor.*` and `purchase.*`); the seed adds missing patterns to an existing set, so a dev database seeded earlier
   gets them, and a seeded pattern removed by hand comes back on the next start.
10. **Series SQ in the Estonian pack, version 5.** The pack defines `SQ` with prefix `SQ-` as pack version 5
    (fingerprint pinned in `EstonianPackFingerprintTests`). A company on version 4 re-applies the pack and gets
    exactly the SQ series (`EstonianQuotePackUpgradeTests`); the dev demo company is brought up to the current
    version on the next server start by `EstonianDemoCompany.CurrentPackPlan` (#223).

Not built (spec "Not in this slice"): email sync, campaigns, the opportunity board widget, quote PDF and
sending, attachments carried to the invoice, scheduled expiry, duplicate detection, personal-data encryption
of person contacts; the vendor check on `contact.link-party` waits for the purchases module (open question 3).
