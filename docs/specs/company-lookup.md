# Company lookup from the register (#164, #87)

## For Villem

When this is built, the customer and vendor forms get a **Find in register** button, and the VAT number field gets a
**Check** button.

1. **Type a name or a registry code and press Find in register.** New Day asks the free public search service of the
   Estonian e-Business Register (it needs no contract). You pick the company from up to ten matches.
2. **A window shows what the register says next to what the form has, field by field:** name, registry code, street,
   postal code, city, country, and whether it is a sole trader. You tick what to take. On a new customer everything that
   differs is ticked; on an existing one, nothing saved before is replaced unless you tick it. Nothing is saved until you
   press Save, as today.
3. **When you type a registry code, the form checks it by itself** and says under the field whether the register has
   the same details, other details (with a Compare link that opens the window), or nothing.
4. **The free search has no VAT numbers.** You type the VAT number; New Day checks it in the EU's VIES service and says
   whether it is valid today, with the name VIES gives.
5. **A company in liquidation, in bankruptcy or deleted from the register gets a warning** in the window. You can still
   save it.
6. **Agents can ask whether a code exists, what its status is and whether a VAT number is valid, but never see names
   and addresses,** so they cannot copy them into a customer. Only a person takes data from the register.
7. **Sole traders are people.** New Day keeps nothing from the register except what you save, marks such a customer as
   a person, and never writes what was searched into its logs.
8. **In development nothing is sent outside:** a test register with made-up companies answers, marked "test data". A
   server asks the real register and VIES only when whoever runs it turns them on.

What you should know:

- The free search gives no VAT number (your decision of 5 Nov: free search only, the VAT number from VIES). The
  register's free daily data file does have VAT numbers: question 1.
- EMTA's open data (taxes paid, turnover, employees, tax debtors) is not in this change: question 2.
- On our live server, the real lookups send what users type to the register and to the European Commission:
  question 3.

## Status and scope

**Status.** Draft, 22 Dec 2026. Needs `villem-approved` before tests are written.

**Issues.** #164 (the slot in the core), #87 (the Estonian Business Register; its EMTA half is question 2) and the VIES
check of #167 (its Peppol half is not touched).

**Depends on** nothing unbuilt. It uses the customer and vendor commands as they are on `main` (`ae329ee`). #60 is
still open, but the commands used here exist. The address parts `street2` and `region` of
`docs/specs/invoice-logo-and-address.md` (increment A, #503) are used once the records have them (decision 21).

**Design doc.** This follows the integrations part: "Outside reads such as the Business Register lookup never run
inside a command … The UI or agent looks up first, then fills the draft", the release 1 row "Business Register lookup,
trigger: registry code entered on a draft" (decision 22), the decision of 5 Nov (free endpoint only; the VAT number from
the VIES check) and the decision of 5 Nov that VIES is in release 1. The "Later integrations" table still lists VIES as
later; that row predates the decision (see "Notes for the review").

Notation as in `docs/specs/slice-1.md`: **Given** · **When** · **Then** (typed error `code`, field, rule). This change has
**no command and no event**: a lookup is a read with outside I/O (see "Commands, events and read models" and
"Simulate"). Scenario ids start with `LK`.

### Test data

Company **Demo OÜ** (12345678, country EE, Estonian pack) in tenant T1; company **Teine OÜ** (country EE) in tenant
T2. **P** is a person (accountant) in Demo OÜ, **A** an agent acting for P over MCP, **Q** a person in Teine OÜ.
Customer **C** "Acme OÜ", reg. no 10000001, VAT no EE100000001, address "Tartu mnt 1, Tallinn", no postal code, city or
country; vendor **V** "Kontoritarbed OÜ", 10000002, EE100000002, "Pärnu mnt 10, Tallinn" (as in `party-snapshot.md` and
`slice-2/documents.md`). The clock reads 22 Dec 2026 10:15:00 UTC unless a scenario moves it; the browser's time zone is
Europe/Tallinn.

The **fixed Estonian register** (decision 9) holds these made-up entries, all with country EE. The register's free
search found nothing for the prefix 1000000 on 22 Dec 2026: no company it lists has these codes.

| Entry | Registry code | Name | Status | Sole trader | Register's address line | Postal code | Former names |
|---|---|---|---|---|---|---|---|
| E1 | 10000001 | Acme OÜ | `active` | no | Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1 | 10111 | Acme Grupp OÜ |
| E2 | 10000002 | Kontoritarbed OÜ | `active` | no | Harju maakond, Tallinn, Kesklinna linnaosa, Pärnu mnt 10 | 10148 | — |
| E3 | 10000003 | Näidis Ehitus OÜ | `in-liquidation` | no | Tartu maakond, Tartu linn, Tartu linn, Näite tn 3 | 50101 | — |
| E4 | 10000004 | Mari Näidis FIE | `active` | yes | Harju maakond, Näidise vald, Näidise küla, Põllu talu | 75301 | — |
| E5 | 10000005 | Näidis Kaubandus AS | `removed` | no | — | — | Näidis Kaubandus OÜ |
| E6 | 10000006 | Näidis Pankrot OÜ | `in-bankruptcy` | no | Harju maakond, Tallinn, Kesklinna linnaosa, Näite tee 6 | 10111 | — |

Split by decision 15, the address lines give: E1 and E2 city "Kesklinna linnaosa, Tallinn", region "Harju maakond",
address "Tartu mnt 1" and "Pärnu mnt 10"; E3 "Näite tn 3", "Tartu linn", "Tartu maakond"; E4 "Põllu talu", "Näidise
küla, Näidise vald", "Harju maakond"; E6 "Näite tee 6", "Kesklinna linnaosa, Tallinn", "Harju maakond"; E5 has none.
Fixed entries have no link.

The **fixed VIES register**: EE100000001 valid, name "Acme OÜ", address "Tartu mnt 1, 10111 Tallinn"; EE100000002
valid, "Kontoritarbed OÜ", "Pärnu mnt 10, 10148 Tallinn"; DE999999999 valid, "Beispiel GmbH", no address. Every other
number with a prefix VIES covers is not valid, with no name and no address. Real VIES answered "not valid" for
EE100000001 to EE100000004 and DE999999999 on 22 Dec 2026, so these are made up.

## What exists today

- **Parties.** Customers (`src/NewDay.Modules.Sales/Customers.cs`: `customer.create`, `customer.update`,
  `customer.restore-version`) and vendors (`src/NewDay.Modules.Purchasing/Vendors.cs`) hold name, registration number,
  VAT number, address (the street line, `docs/specs/slice-4/parties.md` decision 2), postal code, city, country,
  `naturalPerson` and contact fields. Members that can name a person are `[PersonalData]` and sealed
  (`docs/specs/slice-4/personal-data.md`). `naturalPerson` null means "derived": a party with no registration and no VAT
  number is a person; a sole trader with a registry code sets it true. The commands carry consequence classes
  (`src/NewDay.Kernel.Abstractions/Policies.cs`). CRM contacts (`src/NewDay.Modules.Crm/Contacts.cs`) have a
  registration number for companies.
- **Agents propose, persons accept** a party's VAT treatment (`src/NewDay.Modules.Sales/CustomerVatTreatment.cs`,
  `src/NewDay.Modules.Purchasing/VendorVatTreatment.cs`) and a vendor's bank account.
- **Party number rules.** `src/NewDay.Modules.Finance/PartyNumbers.cs`: slots `finance.party-registration-number` (the
  stored form) and `finance.party-numbers` (format problems), and `RegistrationNumbers.Compact`. The Estonian pack
  (`src/NewDay.Localization.EE/EstonianPartyNumbers.cs`): a registry code is exactly 8 digits
  (`localization.ee.invalid-registration-number`), a VAT number starting EE is EE and 9 digits. EU VAT prefixes:
  `src/NewDay.Localization.EU/EuVatNumbers.cs` (`MemberStatePrefixes`, Greece `EL`, no `XI`).
- **Outside sources** follow one pattern: a core interface, a fixed local stand-in, the real source in a localization,
  composed by the server. Exchange rates: `IExchangeRateSource` and `FixedExchangeRateSource` (recorded as `fixed`) in
  `src/NewDay.Modules.Finance/ExchangeRateSources.cs`, the ECB feed in `src/NewDay.Localization.EU/EcbReferenceRates.cs`,
  and `Distribution.ExchangeRateSources` with `ExchangeRates:Ecb:Url` and `ExchangeRates:UseFixed`
  (`src/NewDay.Server/Distribution.cs`, `src/NewDay.Server/ServerApp.cs`, which also sets each `HttpClient`'s timeout
  and answer size). Tax filing: `tax-returns.channels` and `ITaxFilingChannel`
  (`src/NewDay.Modules.TaxReturns/TaxReturnSlots.cs`) with `LocalEmtaFilingChannel`
  (`src/NewDay.Localization.EE/EstonianVatReturn.cs`). E-invoicing: `e-invoicing.providers`
  (`src/NewDay.Modules.EInvoicing/EInvoiceProviders.cs`).
- **Declared routes.** `EndpointContract` (`src/NewDay.Kernel.Abstractions/EndpointContracts.cs`); an `AgentReadable`
  route becomes an MCP read tool named by its operation id (example: `src/NewDay.Modules.Banking/BankRoutes.cs`). A
  route operation is permitted like a command (`ContractSeams.CheckOperation`,
  `src/NewDay.Host/Identity/ContractSeams.cs`); a member operation needs only a membership (`MemberOperations`,
  `src/NewDay.Host/Identity/ScopeCatalog.cs`).
- **Untrusted text** (`src/NewDay.Kernel.Abstractions/ReadTrust.cs`, ADR 0042, `docs/specs/agent-redaction.md`):
  `[UntrustedText]` members are shown only to a person on the web; `ContractEndpoints.ReadJson` hides them from every
  other reader and names them in `X-Redacted-Fields` (MCP: in the structured content).
- **Decision rules** (ADR 0041, `docs/specs/rule-bindings.md`): `IModuleBuilder.DecisionRule`
  (`src/NewDay.Kernel.Abstractions/Modules.cs`), `IRuleRequest` and the read-side rule session `ReadScope.Rules`
  (`src/NewDay.Kernel.Abstractions/Rules.cs`); example `finance.due-date` (`src/NewDay.Modules.Finance/DueDates.cs`).
- **Extension points** (`src/NewDay.Kernel.Abstractions/SystemDeclarations.cs`): Finance declares
  `finance.exchange-rates` (`src/NewDay.Modules.Finance/FinanceModule.cs`), which the EU module provides
  (`src/NewDay.Localization.EU/EuLocalizationModule.cs`).
- **Provenance** (`src/NewDay.Kernel.Abstractions/Context.cs`): a command may carry `provenance.sources`
  (`SourceReference(kind, id, contentHash, label)`); the web already sends `provenance` (`web/src/views/FormRenderer.tsx`).
  Provenance is free text and never sealed (personal-data, "Not in this increment").
- **Nothing looks anything up today.** No code in `src/`, `web/` or `tests/` asks a register or VIES.

## Free public sources (checked 22 Dec 2026)

| Source | What it gives | Terms | Here |
|---|---|---|---|
| e-Business Register **free search** (autocomplete), `https://ariregister.rik.ee/est/api/autocomplete?q=…` ([description](https://avaandmed.ariregister.rik.ee/en/node/31), [RIK help](https://abiinfo.rik.ee/e-ariregistri-paringud/api-teenused)) | Up to 10 entries for a name or registry code, ordered by current name: registry code, name, former names, status, legal address as one line, postal code, a link to the register's page; also `legal_form`, which the description does not list | Open to the public and needs no contract (the API introduction names it, with the e-invoice recipients query, as the exceptions to the contract rule); open data under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/legalcode); no published rate limit. RIK's [conditions](https://www.rik.ee/en/asutusest/kasutustingimused), [general conditions](https://abiinfo.rik.ee/en/general-conditions-use-inquiry-systems-centre-registers-and-information-systems) (clause 6.6: no programs in the query systems themselves) and [data protection](https://abiinfo.rik.ee/en/data-protection-conditions) | **Used**: search and fetch |
| e-Business Register **open data API** (XML services, [introduction](https://avaandmed.ariregister.rik.ee/en/open-data-api/introduction-api-services); REST `ar-rest.rik.ee`, [description](https://avaandmed.ariregister.rik.ee/en/node/35)) | Full details, persons, documents | Needs a contract with RIK (the [help page](https://abiinfo.rik.ee/e-ariregistri-paringud/api-teenused) says so also for the free XML services) and credentials or an API key; 50,000 answers a day and one query at a time; other services by RIK's price list | Not used (Villem, 5 Nov: free endpoint only) |
| e-Business Register **open data files** ([downloads](https://avaandmed.ariregister.rik.ee/en/downloading-open-data), [terms](https://avaandmed.ariregister.rik.ee/en/terms-service)) | Daily files; "basic data" has name, registry code, legal form, **VAT number**, status, first entry date and address of companies entered, in liquidation or in bankruptcy | No contract; accept CC BY 4.0; re-users must respect data protection; no personal identification codes since 1 Nov 2024 | Not used: question 1 |
| EMTA **open data** ([English](https://www.emta.ee/en/business-client/statistics-and-open-data), [Estonian](https://emta.ee/ariklient/amet-uudised-ja-kontakt/uudised-pressiinfo-statistika/statistika-ja-avaandmed)) | Taxes paid, turnover and employees per legal person and sole trader, quarterly (CSV, XLSX, on the 10th of the month after the quarter); a list of legal persons with tax debt of at least €100, updated daily (CSV, XLSX) | Free for everyone to use, reuse and share; **no API**; files on EMTA's Nextcloud have technical limits that may hinder automated download; for the debtor list the user is responsible for lawful and secure use | Not used: question 2 |
| EMTA **VAT number query** ([page](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/paringud-load-ja-teavitused/eesti-kmkr-numbri-kehtivuse-kontrollimine)) | A web form for people | No API and no terms for software | Not used |
| EU **VIES** ([Your Europe](https://europa.eu/youreurope/business/taxation/vat/check-vat-number-vies/index_en.htm); REST `https://ec.europa.eu/taxation_customs/vies/rest-api/`, [Swagger](https://ec.europa.eu/assets/taxud/vow-information/swagger_publicVAT.yaml); SOAP [WSDL](https://ec.europa.eu/taxation_customs/vies/checkVatService.wsdl)) | Whether a VAT number is valid now; name and address only when the member state gives them | Free, no key; the Commission does not guarantee accuracy; errors exist for too many concurrent requests and for a blocked caller | **Used**: VAT number check |

Seen on 22 Dec 2026 (field types and counts only; no real data was kept):

- The free search **answered HTTP 403 to a request with a programming library's default User-Agent**, and answered a
  request whose User-Agent named its software. Its answer is `{"status":"OK","data":[…]}` with at most 10 entries. In
  a sample of 30 entries every member was present: `company_id`, `reg_code` (a JSON number), `name`,
  `historical_names` (a list of strings), `status`, `legal_address`, `zip_code`, `legal_form` and `url`. In a sample
  of 50: `status` was `R` in all (`L` appeared in another search); `legal_address` had 4 comma-separated parts with
  the county first (46), 3 parts with the county first (3) or was empty (1); `zip_code` had five digits (49) or was
  empty (1); `url` always started `https://ariregister.rik.ee`; `legal_form` was `5`, `7`, `3`, `4` or `10`. Searches
  by legal form name gave `3` for sole traders (names with "FIE"), `1` for public limited companies, `2` for general
  partnerships, `4` for limited partnerships, `5` for private limited companies, `6` and `7` for commercial
  associations, `7` for non-profit associations and `8` for foundations. A full 8-digit code returned exactly its
  company.
- VIES `check-status` lists 28 countries (the 27 member states and `XI`). `check-vat-number` answers HTTP 200 with `valid` false
  and name and address `---` for an unknown number, and HTTP 400 `VOW-ERR-11` for a request without a country. Its
  `check-vat-test-service` answers by number: 100 valid, 200 not valid, and with HTTP 200 and `actionSucceed` false:
  201 `INVALID_INPUT`, 300 `SERVICE_UNAVAILABLE`, 301 `MS_UNAVAILABLE`, 302 `TIMEOUT`, 400 `VAT_BLOCKED`, 401
  `IP_BLOCKED`, 500 `GLOBAL_MAX_CONCURRENT_REQ`, 600 `MS_MAX_CONCURRENT_REQ`.

## Decisions

### The seam

1. **A lookup is a read with outside I/O, never a command.** Hooks are pure (design rule 2), so no handler,
   validator, defaulter, contributor or provider asks a register. A person or an agent looks up first; a person then
   saves through the ordinary party commands (design doc, integrations part). A lookup writes nothing: no command, no
   event, no audit record, no stored read model.
2. **The core seam is `IPartyRegistry` in `NewDay.Modules.Finance`** (country-neutral, next to the party number rules).
   A registry has a pure description, `PartyRegistryInfo`: a code, en and et titles, its abilities (`search`, `fetch`,
   `check-vat-number`), the countries it searches and fetches in, the VAT prefixes it checks, the patterns a number must
   match before it is asked, en and et attribution and a terms link. The I/O methods `SearchAsync`, `FetchAsync` and
   `CheckVatNumberAsync` answer entries or a check, or throw one of four exceptions: unavailable (no answer), refused
   (it answered no), busy (try later) and invalid number (it says the number is not in its form). The real registries
   live in localizations (decisions 13 and 18) and are composed by the server (decision 9), like exchange-rate sources
   and filing channels. Partner plugins cannot add a registry in release 1, as they cannot add an e-invoice channel.
3. **Which registers a company asks is a decision rule,** `finance.party-registry-choice` (ADR 0041): a company may
   prefer another installed register (one a later module adds) or none. Request
   `PartyRegistryChoiceRequest(Company, Ability, Key, Installed)`, where `Key` is the party's country for `search` and
   `fetch` and the VAT prefix for `check-vat-number`, and `Installed` is the server's registries in order (filled by the route, as the bank import fills
   `bank.entry-proposal`'s request). Result `PartyRegistryChoice(Codes)`. Built-in rule: the installed registries with
   the ability whose countries (or VAT prefixes) contain the key, in installed order. Check: every code is an installed
   registry with that ability and key, and no code twice; an empty answer is allowed. Declared with
   `IModuleBuilder.DecisionRule`; no refinement and no named provider ship. The rule does not look at the company's
   country pack: the register depends on the **party's** country, so a Finnish company can look up an Estonian
   customer.
4. **Extension point `finance.party-registry`** ("Company registers" / "Ettevõtete registrid", "Where company details
   and VAT number checks come from." / "Kust tulevad ettevõtete andmed ja KMKR numbrite kontroll."), declared by Finance.
   The Estonian module provides it as "e-Business Register (free search)" / "e-äriregister (tasuta otsing)", the EU
   module as "VIES VAT number check" / "VIES-i KMKR numbri kontroll". The System page shows them.

### Asking

5. **Four declared routes** (`EndpointContract`, `AgentReadable`, so each is also an MCP read tool), all with the
   operation `party-registry.lookup` (decision 20) and the company named as for every read:
   - `GET /party-registry` (`list_party_registries`): the registries on this server, in installed order, each with its
     description and `fixed` (decision 9).
   - `POST /party-registry/search` (`search_party_registry`), body `{text, countryCode?}`: up to 10 entries.
   - `POST /party-registry/fetch` (`fetch_party_registry_entry`), body `{registrationNumber, countryCode?}`: the entry or
     none.
   - `POST /party-registry/check-vat-number` (`check_vat_number`), body `{vatNumber}`: the check.

   POST bodies keep search texts and numbers out of URLs, and so out of access logs. The routes are hosted by Finance's
   server edge (`FinanceServer`) and write every answer through `ContractEndpoints.ReadJson`. Their descriptions (and so
   the MCP tools') say that names and addresses are shown to people only and that a person takes them with Find in
   register.
6. **Input.** `countryCode`: trimmed and upper-cased; absent or blank means the company's country
   (`CompanyState.Country`); not two letters A–Z → `party-registry.invalid-country`. `registrationNumber` and
   `vatNumber`: compacted with `RegistrationNumbers.Compact`; nothing left → `party-registry.number-required`. A VAT
   number's first two characters are its prefix; not two letters → `party-registry.invalid-number` (rule
   `vat-prefix`). `text`: trimmed; fewer than 3 letters or digits, or more than 100 characters →
   `party-registry.invalid-text`. After the rule (decision 7) has chosen, a number that does not match the chosen
   registry's pattern (the registration number whole, the VAT number after its prefix) →
   `party-registry.invalid-number` (rule `registry-number-format`); nothing is asked. Patterns use only character
   classes, quantifiers and anchors, so the web can use them too.
7. **Order and fallback.** The route asks the rule through a read-side rule session (`ReadScope.Rules`,
   rule-bindings §3). No code → `party-registry.no-registry` (field `countryCode`, argument `country`) or
   `party-registry.no-vat-registry` (field `vatNumber`, argument `prefix`). A rule refusal (`kernel.rule-result-invalid`,
   `kernel.rule-provider-missing`, `kernel.rule-provider-failed`) answers 400 with the kernel's error unchanged, as
   other reads with rules do (`QueryRefusedException`). The chosen registries are asked in order: the first that
   answers wins, found or not; one that is unavailable, refuses or is busy is passed over; when all fail, the last
   failure is the answer. A registry that says the number is not in its form ends the lookup at once with
   `party-registry.invalid-number` (rule `registry-number-format`).
8. **Answers.** Search: `{registry, retrievedAt, source, entries}`; fetch: `{registry, retrievedAt, source, entry}`;
   VAT: `{registry, checkedAt, source, check}`. An **entry** has the registration number, name, status (`active`,
   `in-liquidation`, `in-bankruptcy`, `removed`, `unknown`), `naturalPerson` (true for a sole trader, false for a legal
   person, null when unknown), country, the party's address fields (`address` = the street line, `postalCode`, `city`,
   `region`), the register's own address line (`fullAddress`), former names and a link. A **check** has the VAT number
   as checked, `valid`, and name and address when given. **`source`** is ready to put into `provenance.sources`: kind
   `registry`, id `{code}@{time}` (time = `retrievedAt` or `checkedAt` in UTC, ISO 8601 to the second; prefixed
   `fixed:` when a fixed register answered), label = the registry's English title. It holds no number, no name and no
   hash. Not found is an answer (200, `entry` null), not an error. Whatever the registry, the route drops a link that is
   not an absolute `https` URL.

### Servers

9. **Fixed registers by default; real ones when configured.** `Distribution.PartyRegistries(configuration, clients,
   environment)` returns, for each register the shipped localizations offer (the EU module's VIES, then the Estonian
   register: the order of `Distribution.Modules()`):
   - its URL setting is set → the real client; the URL must be an absolute `https` URL, otherwise startup fails and
     names the key (as `ExchangeRates:Ecb:Url` does);
   - otherwise, in the Development or Testing environment or with `PartyRegistry:UseFixed` true → a
     `FixedPartyRegistry` with the localization's made-up entries;
   - otherwise none.

   Settings: `PartyRegistry:EeBusinessRegister:Url` (the real value is
   `https://ariregister.rik.ee/est/api/autocomplete`), `PartyRegistry:Vies:Url`
   (`https://ec.europa.eu/taxation_customs/vies/rest-api/`), `PartyRegistry:UseFixed`. `aspire run` is Development, so
   a laptop asks nothing outside. Startup logs one line per offered register: its code and `real`, `fixed` or `off`; a
   server with none logs one warning and still starts (a lookup is a convenience, not needed for correctness).
   `ServerApp` registers the registries as `IPartyRegistry` singletons in that order, each real one with its own named
   `HttpClient` (timeout 10 seconds, the answer size of decision 11, no logging handlers).

   A **fixed register** never throws. Search: the entries whose name or a former name contains the text, or whose
   registry code starts with it, compared trimmed and case-insensitively (invariant culture), sorted by name (ordinal,
   ignoring case), the first 10. Fetch: the entry with exactly that registry code, else none. VAT check: the listed
   check with that number, else not valid with no name and no address. Its answers say `fixed` true, and the web marks
   them "test data".
10. **Cache.** Fetch answers and VAT checks are kept in memory per server process, keyed by tenant, registry code,
    ability, country and the compacted input: found entries and checks (valid or not) for 60 minutes, "not found" for
    5 minutes, failures never; at most 10,000 answers, the least recently used dropped first. A kept answer is
    returned as it was, with its first `retrievedAt` and `source`. Nothing is written to disk or a database. No answer
    crosses tenants. Searches are not kept.
11. **Limits.** Per company, at most 30 calls that reach a register in any 60 seconds (cache hits and refused input do
    not count); more → `party-registry.busy` with the seconds until a call leaves the window. Per register and server,
    at most 4 calls at once and 20 waiting; a call waits at most 10 seconds; a full queue or a longer wait →
    `party-registry.busy` (5 seconds). Each call times out after 10 seconds. Answers larger than 256 KiB (the Estonian
    register) or 64 KiB (VIES) are unreadable. The limits are constants (`PartyRegistryLimits`), per server process.
    The company limit is checked before any register is asked and is never passed over by the fallback.
12. **Failures and what is logged.** Unavailable → 503 `party-registry.unavailable`; refused → 502
    `party-registry.refused`; busy → 429 `party-registry.busy` with header `Retry-After`. Each register call is one
    trace span `party-registry {ability}` with the attributes `party_registry.code` and `party_registry.outcome`
    (`found`, `not-found`, `valid`, `not-valid`, `unavailable`, `refused`, `busy`). A failure logs a warning
    (unavailable, busy) or an error (refused, or an unreadable answer from a register that said 200) with the register's
    code and a cause built only from an HTTP status, an exception type or the register's own fixed error code (such as
    VIES's `MS_UNAVAILABLE`). **No search text, registration number, VAT number or entry text appears in any log line,
    span, metric or error argument**, and the outbound request URL (which carries `q`) is never logged. No admin queue
    item: a person sees the error at once.

### The Estonian register (Localization.EE)

13. **The free search, and only it.** `EstonianBusinessRegister` calls `GET {url}?q={text}` with `Accept:
    application/json`, `User-Agent: NewDayERP/{version} (+https://github.com/integrated-ee/newday-erp)` and no cookies.
    It never opens the register's web pages and never calls a contract service. A refusal is reported, never worked
    around. Fetch is a search with the 8-digit code that keeps the entry whose `reg_code` equals it. Its description:
    code `ee-business-register`, title "e-Business Register" / "e-äriregister", abilities `search` and `fetch`,
    countries `EE`, registration number pattern `^[0-9]{8}$`, attribution "Data: e-Business Register, Centre of
    Registers and Information Systems (RIK), CC BY 4.0" / "Andmed: e-äriregister, Registrite ja Infosüsteemide Keskus
    (RIK), CC BY 4.0", terms `https://creativecommons.org/licenses/by/4.0/`.
14. **Reading the answer.** HTTP 200 with a JSON object whose `status` is `OK` and whose `data` is an array; anything
    else is unreadable (unavailable). HTTP 401 or 403 → refused; 429 → busy (its `Retry-After` seconds when 1 to 3600,
    else 30); 5xx, a timeout or a connection error → unavailable. Each entry:
    - `reg_code` (number or string) → an 8-digit registry code, else the entry is skipped; `name` → name, blank →
      skipped;
    - `status` `R` → `active`, `L` → `in-liquidation`, `N` → `in-bankruptcy`, `K` → `removed`, anything else →
      `unknown`;
    - `legal_form` `3` (sole trader) → `naturalPerson` true; `1`, `2`, `4`, `5`, `6`, `7` or `8` (the codes seen on
      public and private limited companies, partnerships, cooperatives, non-profit associations and foundations) →
      false; any other value, missing or blank → null;
    - `legal_address` → `fullAddress` and the split of decision 15; `zip_code` of five digits → `postalCode`, else null;
    - `historical_names` (strings) → former names, **empty for a sole trader** (a person's earlier name is not shown);
    - `url` → link only when it is an absolute `https` URL on the configured URL's host, else null;
    - `company_id` and unknown members are ignored; country `EE`.

    Texts are trimmed and control characters removed, and a blank text is null; an entry with a text over 500
    characters is skipped. The number of skipped entries is logged, never their content. The made-up entries E1–E6 are
    `EstonianBusinessRegister.LocalEntries`.
15. **The address split** (the register's line is county, municipality, settlement or district, street; shorter lines
    exist). Split on commas, trim, drop blanks. If the first part ends with " maakond" it is `region` and is removed.
    Of what is left: with two or more parts, the last is `address` and the others, in reverse order and with a part
    equal to its neighbour dropped, joined with ", ", are `city`; with one part, it is `city` and `address` is null;
    with none, all three are null. So "Harju maakond, Näidise vald, Näidise küla, Põllu talu" gives "Põllu talu",
    "Näidise küla, Näidise vald", "Harju maakond" (the form of `invoice-logo-and-address.md`), and "Tartu maakond,
    Tartu linn, Tartu linn, Näite tn 3" gives "Näite tn 3", "Tartu linn", "Tartu maakond".
16. **What it does not do.** It gives no VAT number (the free search has none) and no persons, documents or
    representatives. Status is shown as a warning; it never blocks a save.
17. **Conformance tests use recorded made-up answers** (a stub `HttpMessageHandler`), never the real register. One
    smoke test, skipped unless `NEWDAY_LIVE_REGISTRY_TESTS=1`, fetches 10000001 from the real search and expects "not
    found"; it never runs in local CI.

### VIES (Localization.EU)

18. **`ViesVatCheck`** calls `POST {url}check-vat-number` with `{"countryCode": prefix, "vatNumber": rest}` and the
    same User-Agent. It sends no requester and no trader fields, so VIES returns no consultation number (proof of
    checks is not in this change). Its description: code `vies`, title "VIES VAT number check" / "VIES-i KMKR numbri
    kontroll", ability `check-vat-number`, VAT prefixes `EuVatNumbers.MemberStatePrefixes` and `XI`, VAT number pattern
    `^[0-9A-Z+*.]{2,12}$` (the WSDL's), attribution "Data: VIES, European Commission, which does not guarantee its
    accuracy" / "Andmed: VIES, Euroopa Komisjon, kes ei taga nende õigsust", terms the Your Europe page above.
    - HTTP 200 with `valid` → the check: name and address are null when blank or `---`; line breaks in the address
      become ", ".
    - HTTP 200 with `actionSucceed` false, by the first error: `INVALID_INPUT` → invalid number; `SERVICE_UNAVAILABLE`,
      `MS_UNAVAILABLE`, `TIMEOUT`, `VAT_BLOCKED` → unavailable; `GLOBAL_MAX_CONCURRENT_REQ`, `MS_MAX_CONCURRENT_REQ` →
      busy (30 seconds); `IP_BLOCKED` → refused; anything else → unavailable.
    - HTTP 400 → unavailable, logged as an error (we sent something wrong); 403 → refused; 429 → busy (seconds as in
      decision 14); 5xx, a timeout or a connection error → unavailable. Answers are read as in decision 14 otherwise:
      texts trimmed, control characters removed.

    The made-up checks are `ViesVatCheck.LocalChecks`. Conformance tests use recorded answers shaped like those of
    VIES's test service; a skipped-by-default test may call the test service itself (same switch as decision 17).

### People and agents

19. **Personal data.** The register lists sole traders, who are people: their name, registry code and often their home
    address.
    - New Day keeps nothing from a lookup except what a person saves through the party commands, where it is sealed as
      today, and the in-memory cache of decision 10 (at most an hour, per tenant, never written).
    - Search texts, numbers and answers never reach logs, traces, metrics, our own URLs, stream keys, warnings, error
      arguments or provenance; the lookup itself leaves no audit record and no stream (decisions 1, 5, 8 and 12).
    - A sole trader's former names are dropped (decision 14).
    - Agents never see names or addresses (decision 20), so a lookup never sends a sole trader's details to an AI
      provider.
    - Taking a sole trader's entry proposes `naturalPerson` true, so the record is handled as a person: sealed,
      erasable, outside the duplicate index.
    - Purpose: filling the record a person decides to keep, as RIK's terms ask of re-users.
20. **Untrusted text; agents; who may look up.** Register text is outside text: `[UntrustedText("a public register: as
    the register states it")]` on the entry's name, address parts, full address, former names and link, and on the
    check's name and address. So only a person on the web sees them (ADR 0042, approved by Villem on 5 Dec 2026); agents,
    service clients and every MCP caller get them hidden and named in `X-Redacted-Fields` or the tool's structured
    content. Agents see registry codes, statuses, `naturalPerson`, countries, validity, times, the registry
    descriptions and `source`; that is enough to answer "does this code exist, is it in liquidation, is this VAT number
    valid". **Agents cannot take register data into a party**, by construction: that is the one way this lookup differs
    between the UI and MCP, and it is ADR 0042's rule, not a gap. `party-registry.lookup` joins `MemberOperations`: every
    member of the company may look up (public data, no write, limited per company by decision 11), and so may an agent
    acting for one.

### The web

21. **Forms say they can be filled from a register** through generated metadata (design rule 5): a new attribute
    `[RegistryLookup(name, registrationNumber, …)]` in Kernel.Abstractions names which command members take which entry
    fields. `customer.create`, `customer.update`, `vendor.create` and `vendor.update` carry it for name, registration
    number, VAT number, address, postal code, city, country and `naturalPerson` (and `region` once the commands have it,
    #503). The UI metadata gains `registryLookup` on those commands (member names in camelCase). Contract generation
    fails, naming the command and member, when the attribute names a member the command does not have. The web reads
    registry titles from `GET /party-registry` and never names a country or register itself.
22. **Buttons and notes.** A form whose command has `registryLookup` shows **Find in register** next to the
    registration number field when `/me/commands` permits `party-registry.lookup` and `GET /party-registry` lists a
    registry with `search` or `fetch` for the form's country (the company's country when the form has none), and
    **Check** next to the VAT number field when a registry with `check-vat-number` covers the VAT number's prefix.
    Opening a form asks nothing. "Changed" below means the field is left with a value (compacted) that differs from
    the one the form opened with and from the last one asked about.
    - Find in register with a registration number that matches the registry's pattern → fetch, straight to the
      comparison (when the register does not have it, the search dialog opens instead, with "Not found in the
      register."); otherwise the dialog opens with a search box filled with the form's name and searches it (at least
      3 letters or digits); the person picks one of the matches.
    - **Note under the registration number** (the design doc's trigger): when the person has changed the field and it
      matches the pattern, the form fetches it and says "Matches the register." / "Vastab registrile." (no row would be
      offered), "The register has different or more details. Compare" / "Registris on teistsugused või täiendavad
      andmed. Võrdle" (Compare opens the comparison), or "Not found in the register." / "Registrist ei leitud.". On an
      error the note says nothing; the button shows the error.
    - **Note under the VAT number**: when the person has changed the field and it has a covered prefix and a matching
      number, the form checks it and says "Valid: {registry}, {time}" / "Kehtiv: {registry}, {time}" or "Not valid:
      {registry}" / "Ei kehti: {registry}", with Compare when VIES gives a name that differs from the form's. Check does
      the same and also shows errors.
23. **The comparison dialog** (Radix dialog, focus kept inside, every control reachable by keyboard). The header names
    the entry (name, registry code, status). A row for each mapped field where the register has a value: field label,
    "In the form" / "Vormil", "In the register" / "Registris", and a tick "Take" / "Võta".
    - Values are compared trimmed with inner white space collapsed, case kept; registration numbers compacted; the
      country upper-cased. Equal rows are folded into "{n} fields are the same" / "{n} välja on samad".
    - **A missing register value never clears a field** (no row). `naturalPerson` gets a row only when the register
      says sole trader and the form does not, or legal person while the form says person.
    - **Default ticks:** on a create form every differing row is ticked (it is a draft); on a change form a differing
      row is ticked only when the form's value is empty, so a saved value is replaced only by the person's own tick.
    - Status `in-liquidation`, `in-bankruptcy`, `removed` or `unknown` shows a warning: "According to the register,
      this company is in liquidation." / "Registri andmetel on see ettevõte likvideerimisel." (and "in bankruptcy" /
      "pankrotis", "deleted from the register" / "registrist kustutatud", "its status is unknown" / "selle staatus on
      teadmata"). A sole trader shows "A sole trader is a person: their details are personal data." / "Füüsilisest
      isikust ettevõtja on inimene: tema andmed on isikuandmed."
    - The footer shows the registry's attribution and terms link, "Retrieved {time}" / "Päritud {time}" in the
      person's time zone, the link to the register's page when the entry has one (new tab, `rel="noopener
      noreferrer"`), and "Test data, not a real register" / "Testandmed, mitte päris register" when `fixed`.
    - For a VAT check, the only row is the name; the VIES address is shown as text.
    - Register text is shown as text, never as markup.
    - "Take selected" / "Võta valitud" puts the ticked values into the form and closes; "Cancel" / "Loobu" changes
      nothing. **Neither saves anything.**
24. **Save.** The person saves with the form's own button: the ordinary `customer.*` or `vendor.*` command, simulated
    while the form is open as today (so duplicate-number warnings and the localization's format errors show before
    saving), plus the answer's `source` in `provenance.sources`, once per register used. No new command, no new check:
    a saved value from the register is the person's value. A person corrects it later as any party data
    (`customer.update`, `customer.restore-version`); nothing is posted.

### Decision rules (ADR 0041, #549)

| Rule | Slot | Request → result | Built-in | Check | Replaced whole by an outside app? |
|---|---|---|---|---|---|
| Which registers a company asks | `finance.party-registry-choice` | `PartyRegistryChoiceRequest(Company, Ability, Key, Installed)` → `PartyRegistryChoice(Codes)` | Installed registries with the ability covering the key, in installed order | Codes are installed registries with the ability and key; none twice | Yes: an outside app looks companies up itself and sends ordinary `customer.*` / `vendor.*` commands with explicit values (ADR 0041 decision 6); the policy engine treats them as it treats any such command |

Not decision rules: how the Estonian register's answer maps to party fields (the address split, status letters, legal
form): that is what the register says, in its format, owned by its localization; the cache times, limits and timeouts
(technical); the dialog's default ticks (the person decides each field).

## Commands, events and read models

- **Commands: none new.** Register data reaches a party only through the existing `customer.create`,
  `customer.update`, `vendor.create` and `vendor.update`, sent by a person's form with the values the person chose.
  Their members, validation, consequence classes, personal-data sealing and duplicate warnings are unchanged.
- **Events: none new.** The party events are unchanged; a value taken from a register is stored like a typed one. The
  only trace of the register is the `registry` source in the command's provenance (decision 8).
- **Read models: none stored.** The four routes compute their answers live from the registers and the in-memory cache
  of decision 10, which is not a read model: it is never written, replayed or shared between processes. Nothing is
  added to list indexes, the record views or search.
- **Contracts:** four routes and MCP read tools, the answer records of "Public signatures", the UI metadata member
  `registryLookup`, nine error codes, one decision rule, one extension point.

## Simulate

- A lookup is a read, not a command, so there is nothing to simulate in it; it writes nothing (invariant 1).
- The save is the ordinary party command, simulated while the form is open exactly as today, including with values
  taken from the register. Simulate and commit run the same handlers, which never ask a register (invariant 2), so a
  simulated save and its commit give the same events whatever a register says in between.
- `rule-binding.set` for `finance.party-registry-choice` simulates as for every rule (rule-bindings).
- An agent may simulate party commands as today; it cannot fill them from a register (decision 20).

## Scenarios

Every scenario is also checked for writes: no command, event, audit record or table row comes from a lookup
(invariant 1).

### 1. Registries on the server

| # | Given | When | Then |
|---|---|---|---|
| LK1 | Development, no `PartyRegistry:*` settings | P: `GET /party-registry` | 200 `registries`: `vies` (abilities `[check-vat-number]`, `vatPrefixes` the 27 member state prefixes and `XI`, `vatNumberPattern` `^[0-9A-Z+*.]{2,12}$`, `fixed` true), then `ee-business-register` (abilities `[search, fetch]`, `countries` `[EE]`, `registrationNumberPattern` `^[0-9]{8}$`, `fixed` true), each with en and et title and attribution and its terms URL |
| LK2 | Testing environment, no settings | As LK1 | As LK1 |
| LK3 | Production, no settings | Start; `GET /party-registry`; P: fetch 10000001 | Starts with one warning that no company register is configured; `registries` `[]`; 404 `party-registry.no-registry` (field `countryCode`, rule `registry-available`, argument `country` EE) |
| LK4 | Production, `PartyRegistry:EeBusinessRegister:Url` = `https://ariregister.rik.ee/est/api/autocomplete` | `GET /party-registry`; P: check EE100000001 | Only `ee-business-register`, `fixed` false; 404 `party-registry.no-vat-registry` (field `vatNumber`, argument `prefix` EE) |
| LK5 | Production, `PartyRegistry:UseFixed` true | `GET /party-registry` | Both, `fixed` true |
| LK6 | Development, `PartyRegistry:Vies:Url` set | `GET /party-registry` | `vies` `fixed` false, `ee-business-register` `fixed` true |
| LK7 | `PartyRegistry:EeBusinessRegister:Url` = `http://ariregister.rik.ee/est/api/autocomplete`, or `ariregister.rik.ee` | Start | Startup fails with "PartyRegistry:EeBusinessRegister:Url must be an absolute https URL." (the value is not repeated) |
| LK8 | Development | Startup log | One line per register: `vies fixed`, `ee-business-register fixed`; no URL query, no secret |

### 2. Which registers a company asks

| # | Given | When | Then |
|---|---|---|---|
| LK10 | Installed `[vies, ee-business-register]` (descriptions of LK1) | The built-in rule for Demo OÜ with (`fetch`, EE), (`search`, EE), (`check-vat-number`, EL), (`check-vat-number`, XI), (`fetch`, FI), (`check-vat-number`, GB) | `[ee-business-register]`, `[ee-business-register]`, `[vies]`, `[vies]`, `[]`, `[]` |
| LK11 | A test module's named provider `test.only-vies` answers `[vies]`; an admin binds it for Demo OÜ (`rule-binding.set`) | P: fetch 10000001 | 400 `kernel.rule-result-invalid` (VIES cannot fetch); no registry asked |
| LK12 | The bound provider answers `[]` | P: fetch 10000001 | 404 `party-registry.no-registry` |
| LK13 | The bound provider answers `[ee-business-register, ee-business-register]` | P: fetch 10000001 | 400 `kernel.rule-result-invalid` |
| LK14 | Demo OÜ's binding names `test.gone`, which is not installed | P: fetch 10000001 | 400 `kernel.rule-provider-missing`; never falls back to the built-in rule |
| LK15 | LK11's binding for Demo OÜ | Q (Teine OÜ, no binding): fetch 10000001 | 200 from `ee-business-register`: bindings are per company |
| LK16 | Test registries `t-a`, `t-b`, both `fetch` for EE, installed in that order | P: fetch 10000001 when (a) `t-a` is unavailable; (b) both are unavailable; (c) `t-a` answers not found; (d) `t-a` refuses and `t-b` is busy | (a) `t-b`'s answer, `registry.code` `t-b`; (b) 503 `party-registry.unavailable`; (c) not found from `t-a`, `t-b` not asked; (d) 429 `party-registry.busy` (the last failure) |
| LK17 | A Finnish company (country FI, no Estonian pack) in tenant T1 | Its person fetches `{registrationNumber "10000001", countryCode "EE"}` | 200 E1: the register follows the party's country, not the company's pack |

### 3. Fetch, search and VAT check (fixed registers, Development)

| # | Given | When | Then |
|---|---|---|---|
| LK20 | — | P: `POST /party-registry/fetch` `{registrationNumber: " 1000 0001 "}` | 200: `registry` `ee-business-register` (`fixed` true), `retrievedAt` 2026-12-22T10:15:00Z, `source` `{kind registry, id fixed:ee-business-register@2026-12-22T10:15:00Z, label e-Business Register}`, `entry` = E1: `registrationNumber` 10000001, `name` Acme OÜ, `status` `active`, `naturalPerson` false, `countryCode` EE, `address` Tartu mnt 1, `postalCode` 10111, `city` Kesklinna linnaosa, Tallinn, `region` Harju maakond, `fullAddress` Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1, `formerNames` [Acme Grupp OÜ], `link` null |
| LK21 | — | Fetch 10000009 | 200, `entry` null |
| LK22 | — | Fetch "1234567"; "ABC12345"; ""; "   " | 400 `party-registry.invalid-number` (field `registrationNumber`, rule `registry-number-format`) twice; 400 `party-registry.number-required` (rule `required`) twice; no registry asked |
| LK23 | — | Fetch 10000001 with `countryCode` "fi"; with "FIN" | 404 `party-registry.no-registry` (argument `country` FI); 400 `party-registry.invalid-country` (field `countryCode`, rule `country-code`) |
| LK24 | — | Fetch 10000004 | E4: `naturalPerson` true, `formerNames` [], `address` Põllu talu, `postalCode` 75301, `city` Näidise küla, Näidise vald, `region` Harju maakond |
| LK25 | — | Fetch 10000003; 10000005; 10000006 | `in-liquidation`; `removed` with every address field null and `formerNames` [Näidis Kaubandus OÜ]; `in-bankruptcy` |
| LK26 | — | `POST /party-registry/search` `{text: "näidis"}` | Entries 10000004 Mari Näidis FIE, 10000003 Näidis Ehitus OÜ, 10000005 Näidis Kaubandus AS, 10000006 Näidis Pankrot OÜ, in that order |
| LK27 | — | Search "acme grupp" | `[E1]` (by its former name) |
| LK28 | — | Search "100000" | E1, E2, E4, E3, E5, E6 (sorted by name) |
| LK29 | — | Search "ab"; " a . b "; 101 characters | 400 `party-registry.invalid-text` (field `text`; rules `min-length`, `min-length`, `max-length`) |
| LK30 | — | Search "zzzz" | 200, `entries` [] |
| LK31 | A test fixed register with 12 entries "Test 01" to "Test 12" for EE | Search "test" | The first 10 by name |
| LK32 | — | `POST /party-registry/check-vat-number` `{vatNumber: "ee 100 000 001"}` | 200: `registry` `vies` (`fixed` true), `checkedAt` 2026-12-22T10:15:00Z, `source` id fixed:vies@2026-12-22T10:15:00Z, `check` `{vatNumber EE100000001, valid true, name Acme OÜ, address Tartu mnt 1, 10111 Tallinn}` |
| LK33 | — | Check EE100000003 | `valid` false, `name` null, `address` null |
| LK34 | — | Check DE999999999 | `valid` true, `name` Beispiel GmbH, `address` null |
| LK35 | — | Check "GR123456789"; "US123456"; "EE1"; "1234567"; "" | 404 `party-registry.no-vat-registry` (prefix GR); 404 (prefix US); 400 `party-registry.invalid-number` (rule `registry-number-format`); 400 `party-registry.invalid-number` (rule `vat-prefix`); 400 `party-registry.number-required` |
| LK36 | — | Check XI123456789 | Asks `vies`; `valid` false |

### 4. Cache, limits and failures (stub registries `t-ee` for EE search and fetch, `t-vat` for EE checks)

| # | Given | When | Then |
|---|---|---|---|
| LK40 | `t-ee` throws unavailable ("timeout") | P: fetch 10000001; again | 503 `party-registry.unavailable` both times, `t-ee` asked both times (failures are not kept); one warning each with `t-ee`, `fetch` and "timeout", no number |
| LK41 | `t-ee` throws refused ("HTTP 403") | Fetch | 502 `party-registry.refused`; logged as an error |
| LK42 | `t-ee` throws busy (20 seconds) | Fetch | 429 `party-registry.busy` (argument `seconds` 20), header `Retry-After: 20` |
| LK43 | — | Fetch 10000001 at 10:15:00 and 11:14:59 | `t-ee` asked once; both answers equal, `retrievedAt` 10:15:00Z |
| LK44 | LK43 | Fetch 10000001 at 11:15:00 | Asked again; `retrievedAt` 11:15:00Z, `source` id with 11:15:00 |
| LK45 | `t-ee` has no 10000009 | Fetch it at 10:15, 10:19, 10:21 | Asked at 10:15 and 10:21 (not found is kept 5 minutes) |
| LK46 | P fetched 10000001 at 10:15 | Q (tenant T2) fetches it at 10:16; a person of another company in tenant T1 fetches it at 10:16 | T2 asks `t-ee` again; T1's other company gets the kept answer |
| LK47 | — | Search "näidis" twice | `t-ee` asked twice |
| LK48 | — | Check EE100000001 twice within an hour, then EE100000003 twice | `t-vat` asked once for each number |
| LK49 | 30 calls from Demo OÜ reached registries between 10:15:00 and 10:15:30 | P fetches another number at 10:15:40; P fetches a kept number; Q fetches | 429 `party-registry.busy`, `seconds` 20; 200 from the cache; Q's call passes |
| LK50 | `t-ee` holds each call until released | 5 fetches of different numbers at once | At most 4 inside `t-ee` at a time; the fifth runs when one ends |
| LK51 | 4 calls held and 20 waiting | A 25th; and a waiting call held past 10 seconds | Both 429 `party-registry.busy`, `seconds` 5 |
| LK52 | Logs, spans and metrics captured during LK20–LK51 | Search them | None contains a search text, a registration or VAT number, or any entry text; each register call has one span `party-registry fetch`, `… search` or `… check-vat-number` with `party_registry.code` and `party_registry.outcome` |

### 5. The Estonian register (recorded answers)

`U` = `https://registry.example.test/est/api/autocomplete` (a test URL). R1 is a recorded made-up answer:
`{"status":"OK","data":[{"company_id":9000000001,"reg_code":10000001,"name":"Acme OÜ","historical_names":["Acme Grupp
OÜ"],"status":"R","legal_address":"Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1","zip_code":"10111","url":
"https://registry.example.test/est/company/10000001","legal_form":"5"},{"company_id":9000000011,"reg_code":10000011,
"name":"Acme Teine OÜ","historical_names":[],"status":"R","legal_address":"","zip_code":"","url":"","legal_form":"5"}]}`.

| # | Given | When | Then |
|---|---|---|---|
| LK60 | The real client at `U`; the stub answers R1 | Fetch 10000001 | One `GET U?q=10000001` with `Accept: application/json` and `User-Agent: NewDayERP/{version} (+https://github.com/integrated-ee/newday-erp)`, no cookie; the entry is E1 with `link` `https://registry.example.test/est/company/10000001`; 10000011 is not returned |
| LK61 | R1 | Search "acme" | `GET U?q=acme`; both entries in the register's order; the second has `address`, `city`, `region`, `postalCode`, `fullAddress` and `link` null |
| LK62 | Entries with `reg_code` "10000001" (a string), 1000001 (seven digits), and without `name` | Search | The first is read; the other two are skipped; the log says "2 entries skipped" without content |
| LK63 | `status` R, L, N, K, X | Read | `active`, `in-liquidation`, `in-bankruptcy`, `removed`, `unknown` |
| LK64 | `legal_form` "3" with `historical_names` ["Mari Varasem FIE"]; "5"; "1"; "99"; missing; "" | Read | `naturalPerson` true and `formerNames` []; false; false; null; null; null |
| LK65 | `legal_address` "Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1"; "Harju maakond, Näidise vald, Näidise küla, Põllu talu"; "Tartu maakond, Tartu linn, Tartu linn, Näite tn 3"; "Harju maakond, Tallinn, Näite tee 6"; "Harju maakond, Tallinn"; "Tallinn, Tartu mnt 1"; " , Harju maakond ,, "; "" | Split | (address, city, region): (Tartu mnt 1, Kesklinna linnaosa, Tallinn, Harju maakond); (Põllu talu, Näidise küla, Näidise vald, Harju maakond); (Näite tn 3, Tartu linn, Tartu maakond); (Näite tee 6, Tallinn, Harju maakond); (null, Tallinn, Harju maakond); (Tartu mnt 1, Tallinn, null); (null, null, Harju maakond); (null, null, null) |
| LK66 | `zip_code` "10111", "1011", "", missing | Read | 10111, null, null, null |
| LK67 | `url` on another host; `http://` on the host; relative | Read | `link` null each time |
| LK68 | A name with a line feed and U+0000; a name of 501 characters | Read | Control characters removed; the long one skipped |
| LK69 | The stub answers HTTP 403; 401; 429 with `Retry-After: 120`; 429 without it; 500; a timeout; and with HTTP 200: `{"status":"ERROR"}`; `{"status":"OK","data":{}}`; text that is not JSON; 300 KiB of JSON | Fetch | refused; refused; busy 120; busy 30; unavailable; unavailable; then unavailable, logged as an error, four times |
| LK70 | The live switch is off | Run the Localization.EE tests | No request leaves the machine |

### 6. VIES (recorded answers)

`W` = `https://vies.example.test/rest-api/` (a test URL).

| # | Given | When | Then |
|---|---|---|---|
| LK75 | The stub answers `{"countryCode":"EE","vatNumber":"100000001","requestDate":"…","valid":true,"requestIdentifier":"","name":"Acme OÜ","address":"Tartu mnt 1\n10111 Tallinn"}` | Check EE100000001 | One `POST W/check-vat-number` with body exactly `{"countryCode":"EE","vatNumber":"100000001"}` and the User-Agent; check `{EE100000001, valid true, Acme OÜ, "Tartu mnt 1, 10111 Tallinn"}` |
| LK76 | `valid` false, name and address `---` | Check EE100000003 | `valid` false, name and address null |
| LK77 | The stub answers as LK76 | Check EL123456789 | The request body is `{"countryCode":"EL","vatNumber":"123456789"}` |
| LK78 | HTTP 200, `actionSucceed` false with `INVALID_INPUT`; `SERVICE_UNAVAILABLE`; `MS_UNAVAILABLE`; `TIMEOUT`; `VAT_BLOCKED`; `IP_BLOCKED`; `GLOBAL_MAX_CONCURRENT_REQ`; `MS_MAX_CONCURRENT_REQ`; `SOMETHING_NEW` | Check | 400 `party-registry.invalid-number` (field `vatNumber`, rule `registry-number-format`); 503 four times; 502 `party-registry.refused`; 429 busy 30 twice; 503 |
| LK79 | HTTP 400 `{"actionSucceed":false,"errorWrappers":[{"error":"VOW-ERR-11"}]}`; 403; 429; 503; a timeout | Check | 503 (logged as an error); 502; 429; 503; 503 |

### 7. Agents, people and personal data

| # | Given | When | Then |
|---|---|---|---|
| LK85 | Development | A: MCP `fetch_party_registry_entry` `{registrationNumber: "10000001"}` | `registry`, `retrievedAt`, `source` and the entry's `registrationNumber` 10000001, `status` `active`, `naturalPerson` false, `countryCode` EE; `name`, `address`, `postalCode`, `city`, `region`, `fullAddress`, `formerNames` and `link` hidden and named in the structured content |
| LK86 | — | A: `check_vat_number` EE100000001; A: `search_party_registry` "näidis" | `vatNumber`, `valid` true, `checkedAt`, `source`, name and address hidden; four entries with codes, statuses and `naturalPerson` (true for 10000004), texts hidden |
| LK87 | — | P over REST: fetch 10000001; P through an MCP client: the same | REST: every member (LK20); MCP: hidden as LK85 |
| LK88 | The redaction sentinel world gains a fixed register whose entries' and checks' text members are sentinels | The AR100 sweep calls the four routes and tools as a redacted reader and as P | No sentinel reaches the redacted reader; P's REST answers contain each one; AR2a passes for the new answer types |
| LK89 | — | P: fetch 10000004, then `customer.create` with E4's name, registration number, address, postal code, city, country, `naturalPerson` true, posting group DOMESTIC, `vatTreatment` `domestic` and `provenance.sources` = [the answer's `source`] | Customer created as any other: its personal data sealed as today, `naturalPerson` true; the audit record's provenance holds kind `registry`, id `fixed:ee-business-register@2026-12-22T10:15:00Z`, label `e-Business Register`, and nothing else from the entry |
| LK90 | A person with only a sales role in Demo OÜ; a caller that is not a member of Demo OÜ | Fetch for Demo OÜ | 200 (a member operation); 403 |

### 8. The web

Times are shown in Europe/Tallinn (12:15 is 10:15 UTC). If the party commands have `region` (#503) when increment F is
built, `registryLookup` maps it too, and the dialogs of LK102, LK105 and LK110 gain a Region row ("Harju maakond" or
"Tartu maakond"), ticked by the same rules.

| # | Given | When | Then |
|---|---|---|---|
| LK100 | — | Generate the UI metadata | `customer.create`, `customer.update`, `vendor.create`, `vendor.update` have `registryLookup` `{name: "name", registrationNumber: "registrationNumber", vatNumber: "vatNumber", address: "address", postalCode: "postalCode", city: "city", countryCode: "countryCode", naturalPerson: "naturalPerson"}`; no other command has it. A test command whose attribute names `nosuch` fails generation naming the command and `nosuch` |
| LK101 | Development | P opens Change customer on C | Find in register next to Registration number, Check next to VAT number; no search, fetch or check request is sent |
| LK102 | LK101 | P presses Find in register | `POST /party-registry/fetch` `{registrationNumber: "10000001"}` (no country: C has none); the dialog: header "Acme OÜ · 10000001 · Active"; rows Address "Tartu mnt 1, Tallinn" → "Tartu mnt 1" (not ticked), Postal code — → 10111 (ticked), City — → Kesklinna linnaosa, Tallinn (ticked), Country — → EE (ticked); "2 fields are the same" (Name, Registration number); no `naturalPerson` row; footer with the attribution, "Retrieved 22.12.2026 12:15" and "Test data, not a real register" |
| LK103 | LK102 | P ticks Address, presses Take selected; or presses Cancel | Form: Address "Tartu mnt 1", Postal code 10111, City "Kesklinna linnaosa, Tallinn", Country EE, nothing saved (only the form's own simulate runs); Cancel: the form as before |
| LK104 | LK103 after Take | P presses Save | `customer.update` as the form sends it today, with `provenance.sources` [`{kind: "registry", id: "fixed:ee-business-register@2026-12-22T10:15:00Z", label: "e-Business Register"}`]; C's next version has the values; the command's audit record holds that source in its provenance |
| LK105 | New customer | P types registration number "1000 0003" and leaves the field | Fetch of 10000003; note "The register has different or more details. Compare"; Compare opens the dialog of E3 with every differing row ticked and the warning "According to the register, this company is in liquidation." |
| LK106 | New customer | (a) P types 10000009 and leaves the field; (b) types "1234"; (c) fills Name "Kontoritarbed OÜ", Address "Pärnu mnt 10", Postal code 10148, City "Kesklinna linnaosa, Tallinn", Country EE, then types 10000002 and leaves; (d) enters and leaves the field again without changing it | (a) "Not found in the register."; (b) no request and no note; (c) "Matches the register."; (d) no request |
| LK107 | New customer with Country FI | — | No Find in register and no note; after P sets Country EE the button appears |
| LK108 | Dialogs of E5, E6 and a test register's entry with status `unknown` | Open | Warnings "… deleted from the register.", "… in bankruptcy.", "… its status is unknown."; the rows are still offered |
| LK110 | New customer, Name "näidis", no registration number | P presses Find in register | The dialog searches "näidis" and lists Mari Näidis FIE (sole trader, Active), Näidis Ehitus OÜ (In liquidation), Näidis Kaubandus AS (Deleted from the register), Näidis Pankrot OÜ (In bankruptcy), each with its address line; picking Näidis Ehitus OÜ shows rows Name "näidis" → Näidis Ehitus OÜ, Registration number, Address Näite tn 3, Postal code 50101, City Tartu linn, Country EE, all ticked, and the liquidation warning |
| LK111 | The dialog's search box | P searches "ab"; the register is unavailable | The `party-registry.invalid-text` message under the box; the `party-registry.unavailable` message with its next step |
| LK112 | LK110 | P picks Mari Näidis FIE, takes everything, chooses posting group DOMESTIC and VAT treatment domestic, and presses Create customer | A Natural person row (— → Yes, ticked) and the sole-trader note; `customer.create` with `naturalPerson` true and the `source` in `provenance.sources` |
| LK113 | New customer, Name "Acme" | P types VAT number "EE100000001" and leaves the field | Check; note "Valid: VIES VAT number check, 22.12.2026 12:15" with Compare; Compare shows one row, Name "Acme" → Acme OÜ (ticked), and the address as text |
| LK114 | New customer | VAT number EE100000003; GR123456789; Check with VIES unavailable | "Not valid: VIES VAT number check"; no request and no note; the `party-registry.unavailable` message |
| LK115 | The person's language is Estonian | LK102–LK114 | Every text in Estonian as in decisions 22 and 23; registry titles and attribution in Estonian from `GET /party-registry` |
| LK116 | A test register's entry named `<b>X</b>` with link `javascript:alert(1)` | Fetch it; open its dialog | The answer's `link` is null (the route drops it, decision 8); the name shows as the literal text; the web also never renders a link that is not `https` |
| LK117 | `GET /party-registry` answers `[]` | Open New customer | No Find in register, no Check, no notes |
| LK118 | The fixed registers | The dialogs and notes | "Test data, not a real register" on every answer with `fixed` true |

## Invariants (property-tested)

1. **A lookup writes nothing.** Random sequences of the four routes (random texts, numbers, VAT numbers, companies,
   tenants and readers) over the fixed registers execute no command and change no table, stream, event log position or
   audit record (PostgreSQL, Testcontainers).
2. **Hooks never reach a register.** No handler, validator, defaulter, contributor or provider type, and no type in
   `NewDay.Kernel*`, references `IPartyRegistry`; only the routes, the registries and `NewDay.Server` do (architecture
   test). The existing country-term test covers the new Finance code.
3. **The built-in rule passes its own check,** and its answer is exactly the installed codes with the ability and key,
   in installed order (random installed lists, abilities and keys).
4. **The fixed registers are pure:** the same request gives the same answer; search answers are sorted by name, at most
   10, each matching the text.
5. **The cache never changes an answer:** over random fetches, checks, clock moves and failures, every answer equals what
   the registry gave at its `retrievedAt` or `checkedAt`, none is older than its time to live, none crosses tenants, and
   no failure is served from the cache.
6. **Redacted readers never see register text** (random sentinel entries; AR100 extended), and P's REST answers show all
   of it.
7. **The address split loses nothing:** for random part lists (with and without a county, blanks, neighbouring
   duplicates), every non-blank part ends up in exactly one place, `region`, one of the city's parts or `address`, as
   decision 15 gives, except a middle part equal to its neighbour, which appears once.
8. **No input reaches the logs:** for random texts and numbers, no captured log line, span or metric contains them or any
   entry text.

## Public signatures

```csharp
namespace NewDay.Kernel;   // Kernel.Abstractions

/// The command's form can be filled from a company register (spec company-lookup decision 21): which command members
/// the register's fields fill. Generated into the UI metadata as registryLookup.
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RegistryLookupAttribute(string name, string registrationNumber) : Attribute
{
    public string Name { get; } = name;
    public string RegistrationNumber { get; } = registrationNumber;
    public string? VatNumber { get; init; }
    public string? Address { get; init; }
    public string? PostalCode { get; init; }
    public string? City { get; init; }
    public string? Region { get; init; }
    public string? CountryCode { get; init; }
    public string? NaturalPerson { get; init; }
}
```

```csharp
namespace NewDay.Modules.Finance;

public enum PartyRegistryAbility { Search, Fetch, CheckVatNumber }
public enum PartyRegistryStatus { Active, InLiquidation, InBankruptcy, Removed, Unknown }

public static class PartyRegistryText { public const string Source = "a public register: as the register states it"; }

[ContractName("finance.party-registry-info")]
[AgentVisible("a register module's own description, built into its code")]
public sealed record PartyRegistryInfo(
    string Code,                                     // ^[a-z][a-z0-9-]*$, unique on the server
    IReadOnlyDictionary<string, string> Title,       // en and et
    IReadOnlyList<PartyRegistryAbility> Abilities,
    IReadOnlyList<string> Countries,                 // where it searches and fetches (ISO 3166-1 alpha-2)
    IReadOnlyList<string> VatPrefixes,               // the VAT number prefixes it checks
    string? RegistrationNumberPattern,               // the compacted number must match before a fetch
    string? VatNumberPattern,                        // the part after the prefix must match before a check
    IReadOnlyDictionary<string, string> Attribution, // en and et
    string? TermsUrl);

public sealed record PartyRegistryEntry(
    string RegistrationNumber,
    [UntrustedText(PartyRegistryText.Source)] string Name,
    PartyRegistryStatus Status,
    bool? NaturalPerson,
    string CountryCode,
    [UntrustedText(PartyRegistryText.Source)] string? Address,
    [UntrustedText(PartyRegistryText.Source)] string? PostalCode,
    [UntrustedText(PartyRegistryText.Source)] string? City,
    [UntrustedText(PartyRegistryText.Source)] string? Region,
    [UntrustedText(PartyRegistryText.Source)] string? FullAddress,
    [UntrustedText(PartyRegistryText.Source)] IReadOnlyList<string> FormerNames,
    [UntrustedText(PartyRegistryText.Source)] string? Link);

public sealed record VatNumberCheck(
    string VatNumber,
    bool Valid,
    [UntrustedText(PartyRegistryText.Source)] string? Name,
    [UntrustedText(PartyRegistryText.Source)] string? Address);

/// A public register the server asks (decision 2). Outside I/O: called only by the lookup routes, never by a hook.
public interface IPartyRegistry
{
    PartyRegistryInfo Info { get; }
    bool Fixed { get; }
    Task<IReadOnlyList<PartyRegistryEntry>> SearchAsync(string countryCode, string text, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    Task<PartyRegistryEntry?> FetchAsync(string countryCode, string registrationNumber, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    Task<VatNumberCheck> CheckVatNumberAsync(string vatNumber, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
}

// Messages name no party: built from an HTTP status, an exception type or the register's own error code.
public sealed class PartyRegistryUnavailableException(string cause, Exception? inner = null) : Exception(cause, inner);
public sealed class PartyRegistryRefusedException(string cause) : Exception(cause);
public sealed class PartyRegistryBusyException(TimeSpan retryAfter) : Exception { public TimeSpan RetryAfter { get; } = retryAfter; }
public sealed class PartyRegistryInvalidNumberException : Exception;

public sealed class FixedPartyRegistry(PartyRegistryInfo info, IReadOnlyList<PartyRegistryEntry> entries, IReadOnlyList<VatNumberCheck> vatChecks) : IPartyRegistry;

[ContractName("finance.party-registry-choice-request")]
public sealed record PartyRegistryChoiceRequest(CompanyId Company, PartyRegistryAbility Ability, string Key, IReadOnlyList<PartyRegistryInfo> Installed) : IRuleRequest;

[ContractName("finance.party-registry-choice-result")]
public sealed record PartyRegistryChoice(IReadOnlyList<string> Codes);

public static partial class FinanceSlots
{
    public static readonly ProviderSlot<PartyRegistryChoiceRequest, PartyRegistryChoice> RegistryChoice =
        ProviderSlot.Chained<PartyRegistryChoiceRequest, PartyRegistryChoice>("finance.party-registry-choice", PartyRegistryChoices.BuiltIn, PartyRegistryChoices.Check);
}

public static class PartyRegistryChoices
{
    public static PartyRegistryChoice BuiltIn(PartyRegistryChoiceRequest request);
    public static string? Check(PartyRegistryChoiceRequest request, PartyRegistryChoice result);
}

// Routes (decision 5); every answer through ContractEndpoints.ReadJson.
public static class PartyRegistryRoutes
{
    public const string Operation = "party-registry.lookup";
    public static EndpointContract List { get; }      // GET  /party-registry                   list_party_registries
    public static EndpointContract Search { get; }    // POST /party-registry/search            search_party_registry
    public static EndpointContract Fetch { get; }     // POST /party-registry/fetch             fetch_party_registry_entry
    public static EndpointContract CheckVat { get; }  // POST /party-registry/check-vat-number  check_vat_number
}

public sealed record PartyRegistrySearchInput(string Text, string? CountryCode = null);
public sealed record PartyRegistryFetchInput(string RegistrationNumber, string? CountryCode = null);
public sealed record VatNumberCheckInput(string VatNumber);

[AgentVisible("a register module's own description, built into its code")]
public sealed record PartyRegistryView(
    string Code, IReadOnlyDictionary<string, string> Title, IReadOnlyList<PartyRegistryAbility> Abilities,
    IReadOnlyList<string> Countries, IReadOnlyList<string> VatPrefixes, string? RegistrationNumberPattern,
    string? VatNumberPattern, IReadOnlyDictionary<string, string> Attribution, string? TermsUrl, bool Fixed);

[AgentVisible("built by the server from the register's code, title and the answer's time")]
public sealed record PartyRegistrySource(string Kind, string Id, string Label);   // Kind is always "registry"

public sealed record PartyRegistryList(IReadOnlyList<PartyRegistryView> Registries);
public sealed record PartyRegistrySearchAnswer(PartyRegistryView Registry, DateTimeOffset RetrievedAt, PartyRegistrySource Source, IReadOnlyList<PartyRegistryEntry> Entries);
public sealed record PartyRegistryFetchAnswer(PartyRegistryView Registry, DateTimeOffset RetrievedAt, PartyRegistrySource Source, PartyRegistryEntry? Entry);
public sealed record VatNumberCheckAnswer(PartyRegistryView Registry, DateTimeOffset CheckedAt, PartyRegistrySource Source, VatNumberCheck Check);

public static class PartyRegistryLimits
{
    public const int MaxResults = 10, MinTextLettersOrDigits = 3, MaxTextLength = 100, MaxEntryTextLength = 500;
    public const int MaxKeptAnswers = 10_000, CallsPerCompanyPerMinute = 30, CallsAtOnce = 4, CallsWaiting = 20;
    public static readonly TimeSpan FoundKeptFor = TimeSpan.FromMinutes(60), NotFoundKeptFor = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10), CallTimeout = TimeSpan.FromSeconds(10);
}

public static class PartyRegistryErrors { /* the codes below, with [Text] and [NextStep] in en and et */ }
```

```csharp
// NewDay.Host.Identity: MemberOperations gains
public const string PartyRegistryLookup = "party-registry.lookup";   // and joins All

// NewDay.Localization.EE
public sealed class EstonianBusinessRegister(Func<HttpClient> client, Uri url) : IPartyRegistry
{
    public const string Code = "ee-business-register";
    public const string UrlKey = "PartyRegistry:EeBusinessRegister:Url";
    public const string PublicUrl = "https://ariregister.rik.ee/est/api/autocomplete";
    public const int MaxAnswerBytes = 256 * 1024;
    public static PartyRegistryInfo Definition { get; }
    public static IReadOnlyList<PartyRegistryEntry> LocalEntries { get; }   // E1–E6
}
public static class EstonianRegisterAddress
{
    public static (string? Address, string? City, string? Region) Split(string? line);   // decision 15; pure
}

// NewDay.Localization.EU
public sealed class ViesVatCheck(Func<HttpClient> client, Uri url) : IPartyRegistry
{
    public const string Code = "vies";
    public const string UrlKey = "PartyRegistry:Vies:Url";
    public const string PublicUrl = "https://ec.europa.eu/taxation_customs/vies/rest-api/";
    public const int MaxAnswerBytes = 64 * 1024;
    public static PartyRegistryInfo Definition { get; }
    public static IReadOnlyList<VatNumberCheck> LocalChecks { get; }
}

// NewDay.Server
public static partial class Distribution
{
    public const string UseFixedRegistriesKey = "PartyRegistry:UseFixed";
    public static IReadOnlyList<IPartyRegistry> PartyRegistries(IConfiguration configuration, Func<string, HttpClient> clients, IHostEnvironment environment);
}
```

```ts
// web/src/contracts/types.ts
export interface RegistryLookupMeta {
  name: string; registrationNumber: string; vatNumber?: string; address?: string; postalCode?: string;
  city?: string; region?: string; countryCode?: string; naturalPerson?: string;
}
// CommandMeta gains: registryLookup?: RegistryLookupMeta
```

### New error codes

| Code | HTTP | Field | Rule | en | et | Next step (en / et) |
|---|---|---|---|---|---|---|
| `party-registry.no-registry` | 404 | `countryCode` | `registry-available` | No company register for country {country} can be asked here. | Riigi {country} ettevõtete registrist ei saa siit andmeid küsida. | Fill in the details yourself. / Täida andmed ise. |
| `party-registry.no-vat-registry` | 404 | `vatNumber` | `registry-available` | No register here can check VAT numbers starting with {prefix}. | KMKR numbreid, mis algavad tähtedega {prefix}, ei saa siit kontrollida. | Check the number yourself. / Kontrolli numbrit ise. |
| `party-registry.invalid-country` | 400 | `countryCode` | `country-code` | The country must be a two-letter code, such as FI. | Riik peab olema kahetäheline kood, näiteks FI. | — |
| `party-registry.number-required` | 400 | `registrationNumber` or `vatNumber` | `required` | Enter the number to look up. | Sisesta number, mida otsida. | — |
| `party-registry.invalid-number` | 400 | `registrationNumber` or `vatNumber` | `registry-number-format`, `vat-prefix` | The register cannot look up a number in this form. | Register ei saa sellisel kujul numbrit otsida. | Check the number. / Kontrolli numbrit. |
| `party-registry.invalid-text` | 400 | `text` | `min-length`, `max-length` | Type 3 to 100 characters, at least 3 of them letters or digits. | Sisesta 3 kuni 100 märki, neist vähemalt 3 tähte või numbrit. | — |
| `party-registry.unavailable` | 503 | — | `registry-answer` | The register did not answer. | Register ei vastanud. | Try again in a few minutes, or fill in the details yourself. / Proovi mõne minuti pärast uuesti või täida andmed ise. |
| `party-registry.refused` | 502 | — | `registry-answer` | The register refused this server's request. | Register keeldus selle serveri päringust. | Fill in the details yourself and tell whoever runs the server. / Täida andmed ise ja teata serveri haldajale. |
| `party-registry.busy` | 429 | — | `rate-limit` | Too many register lookups just now. Try again in {seconds} seconds. | Registripäringuid on praegu liiga palju. Proovi {seconds} sekundi pärast uuesti. | — |

Arguments are a country code, a VAT prefix or a number of seconds: never personal data. **No `party-registry.*` error
suggests a command:** a lookup is not a step of a command, and the next step is the person's own (fill in the form's
fields, or try again), which the next-step text says. The rule errors (`kernel.rule-*`, 400) are the kernel's and
suggest `rule-binding.set`. Each route also lists the usual 400 (no company), 401 and 403 refusals.

## Existing data and tests

- **Database.** Nothing: no table, no migration, no stored state.
- **Contracts that change on purpose:** the OpenAPI document (four routes), the MCP tool list (four read tools; the
  mcp-parity tests that pin it), the UI metadata (`registryLookup` on four commands), the decision rules reference
  (`finance.party-registry-choice`), `MemberOperations.All` (the system-modules test that lists it), the System page's
  extension points (`finance.party-registry` with its two provisions, and the rule's own point), and the slot count and
  decision rule list in `docs/system/architecture.md` (one more of each).
- **Must not change:** every customer, vendor, registration-normalisation, party-snapshot, VAT-treatment and policy
  scenario; a form when the server lists no registers; the e-invoicing and exchange-rate composition.
- **Documentation** (each in the increment that changes it): `docs/system/components/Modules.Finance.md`, `Host.md`,
  `Contracts.md`, `Kernel.Abstractions.md`, `Localization.EE.md`, `Localization.EU.md`, `Server.md`, `Web.md`,
  `docs/system/architecture.md`, and the generated reference.

## Increments

Each is one PR of one to three hours, with its tests written first from this spec.

| # | What | Scenarios and invariants | Hours | After |
|---|---|---|---|---|
| A | **Seam** (Finance): `IPartyRegistry`, the records and exceptions, `FixedPartyRegistry`, the decision rule (built-in, check, `DecisionRule`), the extension point and its two provisions, `PartyRegistryErrors`; the localizations' `Definition`, `LocalEntries` and `LocalChecks` (data only) | LK10, LK20–LK36 at registry level; 3, 4 | 2–3 | — |
| B | **Routes** (Finance server edge, Host, Server): the four routes and MCP tools, the member operation, input checks, the rule session, order and fallback, `source`, the link check, redaction classes, `Distribution.PartyRegistries` with fixed registers or none (each real client and its URL setting come in D and E) | LK1–LK3, LK5, LK8, LK11–LK17, LK20–LK36, LK85–LK90; 1, 2, 6 | 3 | A |
| C | **Cache, limits, logs**: the in-memory cache, the company window, per-register concurrency, `Retry-After`, spans and log hygiene | LK40–LK52; 5, 8 | 2 | B |
| D | **Estonian register** (Localization.EE): the free-search client, answer reading, address split, named `HttpClient`, `PartyRegistry:EeBusinessRegister:Url` | LK4, LK7, LK60–LK70; 7 | 2–3 | B |
| E | **VIES** (Localization.EU): the client, error mapping, named `HttpClient`, `PartyRegistry:Vies:Url` | LK6, LK75–LK79 | 2 | B |
| F | **Web 1**: `RegistryLookupAttribute` and its generator, the web type, Find in register with fetch on change and create forms, the comparison dialog, Take, the registration number note, status warnings, test-data badge | LK100–LK103, LK105–LK108, LK116–LK118 | 3 | B |
| G | **Web 2**: search in the dialog, the sole-trader row, Check and the VAT note, `source` in `provenance.sources` on save, Estonian texts | LK104, LK110–LK115 | 3 | F |

## Not in this change

- **VAT numbers from the register** (the free daily open-data file): question 1.
- **EMTA open data** (taxes paid, turnover, employees, tax debtors) as risk signals: question 2.
- **Paid register services** (the contract XML and REST services, X-tee): excluded by Villem's decision of 5 Nov.
- **Proof of VIES checks** for intra-EU supplies (requester data and consultation numbers kept with invoices), a check
  when an EU party is created or an invoice is posted, and periodic re-checks: the remaining part of #167 or later.
- **Agents taking register data into a party**: by design (decision 20). An agent can tell a person what to check.
- **CRM contacts** (`contact.create`, `contact.update`): the same attribute fits them later; their person and company
  rules need their own scenarios.
- **Registers of other countries**: each localization adds its own `IPartyRegistry` later.
- **A connector health page** and admin queue items for register failures.
- **Server settings for our live and demo servers** (`infra/`): question 3.
- **New party fields** (`street2`, `region`): they come from #503; this change maps `region` once it exists.

## Questions for Villem

1. **Should the lookup also propose the VAT number, from the register's free daily data file?** The free search has no
   VAT number; RIK's free "basic data" file (daily, no contract, CC BY 4.0) has it for every company. Using it means a
   nightly download and a copy of the whole register on the server. Your decision of 5 Nov was "free endpoint only; the
   VAT number comes from the VIES check". **Recommendation: not now.** People type the VAT number from the invoice or
   contract and VIES confirms it. Revisit if pilots find this a burden; it would get its own spec (a server-wide copy,
   companies only, no sole traders).
2. **EMTA's open data: in release 1 or when an agent needs it?** #87 and your decision of 5 Nov put "EMTA data" in
   release 1; the design doc also says it ships only if the collections agent uses it. EMTA publishes, free but without
   an API, quarterly taxes paid, turnover and employees per company and sole trader, and a daily list of companies with
   tax debt of at least €100; it warns that its file server may hinder automated downloads. The payment reminders spec
   (#110) and the other agent specs do not use these figures yet. **Recommendation: leave EMTA data out of this spec,
   move it from #87 to a new issue, and build it when an agent spec needs credit or vendor risk signals** (companies
   only; sole traders' tax figures are personal data).
3. **Turn on the real lookups on our live server when increments D and E are merged?** They send what users type
   (company names, sometimes a sole trader's name, registry codes and VAT numbers) to RIK and to the European
   Commission's VIES. **Recommendation: yes**: set `PartyRegistry:EeBusinessRegister:Url` and `PartyRegistry:Vies:Url`
   on the live server, keep the demo server on the test registers (`PartyRegistry:UseFixed`), and add RIK and the
   European Commission (VIES) as recipients of lookup requests to our privacy notice and data processing terms.

## Notes for the review

- The design doc's "Later integrations" table still has "VIES VAT check … When a pilot sells cross-border"; the decision
  of 5 Nov put VIES in release 1, which this spec follows. Moving the row is a `docs/design/` change for Villem to
  approve with this spec.
- `legal_form` is not in the free search's description, and its codes are read from what the register answered
  (decision 14). LK64 pins what we read. If RIK drops the member or uses a new code, an entry reads as unknown (null)
  and the dialog offers no natural-person row; the person can still tick Natural person on the form.
- The limits and the cache are per server process; with several instances each has its own. That is enough to stay
  polite to RIK and VIES at our size.
