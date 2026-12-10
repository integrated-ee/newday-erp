# Manufacturing: production orders and their material reservations

This skill tells an agent how material is reserved for production orders in New Day ERP (`production.release-order`,
`production.reopen-order`, `production.change-order`, `production.reserve`, `production.release-reservation`). A
reservation posts nothing; it holds stock for an order's component line until the line consumes it.

## Material reservations

- Release reserves by the company's reservation rule. Use `production.reserve` to set a line's reservation yourself; never release and re-reserve to get around the rule.
- Simulate a release first to see what each component line reserves, its shortage, and which rule decided it (`rule` on
  `production.material-reserved`; empty for the built-in rule).
- A rule never takes stock another order holds: the order released first keeps it. A shortage means the stock is held
  elsewhere or not on hand; tell the person, do not cancel or close other orders to free it.
- Changing which rule reserves the company's material (`rule-binding.set` on `manufacturing.reserve-material`) is a person's job.
  You may suggest it to the person; do not do it yourself.
