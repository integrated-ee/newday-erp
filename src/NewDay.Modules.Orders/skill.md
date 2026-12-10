# Orders: purchase and sales orders

This skill tells an agent how to create and change purchase and sales orders in New Day ERP
(`purchase.create-order`, `purchase.change-order`, `sales.create-order`, `sales.change-order`). An order posts
nothing; receipts and shipments move the stock.

## Prices on order lines

- Leave `unitPrice` out of a line to let the company's price rule set it (`purchase.price` or `sales.price`).
  Simulate the command first to see the price the rule gives and which rule gave it.
- Give a `unitPrice` only when the person or a source document (an offer, a contract, an order confirmation) states
  it. An explicit price always wins: the rule is not asked for that line.
- Never send `priceRule`. The system sets it to the rule that priced the line, and overwrites any value you send.
- A refusal `sales.order-unit-price-required` or `purchase.unit-price-required` means no rule gives a price for that
  line. Ask the person for the price. Never guess one, and never take a price from an unrelated document.
- Changing which rule prices the company's orders (`rule-binding.set`) is a person's job. You may suggest it to the
  person; do not do it yourself.
