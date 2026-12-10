# <Component> (`src/NewDay.<Component>`)

> One paragraph: what this component is for and what it is not for. Who calls it (people through the web, agents
> through MCP, workers), and which components it depends on.

**Specs:** links to `docs/specs/…` that decided its behaviour. **ADRs:** links to `docs/adr/…`.
**Reference:** [commands and events](../reference/<module>.md) (generated).

## Concepts

The domain words a reader needs, one line each.

## Streams and state

Each event stream (its id pattern), what state is folded from it, and which projections or read models it feeds
(sync projections, list indexes, read models), with their keys.

## Commands

Grouped by purpose. For each: what it does, the main rules it checks (error codes), the events it writes, what it
posts to the ledger (debit/credit, accounts by role), and its compensating command. Internal commands (workers,
reactors) are marked as such.

## Events

Only what the reference does not already say: who consumes them (reactors, workers, other modules).

## Read side

Queries and read models: what each list or record shows and where its data comes from.

## Extension points

Provider slots, hooks, contributors and defaulters this component declares or fills, and what a localization or
plugin can change.

## Workers and integrations

Background workers, external channels (with their local fakes), schedules.

## Invariants

What must always hold, and which tests prove it (property tests, scenario IDs).

## Known limits and follow-ups

What is deliberately not built yet, with issue links.
