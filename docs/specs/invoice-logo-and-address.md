# Buyer address in the right order, and the company logo, on sales documents (#503 parts 2 and 3)

## For Villem

**What you get**

- **A. The buyer's address prints in the right order.** The customer card gets two more address fields: *Address line 2*
  and *Region*. With the fields it already has (address, postal code, city, country) the invoice then prints
  `Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond`. Today the postal code, city and country you type on a
  customer are saved but never printed; only the *Address* field is.
- **B. Your logo prints at the top left of invoices and credit memos.** You upload a PNG or JPEG, up to 256 KB and at
  most 2,000 pixels wide and high. You can remove it, and every change stays in the history. An invoice keeps the logo
  it was issued with.

The two parts are independent and can ship in either order.

**What does not change**

- Invoices already posted print exactly as they do now, in both parts.
- Customers with the whole address in the one *Address* field keep working and print exactly as now. We do not try to
  split old text: a wrong guess on an invoice is worse than the old order.
- A company without a logo gets exactly the same document as today.

**What you should know**

1. **The customers you migrated need a one-off correction.** Their address stays in the wrong order until somebody
   puts the parts in their own fields **and shortens *Address* to the street**. That is an ordinary change of the
   customer, not part of this build.
2. **If *Address* already holds the city, postal code and region you filled in, it prints as you wrote it** and the city
   is not printed twice. The check looks for whole parts between commas. So old text without commas, or with only
   some of the parts in it, can still print the city twice on new invoices, until *Address* is shortened.
3. **Vendors do not get the two new fields.** We print no document with a vendor's address on it.
4. **You see the logo on invoices posted after you set it.** The logo page shows the picture itself; the preview of
   an older invoice stays without it, because that invoice was issued without it.
5. **Only a person can change the logo,** as with the company details that print on invoices. An agent that may change
   document templates (`documents.admin`) could still put a picture on an invoice through a template; that is so today.
6. **To go back to an earlier logo, upload that picture again.** There is no *Restore* button for it.
7. **If you use your own invoice template**, the logo appears only after `document.company.logo` is added to it. The
   address needs no change in a template.
8. **E-invoices get better addresses too:** the buyer's city and postal code go in their own fields. This solves the
   buyer's half of the first point of #339 for customers that have a city filled in.
9. **After you erase a private person, their details stay readable where an e-invoice was sent to them.** The buyer's name,
   numbers and address are stored unencrypted with the request, with the state of the sending and in the stored e-invoice
   file, and the export of the person's data does not list them. That is so today and is a known gap; the new fields make
   the address there more complete. Closing the gap is separate work (#897). A stored PDF keeps what it printed, too.

**Please decide** (the spec is written with the recommended answer):

| Question | Recommended |
| --- | --- |
| Should a foreign buyer's country be printed? | Yes, as the two-letter code at the end (`…, 00100 Helsinki, FI`), only when it is not your own country |
| May the print order be fixed in the core for now? The issue recommended that it come from the country's module | Yes. The order is the one the company's own address already has, and no country module would change it today. Each invoice keeps its printed line, so a country's own order can be added later without touching old invoices |
| May the logo belong to the company, not to a template? | Yes, as the issue asks. The design doc lists the logo as a part of a template; then nobody could have a logo without making a template first. Your approval also approves that change in the design doc (see *Design doc* under B) |

---

**Status.** Draft, 21 Dec 2026, revised after the spec review the same day, for `villem-approved`. **Issue.** #503
parts 2 and 3; part 1 (the line table's columns) is a separate change. Extends [parties](slice-4/parties.md) (decisions 2 and 6), [party-snapshot](party-snapshot.md),
[seller-master-data](slice-4/seller-master-data.md) (SM12), [documents-as-posted](documents-as-posted.md),
[documents](slice-2/documents.md) and [file-upload](file-upload.md).

Notation as in [slice-1](slice-1.md): **Given** state or events · **When** command or call · **Then** events, records
or a typed error (`code`, field). Company "Demo OÜ", country EE. Customer C "Acme OÜ". "One-text customer" means a
customer whose only address value is `address`. "The parts" are street (`address`), `street2`, `postalCode`, `city`,
`region`.

## Existing behaviour this builds on (read in the code, 21 Dec 2026)

- `CustomerState` holds `Address`, `PostalCode`, `City` and `CountryCode`; `PartySnapshot` copies all four at posting.
  `PostalAddress` of the company has `Street`, `Street2`, `PostalCode`, `City`, `Region`.
- `SalesDocumentModels.Party` copies only `snapshot.Address` into `DocumentParty`, so neither the PDF nor the e-invoice
  shows the postal code, city or country. `EInvoiceBuilder.Buyer` writes `Line1 = address`, no city or postal code,
  and derives the country from the VAT number's prefix, else the seller's country.
- `CompanySellers.AddressLine` has the seller's order in code: street, street 2, "postal code city", region.
- `EInvoiceRules.CheckParty` refuses a party whose address is null (rule BR-10 for the buyer). It does not look inside
  an address, so an address with only a country would pass.
- `CompanyDetailsHandlers.CompanyRefusal` refuses agents and plugins on the printed seller data (seller-master-data
  decision 12), also when they act for a person.
- The kernel's `record.restore-version` has no scope in `ScopeCatalog`, so no signed-in caller can run it.
- `DocumentIssued` is the issue snapshot of a posted sales document, written by a contributor in the posting's plan.
  Nothing about a logo exists in the code.
- `ContentStore` keeps bytes by tenant, company and SHA-256 and never deletes. Handlers have no access to it.
- The templates' content security policy already allows `img-src data:`.

---

# Increment A: the structured buyer address

## Decisions (A)

1. **Two new customer fields, `street2` and `region`,** with the company address's names, labels and trimming. The
   existing `address` stays the street line (parties decision 2). There is no nested address object: it would be a
   second way to say what the flat fields already say, and would break every caller of `customer.create`. There is no
   field for a parish: `city` holds `Näidise küla, Näidise vald` and `region` holds `Harju maakond`.
   `customer.create` leaves both out of its JSON while they are null, as every new command member does
   ([price-lists](price-lists.md), "Idempotency"), so a retry sent across the upgrade is not refused
   `kernel.command-id-reused` (*decided by the orchestrator, 22 Dec 2026*).
2. **Customers only.** No document of ours prints a vendor's address, and e-invoices go out for sales only. The shared
   `PartySnapshot` gains the members, so they are null on purchase and bank events. Vendors can get the fields later
   the same way.
3. **One fixed order, in one function, for buyer and seller:** the existing `CompanySellers.AddressLine` (street, street
   2, "postal code city", region; blank parts left out; joined by `", "`). The buyer's line is its answer, followed by
   the country code when the address is foreign. The seller's line does not change at all (SM12).
4. **No localization slot now.** The issue recommended one. No shipped module would fill it, since the order the issue
   asks for is the one we have, and a slot nobody fills is untested weight. Because the line is stored at posting
   (decision 5), a slot can be added later without changing an issued document. The core still names no country.
5. **The line is composed at posting and kept in the snapshot** (`PartySnapshot.PrintedAddress`). A later change of
   the customer or of the order never changes an issued document. Composing at render time was rejected for that
   reason.
6. **An address that is already complete prints as it was entered.** `address` is split at commas, and each piece is
   trimmed. It is *complete* when every non-blank one of `street2`, `postalCode`, `city` and `region` stands there as
   whole pieces, ignoring case (`OrdinalIgnoreCase`):
   - a value that itself has commas needs all its pieces there;
   - `postalCode` and `city` also count together: the pieces of "postalCode city" all stand there;
   - empty pieces, as in `Näite tee 1,, Tallinn`, are ignored on both sides (*decided by the orchestrator, 22 Dec 2026*).

   Then `PrintedAddress` is null, no country is added, and the document prints `Address`. This is a comparison, not
   parsing: nothing is taken out of the old text or changed. `street2` is part of the test, because otherwise it would
   be dropped from the invoice without a word. A **one-text customer** is complete by the same rule, as there is
   nothing to look for, so its posting writes the same snapshot values as today. Documents posted before this change
   have no `PrintedAddress` and print as before, even when their snapshot has a city. The seller's line does not use
   this test, so SM12 stays as it is.
7. **Foreign** means the customer has a `countryCode` and it differs from the company's country. The code is printed,
   not a country name: names per language would come from the operating system's data, which changes between versions.
8. **No parsing of old text.** The precedent is `SellerDetailsUpgrade`, which moved the company's old text into the
   street unparsed. Nothing is migrated; no event or record is rewritten.
9. **The templates do not change.** `document.customer.address` stays the one text they print, so company templates
   get the right order too. The parts are added beside it as `document.customer.address_parts`, which the e-invoice
   needs. The contract version stays `1.0.0`: members are only added. The parts are there as soon as the snapshot has
   any address value besides the street, and a country alone is such a value (*decided by the orchestrator, 22 Dec 2026*).
10. **E-invoices take the parts:** `Line1` = street and street 2, the non-blank ones joined by `", "`; `City`;
    `PostalCode`; country = the snapshot's country when it is two capital letters, else today's rule.
    - The country is written as its ISO 3166 code. Greece writes `EL` in its VAT numbers, and a customer's country may be
      stored so too (it can no longer be entered since #903, [parties](slice-4/parties.md) section 8), so `EL` becomes `GR` here as well, as today's rule does for the VAT number's prefix. No other code
      is translated (*decided by the orchestrator, 22 Dec 2026*).
    - `Line1` is null, never empty text, when both street lines are blank.
    - **The buyer's address is null when street, street 2, postal code and city are all blank.** A country or region
      alone is not an address, so `EInvoiceRules` still refuses with BR-10.
    - This also holds for documents posted before this change, because their snapshot already has these facts. An
      e-invoice already requested keeps its stored model.
    - An address that is complete by decision 6 is taken literally too (*decided by the orchestrator, 22 Dec 2026*):
      `Line1` is the whole old text, and the city and postal code also stand in their own fields (the customer of
      BA14g). Nothing is taken out of the text.
    - `region` is left out: the e-invoice model has no member for it. The rule for the electronic address does not
      change.
11. **Personal data.** Both fields are `[PersonalData("customer", …)]` in every command and state that has `city`, and
    are treated like `city` in the views. Inside the posted snapshot they are sealed with the whole snapshot,
    `PrintedAddress` included.
    - After an erasure the document prints `[erased]` once, not once per part.
    - `DocumentParty.AddressParts` is null when any text of the snapshot's address reads
      `ErasedPersonalData.Placeholder`; one such text is enough (*decided by the orchestrator, 22 Dec 2026*). So an
      e-invoice built after an erasure has `Line1` "[erased]", no city or postal code, and the country by today's rule:
      the same as today, never "[erased], [erased]".
    - The country is not personal data on the customer's record, so it stays there after an erasure. In the posted
      snapshot, which is sealed as a whole, it reads `[erased]` like every other text.
    - **Known gap, made a little larger (#897):** a sent e-invoice keeps the buyer in plain text
      (`[UnattributedPersonalData]`), so for a natural person an erasure does not reach it and the export of the person's
      data does not list it. The name, the numbers with the electronic address, the street and second line, the city, the
      postal code and the country stand in three places: the request event (`e-invoice.send-requested`), the outbound
      state row (the model last requested) and the stored file. Before this change the address there was the `address`
      text; now it also has the second line, the city and the postal code. A stored PDF is not reached either
      ([personal-data](slice-4/personal-data.md), *Not in this increment*). (*Corrected after the review of #895,
      decided by the orchestrator, 22 Dec 2026.*)
12. **Explain** cites the address the document prints: the fact `party.address` is `PrintedAddress ?? Address`.
13. **The web's view check passes over custom fields** (*decided by the orchestrator, 22 Dec 2026*). A view with
    sections that leaves out a required field is not valid, and the app then shows the generated form instead. The
    customer forms get sections here, and no shipped view can place a field that a company added itself, so one custom
    field that the company requires would take the address section away. *New sales invoice* already loses its sections,
    totals and *Save draft* that way.
    - Such a field no longer makes a view invalid. The form keeps its sections and shows the field at once, under *Other
      fields* / *Muud väljad* ([custom-fields](slice-4/custom-fields.md), *Open questions* 14).
    - An optional custom field is behind *More fields* / *Rohkem välju*, as on every form with sections (the same item).
      On the customer forms this is new: until now a field in the group `main` stood with the command's own fields.
    - A view that leaves out a required field of the command itself is still not valid.

## Scenarios (A)

C-full = `address` "Näite tee 1", `postalCode` "10111", `city` "Näidise küla, Näidise vald", `region` "Harju maakond",
`countryCode` "EE".

| # | Given | When | Then |
| --- | --- | --- | --- |
| BA1 | — | `customer.create` with C-full and `street2` "  Korpus B " | Record version 1 with `street2` "Korpus B" (trimmed) and `region` "Harju maakond"; simulate gives the same record and writes nothing |
| BA2 | — | `customer.create` with `street2` "" and `region` "   " | Both null |
| BA3 | BA1 | `customer.update` with only `region` "Tartu maakond"; then with `street2` null; then with neither | Only `region` changes; `street2` is cleared; both keep their value |
| BA4 | BA1, then `customer.update` clears both | `customer.restore-version` 1 | A new version with version 1's `street2` and `region` |
| BA5 | A customer record stored before this change | Read it; update its phone | `street2` and `region` read null; the other values are unchanged |
| BA5a | A `customer.create` that ran before this change | Send the same command again; then the same id with a `street2` or a `region` | Its canonical JSON is byte for byte the old one, so the first is a duplicate. The second is refused `kernel.command-id-reused` |
| BA6 | C-full | Post an invoice | `sales.invoice-posted.customer` has the parts and `printedAddress` "Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond"; simulate shows the same |
| BA7 | BA6 | Render SI-1 with each shipped invoice template | The buyer block prints that line once, after the template's address label |
| BA8 | C-full with `street2` "Korpus B" | Post | "Näite tee 1, Korpus B, 10111 Näidise küla, Näidise vald, Harju maakond" |
| BA9 | Only `city` "Tallinn" and `address` "Tartu mnt 1" | Post | "Tartu mnt 1, Tallinn" (no stray separators) |
| BA10 | Only `postalCode` "10111" and `city` "Tallinn", no `address` | Post, render | `address` null, `printedAddress` "10111 Tallinn", and the document prints it, not "—" |
| BA11 | `address` "Mannerheimintie 1", `postalCode` "00100", `city` "Helsinki", `countryCode` "FI" | Post | "Mannerheimintie 1, 00100 Helsinki, FI" |
| BA12 | One-text customer "Harju maakond, 10111, Näidise küla, Näite tee 1", without and with `countryCode` "FI" | Post, render | `printedAddress` null; the text prints exactly as entered, no country added |
| BA13 | Customer with a name only | Post, render | `printedAddress` null; the address prints "—" as today |
| BA14 | `address` "Tartu mnt 1, Tallinn", `city` "tallinn" | Post, render | Complete: `printedAddress` null; prints "Tartu mnt 1, Tallinn" |
| BA14a | `address` "Tartu mnt 1", `city` "Tartu" | Post | "Tartu mnt 1, Tartu": a city inside a street name is not a whole piece |
| BA14b | `address` "Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond" with the postal code, city and region of C-full | Post | `printedAddress` null; prints as entered |
| BA14c | As BA14b, but `address` "Harju maakond, 10111, Näidise küla, Näidise vald, Näite tee 1" | Post | `printedAddress` null: the old order stays until `address` is shortened to the street |
| BA14d | As BA14b, but `address` "Näite tee 1, Näidise küla" | Post | Not complete (one piece of the city is missing): "Näite tee 1, Näidise küla, 10111 Näidise küla, Näidise vald, Harju maakond" |
| BA14e | `address` "Tartu mnt 1, Tallinn", `street2` "Korpus B", `city` "Tallinn" | Post | Not complete: "Tartu mnt 1, Tallinn, Korpus B, Tallinn"; the second line is never lost |
| BA14f | `address` "Tartu mnt 1 Tallinn" (no comma), `city` "Tallinn" | Post | "Tartu mnt 1 Tallinn, Tallinn" |
| BA14g | `address` "Mannerheimintie 1, 00100 Helsinki, Finland", `postalCode` "00100", `city` "Helsinki", `countryCode` "FI" | Post | `printedAddress` null: complete, so no country is added |
| BA15 | SI-1 of BA6; then C gets another address | Render SI-1 again; `sales.post-credit-memo` SI-1; post SI-2 | SI-1 is unchanged; SC-1 carries SI-1's snapshot with its `printedAddress`; SI-2 has the new line |
| BA16 | An invoice event stored before this change, snapshot `address` "Tartu mnt 1", `city` "Tallinn" | Read, render | `street2`, `region`, `printedAddress` null; prints "Tartu mnt 1"; the HTML is byte-identical to before the change |
| BA17 | One plan: C's address changes, then an invoice is posted | — | The invoice has the new line |
| BA20 | Company details with every address part; with a street only; with street "Tartu mnt 1, Tallinn" and city "Tallinn" | `CompanySellers.Read` | `AddressLine` is exactly as before this change in all three (the third repeats the city, as SM12 says) |
| BA21 | A standalone credit memo for C-full | Post | Its snapshot has the same `printedAddress` |
| BA22 | A vendor with postal code and city | Post a purchase invoice, a standalone purchase credit memo and a bank entry to it | The snapshot is as today; `street2`, `region` and `printedAddress` null |
| BA23 | SI-1 of BA8 | Build the e-invoice | Buyer `Line1` "Näite tee 1, Korpus B", `City` "Näidise küla, Näidise vald", `PostalCode` "10111", country "EE"; the e-arve has them as `City` and `PostalCode`, the Peppol XML as `CityName` and `PostalZone` |
| BA24 | SI-1 of BA16 | Build the e-invoice | `City` "Tallinn" from the snapshot |
| BA25 | One-text customer, VAT number "FI12345678", no country | Build the e-invoice | As today: the text in `Line1`, city and postal code null, country "FI" |
| BA26 | `countryCode` "EE", VAT number "FI12345678", with a city | Build the e-invoice | Country "EE" (the address), no longer "FI" |
| BA26a | A customer with only a name and `countryCode` "FI" | Post, build the e-invoice | The buyer's address is null; `EInvoiceRules` gives BR-10 on `invoice.buyer.address` |
| BA26b | The customer of BA10 | Build the e-invoice | `Line1` null, `City` "Tallinn", `PostalCode` "10111"; no BR-10; the XML has no empty address line element. The Peppol XML has the city and the postal code. The e-arve leaves this buyer's whole `LegalAddress` out, because its schema wants a street line with the city ([e-invoice-channel-seams](e-invoice-channel-seams.md) decision 25, ES71a; *decided by the orchestrator, 22 Dec 2026*) |
| BA26c | One-text customer with `countryCode` "FI", no VAT number | Build the e-invoice | The text in `Line1`, country "FI" (before this change the seller's country) |
| BA26d | `countryCode` "EL" with the other parts; SI-1 posted and credited; also with the VAT number "DE123456789" | Build the e-invoices | Country "GR" in each: the ISO code, and still the customer's own country before the VAT number's (*decided by the orchestrator, 22 Dec 2026*) |
| BA27 | Private customer M with every part; SI-1 posted | Erase M; render SI-1; read the customer | The document prints "[erased]" once as the address; `street2` and `region` read "[erased]" |
| BA27a | BA27 | Build SI-1's e-invoice model | `Line1` "[erased]"; `City` and `PostalCode` null; country by today's rule |
| BA28 | M before the erasure | Export M's data | Contains `street2` and `region` |
| BA29 | The web | Open *New customer* and *Change customer* | An *Address* / *Aadress* section holds Address, Address line 2, Postal code, City, Region, Country in this order; every other field shown today is still there, in its order, in the section before it (a designed view hides an optional field it does not place); custom fields still show |
| BA29a | The company requires a custom field of the customer and one of the sales invoice | Open *New customer* and *New sales invoice* | Decision 13: each form keeps its sections, the address section included, and shows the field at once under *Other fields*. A view that leaves out a required field of the command itself is still not valid (*decided by the orchestrator, 22 Dec 2026*) |
| BA29b | The two customer forms, in English and in Estonian | Look at *Address* / *Aadress* | Its hint says that it is the street only, and the fields the hint names stand beside it (*decided by the orchestrator, 22 Dec 2026*) |
| BA30 | C with `region` set | *Edit* on the customer, clear Region, save | The form opens with the current values; the command carries `region: null`; the record shows none |
| BA31 | SI-1 of BA8 | Open the invoice and credit memo records | *Customer address line 2* and *Customer region* are shown with the other address fields |
| BA32 | SI-1 of BA8; an invoice to a one-text customer | Explain the receivables line of each | `party.address` is SI-1's `printedAddress`; the second's `address` |

No new error codes in A.

## Invariants (A, property-tested)

The tests compute the expected line with their own join, written from decisions 3, 6 and 7. They never call
`CompanySellers.AddressLine` or `BuyerAddresses` for the expected value.

- For any customer whose only address value is `address`, the posted snapshot has the same values as before this change
  and the three new members are null.
- For any other customer the document prints either the expected line, or, when the address is complete, `address`
  exactly as entered. In both cases every non-blank part, or each of its pieces between commas, can be
  found in the printed text, ignoring case.
- For any company details, the seller's line equals the test's own join without a country.
- For any sequence of customer changes after posting, SI-1's rendered HTML does not change.
- Replaying the events rebuilds identical customer and invoice states.

## Public signatures (A)

```csharp
// NewDay.Modules.Sales: CreateCustomer, CustomerState and CustomerView gain, trailing
string? Street2 = null, string? Region = null   // CreateCustomer: left out of the JSON while null
// UpdateCustomer gains, trailing (left out keeps, null or blank clears)
Optional<string?>? Street2 = null, Optional<string?>? Region = null
// SalesInvoiceView and SalesCreditMemoView gain, trailing
string? CustomerStreet2 = null, string? CustomerRegion = null

// NewDay.Modules.Finance: PartySnapshot gains, trailing
string? Street2 = null, string? Region = null, string? PrintedAddress = null

public static class BuyerAddresses
{
    // The line a document prints for a buyer, or null when `address` alone is printed (decision 6). Pure.
    // countryCode: the customer's, or null; companyCountry: decides whether the address is foreign.
    public static string? Printed(
        string? address, string? street2, string? postalCode, string? city, string? region,
        string? countryCode, string companyCountry);
}

// NewDay.Modules.Documents
public sealed record DocumentAddress(
    string? Street, string? Street2, string? PostalCode, string? City, string? Region, string? CountryCode);
// DocumentParty gains, trailing; null when the snapshot has no address value besides the street, or is erased
DocumentAddress? AddressParts = null
```

Labels: *Address line 2* / *Aadressi 2. rida*, *Region* / *Maakond*, *Customer address line 2* /
*Kliendi aadressi 2. rida*, *Customer region* / *Kliendi maakond*, *Printed address* / *Trükitud aadress*. `EInvoiceAddress` does not change.

Hint of `address` on `customer.create` and `customer.update`, because the other parts are now printed after it: *Only the
street and house. Postal code, city and region have their own fields.* / *Ainult tänav ja maja. Postiindeksil, linnal ja
maakonnal on oma väljad.* (*decided by the orchestrator, 22 Dec 2026*).

## Existing data and tests (A)

- **Data.** Nothing is migrated. New members are trailing and optional, so stored records and events read with null.
  The first invoice posted after the upgrade to a customer that already has a postal code or city prints them;
  the generated demo company's customers are such customers.
- **Tests that change on purpose.**
  - `PartySnapshotAddressTests`: the snapshot of a customer with postal code and city gains `PrintedAddress`.
  - `FormRenderer.nullClears.test.tsx`: the clearable list gains `region` and `street2`.
  - E-invoice tests whose buyer has a city, or a country that differs from the VAT prefix.
  - Tests that pin the customer form's field order, the generated contracts and `docs/system/reference/`.
  - *Decided by the orchestrator, 22 Dec 2026:*
    - `PartySnapshotContractTests` S21: the posted snapshot's optional members gain `printedAddress`, `region` and
      `street2`.
    - `web/e2e-real/slice1.spec.ts`: `getByLabel('Address')` would now also find *Address line 2*, so it asks for the
      exact label.
    - `CustomFieldContractTests` CF52: `customer.create` now has a `region` of its own, so the test looks for its removed
      custom field *Region* in the custom slot only.
    - `SearchSourceSentinelTests` GS3: the sweep gives every sealed member a text of its own, so also these two.
    - `ProjectsCompanyBaselineTests` DD87 and `PeriodEndPassTests` DD121: the *State* fingerprint, because customer
      records and posted snapshots gain the new members. *Plan* and *Ledger* stay.
  - The document golden files and `CompanyDetailsTests` (SM11, SM12) must **not** change.
- **A test that must learn the new names.** `PersonalDataInventoryTests` finds personal data by the ending of a member's
  name. Its list `PersonalSuffixes` has `City` and `PostalCode` but would miss the new fields, so `Street2` and
  `Region` are added to it. `PD1_every_member_that_looks_like_personal_data_is_classified` then fails if either is
  left unmarked, and `PD1_the_walk_reaches_the_members_it_must_judge` also asserts `CustomerState.Street2` and
  `CustomerState.Region`.
- **System documentation.** `Modules.Finance.md`, `Modules.Sales.md`, `Modules.Documents.md`, `Modules.EInvoicing.md`,
  `Localization.EE.md` (what its files carry), `Web.md`.

---

# Increment B: the company logo

## Decisions (B)

1. **PNG and JPEG only.** SVG is refused: it can hold scripts and external references, and making it safe needs a
   sanitizer we would have to trust. PNG and JPEG cover the need. Everything else is refused too.
2. **Limits: 262,144 bytes (256 KiB); 1 to 2,000 pixels a side.** The image goes into every PDF, so it must be small;
   the pixel limit stops a small file that unpacks to a huge picture. At most 180 by 48 points are printed, so 2,000
   pixels are far more than print needs.
3. **The bytes decide, never the name or the declared type, and a file that is not one whole, sound image is refused.**
   A broken image is worse than a refused one: the browser that makes the PDF leaves it out without an error, and
   invoices would go out without the logo. Some refused files would probably draw; saving the picture anew mends them.
   `CompanyLogoImages.Check` therefore reads the file as far as it can without an image library. It is our own pure code
   with .NET's `ZLibStream`; no dependency is added.
   - **PNG:** the signature; `IHDR` first, 13 bytes long; every chunk inside the file with a correct CRC; no unknown
     critical chunk; an allowed pair of colour type and bit depth; compression and filter method 0, interlace 0 or 1;
     for a palette image a `PLTE` of 1 to 256 colours before the data; at least one `IDAT`, all of them in a row; `IEND`
     last, and nothing after it: leftover bytes can hold a cropped-away part of the picture. The `IDAT` data must unpack
     to **exactly** the size that `IHDR` implies (counting interlace passes), and each row must start with a filter type
     from 0 to 4. Unpacking stops one byte past that size and keeps no pixels, so a compression bomb costs nothing.
   - **JPEG:** `FF D8`; one frame header of the kinds SOF0, SOF1 or SOF2 with 8 bits a sample and 1 or 3 colour
     components; a scan header (SOS) after the frame; `FF D9` as the last two bytes. Segments are walked by their length
     up to the first SOS, each inside the file; after it only the last two bytes are checked. Extra `FF` fill bytes
     before a marker are skipped. The contents of APP segments are never searched, so an EXIF thumbnail with its own
     `FF D8` and `FF D9` does no harm. Other frame kinds and 4 components (CMYK) are refused, the latter to keep its
     colours out of the PDF/A output.
   - **What this does not find:** damaged or missing compression tables and damaged scan data inside a JPEG. Only
     decoding finds those. The upload page covers it: it shows the chosen file with the browser's own decoder and offers
     no *Save* when that fails (CL36a). A direct call of the route has no such check. Neither finds a second picture
     appended to a JPEG, when the file still ends in `FF D9`; it is kept as uploaded, like other hidden information.

4. **The bytes are stored by hash in the company's content store; the record and events hold only the reference.** This
   is what the issue and the design doc ask for. Bytes inside the command were rejected: they would sit in the stored
   command and be read by every posting.
5. **A route checks and stores the file, then runs a command.** A pure handler cannot see the content store, so a
   client-given hash could not be checked, and one wrong hash would stop every invoice from rendering. So
   `POST /documents/logo`:
   1. refuses an agent or a plugin before it reads the file (decision 7);
   2. checks the bytes;
   3. stores them in the caller's company, whether or not the logo changes;
   4. reads them back by their hash. The store never replaces content, so bytes damaged there earlier are found here:
      the answer is `company-logo.content-damaged` and no command runs;
   5. runs the **internal** command `documents.set-company-logo` as the caller, as `POST /files` does with the inbox.
      Clients cannot send that command.

   Because step 3 comes first, uploading the current logo again puts missing bytes back, although it answers
   `changed: false`. Damaged bytes cannot be repaired this way: restore them from a backup, or upload the picture saved
   anew, which has another hash. With `?simulate=true` the route skips step 3, reads back only what is there already, and
   simulates the command. `documents.clear-company-logo` is an ordinary command.
   - **Each request is a new intent with a new command id,** never derived from the hash: otherwise uploading P1, P2 and
     P1 again would return the first result and leave P2. The effect of a **late retry** is accepted: a request sent
     again after somebody else changed the logo sets its own logo once more. The history shows both.
   - **When the command is refused after step 3** (for example an archived company, `company.archived`), the route answers
     422 with the command's errors, as `POST /files` does. The bytes stay in the store; nothing names them, and nothing
     reads them.
   - **When the company's policy makes the command wait for approval,** nothing has changed yet. The route answers 202
     with `changed: false` and the `approvalId`, and the page says that the logo waits for approval. The approval runs the
     stored command, whose bytes are already there. In a simulation the same answer has status 200.
6. **Its own record, `documents.company-logo/{company}`,** not a member of the document profile, whose command sets the
   whole record. Setting the current image again, or clearing when there is none, saves nothing. **The way back to an
   earlier logo is to upload that picture again.** The kernel's `record.restore-version` is not a way back: it has no
   scope, so no signed-in caller can run it. A restore command of our own is not worth its cost for one picture.
7. **A person only, with the scope `documents.admin`.** The logo is printed seller data, so it follows seller-master-data
   decision 12: agents and plugins are refused for upload and clear, `company-logo.needs-person`, also when they act for a
   person; system actors are exempt. No recent sign-in is needed, as for the company's address. The rule stops changes
   through these commands only: an agent with `documents.admin` can still place an image through a document template, as
   today.
8. **The issue snapshot names the logo.** `DocumentIssued` gains `Logo`, read in the posting's own plan. A credit memo
   takes the logo of its own posting, like the seller. Documents issued before this change, or without an issue
   snapshot, print none.
9. **The render worker loads the image.** It reads the bytes by the snapshot's hash and puts the whole `data:` URI in
   the model as `document.company.logo`. When the bytes are missing or damaged, the render fails with
   `document.logo-unavailable`, recorded like a template error; *Render again* tries again. The document is never
   made silently without its logo. Any other storage failure throws and is retried, as today.
10. **The shipped templates print it above the seller's name, top left,** at most 48 points high and 180 wide, in its own
    proportions, never enlarged. The `<img>` with an inline style stands inside `{% if document.company.logo %}` on an
    existing line, and the shared style sheet does not change. So without a logo the HTML is byte-identical. The
    `alt` text is the seller's name. The template version numbers go up by one, because the content changes.
11. **The logo is company data, not personal data.** Hidden information inside the file (for example a camera's
    location) is kept as uploaded and can end up in the PDF; the upload page says so.
12. **Reading it back, and agents.** `GET /documents/logo` gives the current image to persons. When a logo is set but
    its stored bytes are missing or damaged, it answers 500 `company-logo.content-damaged`, never 404
    `company-logo.not-set`: a logo is set, and a page that says *No logo* would hide why invoices do not render. The
    page says that the stored picture cannot be read and still offers *Replace* and *Remove*. Both logo routes are on
    `McpParity.AllowList`, so there is no logo tool.
    - An agent is refused the raw file, as for every uploaded file (agent-redaction decision 9).
    - **The exception, on purpose:** an agent does see the logo as part of a rendered PDF (`preview_document`,
      `get_attachment_content`), because the PDF is the document the customer gets, and it must not differ by reader.
    - An agent's **HTML** preview leaves the image out: `document.company.logo` is null there, so the shipped templates
      print no `<img>`. Otherwise up to 350,000 characters of base64 would go into the answer. Nothing else in the HTML
      differs, and the store is not read.
13. **E-invoices do not change;** the e-invoice model has no logo.

## Scenarios (B)

**P1** = a valid 400 × 120 PNG; **P2** = another; **J1** = a valid RGB JPEG. `sha(x)` = lowercase hex SHA-256.

### Setting and clearing

| # | Given | When | Then |
| --- | --- | --- | --- |
| CL1 | No logo | Upload P1 | 200 `{ sha256: sha(P1), length, mediaType: "image/png", width: 400, height: 120, changed: true }`; record version 1 with these values; the bytes are in the company's content store; the change log names the caller and the reason |
| CL2 | — | Upload J1 named `logo.png`, declared `image/svg+xml` | Accepted as `image/jpeg` |
| CL3 | P1 set | Upload P1 again | 200 with `changed: false`; still version 1 |
| CL4 | P1 set | Upload P2 | Version 2; version 1 still names P1 and its bytes are still stored |
| CL5 | P1 set | `documents.clear-company-logo`; again | Version 2 without a logo; the second saves nothing. Simulate shows the same and writes nothing |
| CL6 | P1, then P2 | Upload P1 again | `changed: true`; version 3 with P1, not the stored result of the first upload |
| CL6a | P1, then P2; a person with every scope | `POST /commands/record.restore-version` for the logo record | 404 `contract.unknown-command`; nothing saved (*erratum E1*) |
| CL6b | The kernel alone, P1, then P2, then cleared | `record.restore-version` to version 1 | Version 4 with P1 (a kernel property; no user can reach it) |
| CL6c | P1 set, its bytes removed from the store | Upload P1 | 200 `changed: false`, still version 1; the bytes are back, and *Render again* makes a failed invoice's PDF |
| CL6d | P1 set, its stored bytes changed | Upload P1; the same with `?simulate=true` | 500 `company-logo.content-damaged`, field `file`; no command runs |
| CL6e | P1 set by a request, then P2 by another person | The first request is sent again | Version 3 with P1 (a new intent) |
| CL7 | No logo | Upload P1 with `?simulate=true` | 200 with `changed: true`; no record, and the bytes are not stored |
| CL8 | — | Upload with `?simulate=yes` | 400 `contract.invalid-payload`, field `simulate` |
| CL9 | — | Upload an SVG, an SVG named `logo.png`, HTML, a GIF, a WebP, a PDF, an animated PNG (*erratum E3*) | 415 `company-logo.type-not-allowed`, field `file`; nothing stored |
| CL10 | — | Upload a PNG of exactly 262,144 bytes; one of 262,145 | Accepted; 413 `company-logo.too-large` |
| CL11 | — | Upload a PNG 2,000 × 1; 2,001 × 1; 0 × 10 | Accepted; 422 `company-logo.dimensions-invalid`; the same |
| CL12 | — | Upload each file of the list *Files that are refused as unreadable* below | 422 `company-logo.unreadable`, field `file`; nothing stored |
| CL13 | — | Upload a 4-component JPEG; a lossless (SOF3) and an arithmetic-coded (SOF9) JPEG; a 12-bit JPEG | 415 `company-logo.type-not-allowed` |
| CL14 | — | Upload no file; an empty file | 400 `company-logo.no-file`; 400 `company-logo.empty` |
| CL15 | A person without `documents.admin` | Upload; clear | 403 `auth.missing-scope`; nothing stored |
| CL15a | An agent with `documents.admin`, also acting for a person; a plugin | Upload; `documents.clear-company-logo`; `SetCompanyLogo` at the handler | `company-logo.needs-person`, rule `person-required`; the upload answers 403 and stores nothing |
| CL15b | A system actor in process | Both commands | Accepted |
| CL15c | The MCP tools | List them | No tool for either logo route; the parity test passes with both on the allow-list |
| CL15d | An archived company | Upload P1 | 422 `company.archived`; no record; the bytes are in the store and nothing names them |
| CL15e | A policy rule that requires approval for `documents.set-company-logo` by persons | Upload P1; then another person approves | 202 with `changed: false` and `approvalId`; no logo is set and an invoice posted now has none. After the approval: version 1 with P1 |
| CL16 | A person with every scope | `POST /commands/documents.set-company-logo`, and `/simulate` | 403 `auth.internal-command` |
| CL18 | Companies A and B | Upload P1 in A | B has no logo and its content store has no P1 |
| CL19 | P1 set | `GET /documents/logo` by a member; by an agent; in a company without a logo | P1's bytes as `image/png` with the headers of an attachment download; 403 `read.untrusted-content`; 404 `company-logo.not-set` |
| CL19a | P1 set, its stored bytes removed; the same with the bytes changed | `GET /documents/logo` by a member; by an agent | 500 `company-logo.content-damaged` in both cases, not 404; the agent gets 403 `read.untrusted-content`, as in CL19 |
| CL20 | The handler alone, as a person | `SetCompanyLogo` with a malformed hash; length 0 or 262,145; type `image/svg+xml`; width 2,001 | Refused `company-logo.unreadable` (`sha256`), `company-logo.empty` for 0 and `company-logo.too-large` for 262,145 (`length`), `company-logo.type-not-allowed` (`mediaType`), `company-logo.dimensions-invalid` (`width`) |

**Files that are refused as unreadable** (CL12), each made from a valid file by one change. Apart from the wrong-CRC cases,
every chunk's CRC is computed again after the change. For the data cases, the zlib stream is valid too, except in the
case that says it is not. Otherwise a check of nothing but CRCs would refuse them all, and the tests would prove nothing.

- PNG, structure: cut in half; extra bytes after `IEND`; first chunk not `IHDR`; no `IEND`; a chunk longer than the file;
  a wrong CRC in `IHDR`, in `IDAT` and in a text chunk; an unknown critical chunk.
- PNG, header: colour type 5; colour type 2 with bit depth 4; interlace method 2.
- PNG, palette: colour type 3 without `PLTE`; `PLTE` after `IDAT`; a `PLTE` whose length is not a multiple of 3.
- PNG, data: no `IDAT`; an `IDAT` that is not zlib data; data that unpacks to one byte less, and to one byte more, than
  `IHDR` implies; a row with filter type 5; a 200 KB file whose data unpacks to about 200 MB (refused
  without unpacking it all).
- JPEG: no frame header; a frame header without SOS after it; SOS before the frame header; a segment before
  the first SOS longer than the file; a last pair of bytes other than `FF D9`; extra bytes after `FF D9`.

Valid and accepted: PNGs of every allowed colour type and bit depth, plain and interlaced; a 1 × 1 interlaced
PNG (its empty passes have no rows, so no filter bytes either); a PNG with two `IDAT` chunks; SOF0, SOF1 and SOF2 JPEGs,
grey and in colour; a JPEG with an EXIF thumbnail; a JPEG with an extra `FF` fill byte before a marker.

### On documents

| # | Given | When | Then |
| --- | --- | --- | --- |
| CL21 | P1 set | Post SI-1 | `documents.document-issued.logo` = P1's hash, length and media type; simulate shows the same |
| CL22 | CL21 | Render with each shipped invoice and credit memo template | One `<img>` in the seller cell, before the seller's name; its `src`, HTML-decoded, is `data:image/png;base64,` followed by P1's bytes in base64; its `alt` is the seller's name |
| CL23 | SI-1 with P1; then P2 set | Render SI-1 again; post SI-2; credit SI-1 | SI-1 shows P1; SI-2 and the credit memo show P2 |
| CL24 | SI-1 with P1; then the logo is cleared | Render SI-1 again; post SI-2 | SI-1 shows P1; SI-2 has no `<img>` |
| CL25 | No logo | Post, render with each shipped template | `logo` null; the HTML is byte-identical to the HTML from before this change |
| CL26 | SI-1 issued before a logo was set, or before this change | Set P1; render SI-1 | No `<img>`; the HTML is byte-identical to before |
| CL27 | A posted invoice without an issue snapshot; P1 set | Render | No logo |
| CL28 | One plan: the logo is cleared, then an invoice is posted | — | The invoice has none |
| CL29 | P1's bytes removed from the store, or changed there | The worker handles SI-1; preview SI-1 | The render failure is recorded with `document.logo-unavailable`, no PDF; the preview answers 422 with the same code. With the bytes back, *Render again* makes the PDF with P1 |
| CL30 | The store throws another error while reading | The worker handles SI-1 | The exception goes up and the event is delivered again; nothing is recorded |
| CL31 | A company template that prints `document.company.logo`; one that does not | Define and render both | Both are accepted; the logo shows only in the first |
| CL32 | A PNG with transparency, a grey JPEG and J1 | Render to PDF with the real renderer | Each PDF is valid PDF/A-3b |
| CL33 | P1 set | Build SI-1's e-invoice | The same as without a logo |
| CL33a | SI-1 with P1 | An agent previews SI-1 as HTML; as PDF; a person previews it as HTML | No `<img>` and no `data:image` text, the rest equal to the person's HTML; the PDF shows the logo; the person's HTML has it |

### In the web

| # | Given | When | Then |
| --- | --- | --- | --- |
| CL34 | A person with `documents.admin` | Ctrl+K "logo" | *Company logo* / *Ettevõtte logo* opens the page `setup/company-logo`; without the scope it is not offered |
| CL35 | P1 set; none set | Open the page | The image with *Replace* and *Remove*; or *No logo* and *Upload* |
| CL35a | CL19a | Open the page; then *Remove* | *The stored picture cannot be read.* / *Salvestatud pilti ei saa lugeda.*, with *Replace* and *Remove*, not *No logo*. After *Remove*: *No logo* and *Upload* |
| CL36 | — | Choose P2 | It is shown before saving; *Save* uploads it, and the page shows what the server now has |
| CL36a | — | Choose a file the browser cannot draw (a JPEG with damaged scan data) | The message *This image cannot be shown. Choose another file.* / *Seda pilti ei saa kuvada. Vali teine fail.*; no *Save*; nothing is sent |
| CL36b | CL15e | *Save* | The page says *Waiting for approval* / *Ootab kinnitamist* and still shows the logo in use |
| CL37 | — | Choose a file the server refuses | The refusal's text; the current logo stays |
| CL38 | — | Read the page | It says: PNG or JPEG, up to 256 KB and at most 2,000 pixels wide and high; used on documents posted from now on; hidden information in the file is kept |

### The approver sees the picture (#920)

*Asked for by the orchestrator, 22 Dec 2026.* When a policy asks for a second person, the approval in the queue said only *Set
company logo*, and the stored command holds a hash and sizes. So the approver approved without seeing the picture.

- `GET /documents/logo/approvals/{approvalId}` gives the picture of a waiting approval, read by the hash its stored
  `documents.set-company-logo` holds, never the logo in use. The bytes behind a hash cannot change, so what is seen is what is approved.
- It is checked against the operation `documents.upload-logo` for the caller's tenant and company, with the rights of that
  moment: who may see it is who may approve it (E2), except that the person who uploaded it may see it too.
- Persons only, like every uploaded file. There is no tool; the route is on `McpParity.AllowList` with the reason of `GET /documents/logo`.
- The headers are those of `GET /documents/logo`.
- Once the approval is answered, the route no longer gives the picture.
- The queue on the home page shows the picture under the item's title, in its own proportions and at most 180 × 80 CSS pixels. It is
  asked for only for a waiting `documents.set-company-logo`, and only when the person may upload logos.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CL39 | P1 set; an upload of P2 waits | A person who may upload logos reads the waiting picture | P2's bytes as `image/png`, with the headers of `GET /documents/logo`, which still gives P1 |
| CL40 | An upload of P1 waits | It is read without the scope `documents.admin`; by an agent with every right; by a person whose role was taken away after signing in | 403 `auth.missing-scope` (rule `documents.admin`); 403 `read.untrusted-content`; 403 `auth.not-permitted` |
| CL41 | The same, and an approval of another command waits | An unknown approval; P1's, in another company; the approval of the other command | 404 `approval.not-found`, field `approvalId`; the same answer three times |
| CL42 | The same | The approval is approved, or rejected; the picture is read | 404 `approval.not-pending`, field `approvalId`, argument `status` |
| CL43 | P1's stored bytes are missing, or changed | The waiting picture is read by a person; by an agent | 500 `company-logo.content-damaged`; 403 `read.untrusted-content` |
| CL44 | The shipped contracts | — | The route is declared with the operation `documents.upload-logo`, as `image/png` and `image/jpeg`, without a tool, and is on the allow-list |
| CL45 | The queue has a waiting logo, another waiting item and a notice about a logo | A person who may upload logos opens the home page | One picture, in the logo's row, with the alt text *Company logo waiting for approval* / *Kinnitamist ootav ettevõtte logo*. Without the right: no picture, and it is not asked for |
| CL46 | CL43; or the server does not answer; or the approval was answered meanwhile | The home page is opened | In the row: *The stored picture cannot be read.* / *Salvestatud pilti ei saa lugeda.*; *The picture could not be loaded.* / *Pilti ei õnnestunud laadida.*; nothing. The queue itself is shown in every case |

*From the review of #1011, 23 Dec 2026:*

- The route reads the approval with the same check as the other reads of an approval. One the caller may not read is not
  found, with the answer of CL41.
- An approval's id is derived from its tenant, company and plan, so one of another tenant is not found either, also where
  that tenant has a company of the same id holding the same picture.
- Every file the documents routes hand out from the books (the logo, a waiting picture, a preview, an attachment's content)
  is sent with `Cache-Control: private, no-store`: what was read with the rights of that moment is not read again from a
  cache once the approval is answered or the rights are gone.
- A file the browser cannot show is a picture that could not be loaded (CL46).

| # | Given | When | Then |
| --- | --- | --- | --- |
| CL39a | An upload of a JPEG waits | A person who may upload logos reads the waiting picture | Its bytes, byte for byte, as `image/jpeg`, the download `logo.jpg` |
| CL41a | An upload of P1 waits; another tenant has a company of the same id that holds P1 too | A person of that tenant with every right there reads it | 404 `approval.not-found`, the answer an unknown approval gets |
| CL41b | A plan that sets P1 and runs another command waits | A person who may upload logos but may not read that approval reads it; one who may | 404 `approval.not-found`, the answer an unknown approval gets; P1 |
| CL43a | An upload of P1 waits; its stored command no longer reads as one | The waiting picture is read | 500 `company-logo.content-damaged` |
| CL46a | The picture is in the queue | The browser cannot show the file | In the row: *The picture could not be loaded.* / *Pilti ei õnnestunud laadida.*; the picture's memory is given back |
| CL47 | The logo, a waiting picture, an invoice's HTML preview, its rendered PDF | Each is read | `Cache-Control: private, no-store` |

### Errata (B), from writing the tests

*Decided by the orchestrator, 22 Dec 2026.*

- **E1 (CL6a).** The server answers a command that no surface offers with 404 `contract.unknown-command`, not with 403
  `auth.unknown-command`. The outcome is the same: nobody can run it.
- **E2 (CL15e, decision B5).** A person approves only what they may run themselves, and the server refuses every internal
  command there with `auth.internal-command`. So nobody could approve a waiting logo. For a step that runs
  `documents.set-company-logo`, the approver is checked against the operation `documents.upload-logo` instead, so an
  approver needs `documents.admin`. Every other internal command stays refused, also in one plan with the logo. The check is made at
  the moment of approving, with the rights the approver has then: scope and role as for the upload itself.
- **E3 (decision B3).** An animated PNG is refused: a PNG with an `acTL` chunk, anywhere in the file, is
  `company-logo.type-not-allowed` (415). Which of its pictures is printed would be the browser's choice, and a second
  picture could hide in it.
- **E4 (decision B3).** The error of `CompanyLogoImages.Check` has the field `file`. The size in pixels is checked before the
  picture data, so a small file that claims a huge size is refused as `company-logo.dimensions-invalid`. `Check` does not
  judge the size in bytes; the route does.
- **E5.** `documents.set-company-logo` has no scope, like every internal command, and `documents.clear-company-logo` needs no
  reason.
- **E6 (CL34).** The page is a page view that the documents module ships, page name `company-logo`, scope
  `documents.admin`, as for *System and modules*.
- **E7 (CL35).** The Estonian texts: *No logo* is *Logo puudub*, *Upload* is *Laadi üles*, *Replace* is *Asenda*, *Remove* is
  *Eemalda*, *Save* is *Salvesta*.

## New error codes (en / et)

| Code | en | et |
| --- | --- | --- |
| `company-logo.no-file` | Choose an image file. | Vali pildifail. |
| `company-logo.empty` | The file is empty. | Fail on tühi. |
| `company-logo.too-large` | The logo can be at most 256 KB. | Logo võib olla kuni 256 KB. |
| `company-logo.type-not-allowed` | The logo must be a PNG or an RGB or grey JPEG image. | Logo peab olema PNG-pilt või RGB- või hallskaalas JPEG-pilt. |
| `company-logo.unreadable` | The image is damaged, incomplete or has extra data after the picture. Save it as a new file and upload that. | Pilt on vigane, poolik või on faili lõpus liigseid andmeid. Salvesta pilt uue failina ja laadi see üles. |
| `company-logo.dimensions-invalid` | The logo can be at most 2,000 pixels wide and high. | Logo võib olla kuni 2000 pikslit lai ja kõrge. |
| `company-logo.needs-person` | Only a person can change the logo. | Logo saab muuta ainult inimene. |
| `company-logo.content-damaged` | The stored copy of this image cannot be read. Save the picture as a new file and upload that. | Selle pildi salvestatud koopiat ei saa lugeda. Salvesta pilt uue failina ja laadi see üles. |
| `company-logo.not-set` | The company has no logo. | Ettevõttel pole logo. |
| `document.logo-unavailable` | The logo this document was issued with cannot be read. | Logo, millega dokument väljastati, ei ole loetav. |

A full upload queue answers the existing `upload.busy`.

## Invariants (B, property-tested)

- For any sequence of set, clear, post and render, a document's HTML has the logo that was set when it was
  posted, or none; rendering it again gives the same HTML.
- `CompanyLogoImages.Check` never throws, for any bytes, and accepts nothing that does not start with a PNG or JPEG
  signature. A valid PNG cut at any point, or with any one byte changed, is refused; a valid JPEG cut at any point
  before its last two bytes is refused, unless the cut happens to end in `FF D9`.
- `Check` never unpacks more than one byte past the size a PNG's header implies.
- Every logo that an upload saved in a record version exists in the company's content store.
- No sequence of agent and plugin calls to the logo route and commands changes the logo record.
- Replaying the events rebuilds an identical logo record and issue snapshots.

## Public signatures (B)

```csharp
// NewDay.Modules.Documents
[ContractName("documents.set-company-logo")] [InternalCommand]
public sealed record SetCompanyLogo(
    Guid CommandId, string Sha256, long Length, string MediaType, int Width, int Height) : Command(CommandId);

[ContractName("documents.clear-company-logo")]
public sealed record ClearCompanyLogo(Guid CommandId) : Command(CommandId);

public sealed record CompanyLogo(string Sha256, long Length, string MediaType, int Width, int Height);
public sealed record CompanyLogoState(CompanyLogo? Logo);          // null after a clear

// DocumentStreams
public const string CompanyLogoCategory = "documents.company-logo";
public static StreamId CompanyLogo(CompanyId company);             // key: the company id alone

public sealed record IssuedLogo(string Sha256, long Length, string MediaType);
// DocumentIssued gains, trailing:   IssuedLogo? Logo = null
// DocumentCompany gains, trailing:  string? Logo = null            // the whole data: URI
// SalesDocumentModels.Invoice and CreditMemo over DocumentIssued gain, trailing:  string? logo = null

public static class CompanyLogoImages
{
    public const long MaxBytes = 262_144;
    public const int MaxPixels = 2_000;
    public static CompanyLogoCheck Check(ReadOnlySpan<byte> content);   // pure
    public static string DataUri(string mediaType, ReadOnlySpan<byte> content);
}
public sealed record CompanyLogoCheck(string? MediaType, int Width, int Height, TypedError? Error);

public sealed record LogoUploadQuery(bool? Simulate);
public sealed record CompanyLogoUploaded(
    string Sha256, long Length, string MediaType, int Width, int Height, bool Changed, Guid? ApprovalId = null);

// PreviewRequest gains, trailing; the route passes false for an agent's HTML preview
bool IncludeLogo = true
```

| Route | Tool | Declared as |
| --- | --- | --- |
| `POST /documents/logo` | none; on `McpParity.AllowList` ("Person-only by rule: the logo printed on documents is seller data") | `Operation` `documents.upload-logo` (scope `documents.admin`), `Upload` (`file`, `MaxBytes`, `UploadReasonForm`), query `LogoUploadQuery`, response `CompanyLogoUploaded`; neither `AgentReadable` nor `AgentWritable` |
| `GET /documents/logo` | none; on `McpParity.AllowList` ("Untrusted content: always refused to MCP callers (agent-redaction decision 9)") | `Operation` `documents.read`, binary `image/png`, `image/jpeg` |

**For the implementer.**

- The contract generator declares only the 200 answer and the refusals. So the 202 of an upload that waits for approval
  goes in the route's `ResponseDescription`, as `POST /files` does with its 201. The 500 is an ordinary `EndpointRefusal`
  on both routes.
- The web client's existing file calls do not fit as they are: `download` drops the error code of every refusal, and
  `uploadAttachmentContent` takes only 200 and 201 as success and reads typed errors only from 4xx answers. The logo
  page needs the 202 (CL36b) and the code of a 500 (CL35a, and CL6d under CL37).

`documents.clear-company-logo` stays a listed command, as `company.set-details` does; an agent that calls it is refused.

## Existing data and tests (B)

- **Data.** Nothing is migrated. Stored `documents.document-issued` events read with `logo` null. Moving a company to
  another installation must take the content store along, which attachments and PDFs need already.
- **Tests that change on purpose.** The list of internal commands (internal-commands IC1) and the scope catalog tests
  gain the new names; tests that pin a shipped template's version 1 on a real render (`RenderWorkerTests`,
  `AsPostedRenderTests`) move to the next version; tests that pin the exact reads of a sales posting gain the logo
  record; the generated contracts and `docs/system/reference/`. The golden HTML files must **not** change.
- **Design doc.** The PR that builds B also changes `docs/design/documents-reporting-migration.md`, *Templates as data*
  (line 24 today). It now says that a template has "asset references (logo, fonts) stored as blobs by hash". New text:
  "asset references (fonts) stored as blobs by hash. The logo is not part of a template: it belongs to the company, is
  stored as a blob by hash, and every template can print it." The page is protected, so that PR needs
  `villem-approved`.
- **With part 1 of the issue.** It changes the same templates and may change the golden files. Whichever merges second
  takes the next version number and compares with the golden files on `main`.
- **System documentation.** `Modules.Documents.md`, `Host.md` (scope), `Contracts.md` (the allow-list), `Web.md`.

---

## Not in this change

- Correcting the addresses of customers already migrated, and any parsing of old address text.
- Address line 2 and region for vendors and contacts.
- An address order per country (decision A4).
- A command that restores an earlier logo.
- The rest of #339: the seller's city in the e-arve (the issue snapshot keeps the seller's address as one line), what to
  do when a party has no city, and `PayToAccount` on credit notes. The seller's address is the next increment, under
  [e-invoice-channel-seams](e-invoice-channel-seams.md) decision 25 (*decided by the orchestrator, 22 Dec 2026*). Until then
  the e-arve has no `LegalAddress` for the seller; the buyer's does not depend on it (BA23).
- The region in e-invoices, and the electronic address rule of a buyer whose country differs from its VAT number's.
- Sealing the buyer that a sent e-invoice keeps: the request event, the outbound state row and the stored file (#897).
- A logo per template, per language or per document type; the logo in e-mail texts, reports and the web app's header; its
  position and size as settings; cleaning hidden information out of the image.

## Not verified

Nothing was built or run for this spec. The tests must prove:

- that the PDF stays valid PDF/A-3b with a transparent PNG (CL32);
- that every image `Check` accepts is really drawn by the browser that makes the PDF. Decision B3 follows the PNG and
  JPEG formats as known to the author; that the browser leaves out a broken image without an error was not tried here;
- that the long `src` stays inside the template engine's output limit (by calculation at most about 2.1 million of 5
  million characters).

The e-arve was compared with the writer's code, not with the XSD. How many existing customers have an address that is
neither complete nor a street only is not known.
