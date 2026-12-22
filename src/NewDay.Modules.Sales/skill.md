# Sales: invoices and credit memos

This skill tells an agent how to post sales invoices in New Day ERP (`sales.post-invoice`), what decides their due
date, and how to keep an unfinished invoice as a draft.

## Due dates

- Leave `dueDate` out to use the company's due-date rule; give it only when the person or the document states it.
- Simulate the invoice first to see the due date the rule gives and which rule gave it (`dueDateRule` on
  `sales.invoice-posted`; empty for the built-in rule, the document date plus the customer's payment terms).
- An explicit `dueDate` always wins: the rule is not asked. It may not be before the document date.
- Changing which rule gives the company's due dates (`rule-binding.set` on `finance.due-date`) is a person's job.
  You may suggest it to the person; do not do it yourself.

## Drafts

- Save a draft (`sales.save-invoice-draft`) instead of posting when a person should check the invoice first, or when
  something it needs is still missing. Only the customer is required; nothing is posted, numbered or taxed yet.
- Read the draft's record (`sales-invoice-draft`) before you change it, and send its `version` as `draftVersion` with
  its `draftId`. A save sends the whole content: a member you leave out is empty afterwards (custom field values
  excepted: a value left out is kept, null clears it). A conflict (`sales.invoice-draft-version-conflict`) means someone
  else saved first: read it again and tell the person what changed.
- Post from a draft (`sales.post-invoice` with the draft's `draftId` and `draftVersion` and its content) only when the
  person asks you to. Posting closes the draft; a closed draft is never posted or changed again.
- Discard a draft (`sales.discard-invoice-draft`) only when the person asks you to. It cannot be undone.
