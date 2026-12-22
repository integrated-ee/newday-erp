# ADR 0024: Personal data by crypto-shredding: two keys per person outside the tenant database, a fail-closed erasure log

Status: **accepted** for #51 (spec `docs/specs/slice-4/personal-data.md`): Villem approved the security choices, the
new dependency and the amendment of ADR 0009 item 4 (#194 item 87); the decisions on the code review of #51 are
#194 item 90 (spec open question 12 (h)-(s)). Revised after the `code-reviewer` design review on draft PR #332, and
after the merge of integration/2026-12-02 (spec decisions 12 (v) and 12 (w), PD66-PD77), and after the second review
of #51 (decisions 12 (x)-(z), PD78-PD80).
Date: 2026-12-02.

**Context.** The design doc decides that personal data in events and evidence is encrypted with a key per person, that
erasure deletes the key, and that the erasure log is replayed after any restore. Events, audit records and journal
entries are immutable and backed up (PITR 35 days, nightly dumps in immutable storage), so only destroying a key can
erase a person. Accounting law (RPS §12) requires source documents to be kept seven years from the end of the
financial year; GDPR art. 17(3)(b) exempts only *to the extent* that obligation needs the data.

**The guarantee.** Erasure puts a subject's data **beyond use**: no running system, and nobody holding the live tenant
database and the live key store, can read it. Backups bound it: tenant-database backups hold that data only as
ciphertext; key-store backups hold the keys until their own short retention expires. **The key store's backup
retention is the upper bound on erasure**, and it is a configured, documented number (proposed 14 days). Dead tuples,
WAL segments and server logs below the error level are not inspected by the tests; restores replay the erasure log.
The guarantee covers the data the inventory attributes to a subject (`[PersonalData]`, and the stored commands of a
pending approval, decision 12 (v)). It does **not** yet cover the members marked `[UnattributedPersonalData]` and the
keys named in the known limits below: they are stored in plaintext, and erasure and export do not reach them. The
largest such gap is e-mail addresses (recipients, reply-to, flagged addresses and the flag's stream key, the inbound
sender and recipient), which follow-up #349 seals.

**Decision.**

1. **Declared on the contract.** `[PersonalData(subjectKind, subjectMember, Document = …)]` marks a member as personal
   data of the subject whose id is in a `Guid` member of the same type; the kind equals the party kind of that person's
   journal lines. A `Guid?` subject member makes the subject optional: the text is sealed when the id is set and holds
   nothing when it is not; a text without a subject is never stored (PD57, PD58). A member whose party is of more than
   one kind (a payment's customer or vendor) names a kind member too (`KindMember`, read from the party reference,
   PD52). `[NotPersonalData]` and `[UnattributedPersonalData]` record exemptions. An architecture test requires a
   classification for every stored member named like personal data or typed so that it can hold anything (the
   inventory, PD62).
2. **Two keys per subject.** *Master* seals everything not required by accounting law; *document* seals what a posted
   document must keep (party name, address and codes on posted invoices). Erasure after retention shreds both. Erasure
   during retention shreds the master key, restricts the document data (it reads as the placeholder everywhere except
   an audited export with `includeRestricted`) and schedules the document key's shredding for the day after the
   retention ends (kernel maintenance). An open balance or a legal person refuses the erasure.
3. **Keys outside the tenant database.** `IPersonalDataKeyStore` (Kernel.Abstractions). Locally a PostgreSQL database
   of its own (`{tenant database}_keys` in development; a separate server in production) with its own short backup
   retention. In Azure: rows in a separate store wrapped by one Key Vault key-encryption key — never one Key Vault key
   per person, because soft-delete and purge protection keep deleted keys recoverable for up to 90 days. Erasure
   replaces a key by a tombstone; it is never created again. Increment 1 keeps local keys unwrapped (open question).
4. **AES-256-GCM-SIV (RFC 8452), deterministic, via BouncyCastle.Cryptography (MIT)**: .NET 10 has no GCM-SIV.
   Nonce: 96 zero bits. Associated data: `{kind}:{id}/{memberPath}`, so a value cannot be moved to another person or
   another member. Plaintext padded to 16-byte buckets (0x80, zeros) so only a length bucket shows. Format
   `pd1:{m|d}:` + unpadded base64url(ciphertext ‖ tag). Why deterministic: no randomness in the kernel's write path
   (design rule 2); replays and rebuilds write identical bytes; a retried command is compared on its sealed payload
   without storing a hash of plaintext. The only leak is equality of one person's value in one member, which record
   history shows anyway. The format is pinned by vectors from OpenSSL's AES-GCM-SIV (which reproduces RFC 8452
   appendix C.2). Rejected: random-nonce AES-GCM; a home-made HMAC-derived nonce.
   *Amended by [docs/specs/provenance-shared-key.md](../specs/provenance-shared-key.md) (#811):* a provenance text
   (reason or source label) of two or more people is sealed once as `pd2:{kinds}:{body}:{shares}`, with a random text
   key that is the XOR of one random share per person, each share sealed with that person's key by the same cipher.
   The shares are drawn in the kernel's commit, never in a decision or simulation. So "no randomness in the kernel's
   write path" and "identical bytes" hold for `pd1:` only; a `pd2:` text sealed again (a rebuilt state) has other
   bytes and the same meaning.
5. **No personal plaintext anywhere else.** List-index sort keys built from personal data keep a 3-character prefix
   (`PersonalDataSortKey.Prefix`); the kernel refuses longer pieces. Ledger texts name parties only by `PartyRef`; the
   kernel refuses a ledger text containing a sealed text of the step. Stream keys and keyed-projection keys hold no data
   the inventory attributes to a subject. Two keys still hold personal data while their follow-ups are open (known
   limits): the e-mail address flag's stream key holds an unattributed address (#349), and the party number index keys
   its rows by an unsalted SHA-256 of a registration or VAT number, which natural persons marked as such stay out of
   (decision 12 (w); hashes written before the marking remain, see the known limit).
   **Warnings** (amended by `docs/specs/command-warnings.md`, #324): command warnings are stored in plaintext on the
   audit record, so they name parties and people by kind, id and number only; the kernel refuses a step whose warning's
   message or args contain a personal text (with a letter) the step seals (`personal-data.in-warning`).
6. **The erasure log fails closed.** Outside the tenant database, backed up separately, hash-chained per tenant from a
   header written at the tenant's first commit. The tenant database records the last head it wrote and the entries an
   erasing commit is about to append. At start the kernel refuses a missing, older or different log
   (`PersonalDataErasureLogException`), finishes pending entries of an interrupted erasure, and reapplies entries a
   restored database lacks (`person-data.reapply-erasure`, shredding keys again in a restored key store). Nothing
   public runs before these checks; a database that recorded no head refuses a log that already holds erasures; the
   head moves past a reapplied entry only once its key is shredded; a reapplied erasure during retention stays
   restricted until the retention its books give, then maintenance shreds the document key; concurrent erasures and
   maintenance each finish their own pending entries, one applier at a time (PD50-PD56, PD59).
7. **Concurrency.** Every step that seals for or posts to a subject reads `person-data.subject/{kind}:{id}`; erasure
   appends to it; so a plan decided before an erasure conflicts and is decided again, then refused.
8. **Retention is a provider slot** (`person-data.retention`); `Localization.EE` answers from the company's opened
   financial years plus seven years. Without a provider, a subject with postings cannot be erased.
9. **No pre-feature data.** The kernel refuses to start on a database written before #51 that holds data; there is no
   switch to turn sealing off. Such a database must be recreated, also because its party lines were stored with the
   name in the text ("SI-1 Acme OÜ"): read now, they would show the name twice ("SI-1 Acme OÜ Acme OÜ", see the display
   text below) and keep the plaintext in the immutable ledger.

**Consequences.**

- **Amends ADR 0009 item 4.** The receivable (and payable) line text becomes "{number}" with the party as `PartyRef`;
  the party's name is read at read time (sealed, so it reads `[erased]` after an erasure). Tests on `main` that assert
  "SI-1 Acme OÜ" on the stored line change with the implementation, under `villem-approved`.
- **Display text of a party line (orchestrator, 2 Dec).** Every surface that shows journal lines to people shows
  `{stored text} {party name}` (`JournalLineText.Display`): the command result of simulate and execute (also a stored
  duplicate), so REST, MCP and the web's Simulation panel; explain (each line's `description`); and the account's
  journal lines (`account.journal-line-list`). The name is the one explain already shows: the `party.name` fact the
  modules' line explainers state about the line (for a posted document its party snapshot, document data), read out of
  the posting command's events as the caller holds them now, so after an erasure it is the placeholder, never the
  plaintext (`PartyLineNames`). The server composes it, so every client gets the same text (one contract). It is display
  only: the stored line text, the events and the audit record never hold it, and the kernel's step results and posted
  entries keep the number only (the in-plan ledger-text check is unchanged). A line whose party no explainer names shows
  its stored text alone, and so does a line whose explainer throws in a command result (logged; the committed command
  never answers an error for a display name, nor do its retries); explain and the account's lines still name the
  failing explainer.
- Lists sorted by a person's name sort by a 3-letter prefix, then by id. Search by name opens and filters in memory.
- Every read of a sealed member needs the subject's keys: a plan or a page fetches the keys it needs together, in one
  key-store round trip (a plan decides again after fetching the keys its first decision met, PD63); SQL cannot filter
  or sort on sealed members.
- Payment and open-item party names, and the party snapshot of tax lines, are document data sealed with the party's
  own keys (PD52). Lookups over open items keep three-character word prefixes, like other personal lookups.
- **Known limit:** a search by name over a personal lookup reads at most 20 pages of its three-character prefix group,
  so in a very large group (thousands of names sharing a prefix) it can miss matches; a keyed (blind) index is a later
  increment.
- **Known limit:** a new tenant database is refused at start when its erasure log already holds erasures of any tenant
  (it cannot yet tell its own tenant); one log folder per tenant database until tenants are provisioned explicitly.
- **Known limit (#372):** a write-off's reason (`settlement.write-off` `reason`, `payments.settlement-applied` `reason`,
  spec `docs/specs/fx-payments-write-off.md`) is free text that may name a person, so it is `[UnattributedPersonalData]`:
  stored in plaintext, and erasure and export do not reach it. The same text is the write-off entry's journal line
  description.
- **Known limit:** a schedule's step arguments (`ScheduledStep.Arguments`, free JSON of any command) are
  `[UnattributedPersonalData]`: personal data in them is stored in plaintext, and erasure and export do not reach it.
  The command a schedule runs seals its own personal members when it runs. The same holds for custom field values
  (`CustomValues`, #36), free JSON the inventory does not walk.
- **Stored commands of an approval (decision 12 (v)).** A pending approval's stored command (`ProposedStep.Input`,
  policy engine #32) is marked `[PersonalDataCommand(nameof(Command))]`: the inventory reads the JSON as the command
  type its sibling `Command` names (resolved by contract name from the installed modules), so its personal members are
  sealed, opened, erased and exported exactly as the command's own, at `steps[].input.{member}`, in `command_log`, the
  `approval.request` audit record, the `approval.requested` event and the approval's state (PD70, PD72-PD74). The
  contract name is resolved through a process-wide registry of every catalog built in the process. When that registry
  does not map the name to exactly the type of the step being stored (two catalogs in one process register the name for
  different types; only test modules do), creating the approval fails loudly, in simulate and execute alike: the kernel
  throws before anything of the approval is stored, so its input is never kept unwalked (in plaintext) or read as the
  wrong type (decision 12 (z), PD80). This replaces "a command no installed module registers stays unattributed" for
  approvals: a stored command that cannot be read as its own type is not stored at all. A retry of a plan whose
  approval is still pending is compared as the plan it is, not as the sealed stored JSON, and gets the same approval
  back as waiting (decision 12 (y), PD79).
- **Known limit:** erasure and export find a subject through its module (`person-data.subjects`), so a person whose
  data is held only in a pending or rejected approval (the proposed customer or vendor was never created) cannot be
  erased or exported yet: `FindSubjectsAsync` returns only subjects some module's subjects provider knows, so it does
  not return such a subject and the find-then-erase flow still commits for the rest (decision 12 (x), PD78); erase and
  export refuse it, named directly, as `personal-data.unknown-subject` until the record exists. The sealed copies stay
  readable meanwhile. Follow-up #354.
- **Find is asked in the company that will erase or export (decision 12 (aa)).**
  `FindSubjectsAsync(tenant, company, text)` takes the company the export or erasure will run in and returns only the
  subjects whose current text matches and that company's `person-data.subjects` providers know, asked as erase and
  export ask them (decision 12 (a)), plus the subjects their facts link that those providers know too. So
  `person-data.export` run in that company accepts the whole result; `person-data.erase` run there accepts it too,
  except that it refuses a legal person (`legal-person`): find does not leave legal persons out, and the caller erases
  the found set without them (PD82). It also refuses a linked subject that is already erased (`already-erased`; no shipped provider links subjects yet). A text that only another company's subjects hold finds nobody, and a company that
  knows no matching subject (also one that does not exist) gets an empty list (PD81).
- **Known limit:** find, export and erasure work per company: a human who is a customer in company A and a customer in
  company B is two subjects, found with each company and erased by one `person-data.erase` per company (PD81); there
  is no tenant-wide erase in one command, so the operator repeats find and erase in every company that knows the
  person. A subject's keys and its `person-data.subject` stream are per tenant, not per company, and a client may give
  a customer, vendor or contact of a second company the same id as one in the first (the create handlers check the id
  only within their own company), so erasing that subject in one company also shreds its data in the other without
  that company's legal-person or open-balance checks, and the other company's erase is then refused as already erased.
- **Known limit (merge of integration/2026-12-02):** the contact details of #248 (customer and vendor e-mail, phone,
  contact person, postal code, city) are sealed with the party's own keys, like its address. A contact person of a
  legal-person party is a different person but has no subject of its own yet, so it cannot be erased apart from the
  party (whose erasure is refused). Country and language codes are not treated as personal data.
- **Known limit (merge of integration/2026-12-02):** e-mail addresses are `[UnattributedPersonalData]` (no customer or
  vendor is identified): a document e-mail's recipient and reply-to address, a delivery status's recipient and the
  flagged addresses (#93), the open-problems row's recipient, and the sender and recipient of an inbound message
  (#112). They are stored in plaintext, and erasure and export do not reach them; the address flag's stream key
  (`email.address/{company}:{address}`) holds the address itself. Follow-up #349 seals them and gives the flag a keyed
  (blind) index; until then the guarantee above does not cover them.
- **Known limit (merge of integration/2026-12-02, narrowed by decision 12 (w)):** the party number index (#248) keys
  its rows by an unsalted SHA-256 of a registration or VAT number, which does not hide a short personal code, and
  erasure does not reach the row. So a customer's or vendor's numbers are not indexed while its `naturalPerson` is
  true (no duplicate warning by number, never named in one; changing `naturalPerson` re-keys the index without a
  warning of its own, PD76, PD77): only legal persons' numbers are indexed. A sole trader whose `naturalPerson` is left
  empty while it has a registration or VAT number is derived a legal person and stays indexed until someone marks it.
  Marking does not remove what was written before it: a number indexed before its party was marked a natural person
  leaves its SHA-256 in the stream key of the emptied index row, and in the audit reads of the saves that read or folded
  that row. Existing databases' party number index is not re-folded either: a natural person indexed before this
  change keeps its row until the party's next save. There are no deployed databases, so no data is affected today.
- **Not personal data: the company's own details.** The tenant company's own contact details (address, e-mail and
  phone in its company details, document profiles and templates, its inbox address, its name as a payer) are
  `[NotPersonalData]`, also when the company is a sole trader's: the company is the controller, and these are the
  details it publishes on its own documents, not data it holds about a data subject.
- **Known limit:** the local file erasure log (`FilePersonalDataErasureLog`) appends a line and flushes it to disk, but
  a crash in the middle of an append can leave a torn last line; the next start then refuses the log as broken. The
  operator fixes it by hand: truncate the file after the last complete line (each line is one JSON object ending in a
  newline; drop the partial tail), then start again - the database's pending entries append that erasure once more. The
  header is written to a temporary file, flushed and renamed into place, but the directory itself is not fsynced after
  the rename, so on a crash right after a tenant's first commit the header can be lost with the directory entry; the
  start then refuses (a missing header) until the log is restored or recreated by hand. Immutable blob storage in Azure
  replaces this file later.
- A key a sealed value needs but the key store does not hold (a key store restored from too old a backup) fails the
  plan or read at once with `PersonalDataKeyMissingException`; it never waits or loops for the key (PD64).
- Losing the key store loses the data: it is backed up, briefly. Losing the erasure log stops the kernel until the log
  is restored from its own backup.
- Stored files, IBANs, free text and workforce data are later increments (spec "Not in this increment").
