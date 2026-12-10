# ADR 0042: Untrusted text is shown to persons only, on every surface

Status: accepted (issue #576). Date: 2026-12-08. Spec: [agent-redaction](../specs/agent-redaction.md), approved by
Villem on 5 Dec 2026. Supersedes ADR 0008 item 7.

**Context.** Design rule 7 keeps text from outside the company (bank files, e-mails, e-invoices, mailed PDFs) away from
the step that chooses commands. Before this, three places applied it, each in its own way: the MCP `explain` tool
dropped reasons and labels (ADR 0008 item 7), the activity log filled them for persons only, and history returned free
text only to a person who asked. Bank counterparty names and remittance texts reached every reader.

**Decision.**

1. A reader **sees untrusted text** exactly when its actor kind is `Person` and the call did not come over MCP
   (`Caller.SeesUntrustedText`, from `Caller.Surface`, which NewDay.Contracts stamps after resolving the caller). Agents,
   integrations (service clients, trusted ones included), system actors and every MCP caller are redacted readers.
2. Read models declare it per member: `[UntrustedText(source)]` for text from outside, `[AgentVisible(reason)]` for a
   member that looks like free text but is company text. An architecture test (AR2a) fails on an unclassified member.
3. One redactor at the wire (`ReadRedaction`, `ContractEndpoints.ReadJson`) writes null into the untrusted paths and
   says what it hid (`redacted`, `X-Redacted-Fields`). Modules never test the reader to hide a field (AR6).
4. Search, sort, filters and record actions never let a redacted reader learn what it cannot read; files from outside
   are refused (`read.untrusted-content`).

**Consequences.** A person on MCP no longer gets reasons and source labels. Agents match by typed fields only (the
Banking skill says so). A partner hook's error message is the one channel no type covers (spec *Known limits*).
