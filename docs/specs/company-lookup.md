# Company lookup from the register (#164, #87)

## For Villem

When this is built, the customer and vendor forms get a **Find in register** button, and the VAT number field gets a
**Check** button.

1. **Type a registry code, or type a name and press Search.** New Day asks the free public search of the Estonian
   e-Business Register, which needs no contract, and shows up to ten matches to pick from.
2. **A window shows what the register says next to what the form has, field by field:** name, registry code, street,
   postal code, city, country, and whether it is a sole trader. You tick what to take. On a new customer everything
   that differs is ticked. On an existing one only empty fields are ticked, so nothing saved before is replaced unless
   you tick it. Nothing is saved until you press Save, as today.
3. **When you type a registry code, the form checks it by itself.** It says under the field whether the register has
   the same details, different or more details (with a Compare link that opens the window), or nothing.
4. **The free search has no VAT numbers.** You type the VAT number. New Day checks it in the EU's VIES service and
   says whether it is valid today, with the name VIES gives.
5. **A company in liquidation, in bankruptcy or deleted from the register gets a warning** in the window. You can
   still save it.
6. **Only people, in the New Day web app, search the Estonian register.** RIK's terms forbid automated scripts unless
   RIK allows them in writing, so agents, integrations and scripts can neither search the register nor fetch from it.
   Agents may check a VAT number with VIES and learn whether it is valid. They never see names or addresses.
7. **Sole traders are people.** New Day keeps nothing from the register except what you save. It marks such a
   customer as a person and never writes what was searched into its logs.
8. **In development nothing is sent outside.** A test register with made-up companies answers, marked "test data".
   A server asks the real register and VIES only when whoever runs it turns them on. A company can also turn lookups
   off.

What you should know:

- The free search gives no VAT number. This follows your decision of 5 Nov: free search only, and the VAT number from
  VIES. The register's free daily data file does have VAT numbers. It is not used here and would need its own spec.
- EMTA's open data (taxes paid, turnover, employees, tax debtors) is not in this change. It moves to a follow-up
  issue and stays in release 1, as you decided on 5 Nov.
- This PR also corrects the design doc in three places (see "Design doc changes in this PR"). Those changes need your
  approval.
- There is one question for you, at the end: turning on the real lookups on our live server, and asking RIK in
  writing whether automated use is allowed. It waits for your answer. All increments go ahead meanwhile, the
  real register clients (D and E) included, but no server is given the real URLs until you answer.

## Status and scope

**Status.** Draft, 22 Dec 2026, revised the same day after the code review. Needs `villem-approved` before tests are
written. The design doc changes need `needs-villem`.

**Issues.** #164 (the slot in the core), #87 (the Estonian Business Register; its EMTA half moves to a follow-up
issue) and the VIES check of #167 (its Peppol half is not touched).

**Depends on** nothing unbuilt. It uses the customer and vendor commands as they are on `main` (`ae329ee`). #60 is
still open, but the commands used here exist. The address parts `street2` and `region` of
`docs/specs/invoice-logo-and-address.md` (increment A, #503) are used once the records have them (decision 24).

**Design doc.** This spec follows the integrations part:

- "Outside reads such as the Business Register lookup never run inside a command".
- The release 1 row "Business Register lookup", whose trigger is a registry code entered on a draft (decision 25).
- The decision of 5 Nov: free endpoint only, and the VAT number from the VIES check.
- The decision of 5 Nov that VIES is in release 1.

This PR changes three places in the design doc (see "Design doc changes in this PR"). Other disagreements are listed
in "Notes for the review".

Notation is as in `docs/specs/slice-1.md`: **Given** · **When** · **Then** (typed error `code`, field, rule). This
change has **no command and no event**: a lookup is a read with outside I/O (see "Commands, events and read models"
and "Simulate"). Scenario ids start with `LK`.

### Test data

- **Companies.** **Demo OÜ** (12345678, country EE, Estonian pack) is in tenant T1. **Teine OÜ** (country EE) is in
  tenant T2.
- **People and agents.**
  - **P** is a person in Demo OÜ with the seeded Accountant role (Bookkeeping: `customer.*`, `vendor.*`, …), signed in
    to the web app (client `newday-web`).
  - **A** is an agent acting for P over MCP, with the seeded agent ceiling (the Bookkeeping patterns).
  - **Q** is a person in Teine OÜ with the same role, signed in to the web app.
  - **S** is a service client of T1 whose role allows `customer.*`.
- **Customer C:** "Acme OÜ", reg. no 10000001, VAT no EE100000001, address "Tartu mnt 1, Tallinn", no postal code,
  no city, no country.
- **Vendor V:** "Kontoritarbed OÜ", 10000002, EE100000002, "Pärnu mnt 10, Tallinn". C and V are as in
  `party-snapshot.md` and `slice-2/documents.md`.
- **Clock.** 22 Dec 2026 10:15:00 UTC unless a scenario moves it. The browser's time zone is Europe/Tallinn.

The **fixed Estonian register** (decision 10) holds the made-up entries below, all with country EE. The register's
free search found nothing for the prefix 1000000 on 22 Dec 2026, so no company it lists has these codes.

| Entry | Registry code | Name | Status | Sole trader | Register's address line | Postal code | Former names |
|---|---|---|---|---|---|---|---|
| E1 | 10000001 | Acme OÜ | `active` | no | Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1 | 10111 | Acme Grupp OÜ |
| E2 | 10000002 | Kontoritarbed OÜ | `active` | no | Harju maakond, Tallinn, Kesklinna linnaosa, Pärnu mnt 10 | 10148 | — |
| E3 | 10000003 | Näidis Ehitus OÜ | `in-liquidation` | no | Tartu maakond, Tartu linn, Tartu linn, Näite tn 3 | 50101 | — |
| E4 | 10000004 | Mari Näidis FIE | `active` | yes | Harju maakond, Näidise vald, Näidise küla, Põllu talu | 75301 | — |
| E5 | 10000005 | Näidis Kaubandus AS | `removed` | no | — | — | Näidis Kaubandus OÜ |
| E6 | 10000006 | Näidis Pankrot OÜ | `in-bankruptcy` | no | Harju maakond, Tallinn, Kesklinna linnaosa, Näite tee 6 | 10111 | — |

Split by decision 18, the address lines give (address, city, region):

| Entry | Address | City | Region |
|---|---|---|---|
| E1 | Tartu mnt 1 | Tallinn | Harju maakond |
| E2 | Pärnu mnt 10 | Tallinn | Harju maakond |
| E3 | Näite tn 3 | Tartu linn | Tartu maakond |
| E4 | Põllu talu | Näidise küla, Näidise vald | Harju maakond |
| E5 | — | — | — |
| E6 | Näite tee 6 | Tallinn | Harju maakond |

Fixed entries have no link.

The **fixed VIES register**:

| VAT number | Valid | Name | Address |
|---|---|---|---|
| EE100000001 | yes | Acme OÜ | Tartu mnt 1, 10111 Tallinn |
| EE100000002 | yes | Kontoritarbed OÜ | Pärnu mnt 10, 10148 Tallinn |
| DE999999999 | yes | Beispiel GmbH | — |

Every other number with a prefix VIES covers is not valid, with no name and no address. Real VIES answered "not
valid" for EE100000001 to EE100000004 and DE999999999 on 22 Dec 2026, so these are made up.

## What exists today

- **Parties.** Customers (`src/NewDay.Modules.Sales/Customers.cs`: `customer.create`, `customer.update`,
  `customer.restore-version`) and vendors (`src/NewDay.Modules.Purchasing/Vendors.cs`) hold name, registration
  number, VAT number, address (the street line, `docs/specs/slice-4/parties.md` decision 2), postal code, city,
  country, `naturalPerson` and contact fields.
  - Members that can name a person are `[PersonalData]` and sealed (`docs/specs/slice-4/personal-data.md`).
  - `naturalPerson` null means "derived": a party with no registration and no VAT number is a person. A sole trader
    with a registry code sets it true. A natural person's numbers are left out of the duplicate index
    (`src/NewDay.Modules.Finance/PartyNumberIndex.cs`).
  - The commands carry consequence classes (`src/NewDay.Kernel.Abstractions/Policies.cs`).
  - CRM contacts (`src/NewDay.Modules.Crm/Contacts.cs`) have a registration number for companies.
- **Agents propose, persons accept** a party's VAT treatment (`src/NewDay.Modules.Sales/CustomerVatTreatment.cs`,
  `src/NewDay.Modules.Purchasing/VendorVatTreatment.cs`) and a vendor's bank account.
- **Party number rules** (`src/NewDay.Modules.Finance/PartyNumbers.cs`). The slots are
  `finance.party-registration-number` (the stored form) and `finance.party-numbers` (format problems), plus
  `RegistrationNumbers.Compact`.
  - The Estonian pack (`src/NewDay.Localization.EE/EstonianPartyNumbers.cs`): a registry code is exactly 8 digits
    (`localization.ee.invalid-registration-number`), and a VAT number starting EE is EE and 9 digits.
  - EU VAT prefixes are in `src/NewDay.Localization.EU/EuVatNumbers.cs` (`MemberStatePrefixes`, Greece `EL`, no
    `XI`).
- **Outside sources** follow one pattern: a core interface, a fixed local stand-in, the real source in a
  localization, all composed by the server.
  - Exchange rates: `IExchangeRateSource` and `FixedExchangeRateSource` (recorded as `fixed`) in
    `src/NewDay.Modules.Finance/ExchangeRateSources.cs`, and the ECB feed in
    `src/NewDay.Localization.EU/EcbReferenceRates.cs`. `Distribution.ExchangeRateSources` reads
    `ExchangeRates:Ecb:Url` and `ExchangeRates:UseFixed` (`src/NewDay.Server/Distribution.cs`,
    `src/NewDay.Server/ServerApp.cs`). `ServerApp` also registers named `HttpClient`s.
  - Tax filing: `tax-returns.channels` and `ITaxFilingChannel` (`src/NewDay.Modules.TaxReturns/TaxReturnSlots.cs`),
    with `LocalEmtaFilingChannel` (`src/NewDay.Localization.EE/EstonianVatReturn.cs`).
  - E-invoicing: `e-invoicing.providers` (`src/NewDay.Modules.EInvoicing/EInvoiceProviders.cs`).
- **Declared routes.** `EndpointContract` lives in `src/NewDay.Kernel.Abstractions/EndpointContracts.cs`. An
  `AgentReadable` route becomes an MCP read tool named by its operation id (example:
  `src/NewDay.Modules.Banking/BankRoutes.cs`).
  - Every MCP tool says `openWorldHint` false (`src/NewDay.Contracts/Generation/McpTools.cs`).
  - Read-side rule refusals answer 400 through `QueryRefusedException` (`src/NewDay.Modules.Planning/PlanningReads.cs`,
    `src/NewDay.Contracts/Surface/ReadEndpoints.cs`).
- **Access.**
  - A command needs the one scope whose most specific pattern covers it (`ScopeCatalog.ScopeFor`,
    `src/NewDay.Host/Identity/ScopeCatalog.cs`), and a role, or an agent's own ceiling, that allows it
    (`src/NewDay.Host/Identity/CommandAccess.cs`). `customer.*` is in the scope `customer.write`, and `vendor.*` in
    `vendor.write`.
  - A route operation is decided like a command by `ContractSeams.CheckOperation`
    (`src/NewDay.Host/Identity/ContractSeams.cs`). A member operation needs only a membership (`MemberOperations`).
  - `GET /me/commands` and MCP `tools/list` list a route only when its operation is permitted
    (`src/NewDay.Contracts/Surface/ReadEndpoints.cs`, `src/NewDay.Contracts/Surface/RouteToolCalls.cs`).
  - Service principals are actor kind `Plugin` (`PrincipalKinds`, `src/NewDay.Host/Identity/IdentityDirectory.cs`).
  - Record actions already know "person only" (`RecordAction.PersonOnly`,
    `src/NewDay.Kernel.Abstractions/ReadSurface.cs`).
  - Only a person's token issued to the web app (`DevTenant.WebClientId`, `newday-web`) may fetch an invite link
    (`src/NewDay.Host/Identity/InvitationLinkEndpoint.cs`, #284). That is the precedent for a route that only the web
    app may call.
- **Untrusted text** (`src/NewDay.Kernel.Abstractions/ReadTrust.cs`, ADR 0042, `docs/specs/agent-redaction.md`).
  `[UntrustedText]` members are shown only to a person on REST (`Caller.SeesUntrustedText`,
  `src/NewDay.Contracts/Callers.cs`). `ContractEndpoints.ReadJson` hides them from every other reader and names them
  in `X-Redacted-Fields` (on MCP, in the structured content).
- **Decision rules** (ADR 0041, `docs/specs/rule-bindings.md`).
  - `IModuleBuilder.DecisionRule` and `IModuleBuilder.Rule` for named providers live in
    `src/NewDay.Kernel.Abstractions/Modules.cs`. `IRuleRequest` and the read-side rule session `ReadScope.Rules` live in
    `src/NewDay.Kernel.Abstractions/Rules.cs`.
  - Examples: `finance.due-date` (`src/NewDay.Modules.Finance/DueDates.cs`), and the named provider
    `manufacturing.reserve-none` (`src/NewDay.Modules.Manufacturing/ReservationRules.cs`).
- **Extension points** (`src/NewDay.Kernel.Abstractions/SystemDeclarations.cs`). Finance declares
  `finance.exchange-rates` (`src/NewDay.Modules.Finance/FinanceModule.cs`), and the EU module provides it
  (`src/NewDay.Localization.EU/EuLocalizationModule.cs`).
- **Provenance** (`src/NewDay.Kernel.Abstractions/Context.cs`). A command may carry a reason and
  `provenance.sources`. A stored provenance's reason and source labels are sealed for the subjects the step names;
  kinds, ids and hashes are not personal data (`src/NewDay.Kernel/ProvenanceSealing.cs`,
  `docs/specs/provenance-and-activity-log.md`).
- **Telemetry** (`src/NewDay.ServiceDefaults/ServiceDefaultsExtensions.cs`). Every `HttpClient` request is traced
  (`AddHttpClientInstrumentation`), and log records are exported with their formatted messages and scopes.
- **Nothing looks anything up today.** No code in `src/`, `web/` or `tests/` asks a register or VIES.

## Free public sources (checked 22 Dec 2026)

| Source | What it gives | Terms | Here |
|---|---|---|---|
| e-Business Register **free search** (autocomplete), `https://ariregister.rik.ee/est/api/autocomplete?q=…` ([description](https://avaandmed.ariregister.rik.ee/en/node/31), [RIK help](https://abiinfo.rik.ee/e-ariregistri-paringud/api-teenused)) | Up to 10 entries for a name or registry code, ordered by current name: registry code, name, former names, status, legal address as one line, postal code, a link to the register's page. Also `legal_form`, which the description does not list | Open to the public and needs no contract: the help page says so, and the API introduction names it, with the e-invoice recipients query, as the exceptions to the contract rule. Open data under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/legalcode). No published rate limit. **Automated use:** RIK's [terms of use](https://www.rik.ee/en/asutusest/kasutustingimused) (30 Dec 2016) say "Use of the Service is prohibited by automated scripts, programs or tools". The exceptions are XML-contract services, this autocomplete when used through the web functionality, open data, and a written authorisation from RIK. Clause 6.6 of the [general conditions](https://abiinfo.rik.ee/en/general-conditions-use-inquiry-systems-centre-registers-and-information-systems) forbids "programs in query systems that are not intended for general-purpose Internet browsing". See also [data protection](https://abiinfo.rik.ee/en/data-protection-conditions) | **Used**, for search and fetch by people in the New Day web app only (decision 6) |
| e-Business Register **open data API** (XML services, [introduction](https://avaandmed.ariregister.rik.ee/en/open-data-api/introduction-api-services); REST `ar-rest.rik.ee`, [description](https://avaandmed.ariregister.rik.ee/en/node/35)) | Full details, persons, documents | Needs a contract with RIK and credentials or an API key. The [help page](https://abiinfo.rik.ee/e-ariregistri-paringud/api-teenused) says a contract is needed also for the free XML services. 50,000 answers a day and one query at a time. Other services are priced by RIK's price list | Not used (Villem, 5 Nov: free endpoint only) |
| e-Business Register **open data files** ([downloads](https://avaandmed.ariregister.rik.ee/en/downloading-open-data), [terms](https://avaandmed.ariregister.rik.ee/en/terms-service)) | Daily files. "Basic data" has the name, registry code, legal form, **VAT number**, status, first entry date and address of companies that are entered, in liquidation or in bankruptcy | No contract. Re-users accept CC BY 4.0 and must respect data protection. No personal identification codes since 1 Nov 2024 | Not used (information in "For Villem") |
| EMTA **open data** ([English](https://www.emta.ee/en/business-client/statistics-and-open-data), [Estonian](https://emta.ee/ariklient/amet-uudised-ja-kontakt/uudised-pressiinfo-statistika/statistika-ja-avaandmed)) | Taxes paid, turnover and employees per legal person and sole trader, quarterly (CSV and XLSX, on the 10th of the month after the quarter). A list of legal persons with tax debt of at least €100, updated daily (CSV and XLSX) | Free for everyone to use, reuse and share. **No API.** Files on EMTA's Nextcloud have technical limits that may hinder automated download. For the debtor list, the user is responsible for lawful and secure use | Not used: follow-up issue |
| EMTA **VAT number query** ([page](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/paringud-load-ja-teavitused/eesti-kmkr-numbri-kehtivuse-kontrollimine)) | A web form for people | No API and no terms for software | Not used |
| EU **VIES** ([Your Europe](https://europa.eu/youreurope/business/taxation/vat/check-vat-number-vies/index_en.htm); REST `https://ec.europa.eu/taxation_customs/vies/rest-api/`, [Swagger](https://ec.europa.eu/assets/taxud/vow-information/swagger_publicVAT.yaml); SOAP [WSDL](https://ec.europa.eu/taxation_customs/vies/checkVatService.wsdl)) | Whether a VAT number is valid now. Name and address only when the member state gives them | A public service for software, free and without a key. The Commission does not guarantee accuracy. Errors exist for too many concurrent requests and for a blocked caller | **Used**: VAT number check, by people and agents |

What we saw on 22 Dec 2026 (we kept field types and counts only, no real data):

- **The free search's answers.**
  - It answered HTTP 403 to a request with a programming library's default User-Agent, and answered a request whose
    User-Agent named its software.
  - The answer is `{"status":"OK","data":[…]}` with at most 10 entries.
  - In a sample of 30 entries every member was present: `company_id`, `reg_code` (a JSON number), `name`,
    `historical_names` (a list of strings), `status`, `legal_address`, `zip_code`, `legal_form` and `url`.
  - In a sample of 50 entries:
    - `status` was `R` in all; `L` appeared in another search.
    - `legal_address` had 4 comma-separated parts with the county first (46), 3 parts with the county first (3), or
      was empty (1).
    - `zip_code` had five digits (49) or was empty (1).
    - `url` always started `https://ariregister.rik.ee`.
    - `legal_form` was `5`, `7`, `3`, `4` or `10`.
  - Searches by legal form name gave these `legal_form` codes:

    | Code | Legal form |
    |---|---|
    | `3` | sole traders (names with "FIE") |
    | `1` | public limited companies |
    | `2` | general partnerships |
    | `4` | limited partnerships |
    | `5` | private limited companies |
    | `6`, `7` | commercial associations |
    | `7` | non-profit associations |
    | `8` | foundations |

  - A full 8-digit code returned exactly its company.
- **VIES.**
  - `check-status` lists 28 countries: the 27 member states and `XI`.
  - `check-vat-number` answers HTTP 200 with `valid` false and name and address `---` for an unknown number, and
    HTTP 400 `VOW-ERR-11` for a request without a country.
  - `check-vat-test-service` answers by test number. 100 is valid and 200 is not valid. The others answer HTTP 200
    with `actionSucceed` false and an error:

    | Number | Error |
    |---|---|
    | 201 | `INVALID_INPUT` |
    | 300 | `SERVICE_UNAVAILABLE` |
    | 301 | `MS_UNAVAILABLE` |
    | 302 | `TIMEOUT` |
    | 400 | `VAT_BLOCKED` |
    | 401 | `IP_BLOCKED` |
    | 500 | `GLOBAL_MAX_CONCURRENT_REQ` |
    | 600 | `MS_MAX_CONCURRENT_REQ` |

## Decisions

### The seam

1. **A lookup is a read with outside I/O, never a command.**
   - Hooks are pure (design rule 2), so no handler, validator, defaulter, contributor or provider asks a register.
   - A person looks up first, then saves through the ordinary party commands.
   - A lookup writes nothing: no command, no event, no audit record, no stored read model.
2. **The core seam is `IPartyRegistry` in `NewDay.Modules.Finance`.** It is country-neutral and sits next to the
   party number rules.
   - **Description.** A registry has a pure description, `PartyRegistryInfo`. It holds:
     - a code, and en and et titles;
     - its abilities (`search`, `fetch`, `check-vat-number`);
     - the countries it searches and fetches in, and the VAT prefixes it checks;
     - the patterns a number must match before the registry is asked;
     - en and et attribution and a terms link;
     - its call limits: at once, per minute and per day (decision 13).
   - **I/O.** The methods `SearchAsync`, `FetchAsync` and `CheckVatNumberAsync` answer entries or a check, or throw
     one of four exceptions:
     - unavailable: there was no answer;
     - refused: the register answered no;
     - busy: try later;
     - invalid number: the register says the number is not in its form.
   - **Where registries live.** The real registries live in localizations (decisions 16 and 21). The server composes
     them (decision 10), as it does exchange-rate sources and filing channels.
   - Partner plugins cannot add a registry in release 1, just as they cannot add an e-invoice channel.
3. **Which registers a company asks is a decision rule:** `finance.party-registry-choice` (ADR 0041). A company may
   prefer another installed register (one a later module adds), or none.
   - **Request:** `PartyRegistryChoiceRequest(Company, Ability, Key, Installed)`.
     - `Key` is the party's country for `search` and `fetch`, and the VAT prefix for `check-vat-number`.
     - `Installed` is the server's registries in order. The route fills it, as the bank import fills
       `bank.entry-proposal`'s request.
   - **Result:** `PartyRegistryChoice(Codes)`.
   - **Built-in rule:** the installed registries that have the ability and whose countries (or VAT prefixes) contain
     the key, in installed order.
   - **Check:** every code is an installed registry with that ability and key, and no code appears twice. An empty
     answer is allowed.
   - **Named provider:** Finance also ships `finance.party-registry-none` ("No company registers" / "Ettevõtete
     registreid ei kasutata"). It answers no codes, so an administrator who binds it with `rule-binding.set` turns
     lookups off for a company.
   - The rule does not look at the company's country pack. The register depends on the **party's** country, so a
     Finnish company can look up an Estonian customer.
4. **Extension point `finance.party-registry`**, declared by Finance:
   - title "Company registers" / "Ettevõtete registrid";
   - description "Where company details and VAT number checks come from." / "Kust tulevad ettevõtete andmed ja KMKR
     numbrite kontroll.".

   The Estonian module provides it as "e-Business Register (free search)" / "e-äriregister (tasuta otsing)". The EU
   module provides it as "VIES VAT number check" / "VIES-i KMKR numbri kontroll". The System page shows them.

### Asking

5. **Four declared routes.** Finance's server edge (`FinanceServer`) hosts them, and every answer is written through
   `ContractEndpoints.ReadJson`.

   | Route | Operation | Body | Answers | MCP read tool |
   |---|---|---|---|---|
   | `GET /party-registry` | `party-registry.list` | — | the registries this caller may use for the company, as the company's rule resolves them (decision 9) | `list_party_registries` |
   | `POST /party-registry/search` | `party-registry.search` | `{text, countryCode?}` | up to 10 entries | none |
   | `POST /party-registry/fetch` | `party-registry.fetch` | `{registrationNumber, countryCode?}` | the entry, or none | none |
   | `POST /party-registry/check-vat-number` | `party-registry.check-vat-number` | `{vatNumber}` | the check | `check_vat_number`, with `openWorldHint` true |

   - **`openWorldHint`.** `EndpointContract` gains an `OpenWorldHint` flag, false by default. The MCP tool generator
     copies it into the tool's annotations. The three routes that ask a register (search, fetch and the VAT check)
     set it, so `check_vat_number` says `openWorldHint` true.
   - **POST bodies** keep search texts and numbers out of URLs and access logs.
   - **Tool descriptions** say that names and addresses are shown to people only.
6. **Who may look up.** The identity policy decides, in `ContractSeams.CheckOperation` and `PermitsOperation`. So
   `GET /me/commands` and MCP `tools/list` follow it, and no read code hides fields by hand (AR6).
   - **Permission: whoever may fill a customer or vendor form.** A lookup is permitted exactly when the caller may run
     `customer.create`, `customer.update`, `vendor.create` or `vendor.update` in the company. That takes the scope
     `customer.write` or `vendor.write`, and a role (and for an agent, its own ceiling) that allows one of them.
     - A scope pattern cannot do this: `ScopeCatalog.ScopeFor` gives each operation exactly one scope.
     - So `EndpointContract` gains `PermittedBy`, a list of commands. An operation with `PermittedBy` is permitted when
       the caller may run at least one of those commands. When the caller may run none, the refusal is the one the
       caller gets for the first command, `customer.create` (for example `auth.missing-scope`, rule
       `customer.write`).
     - The four routes say `PermittedBy` [`customer.create`, `customer.update`, `vendor.create`, `vendor.update`].
       Their operations need no scope pattern, and no role, permission set or agent ceiling changes.
   - **Callers.** `EndpointContract` also gains `Callers`: `Any` (the default), `PeopleAndAgents` or `PeopleInWebApp`.
     The identity policy checks it after the permission.
   - **Search and fetch: people in the web app only.** This follows RIK's terms (see the sources table): until RIK
     authorises automated use in writing, people using the New Day web app are the only users.
     - Search and fetch say `PeopleInWebApp`.
     - Agents and service clients (actor kinds `Agent` and `Plugin`) get `auth.web-app-required` (403), rule
       `person-required`.
     - A person whose token was issued to any client other than the web app (`DevTenant.WebClientId`) gets
       `auth.web-app-required`, rule `web-app-required`. The check is the one `InvitationLinkEndpoint` makes (#284).
       So a person's own script cannot search either.
     - A `PeopleInWebApp` route cannot be `AgentReadable` or `AgentWritable`; contract generation fails if it is. So
       there is no MCP tool for search or fetch.
     - The fixed registers follow the same rules, so development behaves like production.
   - **The list and the VAT check** say `PeopleAndAgents`: they are for people and for the agents acting for them.
     Service clients get `auth.person-or-agent-required` (403), rule `no-service-clients`.
   - **Parity.** Search and fetch are the one thing here that the web app can do and REST clients and MCP cannot. That
     follows from RIK's terms; it is not a gap in API and MCP parity (#578). The web app uses the same REST routes, and
     the identity policy refuses every other client. After a written yes from RIK, a later change can make fetch
     `PeopleAndAgents` and `AgentReadable` while search stays `PeopleInWebApp`.
7. **Input.**
   - `countryCode` is trimmed and upper-cased. Absent or blank means the company's country (`CompanyState.Country`).
     Anything but two letters A–Z → `party-registry.invalid-country`.
   - `registrationNumber` and `vatNumber` are compacted with `RegistrationNumbers.Compact`. Nothing left →
     `party-registry.number-required`.
   - A VAT number's first two characters are its prefix. If they are not two letters → `party-registry.invalid-number`
     (rule `vat-prefix`).
   - `text` is trimmed. Fewer than 3 letters or digits, or more than 100 characters → `party-registry.invalid-text`.
   - After the rule (decision 8) has chosen, a number that does not match the chosen registry's pattern →
     `party-registry.invalid-number` (rule `registry-number-format`), and nothing is asked. The pattern applies to the
     whole registration number, and to a VAT number after its prefix. Patterns use only character classes,
     quantifiers and anchors, so the web can use them too.
8. **Order, fallback and budgets.** The route asks the rule through a read-side rule session (`ReadScope.Rules`,
   rule-bindings §3).
   - **No register chosen.** No code → `party-registry.no-registry` (field `countryCode`, argument `country`) or
     `party-registry.no-vat-registry` (field `vatNumber`, argument `prefix`).
   - **Rule refusal.** `kernel.rule-result-invalid`, `kernel.rule-provider-missing` and `kernel.rule-provider-failed`
     answer 400 with the kernel's error unchanged, as other reads with rules do (`QueryRefusedException`).
   - **Order.** The chosen registries are asked in order. The first that answers wins, found or not.
   - **Fallback.** A registry that is unavailable, refuses, is busy or is paused (decision 14) is passed over. When all
     fail, the last failure is the answer.
   - **Budget.** Each register asked counts toward the company's budget, fallback included (decision 13). When the
     budget is spent, the fallback stops and the answer is `party-registry.busy`.
   - **Invalid number.** A registry that says the number is not in its form ends the lookup at once with
     `party-registry.invalid-number` (rule `registry-number-format`).
9. **Answers.**
   - **Shapes.**
     - Search: `{registry, retrievedAt, entries}`.
     - Fetch: `{registry, retrievedAt, entry}`.
     - VAT check: `{registry, checkedAt, check}`.
     - List: `{registries}`.
   - **An entry** has:
     - the registration number and name;
     - the status (`active`, `in-liquidation`, `in-bankruptcy`, `removed`, `unknown`);
     - `naturalPerson`: true for a sole trader, false for a legal person, null when unknown;
     - the country;
     - the party's address fields: `address` (the street line), `postalCode`, `city`, `region`;
     - the register's own address line (`fullAddress`), former names and a link.
   - **A check** has the VAT number, `valid`, and name and address when given.
   - **The route checks each answer before passing it on.**
     - An entry whose registration number does not match the registry's pattern, or whose country is not the country
       asked (always one of the registry's countries), is dropped from a search. In a fetch it makes the answer "not
       found". The count is logged without content.
     - A check's `vatNumber` is always the route's own compacted input, never the register's echo.
     - A link that is not an absolute `https` URL is dropped.

     So every member an agent can see is one of these: the caller's own input, a server-made value (registry,
     times), an enum, a boolean, or a code that matched the registry's pattern.
   - **Not found** is an answer (200, `entry` null), not an error.
   - **The list** shows, for each installed registry, the abilities this caller may use (decision 6) for which the
     company's rule sends it at least one country or VAT prefix, together with those countries and prefixes.
     - A registry with none left is left out.
     - The route asks the rule for every ability and key the installed registries cover (about 30 asks), in one
       read-side rule session.
     - This filters by permission, as `GET /me/commands` does, never by trust.
   - **No provenance.** Nothing records where a value came from. A value taken from the register is the person's
     value (decision 27).

### Servers

10. **Fixed registers by default; real ones when configured.**
    - **Composition.** `Distribution.PartyRegistries(configuration, clients, environment)` takes each register the
      shipped localizations offer, in the order of `Distribution.Modules()`: the EU module's VIES first, then the
      Estonian register. For each it returns:
      - the real client, when its URL setting is set. In Testing a URL counts only when it is on a loopback address
        (a test server on the machine) or the environment variable `NEWDAY_LIVE_REGISTRY_TESTS` is `1`;
      - otherwise, in Development or Testing, or with `PartyRegistry:UseFixed` true, a `FixedPartyRegistry` with the
        localization's made-up entries;
      - otherwise, none.
    - **Settings.** `PartyRegistry:EeBusinessRegister:Url`, `PartyRegistry:Vies:Url`, `PartyRegistry:UseFixed` and
      `PartyRegistry:Contact` (decision 11).
      - A URL must be an absolute `https` URL with no query, fragment or user info. In Testing an `http` URL on a
        loopback address is also accepted, for test servers. Otherwise startup fails, naming the key and not repeating
        the value.
      - The localizations' `PublicUrl` constants (`https://ariregister.rik.ee/est/api/autocomplete`,
        `https://ec.europa.eu/taxation_customs/vies/rest-api/`) are documentation for whoever runs the server. Nothing
        uses them as a default.
    - **Startup.** `aspire run` is Development, so a laptop asks nothing outside. Startup logs one line per offered
      register: its code and `real`, `fixed` or `off`. A server with none logs one warning and still starts.
      `ServerApp` registers the registries as `IPartyRegistry` singletons in that order.
    - **A fixed register never throws.**
      - Search: the entries whose name or a former name contains the text, or whose registry code starts with it.
        Compared trimmed and case-insensitively (invariant culture), sorted by name (ordinal, ignoring case), the
        first 10.
      - Fetch: the entry with exactly that registry code, else none.
      - VAT check: the listed check with that number. Otherwise the number is not valid, with no name and no address.
      - Its answers say `fixed` true, and the web marks them "test data".
    - **Only real registers are limited.** The cache (decision 12), the budgets and limits (decision 13) and pauses
      (decision 14) apply only to registers that are not fixed.
11. **The register clients' HTTP.** Each real register has its own named `HttpClient`, configured by `ServerApp`:
    - **Behaviour.** Timeout 10 seconds. No redirects followed: a 3xx answer counts as unavailable, marked as an error.
      No cookies. No automatic retries.
    - **Bounded read.** The answer is read in a loop of at most the register's size limit plus one byte, whatever
      `Content-Length` says. The limit is 256 KiB for the Estonian register and 64 KiB for
      VIES. Anything longer is unavailable, marked as an error.
    - **No logging handlers** (`RemoveAllLoggers`).
    - **No HTTP tracing.**
      - The register requests carry a generic `ServiceDefaults` request option, `HttpTelemetry.Untraced`. The tracing
        setup's HttpClient instrumentation filters those requests out (its request filter).
      - No trace headers are sent to the register: the client's handler has a propagator that writes none
        (`SocketsHttpHandler.ActivityHeadersPropagator`).
      - So no exported span or log record holds a register request or its URI.
    - **User-Agent.** `NewDayERP/{version} (+https://github.com/integrated-ee/newday-erp)`.
      - When `PartyRegistry:Contact` is set, it becomes
        `NewDayERP/{version} (+https://github.com/integrated-ee/newday-erp; {contact})`.
      - The contact names whoever runs the server, such as an e-mail address or a URL. It never names a user, tenant
        or company.
      - It must be printable ASCII without parentheses or semicolons, at most 100 characters. Anything else fails
        startup, naming the key.
12. **Cache.** Fetch answers and VAT checks are kept in memory per server process.
    - **Key:** tenant and company, registry code, ability, country, and the compacted input.
    - **How long:** found entries and checks (valid or not) for 60 minutes, "not found" for 5 minutes, failures never.
    - **Size:** at most 10,000 answers; the least recently used is dropped first.
    - A kept answer is returned as it was, with its first `retrievedAt` or `checkedAt`.
    - Nothing is written to disk or a database, and no answer crosses companies. Searches are not kept.
13. **Budgets and limits.**
    - **Company budget.** At most 30 register calls per company in any 60 seconds.
      - Every register a lookup asks counts, fallback included. Cache hits and refused input do not count.
      - The agents of a company together have a smaller budget of their own: at most 10 of those 30.
      - Over budget → `party-registry.busy` with the seconds until a call leaves the window. The budget is checked
        before each register is asked.
    - **Per register and server**, from the register's description:

      | Register | At a time | Per minute | Per UTC day |
      |---|---|---|---|
      | Estonian register | 1 | 30 | 3,000 |
      | VIES | 2 | 60 | 10,000 |

      - At most 20 calls wait for a free slot, each at most 10 seconds.
      - A full queue or a longer wait → `party-registry.busy` with 5 seconds.
      - A spent minute → busy with the seconds until the minute frees.
      - A spent day → busy with the seconds until 00:00 UTC.
      - The fallback passes over a register at its limit.
    - **Per process.** The budgets and limits are per server process. With several instances of the server they
      multiply. A shared limiter is not in this change.
14. **Pausing a register.**
    - **When.** The server stops asking a register when it answers busy, refuses, or is unavailable three times in a
      row. Any answer that is not a failure resets the count.
    - **How long.** After a busy answer that gave a time (`Retry-After` of 1 to 3600 seconds, or the register's own
      time, decisions 17 and 21), for that time. Otherwise, and after a refusal or three unavailable answers, for 5
      minutes.
    - **While paused.** A lookup passes over the register without asking it. When no other register answers, the
      answer is the failure that paused it: `busy` with the seconds left, `refused`, or `unavailable`.
    - **After the pause.** One call is let through on its own, and other calls meanwhile are busy with 5 seconds. If
      that call succeeds, the register is asked as usual again. If it fails, the pause starts again.
    - Pauses are per server process, like the limits.
15. **Failures and what is logged.**
    - **Status codes.**
      - Unavailable → 503 `party-registry.unavailable`.
      - Refused → 502 `party-registry.refused`.
      - Busy → 429 `party-registry.busy`, with header `Retry-After`. The seconds are the pause's (decision 14), the
        budget's or the limit's (decision 13).
      - **Any other exception from a register is unavailable** (503), logged with its type only.
    - **Spans.** Each register a lookup tries, asked or passed over, is one trace span `party-registry {ability}`
      (the server's own span, not an HTTP client span). Its attributes are `party_registry.code` and
      `party_registry.outcome` (`found`, `not-found`, `valid`, `not-valid`, `unavailable`, `refused`, `busy`,
      `paused`).
    - **Log levels.** The route writes the log of each failure; the client only says how serious it is.
      - A warning: unavailable, busy.
      - An error: refused, and an unavailable answer that the client marks as an error. The clients mark an unreadable
        answer from a register that said 200, a redirect, an answer over the size limit, and for the Estonian register
        404 or 410.
      - Each log names the register's code and a cause made only of an HTTP status, an exception type, or the
        register's own fixed error code.
      - The route never hands a register's exception to a logger, and the register exceptions carry no inner
        exception, so no message or stack trace of the HTTP stack reaches a log.
    - **No search text, registration number, VAT number, entry text, request URI or exception message appears in any
      log line, span, metric or error argument.**
    - No admin queue item: a person sees the error at once.

### The Estonian register (Localization.EE)

16. **The free search, and only it.** `EstonianBusinessRegister` calls `GET {url}?q={Uri.EscapeDataString(text)}`
    with `Accept: application/json` and the User-Agent of decision 11.
    - It never opens the register's web pages and never calls a contract service.
    - A refusal is reported, never worked around.
    - Fetch is a search with the 8-digit code that keeps the entry whose `reg_code` equals it.
    - Its description:

      | Field | Value |
      |---|---|
      | Code | `ee-business-register` |
      | Title | "e-Business Register" / "e-äriregister" |
      | Abilities | `search`, `fetch` |
      | Countries | `EE` |
      | Registration number pattern | `^[0-9]{8}$` |
      | Limits | 1 at a time, 30 a minute, 3,000 a day |
      | Attribution | "Data: e-Business Register, Centre of Registers and Information Systems (RIK), CC BY 4.0" / "Andmed: e-äriregister, Registrite ja Infosüsteemide Keskus (RIK), CC BY 4.0" |
      | Terms | `https://creativecommons.org/licenses/by/4.0/` |
17. **Reading the answer.** It must be HTTP 200 with a JSON object whose `status` is `OK` and whose `data` is an
    array. Anything else is unreadable, so unavailable, marked as an error.
    - **HTTP failures.**

      | Answer | Result |
      |---|---|
      | 401, 403 | refused |
      | 429 | busy, with its `Retry-After` seconds when they are 1 to 3600, else with no time (decision 14 then pauses 5 minutes) |
      | 404, 410 | unavailable, marked as an error (the address may have moved) |
      | 3xx | unavailable, marked as an error (decision 11) |
      | 5xx, timeout, connection error | unavailable |

    - **Each entry.** Members may be JSON numbers or strings.
      - `reg_code`: an 8-digit registry code, otherwise the entry is skipped.
      - `name`: the name. A blank name means the entry is skipped.
      - `status`: `R` → `active`, `L` → `in-liquidation`, `N` → `in-bankruptcy`, `K` → `removed`, anything else →
        `unknown`.
      - `legal_form`:
        - `3` (sole trader) → `naturalPerson` true;
        - `1`, `2`, `4`, `5`, `6`, `7` or `8` (the codes seen on companies, partnerships, associations and
          foundations) → false;
        - any other value, missing or blank → null.
      - `legal_address`: `fullAddress`, and the split of decision 18.
      - `zip_code`: five digits → `postalCode`, else null.
      - `historical_names` (strings): the former names. **Empty for a sole trader**, because a person's earlier name
        is not shown.
      - `url`: the link, but only when it is an absolute `https` URL on the configured URL's host. Else null.
      - `company_id` and unknown members are ignored. The country is `EE`.
    - **Texts.** They are trimmed, control characters are removed, and a blank text is null. An entry with a text over
      500 characters is skipped. The number of skipped entries is logged, never their content.
    - **Made-up entries.** E1–E6 are `EstonianBusinessRegister.LocalEntries`.
18. **The address split.** The register's line is county, municipality, settlement or city district, street. Shorter
    lines exist. The steps:
    1. Split on commas, trim each part, and drop blank parts.
    2. If the first part ends with " maakond", it is `region` and is removed.
    3. Parts ending with " linnaosa" (a district of a city) are dropped.
    4. Of what is left:
       - with two or more parts, the last is `address`, and the others, in reverse order and with a part equal to
         its neighbour dropped, are joined with ", " into `city`;
       - with one part, it is `city` and `address` is null;
       - with none, all three are null.

    Examples:

    | Register's line | Address | City | Region |
    |---|---|---|---|
    | Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1 | Tartu mnt 1 | Tallinn | Harju maakond |
    | Harju maakond, Näidise vald, Näidise küla, Põllu talu | Põllu talu | Näidise küla, Näidise vald (the form of `invoice-logo-and-address.md`) | Harju maakond |
    | Tartu maakond, Tartu linn, Tartu linn, Näite tn 3 | Näite tn 3 | Tartu linn | Tartu maakond |
19. **What it does not do.** It gives no VAT number (the free search has none), and no persons, documents or
    representatives. A status is shown as a warning; it never blocks a save.
20. **Conformance tests use recorded made-up answers** from a stub `HttpMessageHandler`, never the real register.
    - **Marker test.** A format-driven test puts a marker into every member of the recorded answers in turn, and checks
      where each marker can go (invariant 9).
    - **Telemetry.** Invariant 8 also runs through the server's real telemetry pipeline against a loopback HTTP
      server.
    - **No test calls the real register.** A test is a program, and RIK's terms forbid automated use without its
      written authorisation (decision 6). A live smoke test may be added after RIK's written yes, skipped unless
      `NEWDAY_LIVE_REGISTRY_TESTS=1` and never run in local CI.

### VIES (Localization.EU)

21. **`ViesVatCheck`** calls `POST {url}check-vat-number` with `{"countryCode": prefix, "vatNumber": rest}` and the
    User-Agent of decision 11.
    - A `/` is added to the URL's path when it does not end with one.
    - It sends no requester and no trader fields, so VIES returns no consultation number. Proof of checks is not in
      this change.
    - Its description:

      | Field | Value |
      |---|---|
      | Code | `vies` |
      | Title | "VIES VAT number check" / "VIES-i KMKR numbri kontroll" |
      | Ability | `check-vat-number` |
      | VAT prefixes | `EuVatNumbers.MemberStatePrefixes` and `XI` |
      | VAT number pattern | `^[0-9A-Z+*.]{2,12}$` (the WSDL's) |
      | Limits | 2 at a time, 60 a minute, 10,000 a day |
      | Attribution | "Data: VIES, European Commission, which does not guarantee its accuracy" / "Andmed: VIES, Euroopa Komisjon, kes ei taga nende õigsust" |
      | Terms | the Your Europe page above |
    - **HTTP 200 with `valid`** gives the check. Name and address are null when blank or `---`. Line breaks in the
      address become ", ".
    - **HTTP 200 with `actionSucceed` false** is read by its first error:

      | Error | Result |
      |---|---|
      | `INVALID_INPUT` | invalid number |
      | `SERVICE_UNAVAILABLE`, `MS_UNAVAILABLE`, `TIMEOUT`, `VAT_BLOCKED` | unavailable |
      | `GLOBAL_MAX_CONCURRENT_REQ`, `MS_MAX_CONCURRENT_REQ` | busy, 30 seconds |
      | `IP_BLOCKED` | refused |
      | anything else | unavailable |

    - **Other HTTP answers.**

      | Answer | Result |
      |---|---|
      | 400 | unavailable, marked as an error (we sent something wrong) |
      | 403 | refused |
      | 429 | busy, as in decision 17 |
      | 3xx | unavailable, marked as an error |
      | 5xx, timeout, connection error | unavailable |

    - Texts are read as in decision 17.
    - The made-up checks are `ViesVatCheck.LocalChecks`.
    - The tests are as in decision 20, on answers shaped like those of VIES's test service. VIES is a service for
      software, so one live smoke test may call its test service (`check-vat-test-service`, number 100). It is
      skipped unless `NEWDAY_LIVE_REGISTRY_TESTS=1` and never runs in local CI.

### People and agents

22. **Personal data.** The register lists sole traders, who are people: their name, registry code and often their
    home address. A sole trader's VAT number is personal data too.
    - **What leaves New Day.**
      - A person's search text (a company's or a sole trader's name) and registry codes go to RIK.
      - VAT numbers go to the European Commission's VIES, which asks the member state's tax administration.
      - When an agent checks a VAT number, the number comes from the agent. The answer goes back to the agent, and so
        to the AI provider the agent runs on: the number, `valid`, the time and the register. Names and addresses do
        not (decision 23).
      - The question for Villem names these recipients.
    - **What New Day keeps.** Only what a person saves through the party commands, sealed as today, and the in-memory
      cache of decision 12 (at most an hour, per company, never written).
    - **What never carries it.** Logs, traces, metrics, our own URLs, stream keys, warnings, error arguments and
      exception messages. A lookup leaves no audit record and no stream (decisions 1, 5 and 15).
    - **Sole traders.** Their former names are dropped (decision 17). Taking a sole trader's entry proposes
      `naturalPerson` true, so the record is handled as a person: sealed, erasable, and outside the duplicate index.
    - **Purpose.** Filling the record a person decides to keep, as RIK's terms ask of re-users.
23. **Untrusted text and agents.**
    - **Register text is outside text.** `[UntrustedText("a public register: as the register states it")]` marks the
      entry's name, address parts, full address, former names and link, and the check's name and address.
      - Only a person on REST sees them (ADR 0042, approved by Villem on 5 Dec 2026).
      - Agents and MCP callers get them hidden, named in `X-Redacted-Fields` or in the structured content.
    - **Agents never search.** In this change they cannot fetch either: search and fetch are for people in the web
      app (decision 6).
      - A later change may let an agent fetch by a registry code it already has.
      - That would only be from a register whose terms allow automated use. For the e-Business Register, that needs
        RIK's written authorisation (the question for Villem).
    - **Agents may check VAT numbers** with VIES. They see the number, `valid`, the time and the register.
    - **Agents cannot take register data into a party**, by construction.

### The web

24. **Forms say they can be filled from a register** through generated metadata (design rule 5).
    - **The attribute.** A new attribute `[RegistryLookup(name, registrationNumber, …)]` in Kernel.Abstractions names
      which command members take which entry fields.
    - **The commands.** `customer.create`, `customer.update`, `vendor.create` and `vendor.update` carry it for name,
      registration number, VAT number, address, postal code, city, country and `naturalPerson`. They will also carry
      `region` once the commands have it (#503).
    - **The metadata.** The UI metadata gains `registryLookup` on those commands, with member names in camelCase.
      Contract generation fails, naming the command and member, when the attribute names a member the command does
      not have.
    - The web reads registry titles from `GET /party-registry` and never names a country or register itself.
25. **Buttons and notes.**
    - **When buttons show.** A form whose command has `registryLookup` asks `GET /party-registry` once when it opens.
      The list shows only what this person may use under the company's rule. Opening a form sends no search, fetch or
      check.
      - **Find in register** shows next to the registration number when a listed registry has `search` or `fetch`
        for the form's country (the company's country when the form has none).
      - **Check** shows next to the VAT number when a listed registry with `check-vat-number` covers its prefix.
      - A failed list shows neither.
    - **Find in register.**
      - With a registration number that matches the registry's pattern, it fetches and goes straight to the
        comparison. When the register does not have the number, the search dialog opens with "Not found in the
        register.".
      - Otherwise the search dialog opens with the form's name in its box. **Nothing is sent until the person presses
        Search** / "Otsi". The text needs at least 3 letters or digits. The person picks one of the matches.
    - **"Changed"** below means the field is left with a value (compacted) that differs from the one the form opened
      with and from the last one asked about.
    - **Note under the registration number** (the design doc's trigger). When the person has changed the field and it
      matches the pattern, the form fetches the number. The note says one of:
      - "Matches the register." / "Vastab registrile.", when no row would be offered;
      - "The register has different or more details. Compare" / "Registris on teistsugused või täiendavad andmed.
        Võrdle", where Compare opens the comparison;
      - "Not found in the register." / "Registrist ei leitud.".

      On an error the note says nothing; the button shows the error.
    - **Note under the VAT number.** When the person has changed the field and it has a covered prefix and a matching
      number, the form checks it. The note says one of:
      - "Valid: {registry}, {time}" / "Kehtiv: {registry}, {time}", with Compare when VIES gives a name that differs
        from the form's;
      - "Not valid: {registry}" / "Ei kehti: {registry}".

      Check does the same and also shows errors.
26. **The comparison dialog.** It is a Radix dialog: focus stays inside, and every control is reachable by keyboard.
    - **Header and rows.** The header names the entry: name, registry code, status. There is a row for each mapped
      field where the register has a value. A row has the field label, "In the form" / "Vormil", "In the register" /
      "Registris", and a tick "Take" / "Võta".
    - **Comparing.** Values are compared trimmed, with inner white space collapsed and case kept. Registration numbers
      are compacted, and the country is upper-cased. Equal rows are folded into "{n} fields are the same" / "{n} välja
      on samad".
    - **A missing register value never clears a field**: it gets no row.
    - **`naturalPerson` row.** It gets a row only when the register says sole trader and the form does not, or the
      register says legal person while the form says person.
    - **Default ticks.** On a create form every differing row is ticked, since it is a draft. On a change form a
      differing row is ticked only when the form's value is empty, so a saved value is replaced only by the person's
      own tick.
    - **Status warnings.** Status `in-liquidation`, `in-bankruptcy`, `removed` or `unknown` shows a warning:

      | Status | en | et |
      |---|---|---|
      | `in-liquidation` | "According to the register, this company is in liquidation." | "Registri andmetel on see ettevõte likvideerimisel." |
      | `in-bankruptcy` | "… is in bankruptcy." | "… on pankrotis." |
      | `removed` | "… has been deleted from the register." | "… on registrist kustutatud." |
      | `unknown` | "… its status is unknown." | "… selle staatus on teadmata." |

    - **Sole traders.** A sole trader shows "A sole trader is a person: their details are personal data." /
      "Füüsilisest isikust ettevõtja on inimene: tema andmed on isikuandmed."
    - **Footer.** The footer shows:
      - the registry's attribution and terms link;
      - "Retrieved {time}" / "Päritud {time}", in the person's time zone;
      - the link to the register's page when the entry has one (new tab, `rel="noopener noreferrer"`);
      - "Test data, not a real register" / "Testandmed, mitte päris register", when `fixed`.
    - **VAT checks.** For a VAT check, the only row is the name. The VIES address is shown as text.
    - **Rendering.** Register text is shown as text, never as markup.
    - **Buttons.** "Take selected" / "Võta valitud" puts the ticked values into the form and closes. "Cancel" /
      "Loobu" changes nothing. **Neither saves anything.**
27. **Save.** The person saves with the form's own button: the ordinary `customer.*` or `vendor.*` command, simulated
    while the form is open as today. Duplicate-number warnings and the localization's format errors therefore show
    before saving.
    - No new command, no new check and no provenance: a value taken from the register is the person's value, as if
      typed.
    - A person corrects it later as any party data (`customer.update`, `customer.restore-version`). Nothing is posted.

### Decision rules (ADR 0041, #549)

| Rule | Slot | Request → result | Built-in | Check | Replaced whole by an outside app? |
|---|---|---|---|---|---|
| Which registers a company asks | `finance.party-registry-choice` | `PartyRegistryChoiceRequest(Company, Ability, Key, Installed)` → `PartyRegistryChoice(Codes)` | Installed registries with the ability covering the key, in installed order | Codes are installed registries with the ability and key; none twice | Yes: an outside app looks companies up itself and sends ordinary `customer.*` / `vendor.*` commands with explicit values (ADR 0041 decision 6). The policy engine treats them as it treats any such command |

- **Named provider shipped:** `finance.party-registry-none`. It answers no codes, which turns lookups off for a
  company.
- **Not decision rules:**
  - How the Estonian register's answer maps to party fields (the address split, status letters, legal form). That is
    what the register says, in its format, and its localization owns it.
  - The cache times, budgets, limits, pauses and timeouts, which are technical.
  - The dialog's default ticks: the person decides each field.

## Commands, events and read models

- **Commands: none new.** Register data reaches a party only through the existing `customer.create`,
  `customer.update`, `vendor.create` and `vendor.update`. A person's form sends them with the values the person
  chose. Their members, validation, consequence classes, personal-data sealing and duplicate warnings are unchanged.
- **Events: none new.** The party events are unchanged. A value taken from a register is stored like a typed one,
  and nothing records that it came from a register.
- **Read models: none stored.** The four routes compute their answers live, from the registers and the in-memory
  cache of decision 12. The cache is not a read model: it is never written, replayed or shared between processes.
  Nothing is added to list indexes, the record views or search.
- **Contracts:**
  - four routes and two MCP read tools;
  - the answer records of "Public signatures";
  - the UI metadata member `registryLookup`;
  - nine `party-registry.*` error codes and two `auth.*` codes;
  - one decision rule with one named provider, and one extension point;
  - `EndpointContract.OpenWorldHint`, `EndpointContract.Callers` and `EndpointContract.PermittedBy`.

## Simulate

- A lookup is a read, not a command, so there is nothing to simulate in it. It writes nothing (invariant 1).
- The save is the ordinary party command, simulated while the form is open exactly as today, including with values
  taken from the register. Simulate and commit run the same handlers, which never ask a register (invariant 2). So a
  simulated save and its commit give the same events whatever a register says in between.
- `rule-binding.set` for `finance.party-registry-choice` simulates as it does for every rule (rule-bindings).
- An agent may simulate party commands as today. It cannot fill them from a register (decision 23).

## Design doc changes in this PR

The design doc disagreed with this spec in three places. This PR changes them, so it needs `needs-villem`:

1. **`docs/design/integrations-testing-business.md`, the lookup sentence.** "The UI or agent looks up first, then
   fills the draft" becomes: a person looks up first in the web app, then fills the draft. Agents see no register
   text. They may check a VAT number in VIES, but they do not search or fetch from the Business Register until RIK
   authorises automated use in writing.
2. **The same file, the VIES row.** It moves from "Later integrations" ("When a pilot sells cross-border") to
   "Release 1 integrations", as decided on 5 Nov ("Release 1 scope for EMTA data and VIES. Decided (5 Nov): both in
   release 1"). Its trigger becomes "VAT number entered or checked on a customer or vendor form".
3. **`docs/design/estonian-compliance.md`, the Business Register row.** It now lands in "Company lookup on the
   customer and vendor forms: a read, never a defaulter" instead of "Defaulter on customer and vendor". A defaulter is
   a pure hook and cannot ask a register.

Other disagreements are not changed here; they are in "Notes for the review".

## Scenarios

Every scenario is also checked for writes: no command, event, audit record or table row comes from a lookup
(invariant 1). "P: fetch" and similar mean P calls the route over REST, as the web does.

### 1. Registries on the server

| # | Given | When | Then |
|---|---|---|---|
| LK1 | Development, no `PartyRegistry:*` settings | P: `GET /party-registry` | 200 `registries`: first `vies` (`abilities` [`check-vat-number`], `vatPrefixes` the 27 member state prefixes and `XI`, `vatNumberPattern` `^[0-9A-Z+*.]{2,12}$`, `fixed` true), then `ee-business-register` (`abilities` [`search`, `fetch`], `countries` [`EE`], `registrationNumberPattern` `^[0-9]{8}$`, `fixed` true). Each has en and et title and attribution, and its terms URL |
| LK2 | Testing, with both URL settings set to `https://registry.example.test/est/api/autocomplete` and `https://vies.example.test/rest-api/`; then to `http://127.0.0.1:{port}/est/api/autocomplete` and `http://127.0.0.1:{port}/rest-api/` | `GET /party-registry`, with `NEWDAY_LIVE_REGISTRY_TESTS` unset, then set to `1` | The first URLs: unset, as LK1, because they are ignored; set to `1`, both have `fixed` false. The loopback URLs: both have `fixed` false either way |
| LK3 | Production, no settings | Start; `GET /party-registry`; P: fetch 10000001 | Starts with one warning that no company register is configured; `registries` []; 404 `party-registry.no-registry` (field `countryCode`, rule `registry-available`, argument `country` EE) |
| LK4 | Production, `PartyRegistry:EeBusinessRegister:Url` = `https://registry.example.test/est/api/autocomplete` | `GET /party-registry`; P: check EE100000001 | Only `ee-business-register`, with `fixed` false; 404 `party-registry.no-vat-registry` (field `vatNumber`, argument `prefix` EE) |
| LK5 | Production, `PartyRegistry:UseFixed` true | `GET /party-registry` | Both registries, `fixed` true |
| LK6 | Development, `PartyRegistry:Vies:Url` set | `GET /party-registry` | `vies` has `fixed` false; `ee-business-register` has `fixed` true |
| LK7 | `PartyRegistry:EeBusinessRegister:Url` set to each of: `http://registry.example.test/est/api/autocomplete`; `registry.example.test/est/api/autocomplete`; `https://registry.example.test/est/api/autocomplete?x=1`; `https://registry.example.test/est/api/autocomplete#top`; `https://user:secret@registry.example.test/est/api/autocomplete` | Start in Production | Each fails startup with "PartyRegistry:EeBusinessRegister:Url must be an absolute https URL without query, fragment or user info." The value is not repeated |
| LK8 | Development | Startup log | One line per register: `vies fixed`, `ee-business-register fixed`. No URL, no secret |
| LK9 | Testing, the Estonian URL on a loopback test server, `PartyRegistry:Contact` = `ops@example.test`; then the contact set to `ops (night)`, to 101 characters, to `ops@exämple.test` | Start; P: fetch 10000001 | With `ops@example.test`, the test server sees `User-Agent: NewDayERP/{version} (+https://github.com/integrated-ee/newday-erp; ops@example.test)`. Each of the other contacts fails startup, naming `PartyRegistry:Contact` |

### 2. Which registers a company asks

| # | Given | When | Then |
|---|---|---|---|
| LK10 | Installed `[vies, ee-business-register]` (descriptions of LK1) | The built-in rule for Demo OÜ with (`fetch`, EE), (`search`, EE), (`check-vat-number`, EL), (`check-vat-number`, XI), (`fetch`, FI), (`check-vat-number`, GB) | `[ee-business-register]`, `[ee-business-register]`, `[vies]`, `[vies]`, `[]`, `[]` |
| LK11 | A test module's named provider `test.only-vies` answers `[vies]`; an admin binds it for Demo OÜ (`rule-binding.set`) | P: fetch 10000001 | 400 `kernel.rule-result-invalid` (VIES cannot fetch); no registry asked |
| LK12 | The bound provider answers `[]` | P: fetch 10000001 | 404 `party-registry.no-registry` |
| LK13 | The bound provider answers `[ee-business-register, ee-business-register]` | P: fetch 10000001 | 400 `kernel.rule-result-invalid` |
| LK14 | Demo OÜ's binding names `test.gone`, which is not installed | P: fetch 10000001 | 400 `kernel.rule-provider-missing`; never falls back to the built-in rule |
| LK15 | LK11's binding for Demo OÜ | Q (Teine OÜ, no binding): fetch 10000001 | 200 from `ee-business-register`: bindings are per company |
| LK16 | Test registries `t-a`, `t-b`, both `fetch` for EE, installed in that order | P: fetch 10000001 when (a) `t-a` is unavailable; (b) both are unavailable; (c) `t-a` answers not found; (d) `t-a` refuses and `t-b` is busy | (a) `t-b`'s answer, `registry.code` `t-b`; (b) 503 `party-registry.unavailable`; (c) not found from `t-a`, and `t-b` is not asked; (d) 429 `party-registry.busy`, the last failure |
| LK17 | A Finnish company (country FI, no Estonian pack) in tenant T1 | Its person fetches `{registrationNumber "10000001", countryCode "EE"}` | 200 E1: the register follows the party's country, not the company's pack |
| LK18 | An admin binds `finance.party-registry-none` for Demo OÜ | P: `GET /party-registry`; fetch 10000001; check EE100000001 | `registries` []; 404 `party-registry.no-registry`; 404 `party-registry.no-vat-registry`. Teine OÜ is unaffected. The provider's answer passes the check |
| LK19 | A test provider `test.no-vat` answers `[]` for `check-vat-number` and as the built-in rule otherwise, bound for Demo OÜ | P: `GET /party-registry` | Only `ee-business-register` (`search`, `fetch`, `countries` [`EE`]); `vies` is left out |

### 3. Fetch, search and VAT check (fixed registers, Development, P)

| # | Given | When | Then |
|---|---|---|---|
| LK20 | — | `POST /party-registry/fetch` `{registrationNumber: " 1000 0001 "}` | 200 with `registry` `ee-business-register` (`fixed` true), `retrievedAt` 2026-12-22T10:15:00Z and `entry` E1: `registrationNumber` 10000001, `name` Acme OÜ, `status` `active`, `naturalPerson` false, `countryCode` EE, `address` Tartu mnt 1, `postalCode` 10111, `city` Tallinn, `region` Harju maakond, `fullAddress` "Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1", `formerNames` [Acme Grupp OÜ], `link` null |
| LK21 | — | Fetch 10000009 | 200, `entry` null |
| LK22 | — | Fetch "1234567"; "ABC12345"; ""; "   " | 400 `party-registry.invalid-number` (field `registrationNumber`, rule `registry-number-format`) for the first two; 400 `party-registry.number-required` (rule `required`) for the last two; no registry asked |
| LK23 | — | Fetch 10000001 with `countryCode` "fi"; with "FIN" | 404 `party-registry.no-registry` (argument `country` FI); 400 `party-registry.invalid-country` (field `countryCode`, rule `country-code`) |
| LK24 | — | Fetch 10000004 | E4: `naturalPerson` true, `formerNames` [], `address` Põllu talu, `postalCode` 75301, `city` "Näidise küla, Näidise vald", `region` Harju maakond |
| LK25 | — | Fetch 10000003; 10000005; 10000006 | `in-liquidation`; `removed` with every address field null and `formerNames` [Näidis Kaubandus OÜ]; `in-bankruptcy` with `city` Tallinn |
| LK26 | — | `POST /party-registry/search` `{text: "näidis"}` | Entries 10000004 Mari Näidis FIE, 10000003 Näidis Ehitus OÜ, 10000005 Näidis Kaubandus AS, 10000006 Näidis Pankrot OÜ, in that order |
| LK27 | — | Search "acme grupp" | `[E1]`, matched by its former name |
| LK28 | — | Search "100000" | E1, E2, E4, E3, E5, E6, sorted by name |
| LK29 | — | Search "ab"; " a . b "; 101 characters | 400 `party-registry.invalid-text` (field `text`); rules `min-length`, `min-length`, `max-length` |
| LK30 | — | Search "zzzz" | 200, `entries` [] |
| LK31 | A test fixed register for EE with 12 entries, "Test 01" to "Test 12" | Search "test" | The first 10 by name |
| LK32 | — | `POST /party-registry/check-vat-number` `{vatNumber: "ee 100 000 001"}` | 200 with `registry` `vies` (`fixed` true), `checkedAt` 2026-12-22T10:15:00Z and `check` `{vatNumber EE100000001, valid true, name Acme OÜ, address "Tartu mnt 1, 10111 Tallinn"}` |
| LK33 | — | Check EE100000003 | `valid` false, `name` null, `address` null |
| LK34 | — | Check DE999999999 | `valid` true, `name` Beispiel GmbH, `address` null |
| LK35 | — | Check "GR123456789"; "US123456"; "EE1"; "1234567"; "" | 404 `party-registry.no-vat-registry` (prefix GR); 404 (prefix US); 400 `party-registry.invalid-number` (rule `registry-number-format`); 400 `party-registry.invalid-number` (rule `vat-prefix`); 400 `party-registry.number-required` |
| LK36 | — | Check XI123456789 | `vies` is asked; `valid` false |
| LK37 | A test register `t-odd` for EE (not fixed) whose fetch of 10000001 answers an entry with `registrationNumber` "1000000X", and whose search for "acme" answers three entries: one with `registrationNumber` "ABC", one with `countryCode` FI, and E1 | P: fetch 10000001; search "acme" | Fetch: `entry` null. Search: only E1. The log says "2 entries dropped" for the search and "1 entry dropped" for the fetch, without content |
| LK38 | A test VAT register whose check of EE100000001 answers `vatNumber` "EE999999999", valid | P: check EE100000001 | `check.vatNumber` is EE100000001, the route's own input |
| LK39 | A test register's E1 with `link` "javascript:alert(1)", then with "http://registry.example.test/x" | P: fetch 10000001 | `link` null both times |

### 4. Who may look up

| # | Given | When | Then |
|---|---|---|---|
| LK40 | — | P (web app): all four routes | 200 (as LK1, LK20, LK26, LK32) |
| LK41 | — | A: REST `POST /party-registry/search` and `POST /party-registry/fetch`; MCP `tools/list`; MCP `list_party_registries`; MCP `check_vat_number` EE100000001 | Search and fetch: 403 `auth.web-app-required`, rule `person-required`. `tools/list` has `list_party_registries` and `check_vat_number`, and no search or fetch tool. The list has only `vies`, with [`check-vat-number`]. The check answers as in LK110 |
| LK42 | — | S: all four routes | 403: `auth.web-app-required`, rule `person-required`, for search and fetch; `auth.person-or-agent-required`, rule `no-service-clients`, for the list and the check |
| LK43 | P with a token issued to another client (`test-cli`) | All four routes | Search and fetch: 403 `auth.web-app-required`, rule `web-app-required`. The list (only `vies`, with [`check-vat-number`]) and the check: 200 |
| LK44 | People of Demo OÜ, signed in to the web app, whose roles allow: only `reporting.read`; only `vendor.*`; only `customer.update`; `customer.*` but in another company of T1 only | Each: all four routes | `reporting.read`: 403 `auth.missing-scope`, rule `customer.write` (the refusal of `customer.create`), for all four. `vendor.*` and `customer.update`: 200 for all four. The other company only: 403 `auth.not-permitted`, rule `role`, for all four |
| LK45 | An agent of P whose own ceiling is [`sales.*`] | MCP `tools/list`; REST `GET /party-registry` | No register tool; 403, the refusal it gets for `customer.create` |
| LK46 | — | `GET /me/commands` for P; for A; for S | P's list has `party-registry.list`, `party-registry.search`, `party-registry.fetch` and `party-registry.check-vat-number`. A's has only `party-registry.list` and `party-registry.check-vat-number`. S's has none of them |
| LK47 | Test routes that are `PeopleInWebApp` and `AgentReadable`; `PeopleInWebApp` and `AgentWritable`; with a `PermittedBy` command that does not exist | Generate the contracts | Each fails generation, naming the route |

### 5. Cache, budgets, limits, pauses and failures

These scenarios use stub registries that are not fixed: `t-ee` for EE search and fetch, and `t-vat` for EE checks.
Each has the limits 4 at a time, 1,000 a minute and 100,000 a day unless a scenario says otherwise.

| # | Given | When | Then |
|---|---|---|---|
| LK50 | `t-ee` throws unavailable (cause `TaskCanceledException`) | P: fetch 10000001; again | 503 `party-registry.unavailable` both times, and `t-ee` is asked both times, because failures are not kept. One warning each, naming `t-ee`, `fetch` and `TaskCanceledException`, with no number |
| LK51 | `t-ee` throws refused (cause "HTTP 403") | P: fetch 10000001 | 502 `party-registry.refused`; logged as an error |
| LK52 | `t-ee` throws busy (20 seconds) at 10:15:00, and busy with no time at 10:16:00 | P: fetch 10000001 at 10:15:00 and at 10:16:00 | 429 `party-registry.busy` (argument `seconds` 20), header `Retry-After: 20`; then 429 with `seconds` 300, because a busy answer without a time pauses the register for 5 minutes |
| LK53 | `t-ee` throws `InvalidOperationException("lookup of 10000001 failed")` | P: fetch 10000001 | 503 `party-registry.unavailable`. The log names `InvalidOperationException` and holds no message |
| LK54 | — | P: fetch 10000001 at 10:15:00 and at 11:14:59 | `t-ee` is asked once. Both answers are equal, with `retrievedAt` 10:15:00Z |
| LK55 | LK54 | P: fetch 10000001 at 11:15:00 | `t-ee` is asked again; `retrievedAt` 11:15:00Z |
| LK56 | `t-ee` has no 10000009 | P: fetch it at 10:15, 10:19 and 10:21 | `t-ee` is asked at 10:15 and 10:21, because not found is kept 5 minutes |
| LK57 | P fetched 10000001 at 10:15 | At 10:16, a person of another company in T1, Q, and P each fetch it | `t-ee` is asked for the other company and for Q; P's answer comes from the cache |
| LK58 | — | P: search "näidis" twice | `t-ee` is asked twice |
| LK59 | — | P: check EE100000001 twice within an hour, then EE100000003 twice | `t-vat` is asked once for each number |
| LK60 | 30 register calls from Demo OÜ between 10:15:00 and 10:15:30 | At 10:15:40: P fetches another number; P fetches a kept number; Q fetches | 429 `party-registry.busy`, `seconds` 20; 200 from the cache; Q's call passes |
| LK61 | `t-a` and `t-b` both fetch for EE; Demo OÜ has 29 register calls in the window; `t-a` is unavailable | P: fetch 10000001 | `t-a` is asked (the 30th call) and `t-b` is not. 429 `party-registry.busy`, with the seconds until a call leaves the window |
| LK62 | — | A checks 10 different VAT numbers between 10:15:00 and 10:15:20, then an 11th at 10:15:30; P checks one at 10:15:30 | A's 11th: 429 `party-registry.busy`, `seconds` 30. P's: 200 |
| LK63 | `t-ee` limited to 1 at a time and `t-vat` to 2, each holding calls until released | 3 fetches at once; 3 checks at once | At most 1 call is inside `t-ee` at a time, and at most 2 inside `t-vat`. The others run as slots free |
| LK64 | `t-ee` (1 at a time) holds a call and 20 wait | A 22nd call; a waiting call held past 10 seconds | Both 429 `party-registry.busy`, `seconds` 5 |
| LK65 | `t-ee` limited to 30 a minute; 30 calls from several companies between 10:15:00 and 10:15:50 | A fetch at 10:15:55 | 429 `party-registry.busy`, `seconds` 5. With another EE register installed, that one answers instead |
| LK66 | `t-ee` limited to 3,000 a day; 3,000 calls on 22 Dec (UTC) | A fetch at 18:00:00Z; a fetch at 00:00:00Z on 23 Dec | 429 `party-registry.busy`, `seconds` 21600; the second is asked |
| LK67 | At 10:15:00 `t-ee` answers busy with retry 120 seconds | P fetches at 10:15:30; P and Q fetch at the same moment at 10:17:00 | 10:15:30: 429 `party-registry.busy`, `seconds` 90, and `t-ee` is not asked. 10:17:00: one of the two is asked and succeeds; the other gets 429 `seconds` 5. After that, `t-ee` is asked as usual |
| LK68 | At 10:15:00 `t-ee` refuses | P fetches at 10:16:00; at 10:20:00 | 10:16:00: 502 `party-registry.refused`, and `t-ee` is not asked. 10:20:00: asked again |
| LK69 | `t-ee` is unavailable at 10:15:00, 10:15:10 and 10:15:20 | P fetches at 10:16:00; at 10:20:20, when `t-ee` is still unavailable; at 10:21:00 | 10:16:00: 503, `t-ee` not asked. 10:20:20: the trial call is asked and fails, and a new pause runs until 10:25:20. 10:21:00: 503, not asked |
| LK70 | `t-ee` answers unavailable, found, unavailable, unavailable | Four fetches | No pause: the found answer reset the count |
| LK71 | Logs, spans and metrics captured during LK20–LK70, and during A's MCP calls in LK41 and LK110 | Search them | None contains a search text, a registration or VAT number, entry text, a request URI or an exception message. Each register tried has one span (`party-registry fetch`, `… search` or `… check-vat-number`) with `party_registry.code` and `party_registry.outcome` |

### 6. The Estonian register (recorded answers)

These scenarios call the client itself (`FetchAsync`, `SearchAsync`), each case on a fresh client, unless they say
"through the routes". An outcome is the client's answer or one of decision 2's exceptions; "(error)" means the client
marks the failure as an error (decision 15). The routes' handling of the exceptions is LK50–LK53 and LK67–LK70.

`U` = `https://registry.example.test/est/api/autocomplete`, a test URL. R1 is a recorded made-up answer:
`{"status":"OK","data":[{"company_id":9000000001,"reg_code":10000001,"name":"Acme OÜ","historical_names":["Acme Grupp
OÜ"],"status":"R","legal_address":"Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1","zip_code":"10111","url":
"https://registry.example.test/est/company/10000001","legal_form":"5"},{"company_id":9000000011,"reg_code":10000011,
"name":"Acme Teine OÜ","historical_names":[],"status":"R","legal_address":"","zip_code":"","url":"","legal_form":"5"}]}`.

| # | Given | When | Then |
|---|---|---|---|
| LK80 | The real client at `U`; the stub answers R1 | Fetch 10000001 | One `GET U?q=10000001` with `Accept: application/json` and `User-Agent: NewDayERP/{version} (+https://github.com/integrated-ee/newday-erp)`. The entry is E1 with `link` `https://registry.example.test/est/company/10000001`. 10000011 is not returned |
| LK81 | R1 | Search "acme" | `GET U?q=acme`. Both entries, in the register's order. The second has `address`, `city`, `region`, `postalCode`, `fullAddress` and `link` null |
| LK82 | R1 | Search "Smith & Sons #1 + Co" | The request URI is exactly `U?q=Smith%20%26%20Sons%20%231%20%2B%20Co` |
| LK83 | Entries with `reg_code` "10000001" (a string), 1000001 (seven digits), and one without `name`; an entry with `legal_form` 5 and `zip_code` 10111 as JSON numbers | Search | The first entry is read and the next two are skipped. The log says "2 entries skipped", without content. The numbers are read as "5" and "10111" |
| LK84 | `status` R, L, N, K, X | Read | `active`, `in-liquidation`, `in-bankruptcy`, `removed`, `unknown` |
| LK85 | `legal_form` "3" with `historical_names` ["Mari Varasem FIE"]; "5"; "1"; 7 (a number); "10"; "99"; missing; "" | Read | `naturalPerson` true and `formerNames` []; false; false; false; null; null; null; null |
| LK86 | `legal_address` set to each of: "Harju maakond, Tallinn, Kesklinna linnaosa, Tartu mnt 1"; "Harju maakond, Näidise vald, Näidise küla, Põllu talu"; "Tartu maakond, Tartu linn, Tartu linn, Näite tn 3"; "Harju maakond, Tallinn, Näite tee 6"; "Harju maakond, Tallinn, Kesklinna linnaosa"; "Harju maakond, Tallinn"; "Tallinn, Tartu mnt 1"; " , Harju maakond ,, "; "" | Split | (address, city, region), in order: (Tartu mnt 1, Tallinn, Harju maakond); (Põllu talu, "Näidise küla, Näidise vald", Harju maakond); (Näite tn 3, Tartu linn, Tartu maakond); (Näite tee 6, Tallinn, Harju maakond); (null, Tallinn, Harju maakond); (null, Tallinn, Harju maakond); (Tartu mnt 1, Tallinn, null); (null, null, Harju maakond); (null, null, null) |
| LK87 | `zip_code` "10111", "1011", "", missing | Read | 10111, null, null, null |
| LK88 | `url` on another host; `http://` on the host; relative | Read | `link` null each time |
| LK89 | A name with a line feed and U+0000; a name of 501 characters | Read | The control characters are removed; the long entry is skipped |
| LK90 | The stub answers in turn: HTTP 403; 401; 429 with `Retry-After: 120`; 429 without it; 500; a timeout; 404; 410; 301 to another URL; and with HTTP 200: `{"status":"ERROR"}`; `{"status":"OK","data":{}}`; text that is not JSON | Fetch each time | refused; refused; busy (120 seconds); busy (no time); unavailable; unavailable; unavailable (error), twice; unavailable (error), with the redirect not followed; then unavailable (error), three times |
| LK91 | 300 KiB of JSON sent chunked without `Content-Length`; 300 KiB with a false `Content-Length` of 1 KiB | Fetch | Unavailable (error), both times. The client reads no more than 256 KiB and one byte |
| LK92 | R1 with markers | For every member of R1's entries (`company_id`, `reg_code`, `name`, `historical_names`, `status`, `legal_address`, `zip_code`, `legal_form`, `url`) in turn, put a unique marker string into it, then P fetches and searches through the routes | Each marker appears only in `[UntrustedText]` members of P's answers, or nowhere. Never in `registrationNumber`, `status`, `naturalPerson` or `countryCode`, and never in a log record, span, metric or error. The same answers written for a redacted reader (as an agent would get them) hold no marker |
| LK93 | Testing, the Estonian URL on a loopback test server answering R1; the server's tracing and logging as ServiceDefaults sets them up, with in-memory exporters | Through the routes, P: fetch 10000001; search "Smith & Sons" | No HTTP client span and no log record for the register request. No exported span, log record or metric contains the search text, the code or the request's query. The loopback server sees no `traceparent` header |
| LK94 | `NEWDAY_LIVE_REGISTRY_TESTS` unset, then `1` | Run the Localization.EE tests | No request leaves the machine either time: no Localization.EE test calls the real register |
| LK95 | Testing, the Estonian URL on a loopback test server whose first answer is R1 with a `Set-Cookie` header, and whose second answer is a 302 to another path of the same server | Through the routes, P fetches 10000001, then 10000002 | The second request carries no `Cookie` header. The 302 is not followed (the other path is never asked), and P gets 503 `party-registry.unavailable`. No request carries a `traceparent` header |

### 7. VIES (recorded answers)

These scenarios call the client itself (`CheckVatNumberAsync`), as in section 6.

`W` = `https://vies.example.test/rest-api/`, a test URL.

| # | Given | When | Then |
|---|---|---|---|
| LK100 | The stub answers `{"countryCode":"EE","vatNumber":"100000001","requestDate":"…","valid":true,"requestIdentifier":"","name":"Acme OÜ","address":"Tartu mnt 1\n10111 Tallinn"}` | Check EE100000001 | One `POST W/check-vat-number` with body exactly `{"countryCode":"EE","vatNumber":"100000001"}` and the User-Agent. The check is `{EE100000001, valid true, Acme OÜ, "Tartu mnt 1, 10111 Tallinn"}` |
| LK101 | `valid` false; name and address `---` | Check EE100000003 | `valid` false; name and address null |
| LK102 | The stub answers as LK101 | Check EL123456789 | The request body is `{"countryCode":"EL","vatNumber":"123456789"}` |
| LK103 | HTTP 200, `actionSucceed` false, with in turn: `INVALID_INPUT`; `SERVICE_UNAVAILABLE`; `MS_UNAVAILABLE`; `TIMEOUT`; `VAT_BLOCKED`; `IP_BLOCKED`; `GLOBAL_MAX_CONCURRENT_REQ`; `MS_MAX_CONCURRENT_REQ`; `SOMETHING_NEW` | Check each time | invalid number; unavailable, four times; refused; busy (30 seconds), twice; unavailable |
| LK104 | HTTP 400 `{"actionSucceed":false,"errorWrappers":[{"error":"VOW-ERR-11"}]}`; 403; 429; 503; a timeout; 302 | Check each time | unavailable (error); refused; busy (no time); unavailable; unavailable; unavailable (error), with the redirect not followed |
| LK105 | `PartyRegistry:Vies:Url` = `https://vies.example.test/rest-api` (no trailing slash) | Check EE100000001 | The request goes to `https://vies.example.test/rest-api/check-vat-number` |
| LK106 | An answer of 100 KiB | Check | Unavailable (error). The client reads no more than 64 KiB and one byte |
| LK107 | Recorded VIES answers with markers | For every member (`countryCode`, `vatNumber`, `requestDate`, `valid`, `requestIdentifier`, `name`, `address` and the `trader…` members) in turn, put a unique marker into it, then P and A check through the route | Each marker appears only in the check's `name` or `address`, or nowhere. The check's `vatNumber` is the route's input |
| LK108 | Testing, the VIES URL on a loopback test server answering as LK100, with the real telemetry pipeline as LK93 | A: MCP `check_vat_number` EE100000001 | No HTTP client span or log record for the register request. No exported record contains the VAT number. No `traceparent` header is sent |

### 8. Agents, people and personal data

| # | Given | When | Then |
|---|---|---|---|
| LK110 | Development | A: MCP `check_vat_number` `{vatNumber: "EE100000001"}` | `registry`, `checkedAt`, `check.vatNumber` EE100000001 and `check.valid` true. `name` and `address` are hidden and named in the structured content |
| LK111 | — | MCP `tools/list` for A | `check_vat_number` has `readOnlyHint` true and `openWorldHint` true. `list_party_registries` has `openWorldHint` false. Every other tool is unchanged |
| LK112 | — | P over REST: fetch 10000001 | Every member, as LK20 |
| LK113 | The redaction sentinel world gains a fixed register whose entries' and checks' text members are sentinels | The AR100 sweep calls the list and the check as a redacted reader and as P, and search and fetch as P | No sentinel reaches the redacted reader; search and fetch refuse it with 403. P's REST answers contain each sentinel. AR2a passes for the new answer types |
| LK114 | — | P: fetch 10000004, then `customer.create` with E4's name, registration number, address, postal code, city and country, `naturalPerson` true, posting group DOMESTIC and `vatTreatment` `domestic` | The customer is created as any other: its personal data sealed as today, `naturalPerson` true, and its numbers outside the duplicate index. The command carries nothing from the lookup but the values |

### 9. The web

Times are shown in Europe/Tallinn, so 12:15 is 10:15 UTC. If the party commands have `region` (#503) when increment F1
is built, `registryLookup` maps it too. The dialogs of LK122, LK125 and LK130 then gain a Region row ("Harju maakond"
or "Tartu maakond"), ticked by the same rules.

| # | Given | When | Then |
|---|---|---|---|
| LK120 | — | Generate the UI metadata | `customer.create`, `customer.update`, `vendor.create` and `vendor.update` have `registryLookup` `{name: "name", registrationNumber: "registrationNumber", vatNumber: "vatNumber", address: "address", postalCode: "postalCode", city: "city", countryCode: "countryCode", naturalPerson: "naturalPerson"}`. No other command has it. A test command whose attribute names `nosuch` fails generation, naming the command and `nosuch` |
| LK121 | Development | P opens Change customer on C | One `GET /party-registry`. Find in register shows next to Registration number, and Check next to VAT number. No search, fetch or check is sent |
| LK122 | LK121 | P presses Find in register | `POST /party-registry/fetch` `{registrationNumber: "10000001"}`, with no country because C has none. The dialog header is "Acme OÜ · 10000001 · Active". Rows: Address "Tartu mnt 1, Tallinn" → "Tartu mnt 1" (not ticked); Postal code — → 10111 (ticked); City — → Tallinn (ticked); Country — → EE (ticked). "2 fields are the same" (Name, Registration number). No `naturalPerson` row. The footer has the attribution, "Retrieved 22.12.2026 12:15" and "Test data, not a real register" |
| LK123 | LK122 | P ticks Address and presses Take selected; or presses Cancel | Take selected: the form has Address "Tartu mnt 1", Postal code 10111, City "Tallinn" and Country EE, and nothing is saved (only the form's own simulate runs). Cancel: the form is as before |
| LK124 | LK123 after Take selected | P presses Save | `customer.update` exactly as the form sends it today, with no provenance added. C's next version has the values |
| LK125 | New customer | P types registration number "1000 0003" and leaves the field | A fetch of 10000003. The note says "The register has different or more details. Compare". Compare opens the dialog of E3, with every differing row ticked and the warning "According to the register, this company is in liquidation." |
| LK126 | New customer | (a) P types 10000009 and leaves the field; (b) types "1234"; (c) fills Name "Kontoritarbed OÜ", Address "Pärnu mnt 10", Postal code 10148, City "Tallinn" and Country EE, then types 10000002 and leaves; (d) enters and leaves the field again without changing it | (a) "Not found in the register."; (b) no request and no note; (c) "Matches the register."; (d) no request |
| LK127 | New customer with Country FI | P sets Country to EE | With FI there is no Find in register and no note; after P sets EE, the button appears |
| LK128 | The dialogs of E5, E6, and a test register's entry with status `unknown` | Open them | The warnings say "… has been deleted from the register.", "… is in bankruptcy." and "… its status is unknown." The rows are still offered |
| LK129 | New customer, Name "Acme", registration number 10000009 | P presses Find in register | A fetch; then the search dialog opens with "Not found in the register." and "Acme" in its box. Nothing more is sent until P presses Search |
| LK130 | New customer, Name "näidis", no registration number | P presses Find in register, then Search | The dialog opens with "näidis" in its box and sends nothing. On Search, `POST /party-registry/search` lists Mari Näidis FIE (sole trader, Active), Näidis Ehitus OÜ (In liquidation), Näidis Kaubandus AS (Deleted from the register) and Näidis Pankrot OÜ (In bankruptcy), each with its address line. Picking Näidis Ehitus OÜ shows these rows, all ticked: Name "näidis" → Näidis Ehitus OÜ, Registration number, Address Näite tn 3, Postal code 50101, City Tartu linn, Country EE. The liquidation warning shows |
| LK131 | The dialog's search box | P searches "ab"; then the register is unavailable | The `party-registry.invalid-text` message under the box; then the `party-registry.unavailable` message with its next step |
| LK132 | LK130 | P picks Mari Näidis FIE, takes everything, chooses posting group DOMESTIC and VAT treatment domestic, and presses Create customer | The dialog shows a Natural person row (— → Yes, ticked) and the sole-trader note. `customer.create` is sent with `naturalPerson` true |
| LK133 | New customer, Name "Acme" | P types VAT number "EE100000001" and leaves the field | A check. The note says "Valid: VIES VAT number check, 22.12.2026 12:15", with Compare. Compare shows one row, Name "Acme" → Acme OÜ (ticked), and the address as text |
| LK134 | New customer | VAT number EE100000003; VAT number GR123456789; Check while VIES is unavailable | "Not valid: VIES VAT number check"; no request and no note; the `party-registry.unavailable` message |
| LK135 | The person's language is Estonian | LK121–LK134 | Every text is in Estonian, as in decisions 25 and 26. Registry titles and attribution come in Estonian from `GET /party-registry` |
| LK136 | A test register's entry named `<b>X</b>` with link `javascript:alert(1)` | Fetch it; open its dialog | The answer's `link` is null, because the route drops it (decision 9). The name shows as the literal text. The web never renders a link that is not `https` either |
| LK137 | `GET /party-registry` answers [] | Open New customer | No Find in register, no Check, no notes |
| LK138 | Demo OÜ is bound to `finance.party-registry-none` | P opens New customer and types a registration number | No buttons, no notes, and no request beyond the list |
| LK139 | The fixed registers | The dialogs and notes | "Test data, not a real register" on every answer with `fixed` true |

## Invariants (property-tested)

1. **A lookup writes nothing.** Random sequences of the four routes over the fixed registers execute no command and
   change no table, stream, event log position or audit record. The sequences vary texts, numbers, VAT numbers,
   companies, tenants and readers. Tested on PostgreSQL with Testcontainers.
2. **Hooks never reach a register.** No handler, validator, defaulter, contributor or provider type references
   `IPartyRegistry`, and no type in `NewDay.Kernel*` does. Only the routes, the registries and `NewDay.Server` do
   (architecture test). The existing country-term test covers the new Finance code.
3. **The rules pass their own checks.** For random installed lists, abilities and keys, the built-in rule's answer is
   exactly the installed codes with the ability and key, in installed order. The `finance.party-registry-none` answer
   is empty. Both pass the check.
4. **The fixed registers are pure.** The same request gives the same answer. Search answers are sorted by name, hold
   at most 10 entries, and each entry matches the text.
5. **The cache never changes an answer.** This holds over random fetches, checks, clock moves and failures:
   - every answer equals what the registry gave at its `retrievedAt` or `checkedAt`;
   - none is older than its time to live;
   - none crosses companies;
   - no failure is served from the cache.
6. **Redacted readers never see register text** (random sentinel entries; AR100 extended), while P's REST answers show
   all of it. For random agent and service tokens, and person tokens of clients other than the web app, search and
   fetch always refuse, and their operations are never listed in `GET /me/commands` or `tools/list`.
7. **The address split loses only districts.** For random part lists (with and without a county, districts, blanks
   and neighbouring duplicates), every non-blank part ends up in exactly one place: `region`, one of the city's parts,
   or `address`, as decision 18 gives. The exceptions are parts ending in " linnaosa", which are dropped, and a middle
   part equal to its neighbour, which appears once.
8. **No input reaches telemetry.** For random texts and numbers, no captured log record, span or metric contains them,
   any entry text, a request URI or an exception message. This runs at the route level in increment C2, and through
   the real telemetry pipeline against a loopback server in increments D and E.
9. **Register text reaches only untrusted members.** Over the recorded RIK and VIES answers, a marker placed in any
   member of the register's format appears only in `[UntrustedText]` members of the route's answer, or nowhere. It
   never appears in a member an agent can see, nor in telemetry.
10. **Budgets and limits hold.** Over random call sequences, clock moves and answers:
    - no register has more calls in flight than its `AtOnce` limit;
    - no register gets more than its per-minute limit in any 60 seconds, or its per-day limit in a UTC day;
    - no company makes more than 30 register calls in any 60 seconds, and its agents no more than 10;
    - a paused register is never asked before its pause ends, and after it only one trial call runs until that call
      answers.

## Public signatures

```csharp
namespace NewDay.Kernel;   // Kernel.Abstractions

/// The command's form can be filled from a company register (spec company-lookup decision 24): which command members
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

/// Who may call a declared route (decision 6); the identity policy checks it after the permission.
public enum EndpointCallers
{
    Any,              // as today
    PeopleAndAgents,  // service clients: auth.person-or-agent-required, rule no-service-clients
    PeopleInWebApp,   // agents and service clients: auth.web-app-required, rule person-required;
                      // a person's token of another client than DevTenant.WebClientId: rule web-app-required
}

// EndpointContract gains three init members:
//   /// The route reaches outside systems: its MCP tool says openWorldHint true (decision 5). False by default.
//   public bool OpenWorldHint { get; init; }
//
//   /// Who may call the route. PeopleInWebApp cannot be AgentReadable or AgentWritable (generation fails).
//   public EndpointCallers Callers { get; init; } = EndpointCallers.Any;
//
//   /// The operation is permitted when the caller may run at least one of these commands in the company; when none,
//   /// the refusal is the first command's. Null: the operation is decided by its own scope, as today.
//   public IReadOnlyList<string>? PermittedBy { get; init; }

// AccessErrorCodes gains auth.web-app-required and auth.person-or-agent-required (HTTP 403; texts below).
```

```csharp
namespace NewDay.Modules.Finance;

public enum PartyRegistryAbility { Search, Fetch, CheckVatNumber }
public enum PartyRegistryStatus { Active, InLiquidation, InBankruptcy, Removed, Unknown }

public static class PartyRegistryText { public const string Source = "a public register: as the register states it"; }

public sealed record PartyRegistryCallLimits(int AtOnce, int PerMinute, int PerDay);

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
    string? TermsUrl,
    PartyRegistryCallLimits Limits);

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
    string VatNumber,   // in a route's answer, always the route's own compacted input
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

// Messages name no party: built from an HTTP status, an exception type or the register's own error code. No inner
// exception, so nothing of the HTTP stack (messages, URIs) travels with them (decision 15).
public sealed class PartyRegistryUnavailableException(string cause, bool error = false) : Exception(cause)
{
    public bool Error { get; } = error;   // logged as an error: our request, the address or the answer is wrong
}
public sealed class PartyRegistryRefusedException(string cause) : Exception(cause);
public sealed class PartyRegistryBusyException(TimeSpan? retryAfter) : Exception
{
    public TimeSpan? RetryAfter { get; } = retryAfter;   // null: the register gave no time (a 5-minute pause)
}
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

/// Answers no registers: binding it turns lookups off for a company (decision 3).
public sealed class PartyRegistryNoneProvider : IChainedProvider<PartyRegistryChoiceRequest, PartyRegistryChoice>
{
    public const string Name = "finance.party-registry-none";
    public static RuleProviderDefinition Definition { get; }
}

// Routes (decision 5); every answer through ContractEndpoints.ReadJson.
public static class PartyRegistryRoutes
{
    // Every route: PermittedBy [customer.create, customer.update, vendor.create, vendor.update].
    public const string ListOperation = "party-registry.list";                         // PeopleAndAgents
    public const string SearchOperation = "party-registry.search";                     // PeopleInWebApp, OpenWorldHint
    public const string FetchOperation = "party-registry.fetch";                       // PeopleInWebApp, OpenWorldHint
    public const string CheckVatNumberOperation = "party-registry.check-vat-number";   // PeopleAndAgents, OpenWorldHint
    public static EndpointContract List { get; }      // GET  /party-registry                   list_party_registries
    public static EndpointContract Search { get; }    // POST /party-registry/search            (no MCP tool)
    public static EndpointContract Fetch { get; }     // POST /party-registry/fetch             (no MCP tool)
    public static EndpointContract CheckVat { get; }  // POST /party-registry/check-vat-number  check_vat_number
}

public sealed record PartyRegistrySearchInput(string Text, string? CountryCode = null);
public sealed record PartyRegistryFetchInput(string RegistrationNumber, string? CountryCode = null);
public sealed record VatNumberCheckInput(string VatNumber);

/// A registry as this caller may use it for the company, under the company's rule (decision 9).
[AgentVisible("a register module's own description, built into its code, filtered by permission and rule")]
public sealed record PartyRegistryView(
    string Code, IReadOnlyDictionary<string, string> Title, IReadOnlyList<PartyRegistryAbility> Abilities,
    IReadOnlyList<string> Countries, IReadOnlyList<string> VatPrefixes, string? RegistrationNumberPattern,
    string? VatNumberPattern, IReadOnlyDictionary<string, string> Attribution, string? TermsUrl, bool Fixed);

public sealed record PartyRegistryList(IReadOnlyList<PartyRegistryView> Registries);
public sealed record PartyRegistrySearchAnswer(PartyRegistryView Registry, DateTimeOffset RetrievedAt, IReadOnlyList<PartyRegistryEntry> Entries);
public sealed record PartyRegistryFetchAnswer(PartyRegistryView Registry, DateTimeOffset RetrievedAt, PartyRegistryEntry? Entry);
public sealed record VatNumberCheckAnswer(PartyRegistryView Registry, DateTimeOffset CheckedAt, VatNumberCheck Check);

public static class PartyRegistryLimits
{
    public const int MaxResults = 10, MinTextLettersOrDigits = 3, MaxTextLength = 100, MaxEntryTextLength = 500;
    public const int MaxKeptAnswers = 10_000, CompanyCallsPerMinute = 30, AgentCallsPerMinute = 10, CallsWaiting = 20;
    public const int UnavailableInARowToPause = 3;
    public static readonly TimeSpan FoundKeptFor = TimeSpan.FromMinutes(60), NotFoundKeptFor = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10), CallTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultPause = TimeSpan.FromMinutes(5), MaxRetryAfter = TimeSpan.FromHours(1);
}

public static class PartyRegistryErrors { /* the codes below, with [Text] and [NextStep] in en and et */ }
```

```csharp
// NewDay.Host.Identity: ContractSeams.CheckOperation and PermitsOperation apply the declared routes' PermittedBy and
// Callers by operation (one route per operation here). No scope, role, permission set or agent ceiling changes.

// NewDay.ServiceDefaults
public static class HttpTelemetry
{
    /// Requests with this option set to true are not traced by the HttpClient instrumentation (decision 11).
    public static readonly HttpRequestOptionsKey<bool> Untraced = new("NewDay.Untraced");
}

// NewDay.Localization.EE
public sealed class EstonianBusinessRegister(Func<HttpClient> client, Uri url, ILogger<EstonianBusinessRegister> logger) : IPartyRegistry
{
    public const string Code = "ee-business-register";
    public const string UrlKey = "PartyRegistry:EeBusinessRegister:Url";
    public const string PublicUrl = "https://ariregister.rik.ee/est/api/autocomplete";   // documentation only
    public const int MaxAnswerBytes = 256 * 1024;
    public static PartyRegistryInfo Definition { get; }                                  // limits 1, 30, 3,000
    public static IReadOnlyList<PartyRegistryEntry> LocalEntries { get; }                // E1–E6
}
public static class EstonianRegisterAddress
{
    public static (string? Address, string? City, string? Region) Split(string? line);   // decision 18; pure
}

// NewDay.Localization.EU
public sealed class ViesVatCheck(Func<HttpClient> client, Uri url) : IPartyRegistry
{
    public const string Code = "vies";
    public const string UrlKey = "PartyRegistry:Vies:Url";
    public const string PublicUrl = "https://ec.europa.eu/taxation_customs/vies/rest-api/";   // documentation only
    public const int MaxAnswerBytes = 64 * 1024;
    public static PartyRegistryInfo Definition { get; }                                      // limits 2, 60, 10,000
    public static IReadOnlyList<VatNumberCheck> LocalChecks { get; }
}

// NewDay.Server
public static partial class Distribution
{
    public const string UseFixedRegistriesKey = "PartyRegistry:UseFixed";
    public const string RegistryContactKey = "PartyRegistry:Contact";
    public const string LiveRegistryTestsVariable = "NEWDAY_LIVE_REGISTRY_TESTS";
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

Two new access codes in `AccessErrorCodes` (Kernel.Abstractions), generic like the other `auth.*` codes: they name
no register, because `EndpointCallers` is not about registers.

| Code | HTTP | Rule | When | en | et | Next step (en / et) |
|---|---|---|---|---|---|---|
| `auth.web-app-required` | 403 | `person-required`, `web-app-required` | An agent, a service client, or a person's token of another client calls a `PeopleInWebApp` route (search, fetch) | Only a person signed in to the New Day web app can do this. | Seda saab teha ainult New Day veebirakendusse sisse loginud inimene. | Open the New Day web app and do it there. / Ava New Day veebirakendus ja tee seda seal. |
| `auth.person-or-agent-required` | 403 | `no-service-clients` | A service client calls a `PeopleAndAgents` route (the list, the check) | A service client cannot do this; only people and the agents acting for them can. | Teenuseklient ei saa seda teha; seda saavad teha ainult inimesed ja nende nimel tegutsevad agendid. | — |

The descriptions of search and fetch say why they are for people in the web app: the registers' terms do not allow
automated use.

- **Arguments** are a country code, a VAT prefix or a number of seconds, never personal data.
- **No `party-registry.*` error suggests a command.** A lookup is not a step of a command. The next step is the
  person's own (fill in the form's fields, or try again), and the next-step text says it.
- **The rule errors** (`kernel.rule-*`, 400) are the kernel's, and they suggest `rule-binding.set`.
- Each route also lists the usual 400 (no company), 401 and 403 refusals.

## Existing data and tests

- **Database.** Nothing: no table, no migration, no stored state.
- **Contracts that change on purpose:**
  - the OpenAPI document: four routes;
  - the MCP tool list: two read tools, and `openWorldHint` true on `check_vat_number` only. The mcp-parity tests that
    pin it change too;
  - the access error codes: `auth.web-app-required` and `auth.person-or-agent-required`;
  - the UI metadata: `registryLookup` on four commands;
  - the decision rules reference: `finance.party-registry-choice` and the provider `finance.party-registry-none`;
  - `GET /me/commands`: the four operations, for callers they permit;
  - the System page's extension points: `finance.party-registry` with its two provisions, and the rule's own point;
  - the slot count and decision rule list in `docs/system/architecture.md`: one more of each.
- **Must not change:**
  - every customer, vendor, registration-normalisation, party-snapshot, VAT-treatment and policy scenario;
  - a form when the server lists no registers;
  - the e-invoicing and exchange-rate composition;
  - every other MCP tool's annotations;
  - the scope catalog, the seeded roles and permission sets, and agent ceilings;
  - the access decision of every route without `PermittedBy` or `Callers`;
  - the tracing of every other HttpClient.
- **Documentation**, each page in the increment that changes it:
  - `docs/system/components/Modules.Finance.md`, `Host.md`, `Contracts.md`, `Kernel.Abstractions.md`,
    `ServiceDefaults.md` (if it has a page), `Localization.EE.md`, `Localization.EU.md`, `Server.md` and `Web.md`;
  - `docs/system/architecture.md`;
  - the generated reference.

## Increments

Each increment is one PR of one to three hours, with its tests written first from this spec.

| # | What | Scenarios and invariants | Hours | After |
|---|---|---|---|---|
| A | **Seam** (Finance): `IPartyRegistry`, the records and exceptions, `FixedPartyRegistry`, the decision rule (built-in, check, `DecisionRule`) and `finance.party-registry-none`, the extension point and its two provisions, `PartyRegistryErrors`. Also the localizations' `Definition`, `LocalEntries` and `LocalChecks` (data only) | LK10; LK18 and LK20–LK36 at the rule and registry level; invariants 3, 4 | 2–3 | — |
| B1 | **Routes** (Finance server edge) over injected registries: the four routes, input checks, the rule session, the list's resolution, order and fallback, the answer checks and link check | LK11–LK19, LK20–LK39; invariant 1 | 3 | A |
| B2 | **Access and composition** (Kernel.Abstractions, Host, Contracts, Server): `EndpointContract.Callers`, `PermittedBy` and `OpenWorldHint`, the identity policy's decision for them and the two `auth.*` codes, the two MCP tools, `Distribution.PartyRegistries` with fixed registers or none, redaction (AR2a, AR100) | LK1, LK3, LK5, LK8, LK40–LK47, LK110–LK113; invariants 2, 6 | 3 | B1 |
| C1 | **Cache and budgets**: the in-memory cache per company, the company and agent budgets, budgets in the fallback | LK54–LK62; invariants 5, 10 (budgets) | 2 | B2 |
| C2 | **Register limits, pauses and telemetry**: per-register limits, waiting, pauses, failure mapping and unexpected exceptions, spans and log hygiene, `HttpTelemetry.Untraced` and its tracing filter, and the shared setup of the register clients' named `HttpClient`s (no redirects, no cookies, no logging handlers, no trace headers, User-Agent and contact) | LK50–LK53, LK63–LK71; invariants 8 (route level), 10 | 3 | C1 |
| D | **Estonian register** (Localization.EE): the free-search client on C2's named client, escaping, answer reading, address split, bounded read, the URL and contact settings and their checks, the marker test, telemetry through the real pipeline | LK2, LK4, LK7, LK9, LK80–LK95; invariants 7, 8 (loopback), 9 | 3 | C2 |
| E | **VIES** (Localization.EU): the client on C2's named client, error mapping, bounded read, the URL setting, the marker test, telemetry through the real pipeline | LK2, LK6, LK100–LK108; invariants 8 (loopback), 9 | 2 | C2 |
| F1 | **Web, part 1**: `RegistryLookupAttribute` and its generator, the web type, the list on form open, button visibility | LK120, LK121, LK127, LK137, LK138 | 2 | B2 |
| F2 | **Web, part 2**: fetch, the comparison dialog, Take and Cancel, the registration number note, status warnings, safe rendering, the test-data badge | LK122, LK123, LK125, LK126, LK128, LK136, LK139 | 3 | F1 |
| G | **Web, part 3**: the search dialog (prefilled, sent on Search), the sole-trader row, Check and the VAT note, save as today, Estonian texts | LK114, LK124, LK129–LK135 | 3 | F2 |

## Not in this change

- **Agents fetching by a code they already have**, from a register whose terms allow automated use. For the Estonian
  register that needs RIK's written authorisation (the question). Agents never search.
- **VAT numbers from the register's free daily open-data file.** This is information only, and would need its own
  spec.
- **EMTA open data** (taxes paid, turnover, employees, tax debtors). It moves to a follow-up issue and stays in
  release 1.
- **Paid register services** (the contract XML and REST services, X-tee), excluded by Villem's decision of 5 Nov.
- **Proof of VIES checks** for intra-EU supplies (requester data and consultation numbers kept with invoices), a check
  when an EU party is created or an invoice is posted, and periodic re-checks. These are the remaining part of #167,
  or later work.
- **Recording where a value came from** (a register source in provenance). A value taken from the register is the
  person's value.
- **CRM contacts** (`contact.create`, `contact.update`). The same attribute fits them later, but their person and
  company rules need their own scenarios.
- **Registers of other countries.** Each localization adds its own `IPartyRegistry` later.
- **A shared limiter** across server instances, a connector health page, and admin queue items for register failures.
- **Server settings for our live and demo servers** (`infra/`): the question.
- **New party fields** (`street2`, `region`). They come from #503; this change maps `region` once it exists.

## Questions for Villem

1. **Turn on the real lookups on our live server, and ask RIK in writing about automated use?**

   **The data flows.**
   - The real lookups send what people type to RIK: company names, sometimes a sole trader's name, and registry
     codes.
   - They send VAT numbers to the European Commission's VIES, which asks the member state's tax administration.
   - When an agent checks a VAT number, the number and the answer (valid or not) also pass through the AI provider
     the agent runs on. Names and addresses never do.

   **RIK's terms** forbid automated scripts, programs or tools. The exceptions include this search when used through
   the web functionality, and a written authorisation from RIK. So in this change only people in the New Day web app
   search and fetch. Agents, integrations and scripts cannot.

   **Recommendation:** yes, in four steps.
   - After increments D and E merge, set `PartyRegistry:EeBusinessRegister:Url`, `PartyRegistry:Vies:Url` and
     `PartyRegistry:Contact` on the live server. Keep the demo server on the test registers
     (`PartyRegistry:UseFixed`).
   - Add RIK, the European Commission (VIES) and the AI provider of our agents to our privacy notice and data
     processing terms as recipients.
   - At the same time, ask RIK in writing whether our server may use the free search for people typing in our forms,
     and for agents fetching by a code they already have.
   - Let agents fetch only after a written yes, in a later change.

   **Waiting for Villem** (left open by the decision lead, 22 Dec 2026; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)).
   All increments go ahead, D (the Estonian register) and E (VIES) included. No server is given the real URLs until
   Villem answers. The question also holds back the letter to RIK and the privacy notice, and so agents fetching from
   the register.

## Notes for the review

- **Design doc disagreements not changed here:**
  - The release 1 row "Business Register lookup" links its protocol to the contract open data API, while this spec
    uses the free search.
  - The EMTA row ("1, optional"), and the sentence that it "ships in release 1 only if the collections agent uses
    it", disagree with the 5 Nov decision "both in release 1". The follow-up issue settles it.
  - `estonian-compliance.md` lists bc4est's Business Register lookup test cases for porting. This spec writes its own
    on made-up data (LK80–LK95) and ports none.
- **Codes read from the register's answers, not from its description:**
  - Status `R` and `L` were seen. `N` (bankruptcy) and `K` (deleted) are inferred and were not seen.
  - `legal_form` `3` (sole trader) and `1`, `2`, `4`, `5`, `6`, `7` and `8` (legal persons) were seen in searches by
    legal form name. `10` was seen but not identified, so it reads as null.
  - Members are read as numbers or strings.
  - LK84 and LK85 pin the reading. If RIK changes a code, the entry reads as unknown (null), never as a sole trader by
    mistake. The person can still tick Natural person on the form.
- **Access.** The review asked that only callers with `customer.write` or `vendor.write` may look up. A scope pattern
  cannot say "either": `ScopeCatalog.ScopeFor` gives each operation exactly one scope. So decision 6 adds
  `EndpointContract.PermittedBy` (the four customer and vendor commands), and needs no change to scopes or roles.
- **Per process.** The budgets, limits, pauses and cache are per server process. With N instances, the limits allow N
  times the calls.
- **Search requests to RIK.** The person's typed text goes to RIK as the search's `q` parameter, which is how the free
  search works. Our own URLs, logs and traces never hold it (decisions 5, 11 and 15).
