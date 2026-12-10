# Seller master data in versioned finance company details (issue #282)

**Goal.** The company's own seller data (legal name, registration number, VAT number, a structured address, contacts and
the bank accounts printed on documents) is versioned **finance master data**, changed by one command with history and
typed validation. Documents, e-invoicing and tax returns read the seller from finance. The documents profile keeps only
document settings (the default language now; templates are selected separately, a logo and a reply-to e-mail come
later). The `documents.document-issued` snapshot keeps its shape.

**Status.** Draft by the test author for the orchestrator, 1 Dec 2026 (night 2). Decisions are in *Open questions*,
each with the choice made and why. Extends `docs/specs/documents-as-posted.md` (#262, open question 5),
`docs/specs/slice-3/e-invoicing.md` (N4a, N14, N35), `docs/specs/slice-3/tax-returns.md` (K51) and
`docs/specs/slice-3/bank.md` (the deferred "linking company bank accounts to the invoice PDF's printed accounts").

**Issues.** #282.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or call · **Then** events, records
or a typed error (`code`, field). Every command is also simulated: the simulation returns the same result and writes
nothing (design rule 3).

**Test data.** Company "Demo OÜ" (12345678, EUR, EE, fiscal year from 1 Jan 2026) with the Estonian pack and the
modules finance, sales, payments, bank, documents (and e-invoicing, tax returns where named). Company bank accounts
(bank spec B1): **LHV** "LHV Pank", IBAN EE382200221020145685, BIC LHVBEE22, G/L 1020; **WEST** "Westbank", IBAN
GB82WEST12345698765432, BIC WESTGB22, G/L 1020. Customer C "Acme OÜ" and SI-1 = documents spec V1.

- **D1** = `company.set-details`: legal name "Demo OÜ", registration number 12345678, VAT number EE123456780, address
  (street "Narva mnt 5", postal code "10117", city "Tallinn"), e-mail `arved@demo.ee`, phone `+372 600 0000`, website
  `demo.ee`, bank accounts [EE382200221020145685].
- **"The company moves"** = D2: same name and registration number; VAT number EE777777777, address (street
  "Pärnu mnt 22", postal code "10141", city "Tallinn"), `billing@moved.example`, `+372 611 1111`, `moved.example`,
  bank accounts [GB82WEST12345698765432].
- A **legacy profile** is a `documents.company-profile` record version saved before this change, with the seller
  fields the profile used to have (address one text, VAT number, e-mail, phone, website, bank accounts with IBAN,
  bank name and BIC).

## Decisions

1. **A finance record, not a stream.** `finance.company-details/{company}` (state `CompanyDetails`) is versioned master
   data (design doc, *Event-sourcing boundary*): every save is a version with the command that made it; set-back is
   `company.restore-details-version` (the kernel's generic `record.restore-version` is refused for this record, as for
   bank accounts, because it would keep the old version number in the state). The company's stream (`company.created`) is unchanged: its name stays the
   company's name in the tenant (lists, switcher), and its registration number is the default until details exist.
2. **One command family** (scope `setup.admin` through `company.*`): `company.set-details` sets the whole record
   (every member; an optional member left out is cleared), with an optional `expectedVersion`; saving the same values
   again saves nothing. `company.restore-details-version` saves an earlier version's values as a new version.
3. **Validation is shape only** (no localization slot for company numbers exists yet; #248 adds `finance.party-numbers`
   on another branch and can be hooked in later): legal name required; registration number 1–35 letters, digits,
   spaces, `-`, `.`, `/`; VAT number, without spaces and in upper case, two letters then 2–13 letters or digits; an
   address needs a street; an e-mail has one `@`, text before it and a dot after it, no spaces. Texts are trimmed;
   blank optional texts are null. VAT numbers and IBANs are stored without spaces in upper case.
4. **Bank accounts are references to the bank module's accounts, by IBAN.** The details list the IBANs to print, in
   order. Finance declares the chained slot `finance.company-bank-account` (company, IBAN → code, name, IBAN, BIC,
   blocked, or nothing); the bank module answers it from its IBAN index and account record. `company.set-details`
   refuses an IBAN that is not a bank account of the company or is blocked. When the seller is read, an account that is
   missing or blocked by then is left out. The printed bank name is the bank account's name.
5. **One seller read.** `CompanySellers.Read(reads, company)` (finance, pure) is what documents, e-invoicing and tax
   returns use: the details record (or, without one, the company's name and registration number and nothing else),
   the address as one line, and the resolved bank accounts. All reads go through the read context, so they are recorded
   and a change between phase 1 and phase 2 reruns the command (K7).
6. **The snapshot keeps its shape.** `SellerSnapshot` is filled from the seller read: `address` is the one-line
   address, `bankAccounts[].bankName` the bank account's name, `companyVersion` the company stream's version and
   `profileVersion` **the details record's version** (null without details). The member keeps its name so stored and
   new events have one contract; its meaning changed for postings after this change (documented on the record).
7. **The documents profile** (`documents.set-company-profile`) has only `defaultLanguage` in its contract. The command
   keeps its legacy members as optional members hidden from the generated contract, so commands stored before #282
   still deserialize (audit, history, explain, a retry of an old command id); a non-null legacy member is refused with
   `document-profile.seller-moved` on that member, suggesting `company.set-details` (SM23a, SM23b). Its scope stays
   `documents.admin`; the seller data it no longer holds is changed under `setup.admin` (`company.*`). The profile record type keeps
   its legacy members so stored versions still read (`KernelJson` refuses unmapped members); a new save copies the
   legacy members of the previous version unchanged, so nothing is lost before the upgrade has copied them. No code
   reads the legacy members except the upgrade (the rendering of documents without a snapshot reads the finance details,
   open question 7).
8. **Upgrade of existing companies: a command issued once by an upgrade step.** `SellerDetailsUpgrade.RunAsync` (the
   documents module, which owns the legacy data) reads the company, its profile and its details; when there is a
   legacy profile with any seller value and no details, it executes `company.set-details` built from them (legal name
   and registration number from the company, the legacy address as the street) under a command id derived from the
   tenant and company. When IBANs are refused as not found or blocked, it retries once without them and reports them
   as left out. The server runs it for each company at start; a rerun finds details and does nothing.
9. **E-invoicing** builds the seller from the issue snapshot when it has a details version (as posted, N4a); otherwise
   (no snapshot, or posted before the company had details) from the current finance seller (N35's "set it, then send").
   The channel account (mailbox) carries the seller read's registration and VAT number.
10. **Tax returns** name the filer (`TaxReturnFiler`) from the seller read: legal name and registration number. The KMD
    taxpayer code is the details' registration number.

Decisions of the review of #282 (2 Dec, orchestrator; logged on #194):

11. **Set-back re-checks the bank accounts** like a set (SM6b); the upgrade's command carries `expectedVersion: 0`
    ("no details yet"), so a person's save between the upgrade's check and its commit is never overwritten (SM6c,
    SM75). A rerun refused for that reason is reported `DetailsExist`.
12. **Fraud protection on printed seller data (security).** `company.set-details`, `company.restore-details-version`,
    `bank-account.create` and `bank-account.update` are refused for agents and plugins (`company.details-needs-person`,
    `bank-account.needs-person`, rule `person-required`), also when acting for a person. A person needs a sign-in within
    15 minutes (the kernel's step-up, `kernel.recent-sign-in-required`, rule `recent-sign-in`, in simulations too) for
    every bank account create or update, and for company details only when the VAT number or the list of printed IBANs
    changes (compared as stored: compact, upper case; from no details, any VAT number or IBAN is a change); an address
    or contact change needs none. **System actors are exempt:** only in-process host code (the upgrade, demo seeds,
    test setups) runs as `ActorKind.System`; the REST, MCP and UI surfaces map every caller to a person or an agent, so
    nothing outside the server can claim it, and the upgrade only copies what a person once entered.
13. **The upgrade runs before documents are issued.** The documents module runs `SellerDetailsUpgradeHost.RunAllAsync`
    as a start-up step: it reads the `company.created` events page by page, takes each company's tenant from that
    event's audit record (as the render worker does), orders the companies by tenant and then company id, runs each as
    the system actor `seller-details-upgrade`, retries a company whose attempt throws (a few times, with back-off), and
    reports a company that keeps failing as `Failed` without stopping the others; two servers starting together save
    one version per company. **Chosen for a failure:** the server starts, the failure is logged as an error, and the
    affected company cannot issue documents (`sales.post-invoice` and `sales.post-credit-memo` are refused with
    `documents.seller-details-required`, suggesting `company.set-details`) while it has a legacy seller and no
    details. Why: refusing to start in Production would take every tenant offline for one company's bad legacy data;
    issuing would print an invoice without the VAT number and IBAN the company had (a legal and payment defect); the
    block is narrow (one company, only issuing), visible (a typed error at the person's posting) and ends as soon as a
    person sets the details. A company with no legacy seller (no profile, or only a language) issues as before.
14. **Documents without a snapshot** print today's finance seller and leave out the IBANs of bank accounts that are
    missing or blocked (SM27; this replaces the "not checked for being blocked" of open question 7).

## 1. Company details

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM1 | LHV, WEST | `company.set-details` D1 with VAT number "ee 1234 56780", bank account "ee38 2200 2210 2014 5685", legal name " Demo OÜ ", e-mail " arved@demo.ee ", website "  " | Record `finance.company-details/{company}` version 1 = D1 (VAT number and IBAN compact upper case, texts trimmed, website null); no events |
| SM2 | — | Legal name blank; registration number `<10>`; VAT number "123"; address with a blank street; e-mail "arved.demo.ee" | One refusal with `company.legal-name-required` (`legalName`), `company.registration-number-invalid` (`registrationNumber`), `company.vat-number-invalid` (`vatNumber`), `company.address-street-required` (`address.street`), `company.email-invalid` (`email`) |
| SM2a | — | Registration number "C-4471901" or 35 characters; VAT number "IE6388047V", "EL094259216"; registration number of 36 characters; VAT numbers "E1", "EE1", "EE12345678901234" | Accepted; accepted; refused `registration-number-invalid`; refused `vat-number-invalid` each |
| SM3 | LHV; WEST blocked; no bank account has IBAN DE89370400440532013000 | Bank accounts [DE89…, WEST]; [LHV IBAN, "ee38 2200 2210 2014 5685"] | `company.bank-account-not-found` (`bankAccounts[0]`) suggesting `bank-account.create` and `company.bank-account-blocked` (`bankAccounts[1]`) suggesting `bank-account.update`; `company.bank-account-duplicate` (`bankAccounts[1]`) |
| SM4 | Without the bank module | D1; D1 without bank accounts | `company.bank-account-not-found` (`bankAccounts[0]`); accepted |
| SM5 | No company; a tenant-level context | D1 | `company.not-found`; `company.context-required` |
| SM6 | D1 saved (v1) | D2; then `company.restore-details-version` 1; D2 with `expectedVersion` 1; D1 again | v2 = D2, v1 kept in the history; v3 = D1's data with version 3; `company.details-version-conflict` (`expectedVersion`); nothing saved (still v3), succeeded |
| SM6a | D1 saved | `company.restore-details-version` 9; the same without details; `record.restore-version` of `finance.company-details/{company}` | `record.version-not-found` (`version`); `record.not-found`; `company.details-restore-not-supported` (`record`) suggesting `company.restore-details-version` |
| SM7 | — | Simulate D1 | The simulated saved record equals the committed one; nothing written |
| SM6b | D1 [A] (v1), then [C] (v2); A blocked | `company.restore-details-version` 1 | `company.bank-account-blocked` (`bankAccounts[0]`); still v2 |
| SM6c | No details | D1 with `expectedVersion` 0; again | Saved (v1); `company.details-version-conflict` (`expectedVersion`) |
| SM8 | D1 | An agent (also on behalf of a person) or a plugin, signed in: set (address only), restore, simulate | `company.details-needs-person` (rule `person-required`) each; nothing saved |
| SM8a | D1 [A] | A person signed in 20 minutes ago or with no sign-in time: change the VAT number, clear it, change, add or remove an IBAN, simulate; then signed in now | `kernel.recent-sign-in-required` (rule `recent-sign-in`) each; then saved. An address or contact change, also with the same VAT number and IBAN typed differently, saves without a recent sign-in; first details with a VAT number or IBAN need one, first details without need none; a restore to other VAT/IBANs needs one, to another address none |
| SM8b | — | The system actor `seller-details-upgrade` with no sign-in sets and changes VAT number and IBANs | Saved |
| SM9 | Company with the pack | `bank-account.create` / `.update` by an agent, a plugin, an agent for P; by a person signed in 20 minutes ago or without a sign-in; by P (a minute ago); by a system actor | `bank-account.needs-person` (rule `person-required`); `kernel.recent-sign-in-required`; committed; committed |

## 2. The seller read

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM10 | Company without details | `CompanySellers.Read` | Name "Demo OÜ", registration 12345678, every other member null, no bank accounts, details version null, the company's version |
| SM11 | D1 with legal name "Demo Osaühing" | Read | Name "Demo Osaühing" (the company's name stays "Demo OÜ"), D1's values, address line "Narva mnt 5, 10117 Tallinn", bank accounts [(EE382200221020145685, "LHV Pank", LHVBEE22)], details version 1 |
| SM12 | Addresses | One line | (street, street2, postal code, city, region) → the non-blank parts of street, street2, "postal code city", region joined by ", ": ("Narva mnt 5", "Floor 3", "10117", "Tallinn", "Harju") → "Narva mnt 5, Floor 3, 10117 Tallinn, Harju"; ("Narva mnt 5", -, -, "Tallinn", -) → "Narva mnt 5, Tallinn"; ("Narva mnt 5", -, "10117", -, -) → "Narva mnt 5, 10117" |
| SM13 | D1 with [WEST, LHV]; then WEST blocked | Read | [LHV] only; before blocking [WEST, LHV] in that order |
| SM14 | D1 | Read inside a command | The command's audit lists a read of `finance.company-details/{company}` at version 1 and of each bank account the slot looked up |

## 3. Documents

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM20 | D1 | `sales.post-invoice` V1 | `documents.document-issued` seller = (Demo OÜ, 12345678, EE123456780, "Narva mnt 5, 10117 Tallinn", `arved@demo.ee`, `+372 600 0000`, `demo.ee`, [EE382200221020145685 "LHV Pank" LHVBEE22], company version, profile version 1 = details version 1): the same values DP1 had from the profile |
| SM21 | — | Generate contracts | `documents.document-issued`'s seller members are exactly `name`, `registrationNumber`, `vatNumber`, `address`, `email`, `phone`, `website`, `bankAccounts`, `companyVersion`, `profileVersion`; a bank account's `iban`, `bankName`, `bic`; `address` is a string (unchanged) |
| SM22 | A legacy profile and no details | Post V1 (also simulated); then details with VAT EE999999999 and post | `documents.seller-details-required` suggesting `company.set-details` (SM77); then the snapshot names EE999999999 and details version 1: the legacy profile is never read for a snapshot |
| SM23 | A legacy profile (v1) | `documents.set-company-profile` `en` | v2: default language `en`, legacy members of v1 unchanged |
| SM23a | — | The profile command with `address`, `vatNumber`, `email`, `phone`, `website` or `bankAccounts` given; a command stored in the old shape read with `KernelJson` | `document-profile.seller-moved` on that member suggesting `company.set-details`, nothing saved; the old JSON reads with its legacy members |
| SM23b | PostgreSQL: a profile command committed in the old shape (before #282) | Open the database with today's modules; read its audit, the record's versions and history; retry the same command (same id) | The audit's command has the legacy members; the version and the history (`documents.set-company-profile`, its command id) read; the retry is a duplicate, no new version |
| SM27 | DP29's invoice stored without a snapshot; LHV blocked | The worker renders it | Today's seller (address, VAT number) and no IBAN or bank name of LHV |
| SM24 | D1 and a profile in `et`; SI-1 posted; the company moves; SI-2 posted; SC-1 credits SI-1 | Snapshots | SI-1: D1's seller, profile version 1; SI-2 and SC-1: D2's seller (WEST "Westbank" WESTGB22), profile version 2; every posting's audit reads the details at exactly that version |
| SM25 | D1; SI-1 posted; then LHV blocked; SI-2 posted | Snapshots; worker renders both | SI-1's snapshot and HTML keep LHV's IBAN; SI-2's snapshot has no bank accounts and its HTML no IBAN |
| SM26 | D1; SI-1 posted; then LHV renamed "LHV (old)" | Render SI-1 again with a reason | Same HTML: "LHV Pank" as posted |

## 4. E-invoicing

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM30 | D1; SI-1 posted; then D2 with legal name "Demo Grupp OÜ" and registration 87654321 | `e-invoice.send` SI-1 | Seller as posted: "Demo OÜ", 12345678, EE123456780, "Narva mnt 5, 10117 Tallinn", country EE; payment account EE382200221020145685 LHVBEE22; nothing of D2 in the event |
| SM31 | SI-1 posted before any details | Send | Refused BR-08 (`invoice.seller.address`) suggesting `company.set-details` (amends N14) |
| SM32 | SM31; then D1 | Send | Accepted: the seller is today's finance seller (D1) because the snapshot has no details version (N35) |
| SM33 | D1, then D2 with registration 87654321 | The inbound worker polls the channel (the outbound worker uses the same account) | The channel account is (tenant, company, 87654321, EE777777777); without details (company 12345678, null) |

## 5. Tax returns

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM40 | Company created with 12345678; details with legal name "Demo Osaühing", registration 87654321 | `vat.file-return` KMD November | File `KMD-87654321-2026-11.xml` with `taxPayerRegCode` 87654321; `vat.return-filed` filer ("Demo Osaühing", 87654321, EE, EUR) |
| SM41 | Company created without a registration number | File KMD; then `company.set-details` with 12345678 and file again | `localization.ee.kmd-registration-code-required` now suggesting `company.set-details` (amends K51); then accepted with `taxPayerRegCode` 12345678 |
| SM42 | November filed with details registration 87654321 | Simulate filing December | The simulated file equals the committed one (simulate = commit) |

## 6. Upgrade of existing companies

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM50 | Legacy profile (et, "Narva mnt 5, 10117 Tallinn", "ee123456780", e-mail, phone, website, [EE382200221020145685 "LHV Pank" LHVBEE22]); LHV; no details | `SellerDetailsUpgrade.RunAsync` as the system actor `seller-details-upgrade` (no sign-in) | Outcome `Copied`, audited as that actor, nothing left out; details v1: legal name "Demo OÜ" and 12345678 from the company, VAT EE123456780, address (street "Narva mnt 5, 10117 Tallinn"), e-mail, phone, website, [EE382200221020145685]; the profile unchanged; SI-1 posted afterwards prints "Narva mnt 5, 10117 Tallinn" and "LHV Pank" as before |
| SM51 | SM50 done | Run again | `DetailsExist`; no command executed |
| SM52 | Legacy profile; details set by a person | Run | `DetailsExist`; the person's details unchanged |
| SM53 | No profile; a profile with only a language | Run | `NothingToCopy` |
| SM54 | Legacy profile with [EE382200221020145685, GB82WEST12345698765432]; only LHV exists | Run | `Copied`; left out [GB82WEST12345698765432]; details bank accounts [EE382200221020145685] |
| SM55 | Legacy VAT number "n/a" | Run | `Refused` with `company.vat-number-invalid`; nothing saved |
| SM56 | The same legacy data in two kernels of the same tenant | Run in each | The committed `company.set-details` has the same command id in both (derived from tenant and company); `Plan` returns the same command each call |

## 6a. The upgrade at start (review decisions 11 and 13; PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM70 | Companies with legacy sellers created in the log order T2/C2, T1/C3, T1/C1 (company ids are unique across tenants) | `SellerDetailsUpgradeHost.RunAllAsync` | Runs in the order (T1, C1), (T1, C3), (T2, C2), each `Copied` into its own tenant with its own legal name and VAT number; each `company.set-details` audited in its tenant as the system actor `seller-details-upgrade` with the derived command id; a second run: all `DetailsExist` |
| SM71 | SM70 | Pages of one `company.created` event | Every company is run once |
| SM72 | T1: "Broken OÜ" (C1, its attempt always throws), "Flaky OÜ" (C3, throws twice), "Fine OÜ" (C5); 3 attempts | Run all | C1 `Failed` after 3 attempts with no details; C3 `Copied` on the third; C5 `Copied` |
| SM73 | Three companies; two kernels on one database | Both run at once | Every outcome `Copied` or `DetailsExist`; one details version and one `company.set-details` audit per company |
| SM75 | A legacy seller; a person saves details between the upgrade's phase 1 and phase 2 | `SellerDetailsUpgrade.RunAsync` | `DetailsExist`; the only details version is the person's |
| SM77 | A legacy seller and no details | `sales.post-invoice`, `sales.post-credit-memo`, also simulated | `documents.seller-details-required` suggesting `company.set-details`; no profile, or a profile with only a language: posts as DP5 |

## 7. Contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM60 | The shipped distribution | Generate contracts | `company.restore-details-version` with `version` (required); `company.set-details` with `legalName` (required), `registrationNumber`, `vatNumber`, `address` (`street` required, `street2`, `postalCode`, `city`, `region`), `email`, `phone`, `website`, `bankAccounts` (array of strings), `expectedVersion`, each labelled en and et; `documents.set-company-profile` has only `defaultLanguage` |

## Invariants (property-tested)

- **The snapshot's shape is unchanged** and its values are the seller read of the details version it names (random
  details changes, bank account blocks, postings, credit memos).
- **Simulate equals commit** for `company.set-details` and for the postings with their snapshot.
- **Replay** rebuilds identical state (issue snapshots, invoices, credit memos), also through the stored JSON.
- **The upgrade is idempotent:** running it any number of times saves at most one details version.

## Not in this increment

- A country-specific check of the VAT and registration numbers (hook into #248's `finance.party-numbers` later).
- A logo, a reply-to e-mail and other document settings; a dedicated settings screen (the generated command form and
  the record history serve until then).
- Structured addresses in the snapshot, the PDF or the e-invoice (BT-35..BT-39): the snapshot keeps one line (its shape
  stays); a later snapshot version can carry the parts.
- Removing the legacy members from the profile record type (needs a reader for old versions or an upcaster).
- Customers' and vendors' structured addresses.

## Open questions (choices made)

1. **Record or stream.** Options: events on the company stream, or a versioned record. **Choice: a record**
   (`finance.company-details`), as the design doc keeps master data in versioned tables; history and set-back come
   free from the kernel. The company stream's name stays the tenant-facing name; the legal name is in the details.
2. **Who owns printed bank accounts.** Options: finance keeps its own list (IBAN, bank name, BIC), or references the
   bank module's accounts. **Choice: references by IBAN** through a finance slot the bank module fills. One place holds
   an account's IBAN and BIC (validated by bank B2), a blocked account stops being printed, and the bank spec's deferred
   "link printed accounts to company bank accounts" is done. IBAN rather than code because it is fixed for an account
   (bank decision 11), unique in the company, and what the legacy profile holds, so the upgrade needs no mapping. Cost:
   printing bank accounts needs the bank module (it ships in the distribution) and a bank account record per printed
   account; the bank name printed is the bank account's name.
3. **Upgrade path.** Options: a kernel migration (forbidden), a new documents command saving finance's record (crosses
   module ownership), a permanent fallback to the legacy profile (two sources forever), or an upgrade step that issues
   the normal `company.set-details` once. **Choice: the upgrade step** (decision 8): no table writes outside commands,
   validation and audit as any change, idempotent by its derived command id and by "details exist". R1 is not live, so
   only development data is affected; a company whose legacy data does not validate is reported and a person sets it.
4. **`profileVersion` meaning.** Renaming it would change the snapshot's shape. **Choice:** keep the name, document
   that it is the details record's version for postings after #282. E-invoicing's "as posted when it has a profile
   version" check therefore means "when the company had details at posting".
5. **Approved tests changed** (need `villem-approved`). Test data: `DocumentsTestData` (bank module installed;
   `Profile()` only the language; new `Seller()` = D1, `BankLhv/BankWest`, `SellerSetup()`, `LegacyProfile()`; the
   kernel and scenario givens use `SellerSetup()`), `AsPostedTestData.CompanyMoves()` (D2 through finance, no language
   parameter), `EInvoicingTestData` (bank module; `Profile()` = D1 through finance; `BankLhv`, `DocumentProfile`).
   Setups only, assertions unchanged: DP27, DP28, DP31 and the as-posted property (`AsPostedRenderTests`,
   `AsPostedPostgresTests`, `AsPostedPropertyTests`), D25 (`RenderWorkerTests`), N4a (`EInvoiceModelTests`), N35
   (`OutboundWorkerTests`), N76 (`EstonianEInvoicingTests`), `DocumentsHostTests`; the model tests D10–D13, the
   documents properties and D20 build the snapshot-less overload from `LegacyProfile()` (`DocumentModelTests`,
   `DocumentPropertyTests`, `RenderWorkerTests`). Changed assertions: DP7 (reads `finance.company-details`, not the
   profile; `AsPostedSnapshotTests`), N14 (suggests `company.set-details`; `EInvoiceRulesTests`), D8 (the profile record
   holds only the language; `TemplateCommandTests`). Deleted: the three D8 IBAN tests of the profile (the IBAN check is
   the bank module's B2, and `company.set-details` refuses IBANs that are not company bank accounts, SM3).
7. **The snapshot-less rendering (documents-as-posted decision 7) prints today's finance seller** (amended by the
   implementer, 1 Dec): the draft said it keeps reading the legacy profile, but DP29 (unchanged, with its setup now
   through finance) expects a document without a snapshot to print the moved company's details, and open question 3
   rejected two sources forever. So "the profile at render time" became "the seller at render time": the details'
   legal name, registration number and printed fields, or without details the company's name and registration number;
   never the legacy profile. The worker reads committed state outside a command and cannot ask the bank module's slot,
   so a printed account shows its IBAN without bank name and BIC (and is not checked for being blocked). E-invoicing's
   fallback (decision 9) is the same rule inside a command, with the slot. Only development data has such documents;
   after the upgrade they print the copied legacy values. **Amended by the review (decision 14):** missing and blocked
   accounts are left out here too.
8. **Approved tests changed by the review** (need `villem-approved`): the test data and setups that create bank accounts
   or set company details now run as a person signed in by the kernel's clock (`DocumentsTestData.Given/Run/WithCompany`,
   `EInvoicingTestData.Given/Run/WithCompany`, N4a and N76 setups); `NewDay.Kernel.Testing` gains
   `TestContexts.SignedIn/SignedInNow`, `InMemoryKernel.UtcNow` and `Scenario.GivenExecutedAs` (setup only; no existing
   scenario changes meaning).
6. **Address formatting** is the generic "street, postal code city, region" line. A localization could format
   differently through a slot later; nothing needs it now.
9. **How the review decisions are built (implementer, 2 Dec).**
   - *Conditional step-up.* `RequiresRecentSignInAttribute` is all-or-nothing, and company details need a step-up only
     when the VAT number or the IBANs change. The kernel now tells handlers `IReadContext.RecentSignIn` (its step-up rule
     applied to its clock once per plan; no clock in the handler, simulate equals execute) and offers the refusal as
     `RequiresRecentSignInAttribute.Refusal`. `company.set-details` and the set-back use it. `bank-account.create` and
     `.update` use it too instead of the attribute, because bank B97 fixes the marked commands to the four it names.
   - *Legacy members of the profile command* are `[ServerFilled]`: left out of every contract (as SM60 and the schema
     test expect), read from stored commands, refused by the handler with `document-profile.seller-moved`. Through the
     API a payload that names one is refused earlier by the reader (`contract.invalid-payload`, rule `server-filled`).
   - *Rendering without a snapshot* runs the seller read over committed state through the new kernel interface
     `ICommittedReads` (both kernels), so the bank module's slot leaves out missing and blocked accounts (SM27) and the
     printed bank name and BIC are the account's.
   - *The hosted upgrade* lists the company streams page by page (one per `company.created`), takes each tenant from
     the audit of the stream's `company.created`, and runs in `DocumentsWorker.StartAsync`, before the server listens.
     Issuing waits through a validator on `sales.post-invoice` and `sales.post-credit-memo`.
