# Why a new architecture

A traditional ERP was built for a person at a keyboard: the person reads the screen, judges the
context and is the last line of defence. When AI agents do the routine work, that safety net is
gone, so the system itself has to carry it.

The New Day column describes the design. Not every row is built yet: [system/architecture.md](system/architecture.md)
records what exists today and lists the known gaps. No AI runs inside the product yet (rows 7, 16 and 17; agents are
outside MCP clients for now), there is no plugin runtime (row 6), and rows 13 and 15 are partly built.

| # | Topic | Traditional ERP | Problem when agents do the work | Agentic ERP (New Day) | What it buys |
| --- | --- | --- | --- | --- | --- |
| 1 | Changing data | Any code path writes tables directly | No rule is guaranteed; who changed what depends on optional logging | Every change is a typed command; only the kernel writes | Every record traces to a command and actor, with the reason and source documents when given |
| 2 | Business logic | Posting can call services, read the clock, trigger side effects | Same action can give different results; tests prove little | Pure, deterministic handlers; no AI in posting | Reliable tests, exact replay, errors that say what to do next |
| 3 | Preview | Limited or no dry run | Nobody can check an agent's change before it happens | Simulate runs the same code as commit | You approve what will happen, not what did |
| 4 | Mistakes and history | Some edits after the fact; audit logging optional | Agents make many changes; any may need undoing | Immutable postings, a compensating command for every posting, versioned master data, `explain` | Any mistake corrected by a traceable reversal; full audit trail by default |
| 5 | Interfaces | UI, API and integrations built separately and drift | Agents and people end up on different rules | One definition generates REST, MCP tools, JSON Schemas and UI metadata | One set of rules everywhere |
| 6 | Customizations | Extensions run with full access | A bad plugin corrupts data or breaks determinism | Fixed hooks; partner code sandboxed in WebAssembly with limits | Safe add-ons, conflicts caught at install |
| 7 | Incoming documents | A person reads the email or PDF | Hidden instructions trick the AI (prompt injection) | AI extracts fields only; the agent that chooses commands never sees document text; policies and approvals gate risky changes | Hidden instructions in a document cannot steer which commands run |
| 8 | Country rules | A separate build or heavy fork per country | Country logic spreads through the core untested | Neutral core plus a module per country | Law changes are module releases; new country = new module |
| 9 | Quality | Manual testing and code review | Agents write more code than anyone can review | Tests from the spec first; invariants property-tested | People review requirements and results, not code |
| 10 | Authority | Role permissions: can post or cannot | Agents need bounded authority ("up to EUR 5k, never bank details") | Permission and policy check on every command; each agent has its own identity, bounded by its owner's rights and an autonomy level | Grant autonomy gradually, revoke within a minute |
| 11 | Retries and duplicates | Integration retries can create duplicate documents | Agents and integrations retry constantly | Idempotent commands keyed by command id; numbering gapless under retries | A retry with the same command id never posts twice |
| 12 | Speed and parallelism | Built for human pace; table locks, overnight batches | Many parallel agents hit locks and deadlocks | Decide without locks, commit under short locks taken in a fixed order (no deadlocks); a conflict reruns the decision | Many agents work in parallel; only work on the same record or number series waits its turn |
| 13 | Reacting to events | Scheduled jobs that scan tables for changes | Agents must react to every change, once | Event stream with a stored cursor per subscriber: no event skipped, related changes in commit order, idempotent handlers | Agents react to every change; none missed, none applied twice |
| 14 | Logic in screens | Rules in page triggers, dialogs, wizards | An agent has no screen; rules get skipped | UI only renders server metadata; all decisions on the server | Screen and API behave identically |
| 15 | Purpose of the UI | Screens for typing data in | People now supervise, not type | Review-first UI: approval cards, activity feed, exception queue, daily summary for supervisors | One person oversees many agents |
| 16 | Trust in AI | Not needed; auditors spot-check people | AI accuracy varies by task and model version | Evals per agent, audit sampling, autonomy raised on track record | Trust earned by evidence; regressions caught |
| 17 | Where AI sits | Not applicable | AI calls are slow, cost money, vary between runs | AI reads, extracts, classifies and proposes commands; deterministic code posts, costs, numbers and closes | Ledger results are reproducible and never depend on a model; the core works without AI |

**The cost:** more work per feature, more moving parts (permanent event history, commands that
rerun), less freedom for partner extensions, a tight speed budget for simulate, and a younger,
less proven stack.

**In one line:** a traditional ERP trusts the person at the keyboard; an agentic ERP cannot, so
it builds those checks into the kernel and applies them to people, agents and plugins alike.
