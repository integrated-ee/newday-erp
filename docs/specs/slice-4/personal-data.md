# Personal data: inventory, two keys per person, erasure, restriction and export (issue #51, increment 1)

**Goal.** GDPR erasure that respects accounting retention. Personal data of a natural person is sealed with keys per
person wherever the kernel stores it; erasure shreds the keys, so every copy (events, audit, records, read models,
backups) becomes **beyond use** while ledgers stay balanced and replay rebuilds identical state. During a retention
period only what accounting law needs is kept, restricted, and shredded when the period ends. A person's data can be
found across the records that name them and exported, machine-readable.

**Status.** Draft by the test author, 2 Dec 2026, revised after the `code-reviewer` design review on draft PR #332
(points 1–8 answered below). With ADR 0024 (proposed). Stage 1: spec and failing tests only. Design doc: main tab
"Personal data"; Estonian compliance tab (RPS §12); Platform tab (the erasure log is replayed after any restore);
Documents tab (evidence encrypted with the person's key: increment 2).

**The guarantee, stated honestly.** After an erasure no running system, and nobody holding the live tenant database
plus the live key store, can read the person's data: it is beyond use. Backups are the upper bound. Tenant-database
backups (PITR 35 days, nightly dumps) hold only ciphertext and no personal plaintext (ledger texts and list indexes
carry none, PD8, PD10). The key store lives outside the tenant database and has its **own short backup retention**;
until its oldest backup taken before the erasure has expired, someone with that key-store backup and a database backup
could still read the data. That retention (proposed 14 days, open question 2) is the real bound on erasure. Dead
tuples, the WAL and server logs below the error level are outside what the tests can see; restores replay the erasure
log.

Notation as in `docs/specs/slice-1.md`. Every command scenario is also simulated: the simulation returns the same
result and writes, erases, creates keys and logs nothing (design rule 3).

## Test data

Kernel-level scenarios use the toy module `pd-test` (subject kinds `pd-person`, `pd-contact`):

- **P** "Mari Maasikas", `mari.maasikas@example.test`, `5555 0101`, "Kase 1, Tartu", segment `SEGMENT-SENTINEL-7Q`
  (not personal data); e-mail then changed to `mari.m@example.test` (version 2). **Q** "Jaan Tamm",
  `jaan.tamm@example.test`, `5555 0202`, "Vahtra 2, Tallinn". **N** "Õie Õunapuu", "Pärnu mnt 7, Pärnu" (non-ASCII).
  **C** a contact "Mari M." with P's current e-mail, linked to P.
- **S-1**: a sale to P on 5 Nov 2026, 100.00: event `pd-test.sale-posted` with the person's name and billing snapshot
  as **document** data; entry 1200 +100.00 (party `pd-person:{P}`, text "S-1") / 3000 −100.00 ("S-1 Sales").
  **PAY-1** on 20 Nov 2026 pays it (1000 / 1200 party P), so P's balance is zero. A sync projection of totals per
  person, a list index of people by name prefix and a read model of sale rows carry the name too (document data).
- Toy retention: kept until 31 December of the record's year + 7 years, so S-1 and PAY-1 until **31 Dec 2033**.

Real-module scenarios (PD46–PD48): company EE with the Estonian pack, private customer **M** "Mari Maasikas" (no
registration or VAT number, "Kase 1, Tartu"), invoice SI-1 (3 × 100.00 + 1 × 50.00 at 24%), credited in full the next
day.

## Decisions

1. **The subject.** A natural person the tenant holds data about, identified by the kind and id of the record that
   names them: `PersonalDataSubject(kind, id)`, text `{kind}:{id}`. The kind is the party kind of that person's journal
   lines (`customer`, `vendor`, `contact`, `resource`). The module owning a kind answers the chained slot
   `person-data.subjects` with `PersonalDataSubjectFacts(naturalPerson, linked)`; null means no module knows the
   subject. **Natural-person flag:** CRM contacts have it (`ContactKind.Person`); customers and vendors gain
   `NaturalPerson` (bool?, null = derived: no registration number and no VAT number means a natural person; a sole
   trader with a registry code sets it to true; on `customer.update` and `vendor.update` left out keeps it and null clears
   it, so it is derived again, PD71). Legal persons' data is still sealed (one code path) but they cannot be
   erased (PD20, PD48). One human can be several subjects (a customer, a contact, a vendor):
   `FindSubjectsAsync(tenant, company, text)` resolves a text (e-mail, phone, name, personal ID code) to every subject
   whose current sealed text equals it (trimmed, case-insensitive) plus the subjects their facts link, and only
   subjects the subjects providers know **in that company**, the company the export or erasure will run in (12 (aa)).
   `person-data.export` run in that company accepts every subject find returns; `person-data.erase` run there accepts
   them too, except that it refuses a legal person (`legal-person`, PD82) (PD78, PD81). Erase and export take the set
   (PD44). A human known in two companies is found and erased once per company; there is no tenant-wide erase in one
   command (PD81, Known limits). Users and members of the identity module are increment 3.
2. **The inventory.** `[PersonalData(subjectKind, subjectMember, Document = …)]`, `[UnattributedPersonalData(reason)]`,
   `[NotPersonalData(reason)]`; an architecture test requires a classification for every stored member named like
   personal data (PD1–PD5).
3. **Sealing.** The kernel seals every text inside a `[PersonalData]` member wherever it stores the type (events,
   audit commands, stored results, record versions, projection and sync-projection states, read-model rows), with the
   subject's master key, or document key when `Document = true`. Format (ADR 0024): `pd1:{m|d}:` + unpadded base64url
   of AES-256-GCM-SIV with an all-zero nonce, associated data `{kind}:{id}/{memberPath}` (the camel-case JSON path of
   the text within its stored type, `[]` for collection elements), plaintext padded to 16-byte buckets (0x80 then
   zeros). Deterministic (no randomness in the write path, identical replays, retries compared on sealed payloads).
   *Erratum (#811, [provenance-shared-key](../provenance-shared-key.md)):* the format list gains `pd2:{kinds}:{body}:{shares}`,
   the form of a provenance reason or label of two or more people, sealed once with a key they share; its shares are
   random, drawn in the commit, so "deterministic" holds for `pd1:` only.
   **No personal plaintext outside sealed members:** list-index sort keys and partitions built from personal data keep
   only `PersonalDataSortKey.Prefix` (3 characters, upper-cased); the kernel refuses an entry containing a longer piece
   of a sealed text of its state, case-insensitively (`personal-data.in-list-index`). A partition is searched whole,
   never split on `|`, after masking only what cannot be personal data: GUIDs, the fixed-format segments the key helpers
   mark (document numbers, dates, moments; decision 13, #752), `|words`, and only what an installed
   query declares: sort columns `|sort:{column}` (`[Sortable]`), filter names `|{name}:` (`[Filter]`, `[RangeFilter]`)
   and a filter's value when it is one of that filter's option codes (`[Option]`); an undeclared word in those positions,
   and any other value of a declared filter, is searched like any text (docs/specs/list-usability-2.md LV70-LV74,
   LV78, LV79, ADR 0026 item 9). **Search indexes (amended 22 Dec 2026, #122, docs/specs/global-search.md decision 3 and
   errata 3 and 8):** in a `search.*` index the keys built from terms the card declares not personal are left out of the
   check (they come from members that are not sealed). Every other key, and every partition without its GUIDs and its label, is compared
   with the sealed texts of the state, both folded (case and marks ignored) and counted in runes: a text with a letter in
   windows of four runes of which at least one is a letter, a text without letters (a postal code, a phone number) only as
   a whole, and texts under four runes not at all. A window or whole text found inside a key refuses it. A card
   with a personal term its source does not declare is refused with the same code. The check of a search index also runs
   when the index is rebuilt: the state is then left out of it and logged, and start goes on. The check is a safety net for trusted in-process modules, not a boundary against
   adversarial plugin code (an encoded or reversed text gets past it); it applies no Unicode normalisation, and a whole
   name of three letters or fewer may appear (the prefix allowance). **Ledger texts carry no personal
   data:** a journal line names its party by `PartyRef` and the read side renders the name at read time; the kernel
   refuses a step whose entry or line texts contain, as whole words, a sealed text with a letter of the step
   (`personal-data.in-ledger-text`; texts without a letter are not compared, decision 15, #752). This
   amends ADR 0009 item 4: the receivable line reads "SI-1", not "SI-1 Acme OÜ" (existing tests on `main` that assert
   the old text change with this, under `villem-approved`). Keys of keyed projections and stream keys never contain
   personal data. **Warnings carry no personal data** (amended by `docs/specs/command-warnings.md`, #324): stored on the
   audit record in plaintext, they name parties and people by kind, id and number only, and the kernel refuses a step
   whose warning's message or args contain, as whole words, a personal text with a letter that the step seals
   (`personal-data.in-warning`; texts without a letter, such as postal codes and phone numbers, are not compared).
4. **Two keys per subject**, in `IPersonalDataKeyStore` (Kernel.Abstractions) **outside the tenant database**:
   *master* (everything not required by accounting law: the party record, contact details) and *document* (what
   accounting law requires with posted documents: a posted invoice's party name, address and codes). Keys are created
   on the first commit that seals with them (never by a simulation), are the same afterwards (also under concurrent
   first use), and erasure leaves a tombstone so they are never created again. Local: `PostgresPersonalDataKeyStore`
   on a database of its own (default for development and tests: `{tenant database}_keys`; production: a separate server
   with its own short backup retention). Azure later: rows wrapped by one Key Vault key, never one Key Vault key per
   person (soft-delete and purge protection would keep "deleted" keys for 90 days). A sealed value whose key is neither
   present nor erased is a fault (`PersonalDataKeyMissingException`), never the placeholder.
5. **`person-data.erase`** `(subjects[], on)` — kernel command, `[RequiresRecentSignIn]`, scope `identity.admin`;
   `on` is `[ServerFilled, ClockDate]` (the kernel's UTC date). Checks, the first failing one answers: step-up; actor is
   a person (`person-required`); the kernel has an erasure log (`erasure-log-missing`); at least one subject
   (`no-subjects`, field `subjects`); then per subject *i*: known kind (`unknown-subject`, `subjects[i].kind`); held
   (`unknown-subject`, `subjects[i].id`); not erased, also not partly (`already-erased`); a natural person
   (`legal-person`); balance zero in every company: the sum of primary-ledger lines whose party is the subject
   (`open-balance`, arg `balance` at currency precision); retention: for every journal entry of a step that named the
   subject (a sealed member or a line party), the slot `person-data.retention` gives the last day to keep it; without a
   provider and with such entries, `kernel.no-provider`. Accepted, per subject one event on
   `person-data.subject/{kind}:{id}`: `person-data.erased(kind, id, on, restrictedUntil)`:
   - **retention over** (`on` after the latest last day, or no such entries): `restrictedUntil` null; both keys shredded;
     log entries master then document.
   - **retention running**: `restrictedUntil` = the latest last day; the master key is shredded (log entry master); the
     document data is **restricted**: it reads as `[erased]` in every ordinary read, and only `person-data.export` with
     `includeRestricted` returns it (for the accounting obligation). The kernel's maintenance
     (`IPersonalDataMaintenance`, run daily by the host and at every start) runs the internal
     `person-data.shred-document-key` on the day after `restrictedUntil`: event `person-data.document-key-shredded`,
     document key shredded, log entry document.
   No record version, journal entry or number is written. Keys are shredded and the log appended after the commit
   (execute only).
6. **Concurrency.** Every step that seals for, or posts a line to, a subject reads `person-data.subject/{kind}:{id}`
   (a recorded version read); erasure appends to it. A plan decided before an erasure commits therefore conflicts, is
   decided again and is refused `personal-data.subject-erased` (PD13, PD14). After erasure any step that would store new
   data naming the subject is refused the same way; steps that only read it run.
7. **The erasure log fails closed.** `IPersonalDataErasureLog`, outside the tenant database, backed up separately;
   locally `FilePersonalDataErasureLog` (a JSON-lines file per tenant), tests in memory, immutable blob storage in Azure
   later. The tenant's first commit writes the log **header** (hash `sha256("newday-erasure-log/v1/{tenant}")`). Each
   entry is **hash-chained**: `sha256(previousHash + "\n" + "{seq}|{tenant}|{kind}:{id}|{master|document}|{commandId}|{erasedAt:O}")`.
   The tenant database records the log head it last wrote (count, hash) and, inside each erasing commit, the entries it
   is about to append. At every start: no header while the database recorded one → refuse to start; the log ends where
   the database's pending entries begin → append them (a crash between commit and log, PD39); the log is otherwise
   behind the database → refuse (an older log, PD37); the hashes differ at the database's count → refuse (another log,
   PD38); the log is ahead (a restored database) → apply the extra entries through the internal
   `person-data.reapply-erasure` (event `person-data.erasure-reapplied`, key shredded in the key store in use, PD40).
   A missing log file is a missing header, never "no erasures". Refusal is `PersonalDataErasureLogException`; the
   operator restores the log from its own backup.
8. **`person-data.export`** `(subjects[], includeRestricted, on)` — person only, recent sign-in, `identity.admin`;
   per subject `person-data.exported(kind, id, on, includeRestricted)`; refused for unknown and erased subjects. The
   data is read with `IPersonalDataExport.ExportPersonalDataAsync(tenant, subjects, includeRestricted)`: items
   `(subject, source record|event|command, location, version, contract, member, value, restricted)`, ordered by subject,
   source, location, version, member; derived states and rows are not listed. Empty after full erasure.
   **Erratum #815 (decision lead, 22 Dec 2026, on #194).** The reason and the source labels given with a command are
   sealed for the people the command stores data about, so they are personal data of those people, and the export lists
   them **in full**, also when they name others: whoever exports checks the copy before it is handed over. Each is an item
   with source `command`, the command's id and name, the member `provenance.reason` or `provenance.sources[n].label`, and
   `at`, the time the command was committed (null for every other item). It is listed for each exported person it is
   sealed for, by the rule of [provenance-shared-key](../provenance-shared-key.md) decision 10: when one of its people is
   erased, for nobody. `approval.request` lists its texts once per source, from the command and from its event, not from
   its audit record again. A text that does not open although nobody it can be sealed for is erased is a fault
   (`PersonalDataKeyMissingException`), as for the person's other data: the export never leaves it out unsaid. The reason of a
   command that stores nothing about anyone is kept as written, belongs to nobody and is not listed (PD101-PD106).
9. **Retention** is the exclusive slot `person-data.retention` (`RetentionRequest(company, recordDate)` → last day,
   inclusive). `Localization.EE`: the last day of the company's **opened financial year that contains the date** (from
   its fiscal-year history, so a shortened or extended first year counts) plus seven years (RPS §12).
10. **No pre-feature data.** #51 raises `KernelSchema.CurrentVersion`; a database at the older version that holds
    committed data refuses to start (`PersonalDataMigrationException`); recreate dev and demo databases. There is no
    switch that turns sealing off.
11. **Retries after erasure.** A retry of a command naming an erased subject is a duplicate when its non-personal
    members equal the stored command's, and `kernel.command-id-reused` when they differ. Its personal members cannot be
    compared: doing so would be an oracle for the erased data (open question 9).

## Scenarios

### Inventory (architecture test)

`LinePersonText.Text` (invoice-line-person-names, #508) is `[PersonalData(…, Document = true)]` with `KindMember`, used by
`SalesLine.personText`, `PostedSalesLine.personText` and `EInvoiceLine.personItemName`. The whole-word comparison of
`personal-data.in-warning` and `in-ledger-text` is `PersonalDataText.ContainsWords` in Kernel.Abstractions.

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PD1 | shipped modules (identity aside) | walk every stored type | every member named like personal data (`…Email`, `…Phone`, `…Address`, personal ID code, birth date, job title, first/last/full name; `Name`, `RegistrationNumber`, `VatNumber` on party types or with a party prefix) is classified |
| PD2 | a `[PersonalData]` member | — | its subject member is a `Guid` or `Guid?` of the same type (PD57); the kind has the party-kind form |
| PD3 | a `[PersonalData]` member | — | every member inside it named like personal data is text |
| PD4 | an exemption | — | it has a reason; no member has two classifications |
| PD5 | customers, vendors, contacts | — | record members are master data of the party's own kind and id; `SalesInvoicePosted.CustomerName` and `.Customer` are document data; `customer` is also the posting party kind |

### Sealing, keys, ledger and indexes

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PD6 | key 0x00..0x1f, `customer:…c0c1` | seal "Mari Maasikas" at `name` | `pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI` (pinned, also "", a non-ASCII text at `billing.address`, and `pd1:d:` for the document key); bound to subject, path and key; 16-byte buckets (15 chars → 32 bytes, 16 → 48) |
| PD7 | key stores (memory, PostgreSQL) | create, again, other kind/subject/tenant, erase, erase again, erase unknown, 16 concurrent first uses | one key, same later; distinct per kind, subject, tenant; tombstone; one key under concurrency. The default key database is not the tenant database, and the tenant database holds no key bytes, hex or base64 |
| PD8 | P, Q, N, sales and payments | scan every table and the server log | no name (any case, also JSON-escaped), e-mail, phone or address of P, Q, N; `pd1:` values and the segment present |
| PD9 | P, Q, S-1 | read everything; simulate | as written; list index rows `("JAA", Q)`, `("MAR", P)` with P's state; simulate equals execute |
| PD10 | S-1 | read the journal; post a sale whose text names the person; list people under full names | "S-1" (party P), "S-1 Sales"; `personal-data.in-ledger-text`; `personal-data.in-list-index`; nothing written |
| PD11 | P with S-1; key lost without tombstone | read P | `PersonalDataKeyMissingException` |
| PD12 | — | simulate registering P; register; simulate S-1; post S-1 | no key; master only; still no document key; document key |
| PD13 | P registered, S-1, PAY-1, a command naming nobody | read the audit records | the first three read `person-data.subject/pd-person:{P}`; the last does not |
| PD14 | S-3 to P decided; P erased before S-3 locks (PostgreSQL) | S-3 continues | conflict, decided again, `subject-erased`; nothing of S-3 stored |

### Erasure refused (also simulated; nothing erased)

| Id | When | Then |
| --- | --- | --- |
| PD15 | by an agent (on a person's behalf), a plugin, the system | `person-required`, rule `person-required` |
| PD16 | by a person signed in 16 minutes ago | `kernel.recent-sign-in-required` |
| PD17 | kernel without an erasure log | `erasure-log-missing`; the PostgreSQL kernel's default is no log |
| PD18 | no subjects; `[Q, unicorn:P]`; an unknown id | `no-subjects` on `subjects`; `unknown-subject` on `subjects[1].kind`; on `subjects[0].id` |
| PD19 | P erased (partly) | `already-erased` on `subjects[0].id` |
| PD20 | a subject reported as a legal person | `legal-person` on `subjects[0].id` |
| PD21 | S-1 unpaid | `open-balance`, `balance` `100.00`; after PAY-1 it commits |
| PD22 | no retention provider; 2060 | P (postings): `kernel.no-provider`; Q (none): commits |
| PD23 | 1 Jan 2034, caller sends `on` 2020-01-01 | command and event carry 2034-01-01; erasure full |
| PD24 | simulate at 1 Jan 2034 | succeeds; both keys active, log unchanged, P as written; execution equals it |

### Erasure

| Id | Given / When | Then |
| --- | --- | --- |
| PD25 | erase P on 1 Jan 2034 | one `person-data.erased(pd-person, P, 2034-01-01, null)` on P's subject stream; no entry, record or number; both P keys erased, Q's active; log entries master, document (command id, commit time); 2 record versions |
| PD26 | erase P on 1 Feb 2027 | `restrictedUntil` 2033-12-31; master erased, document active; log master only; P's record, the sale's name and snapshot and the sale row read `[erased]`; export empty; export with restricted data: only the sale's `personName`, `billing.name`, `billing.address`, flagged restricted |
| PD27 | PD26; maintenance on 31 Dec 2033, on 1 Jan 2034, again | 0; 1 (event `document-key-shredded` 2034-01-01, document key erased, log document); 0; restricted export empty |
| PD28 | PD25 | P's state, both versions, sale event (snapshot version 2), audit command, totals, sale state, sale row `[erased]`; list index `("JAA", Q)`, `("[ER", P)`; a null member stays null |
| PD29 | PD25 and S-2 to Q | Q, Q's row, Q's keys unchanged |
| PD30 | PD25 | journal exactly as before; every entry balanced; trial balance unchanged |
| PD31 | PD25 | replay equals live; live equals before with P's values replaced (subject streams aside) |
| PD32 | P and N erased (PostgreSQL) | no table or server log holds their values in any case or escaping; Q as written |
| PD33 | P partly erased | a sale to P, a payment from P, a change of P's e-mail: `subject-erased`, nothing written; Q's sale and a command naming nobody commit |
| PD34 | PD25 | same registration again: duplicate with placeholders; other segment, same id: `kernel.command-id-reused`; erase again: duplicate |

### Erasure log and restore

| Id | Given / When | Then |
| --- | --- | --- |
| PD35 | the tenant's first commit; later a full erasure | header (count 0, hash of `newday-erasure-log/v1/{tenant}`); entries 1 and 2 chained exactly by the formula; head (2, last hash) |
| PD36 | a database that recorded a log, started with an empty log or none | `PersonalDataErasureLogException` |
| PD37 | started with a backup of the log taken before an erasure | refused |
| PD38 | started with a log of as many entries but another chain | refused |
| PD39 | erasure commits, then a crash before keys and log (test hook) | keys active, log empty; next start: both keys erased, both entries appended, one `erased` event, no `reapplied` |
| PD40 | tenant and key databases copied before P's erasure; P erased on the original; start on the copies with the live log | two `erasure-reapplied` (master, document; original command and time), no `erased`; P's keys erased in the copied key store; P `[erased]`, Q as written; no table of the copy holds P's values; restart adds nothing; the original adds nothing |
| PD41 | in-memory and file logs | no header: head null, read and append refused; header once; one entry per subject and key; chain by the formula; a snapshot stays as taken; a changed, removed or swapped line breaks the chain; a new instance reads the same |

### Export, resolution, migration, real modules, surface

| Id | Given / When | Then |
| --- | --- | --- |
| PD42 | export [P, C] | exactly P's name, both e-mails, phone, address and C's name; record v1/v2 `email`, event `billing.address`, command `phone`, C's record `name`, and the reason given with each command (#815); nothing of Q; none restricted; sorted |
| PD43 | export command | agent: `person-required`; person: `person-data.exported(pd-person, P, 2027-02-01, false)`; unknown: `unknown-subject` on `subjects[0].id`; fully erased: `already-erased` (partly erased: PD60) |
| PD44 | C has P's e-mail and links P | " MARI.M@Example.test " → [C, P]; Q's phone → [Q]; P's old e-mail → none; erase [C, P] → two events in that order, both `[erased]` |
| PD45 | a database at the schema version before #51 with data; an empty one | refused `PersonalDataMigrationException`; the empty one migrates |
| PD46 | M, SI-1 credited; fiscal year from 1 Jan 2026 / from 1 Jul 2026 / from 1 Jul 2026 with SI-1 on 10 Aug 2027 in the opened year 2027/28 | on 31 Dec 2033 / 30 Jun 2034 / 30 Jun 2035 the erasure (simulated) is partial, restricted until that day; the next day it is full |
| PD47 | M, SI-1 | receivable "SI-1" (party M), "SI-1 Teenused", "SI-1 Standardmäär 24%". Full erasure: customer name and address `[erased]`, codes null, terms 14; SI-1 `customerName` and snapshot `[erased]` (version 1), totals unchanged; journal exactly as before. During retention: customer and invoice read `[erased]`; restricted export holds the invoice's `customerName` and `customer.address`. PostgreSQL: no "maasikas" in any table before or after; entries balance; replay equals live |
| PD48 | customer C "Acme OÜ" (registry code) | erase: `legal-person` |
| PD49 | — | `person-data.erase`, `.export`, `.reapply-erasure`, `.shred-document-key` need `identity.admin`; the last two are internal |

### Added after the code review of #51 (orchestrator decisions, open question 12 (h)–(u))

| Id | Given / When | Then |
| --- | --- | --- |
| PD50 | P and Q paid; Q's erasure has written its pending entries, uncommitted; P's erasure commits meanwhile and finishes after Q committed; Q finishes last, or stops right after its commit (PostgreSQL) | both commit; after a restart all four keys erased; log: P and Q master and document (master first per subject), no more; `erased` twice, no `reapplied` |
| PD51 | P erased during retention; on 1 Jan 2034 Q's erasure (pending, uncommitted) interleaved with maintenance shredding P's document key, as PD50 | maintenance 1; after a restart P's document key and Q's keys erased; log P master, then P document, Q master, Q document; maintenance finds nothing |
| PD52 | every shipped module (`Distribution.Modules()`); private customer M paid by PR-1, M as vendor paid by PM-1, as resource with a time entry billed under `name` (SI-2, #508), as contact person; in memory: SI-1 and PR-1 of M, M erased; SI-2 with M erased as a resource during its retention | no table holds "maasikas" or M's address before or after M's erasure under all four kinds; the open-item list's party name of SI-1 and PR-1 reads `[erased]` after M's erasure (payment and open-item party names are sealed for the party's subject or named at read time); SI-2's line reads its fallback (role) text and the restricted export holds its person text |
| PD53 | B restored before P's full erasure; its first start fails right after the first reapply committed | the next start reapplies the rest: `erasure-reapplied` master and document once each; both keys erased in B_keys; a third start adds nothing |
| PD54 | B restored before P's erasure during retention (1 Feb 2027) | B reapplies master only; the sale's name reads `[erased]`, the restricted export holds it, the document key is active; maintenance on B: 0 on 31 Dec 2033, 1 on 1 Jan 2034 (document key erased in B_keys, log master, document) |
| PD55 | a new database (no log head) started with a log that already holds entries for the tenant | refused `PersonalDataErasureLogException`, at every start; the log is unchanged (never adopted) |
| PD56 | a kernel constructed directly (no `CreateAsync`) on a database that recorded a log, given an empty log; on a database with an interrupted erasure (PD39), given the log | every public command and read (execute, simulate, state, list index, export, subject lookup, maintenance) fails with `PersonalDataErasureLogException`, also on a second call, and writes nothing; with the interrupted erasure, the first read or command returns only after both keys are erased and both entries logged (P reads `[erased]`; a change of P's e-mail is `subject-erased`) |
| PD57 | `[PersonalData]` text with a `Guid?` subject: a visit by P, a visit by nobody; `ProjectEntryState.ResourceName` of a time entry | sealed with the subject's key when the id is set (no plaintext in any table), `[erased]` after the subject's erasure; null without a subject |
| PD58 | a `[PersonalData]` text whose subject id is null or `Guid.Empty` | refused or throws; nothing stored, no plaintext |
| PD59 | P's erasure committed; its key and log step failed in a running kernel | the next maintenance run of that kernel erases both keys and logs both entries; again: nothing more; a restart adds nothing |
| PD60 | P erased during retention | `person-data.export` with `includeRestricted` commits (`exported(.., true)`) and is the audited path to the restricted data; without it commits too; after the document key is shredded: `already-erased` on `subjects[0].id` |
| PD61 | people named "Sale" and "Sales"; a sale's revenue line reads "S-n Sales" | the sale to "Sale" posts (not a whole word of the text); the sale to "Sales" is `in-ledger-text` |
| PD62 | every stored type (architecture test) | every member typed `JsonElement`, `object`, abstract or interface (also as a collection element or Optional) is classified |
| PD63 | a plan registering 10 people; a plan posting sales to them; a list-index page of 50 people read by a freshly started kernel (PostgreSQL) | each sends at most 2 commands to the key database |
| PD64 | P registered; P's key row deleted from the key database (a key store restored from an older backup); a restarted kernel (PostgreSQL) | simulating and executing a change of P's e-mail each fail with `PersonalDataKeyMissingException` within 10 seconds (no re-decision loop); then a command on an unrelated stream commits within 10 seconds (no lock held) |
| PD65 | a backup of the tenant and key databases taken after P's full erasure, or maintenance's document-key shredding, committed and before its key and log step; the original finishes at restart; the backup started with the live log (PostgreSQL) | the backup already holds the erasure: it shreds the keys in its key store and emits no `erasure-reapplied` (one `erased`, or one `document-key-shredded`, as before); maintenance finds nothing; a second start adds nothing. A backup taken after P's erasure during retention and started after A's maintenance shredded the document key: one `erasure-reapplied` (document) and no `document-key-shredded` of its own, still two log entries |

### Added after the merge of integration/2026-12-02 (contact details #248, list sorting #245, approvals #32)

Test data of these rows: private customer **M** "Mari Maasikas" ("Kase 1", e-mail `mari.maasikas@example.test`, phone
`+372 5555 0101`, contact person "Peeter Maasikas", postal code `50090`, city "Rakvere", country `EE`, language `et`),
then changed: e-mail `mari.m@example.test`, city "Kallaste", postal code cleared. Private vendor **T** "Tiina Tamm" ("Lepa 3",
`tiina.tamm@example.test`, `+372 5555 0303`, contact "Toomas Tammeorg", `71003`, "Viljandi", `EE`, `et`), then changed:
phone `+372 5555 0404`, contact "Kalle Kuusemets". Company customer **A** "Acme OÜ" (registry code) with contact person
"Kalev Kuusik". **B** "Aino Aasmäe" and **U** "Urmas Uba": a second private customer and vendor, for sorting.

| Id | Given / When | Then |
| --- | --- | --- |
| PD66 | M, T and A created and M and T changed as above (PostgreSQL) | no table holds any of their e-mails, phones, contact persons or cities in any case; every stored state and record version of M and T holds each of `email`, `phone`, `contactName`, `postalCode` and `city` it has as a `pd1:m:` value and `countryCode`, `languageCode` as written; M, T and A read their current values as written (ADR 0024 known limit: the contact details of #248 are sealed with the party's own keys, like its address) |
| PD67 | PD66; M and T erased (no postings: full erasure) | M's and T's `email`, `phone`, `contactName`, `postalCode`, `city` (and name and address) read `[erased]` in the state and in both record versions; country `EE` and language `et` unchanged (not personal data); M's postal code, cleared in version 2, stays null there and in the state while version 1 reads `[erased]`; nothing of A changes. PostgreSQL: no table holds M's or T's texts; replay equals live |
| PD68 | PD66 | export of `customer:M` lists exactly: the `customer.create` command's name, address, e-mail, phone, contact person, postal code and city; the `customer.update` command's e-mail and city; record version 1 with the seven members and version 2 with six (the new e-mail and city, no postal code); the reason of both commands with their time (#815); none restricted; nothing of T or A. The same for `vendor:T` (`vendor.create`, `vendor.update` phone and contact person). After the erasure of PD67 both exports are empty |
| PD69 | B, M with SI-1, SI-2 and SC-1 (crediting SI-1); U, T with PI-1, PI-2 and PC-1; the four document lists read sorted by `customerName` / `vendorName`, both directions, before and after the credit memos (PostgreSQL) | no list-index partition or sort key holds a four-character piece of any of these names (any case): the sort keys built from a party's name keep only `PersonalDataSortKey.Prefix` (`AIN`, `MAR`, `URM`, `TII`); ascending lists B's documents before M's and T's before U's, descending the exact reverse; the rows show the names as written |
| PD70 | Bot (agent-1 for Ann) creates the private vendor T from an e-mail (provenance `email`): `vendor.create` waits for approval (policy engine #32, document-sourced party data); Ben approves (the plan commits as the stored command, `CommitsAs`) | while pending: no table holds T's name, address, e-mail, phone, contact person or city (PostgreSQL: `command_log`, `audit_record`, `event`, the approval's `stream` row included); the approval's step input reads as written (decision 12 (v)). Approved: T is created as the agent; still no plaintext in any table; T reads as written |
| PD71 | customer K and vendor K' with a registry code and `naturalPerson` true | a change leaving `naturalPerson` out keeps true (erasure simulates); `naturalPerson` given as null clears it, so it is derived again: `legal-person` on `subjects[0].id`; given true again, erasure simulates. The generated metadata marks `customer.update`'s and `vendor.update`'s `naturalPerson` as cleared by null (`x-null-clears`), like the other clearable members |
| PD72 | PD70 approved | the agent's retry of the same `vendor.create` (same command id, a new plan) is a duplicate (`committed`, `duplicate`), never `kernel.command-id-reused`; on both kernels |
| PD73 | PD72, then T erased (no postings: full) | the same retry is still a duplicate (decision 11: compared on the non-personal members, the personal ones masked) |
| PD74 | PD70 pending, then approved, then T erased | before the erasure the export of `vendor:T` holds, next to the `vendor.create` command and record items, the approval's copies: source `command`, contract `approval.request`, and source `event`, contract `approval.requested`, member `steps[].input.email` (and the other members) with T's values; after the erasure the approval state's step input reads `[erased]` for `name`, `address`, `email`, `phone`, `contactName`, `postalCode`, `city`, while `postingGroup` and `commandId` read as written; the export is empty. PostgreSQL: no table holds T's texts |
| PD75 | every stored type (architecture test) | members named like `…ContactName`, `…City`, `…PostalCode`, `…Recipient(s)`, `…Sender` or `…ReplyTo`, or named exactly `To`, `Cc` or `Bcc`, are classified too (`LinkTo` or `UpTo` are not addresses, so `To` is not matched as an ending) (the contact details of #248 and the e-mail parties of #93, #112) |
| PD76 | natural-person customers N1 and N2 (`naturalPerson` true, no country) both with registration number `48001010007` (a personal code) and VAT number `EE100000777`; the same for vendors | N2 is saved with no duplicate warning; no row of the party number index exists for either number's comparison key, on both kernels; PostgreSQL: no table holds the SHA-256 hex of either key nor the plain numbers (decision 12 (w)). A legal-person customer L with `48001010007` created afterwards gets no warning either (N1, N2 are not indexed) |
| PD77 | legal-person customer L with registration number `10000005`; `customer.update` L `naturalPerson` true; then legal customer X created with `10000005`; then `customer.update` L `naturalPerson` false; then legal customer Y created with `10000005` | after the first update the index row of `10000005` lists no L and X is saved without a warning; the updates changing only `naturalPerson` carry no warning (decision 4 of the parties spec warns only when a number's comparison key changes); after the second update the row lists L and X again and Y warns naming L and X in number order; on both kernels. Legal persons' duplicate warnings are otherwise as in parties P26-P35 |

### Added after the second review of #51 (orchestrator decisions, open question 12 (x)-(z))

Test data of PD78 and PD79: as PD66-PD74, plus private customer **C** "Piret Pihlakas" ("Pihlaka 5") with T's e-mail
`tiina.tamm@example.test`. PD80 uses the toy module `pd-ambiguous` and a second toy module that registers the same
command name for another type (see the row).

| Id | Given / When | Then |
| --- | --- | --- |
| PD78 | C created; Bot (agent-1 for Ann) proposes the private vendor T from an e-mail (PD70), so T exists only inside the approval's `steps[].input`; the approval left pending, or rejected by Ben, or approved by Ben | `FindSubjectsAsync(tenant, company EE, " TIINA.TAMM@Example.test ")` (the company the export and erasure run in, 12 (aa)) returns `[customer:C]` while pending and after the rejection (T is not returned: no module's subjects provider knows it), and `[customer:C, vendor:T]` after the approval (T created; each subject once); `person-data.export` and then `person-data.erase` of exactly the returned set commit (one `person-data.exported` and one `person-data.erased` per returned subject), and C reads `[erased]`; on both kernels |
| PD79 | PD70 pending | the agent retries the same `vendor.create` (same command id, a new plan), simulated and executed: not committed, not a duplicate, the same approval id, level approval required, the same error codes as the first answer, never `kernel.command-id-reused` or `approval.command-already-pending`; still exactly one `approval.requested`; the approval still pending with its input as written; T not created; PostgreSQL: no table holds T's texts; on both kernels |
| PD80 | two module catalogs built in one process register the command name `pd-ambiguous.register` for two different types (one with a `[PersonalData]` name, the other with none); a kernel installing the first; policy: Bot's `pd-ambiguous.register` and `pd-ambiguous.register-unique` (a name one type only registers) need approval | Bot's `pd-ambiguous.register` with the name "Urmas Udras" fails loudly, simulated and executed (an exception, or a refusal with a typed error; never a pending approval): no `approval.requested` event, no approval; PostgreSQL: no table holds the name. Bot's `pd-ambiguous.register-unique` with "Viivi Vaher" waits for approval as usual and its input reads as written; PostgreSQL: no table holds that name either; on both kernels |

### Added after the third review of #51 (orchestrator decision, open question 12 (aa))

Test data: real Sales modules with the Estonian pack. Company **A** is the company of PD66-PD80 (EE, the default test
company); company **B** a second company (EE, pack applied) in the same tenant. Private customer **C1** "Mari
Maasikas" in A and private customer **C2** "Mari Maasikas" in B, both with e-mail `mari.maasikas@example.test` (one
human, two subjects with different ids). Legal-person customer **Acme** "Acme OÜ" (registry code `10000001`, no
`naturalPerson`, so derived legal) in A with e-mail `tiina.tamm@example.test`, and private customer **T** "Tiina Tamm"
in A with the same e-mail (a customer here; no vendor T exists in this row); Acme's id sorts before T's.

| Id | Given / When | Then |
| --- | --- | --- |
| PD81 | C1 in A, C2 in B | `FindSubjectsAsync(tenant, A, " MARI.MAASIKAS@Example.test ")` returns `[customer:C1]` only; with B, `[customer:C2]` only; with a third company that does not exist, nothing. `person-data.erase` of `[customer:C2]` run in A is refused `unknown-subject` on `subjects[0].id` (12 (a)); nothing erased. `person-data.export` and then `person-data.erase` of A's result, run in A, commit (one `exported` and one `erased`, for C1); C1 reads `[erased]` while C2 still reads its name and e-mail as written, and find with B still returns `[customer:C2]` (with A, nothing). Then the erasure of B's result run in B commits and C2 reads `[erased]`; on both kernels |
| PD82 | Acme and T in A | `FindSubjectsAsync(tenant, A, "tiina.tamm@example.test")` returns `[customer:Acme, customer:T]`; `person-data.export` of that set commits (one `exported` per subject, in that order); `person-data.erase` of that set is refused `legal-person` on `subjects[0].id`, nothing erased (T and Acme read as written); `person-data.erase` of `[customer:T]` commits (one `erased`, T reads `[erased]`, Acme reads its name and e-mail as written); on both kernels |

### Added for #451 (retention per country)

A localization's retention answer applies to the companies of its own country only. The provider that fills
`person-data.retention` checks the company's country (from the company record, not the packs applied) and gives no
answer for a company in another country; that company then gets the default, as if no provider were installed
(PD22), so its accounting law is never taken from another country's localization. Test data: company **A** (country
EE, financial year from 1 Jan 2026) and company **F** (country FI, financial year from 1 Jan 2026) in the same tenant,
both kernels with `Localization.EE` installed.

| Id | Given / When | Then |
| --- | --- | --- |
| PD83 | A, with or without the Estonian pack applied | The retention for a record dated 5 Nov 2026 is 31 Dec 2033 (decision 9); for one dated 5 Nov 2027 (year 2027 opened) 31 Dec 2034 |
| PD84 | F, no pack applied | No answer for any record date: whatever asks the slot gets `kernel.no-provider`, as PD22; A in the same tenant still gets PD83's answer |

### Added for #969 (a module that cannot answer)

Finding, erasing and exporting ask `person-data.subjects` what each module knows about a person. When a module cannot
answer (it refuses, fails, gives an answer that cannot be used, or drops what an earlier module answered, #909), the whole request is refused with
`personal-data.provider-failed`: no field, rule `provider-answers`, args `slot` and `provider`, the name of the installed
module (`unknown` when it cannot be told). Its part is never left out unsaid. What the module says itself (code, text, rule,
args, exception) stays out of the error, since it may hold the person's data; the trace gets the module's name and the
exception's type name only. Whoever runs the server updates or repairs a module of ours; whoever manages the
extensions updates or uninstalls an extension. `FindSubjectsAsync` throws it as `QueryRefusedException`,
which the read surface answers with 400; no REST or MCP route offers the search yet. The two commands are refused with
it as with any other error. A failing database, a timeout of it, a lost key (PD64) and a cancellation stay what they
are, also inside a plugin's read ([wasm-plugin-host](../wasm-plugin-host.md) WPH46, #1026). One limit: a stored state that cannot be read (it does not fit its type) is reported as the
failure of the module that read it. Test data: P (new e-mail), Q and
contact C with P's e-mail, linked to P, and a module whose provider fails for P with P's name in its text; both kernels.

| Id | Given / When | Then |
| --- | --- | --- |
| PD110 | the provider refuses with P's name in the text, the rule and the args, throws, asks a slot nobody provides, or answers without the linked subjects; find P's e-mail; find Q's phone | `personal-data.provider-failed` naming the module, with nothing of P or C in the error, the exception or the trace; Q is found as before |
| PD111 | it fails for P only; find C's name | refused the same way: C's facts link P |
| PD112 | as PD110; `person-data.erase` and `person-data.export` of Q and P, simulated and executed | the same error each time; nothing is written and both keys stay active |
| PD113 | the provider refuses once with P's e-mail as `args.provider` and answers when asked again; find P's e-mail | refused with `provider` `unknown` |
| PD114 | a cancellation, a database error, a database that does not answer in time or a lost key while the provider reads; find, erase, export | the same exception comes out of each; nothing is written |
| PD115 | a module after the toy module answers that nobody knows P, that P is no natural person, or C without its links; find, erase, export | the same error, naming the module that dropped the answer, with nothing of P or C; nothing is written and P's key stays active |

### Added for #752 (document numbers, dates and moments in list index keys)

**The bug.** The list index check (decision 3) compares a sealed text without a letter (a postal code, a registration
code, a phone written as digits) whole against every key and partition of its state. The key helpers write digits that
are not personal data: `ListKeys.Number` pads a document number's trailing digits to 19 (`SI-150` is
`SI-␁0000000000000000150`), `Date` writes `2026-11-05`, `DateDescending` seven digits, `Moment` the 19-digit UTC ticks.
A party's postal code inside one of them refuses an ordinary posting. Proven on both kernels by the failing tests of
#752: a customer with postal code `0150` (Oslo) gets no invoice SI-150, one with `00100` (Helsinki) no SI-100, one with
`2026` no invoice dated in 2026 (`personal-data.in-list-index`, index `sales.invoice-list`). The ledger text check has
the same fault for whole words: a customer with postal code `10115` (Tallinn) gets no SI-10115, one with registration
code `10000150` no SI-10000150 (`personal-data.in-ledger-text`, the entry's text is the invoice number).

**How likely.** A code with leading zeros (Norway 0xxx, Finland 00xxx, also US, Italian and French codes starting
with 0) is inside the padding of every number that starts with its other digits: `00100` blocks SI-100, SI-1000 to
SI-1009, SI-10000 to SI-10099, and so on, about one number in a thousand below a million, for every customer with that
code. Any other code blocks the numbers whose digits contain it (rare below 100 000, certain when the number equals
it). A four-digit code equal to a year blocks every document of that customer dated or due in that year. A 19-digit
moment holds a given four-digit code in about one entry in 600, at random.

13. **Fixed-format key segments.** `ListKeys.FixedMark` is the reserved character U+0003. The helpers that write
    digits which are not personal data close each run of digits they write between two marks, a *closed run*
    `␃digits␃`, and nothing else writes the mark:
    - `Date(d)`: `␃yyyy-MM-dd␃`; `DateDescending(d)`: `␃` seven digits `␃`; `Moment(t)`: `␃` 19 digits `␃`.
    - `Number(no)`: the text before the trailing digits with each run of ASCII digits in it closed, then the
      separator, then the padded digits closed: `SI-150` → `SI-␁␃0000000000000000150␃`, `2026/150` →
      `␃2026␃/␁␃0000000000000000150␃`, `ABC` → `ABC␁␃0000000000000000000␃`.
    - **Lookup keys (review B1; round 2 MA1, MA4, minor 3; implementation review M2).** `SearchKeys` (and so `Lookup` and `PersonalLookup`)
      closes every run of ASCII digits in the id key, as `Number`'s text part does: the folded id `SI-10115` is the key
      `SI-␃10115␃`. An id in GUID form (`ToString("D")`, 36 characters) is left unmarked, so the check still blanks it
      as a GUID (MA1: marked, `…0000␃EE␃100001` is no GUID, and its hex would be searched for windows such as `EE10`
      of a VAT number `EE100000001`). A word key of the label or detail closes its digit runs only when **every** run
      in that word is also a run of the id's key (a detail repeating the document number, `10115 Tallinn` of
      SI-10115). A word with any other run stays all-open, unmarked, and is checked in full, so it is never masked
      (MA4: a phone shown in a detail is still refused; implementation review M2: a word that mixes the id's run with
      others, `2026-11-05` of PO-11 or `SO-5 2026-11-05` of SH-5, is keyed as typed, so `2026-11` and `SO-5 2026`
      still find them, as LV93 promises). Word starts are found on
      the text without marks, as today; the marks are added after. The three-character cut of `PersonalLookup` counts
      characters other than the mark, and the run it cuts stays open: `10115 Tallinn` of SI-10115 → `␃101`, and also a
      run that ends exactly at the third character loses its closing mark (`123 Main` of X-123 → `␃123`, never
      `␃123␃`, minor 3). An open run masks nothing (below), so the prefix allowance is unchanged.
    - **Lookup prefix (round 2 MA2, minor 2).** `SearchText` stays unmarked: list searches (`SearchMatches`, LU10)
      compare it with unmarked row fields. A new helper `ListKeys.LookupPrefix(text)` first trims and folds (as
      `SearchText`), then closes every digit run but the one that ends the text, which stays open: `SI-101` →
      `SI-␃101`, `  si-10115 ` → `SI-␃10115`, `10115 x` → `␃10115␃ X`, blank → empty. Each is a prefix of the key it
      finds. A lookup reads the word keys under both `LookupPrefix` (the closed words) and, when it differs,
      `SearchText` (the words left as typed), and merges what it finds; the personal fallback reads the first three
      characters of each, counted without marks as the cut counts them. `LookupPrefix` is for reads only: it ends in
      an open run, so a key built from it could close that run around digits written after it. Only
      `ListIndexReads.cs` calls it (a PD97 lint). The in-memory `Matches` and `SearchMatches` answer as before. A lookup over no personal data finds PO-150 by `PO-1`
      (`PO-␃1` is a prefix of `PO-␃150␃`).
    - `CheckListIndex` masks, in every sort key and partition, each closed run: `␃`, then only ASCII digits and
      hyphens (`[0-9-]*`), then `␃`. An unclosed mark, or one followed by any other character before the next mark,
      masks nothing. Digits written straight after a closed run are not part of it (`Date(d) + "55550101"` is searched;
      PD93). A run with a letter, a space, `+`, `@` or `.` in it is never masked, so a mark can only hide a letterless
      text made of digits and hyphens, and only where a module passed that text through one of these helpers
      (decision 14 proves no shipped module does). The rest of the key is searched as before; lettered pieces are
      searched in the key with the marks deleted (not masked), so a mark cannot split a four-character window
      (review m3).
    - `CheckListIndex` also searches the key with only GUIDs blanked (before the marks are masked) for every sealed text
      that itself holds the mark, so a person's text written into a key by hand cannot pass as a closed run (review M5).
      For the lettered search it blanks GUIDs again after deleting the marks (belt and braces for MA1: a GUID a module
      passed through a marking helper is still blanked). When the masked key still holds a mark (an open run, or a
      closing mark whose opening one a module wrote by hand or with `LookupPrefix`), the check also searches the raw
      key (GUIDs blanked, nothing masked) for every letterless sealed text, so `LookupPrefix("SI-101") + phone +
      Date(d)`, whose `␃101{phone}␃` is a closed run, is refused (implementation review minor 1).
    - So that only the helpers write the mark, `ListKeys` replaces every C0 control character (U+0000 to U+001F) in a
      text it is given with a space (today only NUL and the separator), in `Text`, `Id`, `Filter`, `PersonalText`,
      `SearchKeys`, `SearchText`, `LookupPrefix`, `Lookup`, `PersonalLookup`, `Join` and the text part of `Number`. The collated overloads
      (`Text(text, collation)`, `PersonalText(text, collation)`) clean the text before the collation keys it (review
      M3). A company collation whose key holds the mark or any other C0 character but the separator is refused like
      one holding the separator (`kernel.invalid-index-key`, rule `index-key-valid`), and nothing is stored.
    - **`Join` cleans, never throws (round 2 MA3).** `Join` keeps in each part the separator and the helpers' closed
      runs, and replaces any other C0 character, and any mark that is not part of a closed run (`␃` digits and
      hyphens `␃`), with a space, as the other helpers clean their texts. It never throws: a lot number scanned from a
      GS1 barcode holds U+001D and one pasted from a spreadsheet a tab, and such a receipt must commit and be indexed
      (`L␝01` is keyed `L 01`).
    - **The helpers are for keys only (review M1).** A key helper's output holds the mark, so it must not reach a row,
      an id or a lookup option's text. These call sites use it outside a key and change to plain ISO
      (`d.ToString("yyyy-MM-dd", InvariantCulture)`) in the implementation PR:
      `SetupReads.cs:502` (accounting period row id), `PlanningReads.cs:395` (a row id `{key}@{date}`) and `:448`
      (parses the last part of a sort key: it strips the marks before `DateOnly.Parse`), `OrderReads.cs:482, 484, 579`,
      `OrderOperationsReads.cs:341`, `SalesOrderReads.cs:386, 388` (lookup option details) and
      `ManufacturingListReads.cs:415, 431` (version lookup options). PD100 guards the rows and options the sweep's
      world reaches and the purchase order lookup. The rule PD100 checks is "no C0 character other than the
      separator" (round 2 minor 5): row ids that join their parts with `Join` (`InventoryReads.cs:806, 841`,
      `MethodChangeReads.cs:43`) hold U+0001 by design and are round-tripped by clients as opaque ids; they hold no
      closed run, because their parts are item, location and version codes, not key helper output. The mark and every
      other C0 character never belong in a row or option.
    - **Why a mark, not shapes or typed parts.** The key is a string the module joins with `ListKeys.Join` or `+`, and
      the kernel sees only that string, also when it checks a stored key at a rebuild. Guessing by shape (mask every
      19-digit or `yyyy-MM-dd` segment) would also mask a segment a module built by hand from a sealed text (a phone
      `55550101` padded with `ToString("D19")`), and the kernel could not tell the two apart. Typed key parts would
      change `ListIndexEntry` and every key builder (about forty index definitions) for the same result. The mark is
      in the stored key, so the check is the same in both kernels, and the kernel can verify what it masks: digits
      and hyphens between marks only the helpers write.
    - **Why U+0003.** U+0001 is the separator and U+0002 is what `RangeEnd` appends, so `[part, RangeEnd(part))` still
      holds exactly the keys `{part}␁…`. The mark sorts below every printable character, so keys written by the same
      helper keep their order (dates, numbers of one series, moments: the closing mark is at the same place in each).
      Only the relative order of two series whose prefixes have a digit and a non-digit at the same place can change
      (`SI1…` and `SI-…`); no list promises an order between series.
    - **Versioning (review M2).** `ListKeys.FormatVersion` (2 with this change; today's format is 1) is part of what
      an index is built from: the PostgreSQL kernel records `list_index.category` as
      `{category}[|collation:{fingerprint}]|keys:{FormatVersion}`, as it already folds in the collation fingerprint
      (`PostgresKernel.BuiltFrom`). Every index is rebuilt once at the first start after the change (in `live`, at the
      deploy), with no index version of any module raised, and any later format change rebuilds them all again. The
      in-memory kernel builds its entries on every start. A further start finds every index built at the current
      format and builds nothing (`list_index.built_at` unchanged, minor 1). The rebuild never runs the personal-data check (it stores
      the entries of states already committed), so it cannot refuse a start. Its cost: one pass over the stream rows
      of every indexed category while commits wait on a share lock on `stream`, a few seconds at `live`'s size (review
      m1). The as-of reads that build a cursor from a key helper (`OpenAmounts.PostedAfterAsync`,
      `BankAccountFigures.LatestStatementAsync`) agree with the stored keys again only after the rebuild; PD99 proves
      they do. **The key helpers are for list index keys only** (implementation review M1): `FormatVersion` rebuilds
      list indexes, not read models, whose rows are rebuilt only when the model's own version rises. A read model that
      keys its rows with a key helper must raise its model version when the format changes; better, it does not use
      them. The inbound e-invoice order model (`EInvoicingReads.cs:362`) goes back to `UtcTicks.ToString("D19")`, as
      its descending key already is, so its rows keep their keys and need no rebuild; PD100 checks its keys hold no
      mark.
    - **Cursors (review m2).** A scan cursor holds a sort key. Its prefix moves from `s1.` to `s2.`
      (`ListIndexReads.BoundPrefix`), so a scan cursor made before the change is refused as invalid paging (LU27)
      instead of continuing from a key the rebuilt index no longer holds. A plain page cursor is not bound; one made
      before the deploy and used after it continues from the wrong place once (an empty or short next page); cursors
      are not stored, so this lasts one click. The same holds, and is accepted as a known limit, for the other cursor
      formats that carry a sort key built by the helpers (implementation review minor 3): `m2.` (`ListPaging`), `i1.`
      (`ListIndexCursor`), `t1.` (lot trace), `p1.` (planning) and `k1.` (`ReadSurface`). None is bound to the key
      format; each continues once from the wrong place after the deploy.
14. **Sentinel sweep: the guard for what the mark hides.** The run-time check cannot see a sealed text a module passes
    through `Number`, `Date`, `DateDescending`, `Moment` or a lookup key. A test proves no shipped module does, as GS3
    does for the search terms of #753. A demo company of every shipped module in which every sealed member of the
    seeded customers, vendors and contacts (and so the snapshots of their documents) holds a distinct sentinel: some
    with letters, and letterless ones made only of digits and hyphens (the only texts a mark can hide: `97531`,
    `8642-0975`, `86420864`). It commits the seed and builds every list index entry of every stream the kernel holds
    (`ModuleCatalog.ListIndexEntries`). Then, on the raw keys and partitions (GUIDs blanked, nothing else masked):
    - no entry holds a whole letterless sentinel, either in the key with the marks deleted or as `ListKeys.Number`
      writes it (review M4: a sentinel with a hyphen is split by `Number` into a prefix and padded digits);
    - no entry holds four consecutive characters of a sentinel with a letter, case ignored, in the key with the marks
      deleted;
    - no journal entry or line text holds a letterless sentinel (the guard decision 15 relies on).
    A negative control proves the sweep finds a sentinel padded like a number, wrapped in `Number`, and with a mark
    inside. **Coverage (review M4).** Every category that a list index reads and whose state type
    `PersonalDataInventory.Holds` is reached by the seed or is on the sweep's allow-list with a reason; an allow-list
    entry the seed reaches, or that holds no personal data, fails the test. Today the seed reaches customers, vendors,
    contacts, sales invoices, credit memos and quotes, purchase invoices and credit memos, and open items; the
    allow-list has one entry, `bank.payment-file` (its keys are the execution date and the file id, its partitions
    the bank account code and status; no party member is read; seeding it needs the four-eyes vendor bank account
    flow). Bank postings and project resources are not on the list because their states hold no personal data the
    inventory knows. A module that starts listing a new state holding personal data fails the sweep until it is
    seeded or allowed with a reason.
    An architecture test (a lint, not a proof: a mark computed another way is not found) finds the mark (`\u0003`,
    `\x03`, `(char)3`, `(char)0x03`, the character itself, or `FixedMark`) in no source but `ListKeys` (writes it),
    `PersonalDataKernel` (masks it) and `ModuleCatalog` (refuses it in a collation key).
15. **Ledger texts compare only texts with a letter.** `CheckStep` skips sealed texts without a letter in the ledger
    text check, as the warning check already does (command-warnings decision 1). A journal text is made of document
    numbers, dates and amounts; a postal code or registration code equal to one of them is a coincidence, and refusing
    the posting blocks the books on data that is not personal.
    **What is left, honestly.** A module that wrote a letterless personal text into a journal text (a natural
    person's personal code used as registration number, a phone written as digits) would no longer be refused. So
    would a user who types one into a free text that becomes a journal line description, the likeliest being a bank
    posting's line description (`bank.post-to-account`, or a statement line's remittance text carried into it): the
    text would stay in plaintext in an immutable ledger and outlive an erasure. Shipped modules name the party by
    `PartyRef` only, and decision 14's sweep fails if one writes a letterless sentinel into a journal text; partner
    plugin code and typed descriptions are not covered by either (the check is a safety net, not a boundary,
    decision 3; free text is not inventoried, "Not in this increment"). **This is a security choice for Villem**
    (`needs-villem` on the PR): accept the residual risk as above, or keep refusing letterless texts in journal texts
    and accept the wrong refusals PD88 and PD89 show. The same choice covers list index keys: a label or detail run
    is marked only when the id holds it (round 2 MA4), so a phone shown in a lookup detail is still refused, but a
    sealed letterless text that equals a run of the option's own document number is masked there too. A length threshold (compare letterless texts of 11 characters or
    more, the length of an Estonian personal code) was considered and rejected for the core: lengths are
    country-specific and the core is country-neutral (design rule 8). A later alternative that keeps the core neutral
    is a localization slot that says which letterless sealed texts are identifying in that country (an Estonian
    personal code by its checksum), which the ledger check would then compare again.
16. **Scope: global search (#122, PR #753).** Its decision 3 masks, for `search.*` indexes only, the keys built from
    terms a card declares not personal, and leaves this bug to #752. Both masks belong in the one masking step of
    `CheckListIndex` (GUIDs, closed runs, declared labels and codes, declared non-personal search terms). When both
    have landed, #753's decision 3 is amended to say so: a document number in a search key is written with
    `ListKeys.Number` and so carries the marks; GS3's sentinel sweep and decision 14's share one sentinel fixture.
    Whichever lands second makes that change. **Done (22 Dec 2026):** global-search erratum 8; its keys are folded texts,
    not `ListKeys.Number`, and are left out of the check as a whole.

**Not changed (known limits).**
- A filter value is not typed: `ListKeys.Filter` lower-cases it (`|invoice:si-10115`), and the partition is searched
  as before. The credit memo of SI-10115 to a customer with postal code 10115 is still refused (rare: the code must
  equal four or more consecutive digits of the invoice number). Follow-up #759.
- Numeric segments a module pads by hand (`ToString("D6")` line numbers, `D9` statement lines, `D19` positions and
  versions in Banking, E-invoicing, Inventory, Manufacturing and Orders keys, the Crm quote revision) are not marked
  and are searched as before. A wrong refusal is possible there; nothing leaks. A `ListKeys.Sequence` helper with the
  marks is follow-up #758, not this change.
- The text part of a document number keeps its letters searched: a number series prefix that holds a sealed text with
  a letter is refused as before (PD93).
- A lookup word that mixes the id's digits with others stays unmarked (decision 13, implementation review M2), so a
  party whose letterless sealed text equals the id's run in such a word is refused there (`10115 · 55550101` of
  SI-10115 to a customer with postal code 10115). A wrong refusal is possible; nothing leaks.
- The lot list's cursor rebuilds the lot's stream key for its tie-break from the sort key (`LotReads.cs:173`), which
  holds the lot as `Join` cleaned it. For a lot that holds a control character (`L␝01`, keyed `L 01`) that stream key
  is not the lot's, so a page that ends on it may repeat or skip a row with the same sort key on the next page. Lots
  with control characters are rare (a scanned GS1 code); accepted (implementation review minor 4).

**The implementation PR also updates** `docs/system/components/Kernel.Abstractions.md` (`ListKeys`: the mark, closed
runs, `FormatVersion`, `Join` cleaning, C0 cleaning, marked lookup keys and `LookupPrefix`) and
`docs/system/components/Kernel.md` (the masking step of `CheckListIndex`, the raw search for marked sealed texts, the
ledger text check, `BuiltFrom` with the key format, the collation refusal) (review m9).

| Id | Given / When | Then |
| --- | --- | --- |
| PD85 | Customer with postal code `0150`; invoice series at 149, so `sales.post-invoice` draws SI-150; also SI-1 (series at 0) as the control | Both commit and are rows of `sales.invoice-list`, on both kernels (today SI-150 is refused `personal-data.in-list-index`) |
| PD86 | Postal code `00100`; SI-100 | Commits and is listed, both kernels |
| PD87 | Postal code `2026`; SI-1 dated 5 Nov 2026 (the date part of every key, due date too) | Commits and is listed, both kernels |
| PD88 | Postal code `10115`; SI-10115 (also a whole word of the entry's text and the invoice lookup's id key) | Commits and is listed, both kernels (today `personal-data.in-ledger-text`; once that is fixed the keys would refuse it too) |
| PD89 | Registration code `10000150`; SI-10000150 | Commits and is listed, both kernels (today `personal-data.in-ledger-text`) |
| PD90 | Postal code `0150`; SI-1 posted; credit memo series at 149 | `sales.post-credit-memo` of SI-1 draws SC-150 and commits, both kernels |
| PD91 | Vendor with postal code `0150`; purchase order series at 149; purchase invoice series at 149 | PO-150 commits (order states hold no sealed text, so the check does not run; a guard). PI-150 (the invoice holds the vendor's snapshot) commits |
| PD92 | Toy module: person P with phone `0150`, `2026`, the seven digits of `DateDescending(5 Nov 2026)`, or five digits taken from the ticks of `Moment(5 Nov 2026 10:00 UTC)`; P listed at `Number("P-150")`, `Date(5 Nov 2026)`, `DateDescending(…)`, `Moment(…)` respectively; also at `Join(Date(d), Number("P-150"))` with phone `2026` and address `0150` | Registered and listed, both kernels. No shipped Moment-keyed index (CRM interactions, inbox items, received e-invoices) holds a sealed text today, so this case is kernel-level |
| PD93 | Toy module: P listed at a key built by hand, `P-␁0000000000000000150` with phone `0150` (no mark); at `Join(Date(d), Text(name))` (name with letters); at `Number("Mari Maasikas 150")`; at `Date(d) + "55550101"` with phone `55550101` (digits straight after a closed run); at `P␁` + phone where the phone is `␃55550101␃` (a sealed text holding the mark, written by hand); at `LookupPrefix("SI-101") + phone + Date(d)` with phone `55550101` | Each refused `personal-data.in-list-index`, nothing stored, both kernels: only closed runs the helpers write are masked, never a letter, never digits outside them, never a sealed text that holds the mark |
| PD94 | Toy module: P with address `1500` | `pd-test.post-sale` S-1500 (entry text `S-1500`) commits; `pd-test.post-sale-named` (the text names P) is still refused `personal-data.in-ledger-text` (PD10), both kernels |
| PD95 | `ListKeys.Text`, `Id`, `PersonalText`, `Filter`, `SearchKeys`, `Lookup`, `PersonalLookup` and `Number` of a text holding U+0002, U+0003 and U+001F; the collated `Text` and `PersonalText` with the Estonian collation; `Join` of the helpers' output, of a part holding U+0002, U+001D or a tab, an unclosed mark or a mark around a letter; a stock receipt of lots `L␝01` and `L⇥02`; a company collation whose key starts with `␃1␃` | No result holds a C0 control character of its input (the separator and the helpers' own closed runs aside); `Join` keeps the helpers' output and puts a space for anything else, never throwing; the receipt commits and its lots are keyed `L 01` and `L 02`; the collation's key is refused `kernel.invalid-index-key` and nothing is stored |
| PD96 | Decision 14's seeded world, every shipped module | No list index entry holds a letterless sentinel (marks deleted, or as `Number` writes it) or four characters of a lettered one; no journal text holds a letterless sentinel; the seed reaches at least the invoice, credit memo, customer, vendor and contact lists; every listed category holding personal data is seeded or allowed with a reason; the negative control is found |
| PD97 | Every product source file (a lint) | The mark (`\u0003`, `\x03`, `(char)3`, `(char)0x03`, the character, `FixedMark`) appears only in `ListKeys`, `PersonalDataKernel` and `ModuleCatalog`; `LookupPrefix` is called only in `ListIndexReads.cs` |
| PD98 | The helpers; invoice SI-10115, purchase invoice PI-10115 and the open item of SI-10115, each of a party with postal code `10115`; PO-150; PO-11 ordered 5 Nov (detail `… 2026-11-05`) and shipment SH-5 of SO-5 posted 5 Nov (detail `SO-5 2026-11-05`); a customer whose id is `…-0000ee100001` with VAT number `EE100000001`; toy lookups over a person whose detail repeats the option's number `P-10115` (phone `10115`) or shows the phone `55550101` (option `P-1`) | `Date`, `Number`, `DateDescending` and `Moment` write closed runs (`␃2026-11-05␃`, `SI-␁␃…150␃`); `SearchKeys` holds `SI-␃10115␃`, leaves a GUID id unmarked, closes a word's runs only when the id holds every one of them (`2026-11-05` of PO-11 and `SO-5 2026-11-05` of SH-5 stay as typed); `PersonalLookup` cuts `10115 …` to `␃101` and `123 …` to `␃123`; `SearchText("SI-101")` is `SI-101` and `LookupPrefix("SI-101")` `SI-␃101`; `Matches` and `SearchMatches` answer as before (`SI-101` and `1000` still find). The documents post; the sales invoice, purchase invoice and open item lookups find them by `SI-101`/`PI-101`, `si-10115`/`pi-10115` and the whole number, and the invoice list's search by `SI-101` and `1011`; the purchase order lookup finds PO-150 by `PO-1` and PO-11 by `2026-11`; the shipment lookup finds SH-5 by `SO-5 2026`; the customer is created; the toy person is listed in the first case and refused `personal-data.in-list-index` in the second; all on both kernels |
| PD99 | PostgreSQL: a database with invoices of 5 and 12 Nov and statement S1 (1-30 Nov), its `list_index.category` values stripped of `\|keys:…` and its stored keys and partitions of the marks (the old format); the kernel restarts on it. Also a scan cursor of the invoice list with its prefix set back to `s1.` | Every index records `\|keys:`, and a third start leaves every `built_at` as the second set it; the statement and open item keys carry the mark again; the latest statement as of 30 Nov is S1 and as of 29 Nov none; open items posted after 4 Nov are two, after 5 Nov one, after 12 Nov none. The new scan cursor starts `s2.`, and the `s1.` one is refused as invalid paging |
| PD100 | Decision 14's seeded world: every query (with no filter) and every lookup (empty search); the purchase order lookup of PO-150; the inbound e-invoice order model after one e-invoice is received | No row string or option id, label or detail holds a C0 control character other than the separator (which `Join`-built row ids hold by design); PO-150's option shows `2026-11-01`; no key of the order model holds a C0 character but the separator, and its ascending key holds the receipt's ticks as 19 plain digits |

### The reasons of commands in the export (#815, decision 8)

| Id | Given / When | Then |
| --- | --- | --- |
| PD101 | a command about P with a reason and a label, one about P with neither; export [P]; [Q] | [P]: the reason and the label of the first, with its id, name and time; nothing of the second. [Q]: neither |
| PD102 | a command that stores data about P and Q and only reads N; one that only reads P; export each and together | the first's texts in full for each exported one of P and Q, never for N; the second's for nobody |
| PD103 | a shared reason of P and Q, one of P alone, one of Q alone; P erased during retention; then the retention ends | during retention: P's own only with `includeRestricted`, marked restricted; the shared one only with it and with both exported. Afterwards: P's own and the shared one for nobody, Q's own still for Q |
| PD104 | an agent's command that waits for approval, then approved; export [P] | waiting: the request's reason and label once from the command, with the time of the request; approved: also those of the command, with its own time |
| PD105 | PostgreSQL: a reason stored in the nested form from before #811 for P and Q, N only read | listed for P and Q as written, never for N |
| PD106 | PostgreSQL: a shared reason of P, Q and N; P's key rows deleted, not erased; export [N]; then Q erased, export [N] | `PersonalDataKeyMissingException` that names the command; then no fault and the reason is not listed (erased wins over lost, as PSK13) |

## Approved tests changed

#815 (decision 8): PD42 (`PersonalDataScenarios`) and PD68 (`PersonalDataPartyDetailsTests`, both kernels) assert the exact
content of an export. The test context gives every command a reason, so the expected lists gain it. Nothing else in them
changes.

#752 (decision 13): `tests/NewDay.Kernel.Tests/ListKeysReviewTests.cs`
`m8_a_descending_date_key_sorts_later_dates_first_and_leaves_the_rest_of_the_key_ascending` asserts the key of
`DateDescending` is 7 characters; with the closed run it is 9 (a mark, seven digits, a mark). Its order assertions
stay.

#752 (decision 13, built-from): `tests/NewDay.Kernel.Postgres.Tests/Postgres/CollationRebuildTests.cs`
`M1_a_new_collation_version_or_a_pack_installed_or_removed_rebuilds_the_collated_index_on_the_next_start` (#327)
asserts the stored `list_index.category`; every expected value gains the key-format suffix `|keys:2`. Its rebuild
assertions stay.

#752 (PD95): `tests/NewDay.Kernel.Tests/ListKeysFixedMarkTests.cs` (a test of this increment) allows a trailing open run
in `PersonalLookup`'s cut key, which decision 13 requires (`␃015` from `␃0150␃`).


Decision 12 (aa) changes the call shape of `FindSubjectsAsync` (the company is added). These tests are not on `main`
yet (earlier commits of this branch); each changes only the call, its assertions stay:

- `tests/NewDay.Kernel.Postgres.Tests/Shared/PersonalDataScenarios.cs`
  `PD44_a_human_is_resolved_to_every_subject_they_are_and_erased_as_one` (both kernels): the three finds pass the
  test company.
- `tests/NewDay.Kernel.Postgres.Tests/Postgres/PersonalDataReviewPostgresTests.cs` (PD56, the kernel constructed after a
  failed start): the subject lookup passes the test company and still fails with `PersonalDataErasureLogException`.
- `tests/NewDay.Modules.Sales.Tests/PersonalDataPartyDetailsTests.cs`
  `PD78_find_returns_only_subjects_a_module_knows_so_find_then_export_and_erase_commits`: the find passes company EE.

## Not in this increment

- **Stored files** (PDFs, e-invoice XML, attachments): increment 2 seals evidence with the person's document key and
  deletes renders at erasure. Until then the UI does not offer the erase action (open question 4).
- **IBANs** of natural persons: looked up by value; need a keyed (blind) index; increment 2.
- **Free text** (line descriptions, notes, interaction text) is not inventoried or sealed. (Reasons and source labels are,
  since #368: [provenance-shared-key](../provenance-shared-key.md); the export lists them since #815.)
- **Workforce data** (identity users and members): increment 3. **Unattributed data** purge after retention.
- The Azure key store and Key Vault wrapping; the export's REST/MCP read route; record classes other than journal
  entries.

## Known limits (from ADR 0024)

- A search by name over a personal lookup reads at most 20 pages of its three-character prefix group, so in a very
  large group it can miss matches; a keyed (blind) index is a later increment.
- A new tenant database is refused at start when its erasure log already holds erasures of any tenant; one log folder
  per tenant database until tenants are provisioned explicitly.
- A schedule's step arguments (`ScheduledStep.Arguments`) and custom field values (`CustomValues`, #36) are free JSON
  the inventory does not walk: `[UnattributedPersonalData]`, stored in plaintext, not reached by erasure or export. The
  command a schedule runs seals its own personal members when it runs. The stored commands of a pending approval
  (`ProposedStep.Input`) are not such free JSON: decision 12 (v) seals them as the command they are (PD70-PD74, PD80).
- Erasure and export find a subject through its module (`person-data.subjects`), so a person whose data is held only
  in a pending or rejected approval (the proposed customer or vendor was never created) cannot be erased or exported
  yet: `FindSubjectsAsync` does not return such a subject, and erase and export refuse it as
  `personal-data.unknown-subject` (PD78). The sealed copies stay readable meanwhile. Follow-up #354.
- An item of an export does not say which company its command, event or record is of.
- Find, export and erasure work per company (12 (a), 12 (aa)): a human who is a customer in company A and a customer
  in company B is two subjects, found with each company and erased by one `person-data.erase` per company (PD81).
  There is no tenant-wide erase in one command; the operator repeats find and erase in every company that knows the
  person.
- The contact details of #248 (customer and vendor e-mail, phone, contact person, postal code, city) are sealed with
  the party's own keys, like its address (PD66-PD68). A contact person of a legal-person party is a different person
  but has no subject of its own yet, so it cannot be erased apart from the party (whose erasure is refused). Country
  and language codes are not personal data.
- E-mail recipients and flagged addresses (#93) and the sender of an inbound message (#112) are
  `[UnattributedPersonalData]`. The address flag's stream key holds the address itself; erasure does not reach it (a
  keyed index, later). (ADR 0024 also lists the party number index of #248; decision 12 (w) keeps natural persons'
  numbers out of it, PD76, PD77.)
- Messages of schedule occurrences refused before #741 (currencies §8 decision 13) stay in plaintext in five places:
  the `schedule.run-recorded` event, the audit record of its `schedule.record-run`, that command's `command_log` row,
  the run row and the run state. They are `[UnattributedPersonalData]` and `[UntrustedText]` (hidden from agents), not
  `[PersonalData]`: erasure does not reach them and export does not list them. Records stored since hold codes only.
- The local file erasure log can be left with a torn last line by a crash during an append (the next start refuses it;
  the operator truncates the partial tail), and its header rename is not followed by a directory fsync (a crash right
  after a tenant's first commit can lose the header; start refuses until the log is restored).
- **Erratum (#96, `docs/specs/report-export-and-scheduling.md`), pending Villem's answer to that spec's question 3.**
  E-mailed report packs keep their files: rendered snapshots of reports, stored by hash in the content store's area
  `report-deliveries`. One file can name many parties (an aged report names every customer with an open item).
  Increment 2's deletion of renders at erasure (*Not in this increment*, *Stored files*) does not reach these files:
  erasing a party a file names neither changes nor deletes it, also when it is the only party named. Each file records
  the parties it names (`PreparedReportFile.Parties`), and it is deleted with its delivery when the delivery's
  retention ends (`Reporting:DeliveryRetentionDays`, 400 days). Until question 3 is answered nothing deletes these
  files (that spec's increment S9 waits for it). This follows the recommendation of question 3 and
  departs from the design doc, which encrypts evidence that holds personal data with the person's key. If Villem
  chooses the alternative (files that name one person encrypted with that person's key), this erratum is narrowed to
  files that name several persons.

## Open questions for Villem (choices made)

1. **No separate natural-person check for contacts beyond `ContactKind`; customers and vendors gain `NaturalPerson`**
   (null = derived from having no registry or VAT number). Alternative: always ask the user.
2. **Key-store backup retention: 14 days** (security choice). It is the bound on erasure; shorter means less recovery
   time for lost keys, which lose data.
3. **Keys unwrapped in the local key database**; wrap with a Key Vault key before production (security choice).
4. **Erase action hidden in the UI until stored files are covered** (increment 2).
5. **Partial erasure during retention** (master shredded, document restricted, document shredded later) instead of
   refusing; the issue's "pseudonymisation where accounting law requires retention" is met this way.
6. **Unattributed personal data** (bank statement counterparties, unmatched e-invoice parties) is listed, not sealed.
7. **Crypto: AES-256-GCM-SIV via BouncyCastle.Cryptography (MIT)**, deterministic, 16-byte padding: new dependency
   and security choice (ADR 0024).
8. **Ledger texts stop naming parties** (amends ADR 0009 item 4; existing tests asserting "SI-1 Acme OÜ" change under
   `villem-approved`); list sorting by name becomes 3-letter-prefix sorting (UX cost).
9. **Retries after erasure** are compared on non-personal members only (decision 11).
10. **Scope `identity.admin`**; open balance and legal persons refuse; pre-#51 databases must be recreated.
11. **Code prefixes:** commands and events `person-data.*`, error codes `personal-data.*`, as given.
12. **Implementation choices (implementer, 2 Dec).** (a) A subject's facts are looked up in the company the command runs
    in (customers, vendors, contacts and resources are per company). (b) Resources are natural persons. (c) Payment and
    open-item party names, e-invoice parties, bank counterparties and tax-return copies are `[UnattributedPersonalData]`
    (a party reference is not one subject kind, or no subject is known yet); payment ledger lines now read the payment
    number only, like receivables and payables. `ProjectEntryState.ResourceName` is unattributed (its resource is
    optional); the time event seals it. (d) Lists and lookups over personal data keep three-character prefixes
    (`ListKeys.PersonalText`, `ListKeys.PersonalLookup`); a search reads the prefix of its text and matches the opened
    options in memory (at most 20 pages). (e) The list-index check refuses any four-character piece of a personal text
    that holds a letter, and a text without letters (a phone number) whole; the ledger-text check refuses an entry or
    line text containing a personal text of the step longer than three characters, ignoring case. (f) The host seals
    with the `{tenant}_keys` store unless `PersonalData:KeysConnectionString` is set, and erases only with
    `PersonalData:ErasureLogDirectory` set. (g) The in-memory kernel (a test double) keeps plaintext and shows erased
    subjects' texts as the placeholder on every read; the PostgreSQL kernel stores only sealed texts.
    **Orchestrator, review of #51 (2 Dec):** (h) concurrent erasures, and an erasure concurrent with maintenance's
    document-key shredding, each shred their keys and write their log entries; no pending entry is lost (PD50, PD51).
    (i) Payments keep no natural person's name in plaintext: `OpenItemOpened.PartyName`, `PaymentRecorded.PartyName`
    and the open-item lookup and search keys are sealed for the subject the party reference names, or not stored and
    named at read time; this replaces (c) for payment and open-item party names (PD52). (j) A start that fails after
    reapplying some log entries reapplies the rest at the next start: the database's log head never runs ahead of what
    was reapplied (PD53). (k) A restricted erasure reapplied after a restore keeps its `restrictedUntil`, and
    maintenance shreds the document key after retention in the restored database (PD54). (l) A database without a log
    head and a log with entries: start refuses with `PersonalDataErasureLogException`, never adopts the log (PD55).
    (m) Until the log is checked and pending erasures are applied at start, no public command or read runs; a failed
    start leaves every public entry point refusing (PD56). (n) A `[PersonalData]` member whose subject member is a
    `Guid?` is sealed when the id is set and holds no text when it is null; `ProjectEntryState.ResourceName` is such a
    member, replacing its exemption in (c) (PD57); a personal text whose subject id is missing or `Guid.Empty` is
    refused or throws, never stored (PD58). (o) Maintenance also drains pending erasures (PD59). (p) `person-data.export`
    with `includeRestricted` is the audited path and works for a subject erased during retention; only a fully erased
    subject is refused (PD60). (q) The ledger-text check matches whole words only (PD61). (r) Stored members typed
    `JsonElement`, `object`, abstract or interface are classified (PD62). (s) One key-store round trip per plan or page,
    not per subject: at most 2 (PD63).
    **Orchestrator, re-review of #51 (2 Dec):** (t) A key that is neither present nor erased is a fault raised at once
    (`PersonalDataKeyMissingException`), in simulate and execute alike; a plan never re-decides waiting for it and holds
    no lock afterwards (PD64). (u) Reapplying a log entry the database already holds - the subject already erased, the
    document key already shredded - only finishes the key step; it emits no `erasure-reapplied`, and start stays
    successful and idempotent (PD65).
    **Orchestrator, review of the merge of integration/2026-12-02 (2 Dec):** (v) The stored commands of an approval are
    personal data: inside `ProposedStep.Input` (in `command_log`, the `approval.request` audit record, the
    `approval.requested` event and the approval's state) the members of the proposed command are sealed exactly as if the
    command were stored itself - the inventory reads `Input` as the command type its sibling `ProposedStep.Command` names,
    with member paths `steps[].input.{member}` - readable while the subject lives, `[erased]` after its erasure, part of
    its export (PD70, PD72-PD74). This keeps the guarantee for the common agent path (document-sourced party data waits
    for approval) and replaces the ADR 0024 known limit on `ProposedStep.Input`.
    **Villem, 2 Dec:** (w) The party number index of #248 (rows keyed by an unsalted SHA-256 of a registration or VAT
    number) holds no numbers of natural persons: an Estonian personal code can be recovered from its hash, and erasure
    does not reach the row. A customer's or vendor's registration and VAT numbers are not indexed while its
    `naturalPerson` is true, so a natural person gets no duplicate warning by number and is never named in one; legal
    persons keep the warning. Changing `naturalPerson` re-keys the index like a change of the number, without a warning
    of its own (PD76, PD77). This narrows the ADR 0024 known limit on the party number index to legal persons.
    **Orchestrator, second review of #51 (2 Dec):** (x) `FindSubjectsAsync` returns only subjects for which some
    module's `person-data.subjects` provider returns facts in the company it is asked for (12 (aa)). Since approval
    inputs are sealed (12 (v)), a text found only inside a pending or rejected approval's `steps[].input` (a vendor an
    agent proposed from an e-mail and nobody created) would otherwise be returned, and erase and export refuse the whole
    set it is part of (`unknown-subject`), breaking the find-then-erase flow of PD44 (PD78). Such a subject cannot be
    erased or exported yet (Known limits, follow-up #354). The contract: export run in the company find was asked for
    accepts every subject find returns; erase run there accepts them too, except that it refuses a legal person
    (`legal-person`, decision 5). Find does not leave legal persons out: export accepts them, so a legal person whose
    text matches is returned, and the caller erases the found set without it (PD82). (y) A retry of a plan whose approval is still pending is compared as the plan it is, not as its sealed stored
    JSON against the retry's plaintext: it gets the same approval back as waiting, never `kernel.command-id-reused`,
    `approval.command-already-pending` or a second approval (PD79). (z) A stored command of an approval is read as the
    type its contract name resolves to; when the registry the kernel resolves contract names with does not map the name
    to exactly the type of the step being stored (two catalogs in one process register the name for different types),
    creating the approval fails loudly - an exception or a typed refusal, in simulate and execute alike - instead of
    storing the input unwalked (in plaintext) or read as the wrong type. Nothing of the approval is stored (PD80).
    **Orchestrator, third review of #51 (2 Dec):** (aa) `FindSubjectsAsync(TenantId tenant, CompanyId company, string
    text, CancellationToken cancellationToken = default)` takes the company the export or erasure will run in, and
    returns only subjects that company's `person-data.subjects` providers know, plus the subjects their facts link (as
    before). Why: erase and export look a subject up only in the company the command runs in (12 (a)), while a find
    over the whole tenant also returned subjects of other companies (customer C2 of company B when asked for company A),
    which erase and export in A refuse as `unknown-subject`. A text that only another company's subjects hold finds
    nobody; a company that knows no matching subject (also one that does not exist) gets an empty list. The overload
    without a company is removed (it superseded no approved call on `main`; the tests of this branch that called it
    are listed under "Approved tests changed") (PD78, PD81, PD82).
