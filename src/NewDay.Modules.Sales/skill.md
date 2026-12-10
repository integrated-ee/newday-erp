# Sales: invoices and credit memos

This skill tells an agent how to post sales invoices in New Day ERP (`sales.post-invoice`) and what decides their due
date.

## Due dates

- Leave `dueDate` out to use the company's due-date rule; give it only when the person or the document states it.
- Simulate the invoice first to see the due date the rule gives and which rule gave it (`dueDateRule` on
  `sales.invoice-posted`; empty for the built-in rule, the document date plus the customer's payment terms).
- An explicit `dueDate` always wins: the rule is not asked. It may not be before the document date.
- Changing which rule gives the company's due dates (`rule-binding.set` on `finance.due-date`) is a person's job.
  You may suggest it to the person; do not do it yourself.
