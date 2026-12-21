# Buyer address in the right order, and the company logo, on sales documents (#503 parts 2 and 3)

## For Villem

**What you get**

- **A. The buyer's address prints in the right order.** The customer card gets two more address fields: *Address line 2*
  and *Region*. With the fields it already has (address, postal code, city, country) the invoice then prints
  `Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond`. Today the postal code, city and country you type on a
  customer are saved but never printed; only the *Address* field is.
- **B. Your logo prints at the top left of invoices and credit memos.** You upload a PNG or JPEG, up to 256 KB. You can
  remove it, and every change stays in the history. An invoice keeps the logo it was issued with.

The two parts are independent and can ship in either order.

**What does not change**

- Invoices already posted print exactly as they do now, in both parts.
- Customers with the whole address in the one *Address* field keep working and print exactly as now. We do not try to
  split old text: a wrong guess on an invoice is worse than the old order.
- A company without a logo gets exactly the same document as today.

**What you should know**

1. **The customers you migrated need a one-off correction.** Their address stays in the wrong order until somebody
   puts the parts in their own fields. That is an ordinary change of the customer, not part of this build.
2. **A customer with the whole address in *Address* and also a city filled in will print the city twice** on new
   invoices, until *Address* is shortened to the street. We cannot tell such customers from correct ones.
3. **Vendors do not get the two new fields.** We print no document with a vendor's address on it.
4. **You see the logo on invoices posted after you set it.** The logo page shows the picture itself; the preview of
   an older invoice stays without it, because that invoice was issued without it.
5. **If you use your own invoice template**, the logo appears only after `document.company.logo` is added to it. The
   address needs no change in a template.
6. **E-invoices get better addresses too:** the buyer's city and postal code go in their own fields. This solves the
   buyer's half of the first point of #339 for customers that have a city filled in.

**Please decide** (the spec is written with the recommended answer):

| Question | Recommended |
| --- | --- |
| Should a foreign buyer's country be printed? | Yes, as the two-letter code at the end (`…, 00100 Helsinki, FI`), only when it is not your own country |
| Who may change the logo? | The same people and agents who may change document templates. A template already controls the whole page, so a stricter rule for the logo would protect nothing |
| May the logo belong to the company, not to a template? | Yes, as the issue asks. The design doc lists the logo as a part of a template; then nobody could have a logo without making a template first |

---

**Status.** Draft, 21 Dec 2026, for `villem-approved`. **Issue.** #503 parts 2 and 3; part 1 (the line table's columns)
is a separate change. Extends [parties](slice-4/parties.md) (decisions 2 and 6), [party-snapshot](party-snapshot.md),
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
2. **Customers only.** No document of ours prints a vendor's address, and e-invoices go out for sales only. The shared
   `PartySnapshot` gains the members, so they are null on purchase and bank events. Vendors can get the fields later
   the same way.
3. **The order comes from the chained slot `finance.address-line`.** Built-in default: street, street 2, "postal code
   city", region, then the country code when the address is foreign; blank parts are left out; joined by `", "`. A
   localization replaces the answer for the countries it knows. No shipped localization fills it, because the
   default is already the order the issue asks for; a test module proves the slot. It is a printing convention, not
   a business decision rule, so it has no company binding (ADR 0041) and no external-command replacement. A blank
   answer falls back to the default, so a faulty localization cannot blank an address.
4. **The seller's line uses the same slot,** so buyer and seller never print in different orders. With the default the
   text is what SM12 gives today. A company's own address is never foreign. The slot is asked under the condition of
   decision 6 here too.
5. **The line is composed at posting and kept in the snapshot** (`PartySnapshot.PrintedAddress`). A later change of
   the customer, the localization or the default never changes an issued document. Composing at render time was
   rejected for that reason.
6. **One-text customers are untouched.** When `street2`, `postalCode`, `city` and `region` are all blank, the slot is
   not asked and `PrintedAddress` is null, also when a country is set. The document prints `PrintedAddress`, else
   `Address`. So these postings write the same snapshot values as today, and documents posted before this change print
   as before, even when their snapshot has a city.
7. **Foreign** means the customer has a `countryCode` and it differs from the company's country. The code is printed,
   not a country name: names per language would come from the operating system's data, which changes between versions.
8. **No parsing of old text.** The precedent is `SellerDetailsUpgrade`, which moved the company's old text into the
   street unparsed. Nothing is migrated; no event or record is rewritten.
9. **The templates do not change.** `document.customer.address` stays the one text they print, so company templates
   get the right order too. The parts are added beside it as `document.customer.address_parts`, which the e-invoice
   needs. The contract version stays `1.0.0`: members are only added.
10. **E-invoices take the parts:** `Line1` = street and street 2 joined by `", "`; `City`; `PostalCode`; country = the
    snapshot's country when it is two capital letters, else today's rule. This also holds for documents posted before
    this change, because their snapshot already has these facts. An e-invoice already requested keeps its stored model.
    `region` is left out: the e-invoice model has no member for it. The rule for the electronic address does not
    change.
11. **Personal data.** Both fields are `[PersonalData("customer", …)]` in every command and state that has `city`, and
    are treated like `city` in the views. Inside the posted snapshot they are sealed with the whole snapshot,
    `PrintedAddress` included. After an erasure the document prints `[erased]` once, not once per part. The e-invoice
    request event keeps its buyer unsealed today (`[UnattributedPersonalData]`, a known gap of personal-data). This
    change adds the city and postal code to what stands there for customers that keep them apart; it does not close
    the gap.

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
| BA6 | C-full | Post an invoice | `sales.invoice-posted.customer` has the parts and `printedAddress` "Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond"; simulate shows the same |
| BA7 | BA6 | Render SI-1 with each shipped invoice template | The buyer block prints that line once, after the template's address label |
| BA8 | C-full with `street2` "Korpus B" | Post | "Näite tee 1, Korpus B, 10111 Näidise küla, Näidise vald, Harju maakond" |
| BA9 | Only `city` "Tallinn" and `address` "Tartu mnt 1" | Post | "Tartu mnt 1, Tallinn" (no stray separators) |
| BA10 | Only `postalCode` "10111" and `city` "Tallinn", no `address` | Post, render | `address` null, `printedAddress` "10111 Tallinn", and the document prints it, not "—" |
| BA11 | `address` "Mannerheimintie 1", `postalCode` "00100", `city` "Helsinki", `countryCode` "FI" | Post | "Mannerheimintie 1, 00100 Helsinki, FI" |
| BA12 | One-text customer "Harju maakond, 10111, Näidise küla, Näite tee 1", without and with `countryCode` "FI" | Post, render | `printedAddress` null; the text prints exactly as entered, no country added |
| BA13 | Customer with a name only | Post, render | `printedAddress` null; the address prints "—" as today |
| BA14 | `address` "Tartu mnt 1, Tallinn", `city` "Tallinn" | Post | "Tartu mnt 1, Tallinn, Tallinn": nothing is guessed or removed |
| BA15 | SI-1 of BA6; then C gets another address | Render SI-1 again; `sales.post-credit-memo` SI-1; post SI-2 | SI-1 is unchanged; SC-1 carries SI-1's snapshot with its `printedAddress`; SI-2 has the new line |
| BA16 | An invoice event stored before this change, snapshot `address` "Tartu mnt 1", `city` "Tallinn" | Read, render | `street2`, `region`, `printedAddress` null; prints "Tartu mnt 1"; the HTML is byte-identical to before the change |
| BA17 | One plan: C's address changes, then an invoice is posted | — | The invoice has the new line |
| BA18 | Company details with every address part; a test localization that answers `finance.address-line` with "city postalCode, street" | Post to C-full; read the seller | Buyer and seller both print in that order |
| BA19 | A test localization that answers with blank text | Post to C-full | The default order |
| BA20 | Company details with every address part; with a street only | `CompanySellers.Read` | `AddressLine` equals SM12's text in both |
| BA21 | A standalone credit memo for C-full | Post | Its snapshot has the same `printedAddress` |
| BA22 | A vendor with postal code and city | Post a purchase invoice, a standalone purchase credit memo and a bank entry to it | The snapshot is as today; `street2`, `region` and `printedAddress` null |
| BA23 | SI-1 of BA8 | Build the e-invoice | Buyer `Line1` "Näite tee 1, Korpus B", `City` "Näidise küla, Näidise vald", `PostalCode` "10111", country "EE"; the e-arve has them as `City` and `PostalCode`, the Peppol XML as `CityName` and `PostalZone` |
| BA24 | SI-1 of BA16 | Build the e-invoice | `City` "Tallinn" from the snapshot |
| BA25 | One-text customer, VAT number "FI12345678", no country | Build the e-invoice | As today: the text in `Line1`, city and postal code null, country "FI" |
| BA26 | `countryCode` "EE", VAT number "FI12345678", with a city | Build the e-invoice | Country "EE" (the address), no longer "FI" |
| BA27 | Private customer M with every part; SI-1 posted | Erase M; render SI-1; read the customer | The document prints "[erased]" once as the address; `street2` and `region` read "[erased]" |
| BA28 | M before the erasure | Export M's data | Contains `street2` and `region` |
| BA29 | The web | Open *New customer* and *Change customer* | An *Address* / *Aadress* section holds Address, Address line 2, Postal code, City, Region, Country in this order; every other field shown today is still there, in its order, in the section before it (a designed view hides an optional field it does not place); custom fields still show |
| BA30 | C with `region` set | *Edit* on the customer, clear Region, save | The form opens with the current values; the command carries `region: null`; the record shows none |
| BA31 | SI-1 of BA8 | Open the invoice and credit memo records | *Customer address line 2* and *Customer region* are shown with the other address fields |

No new error codes in A.

## Invariants (A, property-tested)

- For any customer whose only address value is `address`, the posted snapshot has the same values as before this change
  and the three new members are null.
- The default line holds every non-blank part exactly once, in the order of decision 3, with no empty segment and no
  leading or trailing separator; without a foreign country it equals `CompanySellers.AddressLine` of the same parts.
- For any sequence of customer changes after posting, SI-1's rendered HTML does not change.
- Replaying the events rebuilds identical customer and invoice states.

## Public signatures (A)

```csharp
// NewDay.Modules.Sales: CreateCustomer, CustomerState and CustomerView gain, trailing
string? Street2 = null, string? Region = null
// UpdateCustomer gains, trailing (left out keeps, null or blank clears)
Optional<string?>? Street2 = null, Optional<string?>? Region = null
// SalesInvoiceView and SalesCreditMemoView gain, trailing
string? CustomerStreet2 = null, string? CustomerRegion = null

// NewDay.Modules.Finance: PartySnapshot gains, trailing
string? Street2 = null, string? Region = null, string? PrintedAddress = null

public sealed record AddressLineRequest(
    CompanyId Company, string CountryCode, bool Foreign,
    string? Street, string? Street2, string? PostalCode, string? City, string? Region);

public static class AddressLines
{
    // "finance.address-line", chained, initial value BuiltIn
    public static readonly ProviderSlot<AddressLineRequest, string> Slot;
    public static string BuiltIn(AddressLineRequest request);
}

// NewDay.Modules.Documents
public sealed record DocumentAddress(
    string? Street, string? Street2, string? PostalCode, string? City, string? Region, string? CountryCode);
// DocumentParty gains, trailing; null when the snapshot has no address value besides the street
DocumentAddress? AddressParts = null
```

`AddressLineRequest.CountryCode` is the address's country, or the company's when the address names none. Labels: *Address
line 2* / *Aadressi 2. rida*, *Region* / *Maakond*, *Customer address line 2* / *Kliendi aadressi 2. rida*, *Customer
region* / *Kliendi maakond*, *Printed address* / *Trükitud aadress*. `EInvoiceAddress` does not change.

## Existing data and tests (A)

- **Data.** Nothing is migrated. New members are trailing and optional, so stored records and events read with null.
  The first invoice posted after the upgrade to a customer that already has a postal code or city prints them;
  the generated demo company's customers are such customers.
- **Tests that change on purpose.** `PartySnapshotAddressTests` (the snapshot of a customer with postal code and city
  gains `PrintedAddress`); `FormRenderer.nullClears.test.tsx` (the clearable list gains `region` and `street2`);
  e-invoice tests whose buyer has a city, or a country that differs from the VAT prefix; tests that pin the customer
  form's field order; the generated contracts and `docs/system/reference/`. The document golden files must **not**
  change.
- **System documentation.** `Modules.Finance.md`, `Modules.Sales.md`, `Modules.Documents.md`, `Modules.EInvoicing.md`.

---

# Increment B: the company logo

## Decisions (B)

1. **PNG and JPEG only.** SVG is refused: it can hold scripts and external references, and making it safe needs a
   sanitizer we would have to trust. PNG and JPEG cover the need. Everything else is refused too.
2. **Limits: 262,144 bytes (256 KiB); 1 to 2,000 pixels a side.** The image goes into every PDF, so it must be small;
   the pixel limit stops a small file that unpacks to a huge picture. At most 180 by 48 points are printed, so 2,000
   pixels are far more than print needs.
3. **The bytes decide, never the name or the declared type.** `CompanyLogoImages.Check` reads the file's structure, in
   our own code and without decoding pixels:
   - PNG: the signature, `IHDR` first, every chunk inside the file, ending with `IEND`;
   - JPEG: `FF D8`, every segment inside the file up to the frame header, 1 or 3 colour components, and `FF D9` as the
     last two bytes. A 4-component (CMYK) JPEG is refused, to keep its colours out of the PDF/A output.

   Bytes after `IEND` are refused as well. No image library is added.
4. **The bytes are stored by hash in the company's content store; the record and events hold only the reference.** This
   is what the issue and the design doc ask for. Bytes inside the command were rejected: they would sit in the stored
   command and be read by every posting.
5. **A route checks and stores the file, then runs a command.** A pure handler cannot see the content store, so a
   client-given hash could not be checked, and one wrong hash would stop every invoice from rendering. So:
   - `POST /documents/logo` checks the bytes, stores them, and runs the **internal** command
     `documents.set-company-logo` as the caller, as `POST /files` does with the inbox. Clients cannot send the command.
   - `documents.clear-company-logo` is an ordinary command.
   - With `?simulate=true` the route checks the bytes, simulates the command and stores nothing.
6. **Its own record, `documents.company-logo/{company}`,** not a member of the document profile, whose command sets the
   whole record. Setting the same image again, or clearing when there is none, saves nothing. The state has no version
   number of its own, so the kernel's `record.restore-version` sets an earlier logo back correctly; stored bytes are
   never deleted, so the earlier image is still there.
7. **Who.** Upload and clear need the scope `documents.admin`, as templates do. There is no person-only rule: whoever
   may define a template can already put any picture on an invoice.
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
12. **Reading it back:** `GET /documents/logo` gives the current image to persons. An image can hold text aimed at an
    agent, so agents are refused, as for uploaded attachments (agent-redaction decision 9).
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
| CL6 | P1, then P2, then cleared | `record.restore-version` to version 1 | Version 4 with P1 |
| CL7 | No logo | Upload P1 with `?simulate=true` | 200 with `changed: true`; no record, and the bytes are not stored |
| CL8 | — | Upload with `?simulate=yes` | 400 `contract.invalid-payload`, field `simulate` |
| CL9 | — | Upload an SVG, an SVG named `logo.png`, HTML, a GIF, a WebP, a PDF | 415 `company-logo.type-not-allowed`, field `file`; nothing stored |
| CL10 | — | Upload a PNG of exactly 262,144 bytes; one of 262,145 | Accepted; 413 `company-logo.too-large` |
| CL11 | — | Upload a PNG 2,000 × 1; 2,001 × 1; 0 × 10 | Accepted; 422 `company-logo.dimensions-invalid`; the same |
| CL12 | — | Upload P1 cut in half; P1 with extra bytes at the end; a PNG whose first chunk is not `IHDR`; a JPEG without a frame header; a JPEG that does not end with `FF D9` | 422 `company-logo.unreadable`, field `file` |
| CL13 | — | Upload a 4-component JPEG | 415 `company-logo.type-not-allowed` |
| CL14 | — | Upload no file; an empty file | 400 `company-logo.no-file`; 400 `company-logo.empty` |
| CL15 | A caller without `documents.admin` | Upload; clear | 403 `auth.missing-scope`; nothing stored |
| CL16 | Any caller | `POST /commands/documents.set-company-logo`, and `/simulate` | 403 `auth.internal-command` |
| CL17 | An agent with `documents.admin` | The tool `upload_company_logo` with P1, without and with a reason | Refused for the missing reason, as `POST /files` refuses it; accepted |
| CL18 | Companies A and B | Upload P1 in A | B has no logo and its content store has no P1 |
| CL19 | P1 set | `GET /documents/logo` by a member; by an agent; in a company without a logo | P1's bytes as `image/png` with the headers of an attachment download; 403 `read.untrusted-content`; 404 `company-logo.not-set` |
| CL20 | The handler alone | `SetCompanyLogo` with a malformed hash; length 0 or 262,145; type `image/svg+xml`; width 2,001 | Refused `company-logo.unreadable` (`sha256`), `company-logo.too-large` for 262,145 and `company-logo.empty` for 0 (`length`), `company-logo.type-not-allowed` (`mediaType`), `company-logo.dimensions-invalid` (`width`) |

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

### In the web

| # | Given | When | Then |
| --- | --- | --- | --- |
| CL34 | A person with `documents.admin` | Ctrl+K "logo" | *Company logo* / *Ettevõtte logo* opens the page `setup/company-logo`; without the scope it is not offered |
| CL35 | P1 set; none set | Open the page | The image with *Replace* and *Remove*; or *No logo* and *Upload* |
| CL36 | — | Choose P2 | It is shown before saving; *Save* uploads it, and the page shows what the server now has |
| CL37 | — | Choose a file the server refuses | The refusal's text; the current logo stays |
| CL38 | — | Read the page | It says: PNG or JPEG, up to 256 KB; used on documents posted from now on; hidden information in the file is kept |

## New error codes (en / et)

| Code | en | et |
| --- | --- | --- |
| `company-logo.no-file` | Choose an image file. | Vali pildifail. |
| `company-logo.empty` | The file is empty. | Fail on tühi. |
| `company-logo.too-large` | The logo can be at most 256 KB. | Logo võib olla kuni 256 KB. |
| `company-logo.type-not-allowed` | The logo must be a PNG or an RGB or grey JPEG image. | Logo peab olema PNG-pilt või RGB- või hallskaalas JPEG-pilt. |
| `company-logo.unreadable` | The image is damaged or incomplete. | Pilt on vigane või poolik. |
| `company-logo.dimensions-invalid` | The logo can be at most 2,000 pixels wide and high. | Logo võib olla kuni 2000 pikslit lai ja kõrge. |
| `company-logo.not-set` | The company has no logo. | Ettevõttel pole logo. |
| `document.logo-unavailable` | The logo this document was issued with cannot be read. | Logo, millega dokument väljastati, ei ole loetav. |

A full upload queue answers the existing `upload.busy`.

## Invariants (B, property-tested)

- For any sequence of set, clear, restore, post and render, a document's HTML has the logo that was set when it was
  posted, or none; rendering it again gives the same HTML.
- `CompanyLogoImages.Check` never throws, for any bytes, and accepts nothing that does not start with a PNG or JPEG
  signature. A valid PNG cut at any point is refused.
- Every logo that an upload saved in a record version exists in the company's content store.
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
    string Sha256, long Length, string MediaType, int Width, int Height, bool Changed);
```

| Route | Tool | Declared as |
| --- | --- | --- |
| `POST /documents/logo` | `upload_company_logo` | `Operation` `documents.upload-logo` (scope `documents.admin`), `AgentWritable`, `Upload` (`file`, `MaxBytes`, `UploadReasonForm`), query `LogoUploadQuery`, response `CompanyLogoUploaded` |
| `GET /documents/logo` | none; on `McpParity.AllowList` ("an uploaded image, for persons only") | `Operation` `documents.read`, binary `image/png`, `image/jpeg` |

## Existing data and tests (B)

- **Data.** Nothing is migrated. Stored `documents.document-issued` events read with `logo` null. Moving a company to
  another installation must take the content store along, which attachments and PDFs need already.
- **Tests that change on purpose.** The list of internal commands (internal-commands IC1) and the scope catalog tests
  gain the new names; tests that pin a shipped template's version 1 on a real render (`RenderWorkerTests`,
  `AsPostedRenderTests`) move to the next version; tests that pin the exact reads of a sales posting gain the logo
  record; the generated contracts and `docs/system/reference/`. The golden HTML files must **not** change.
- **With part 1 of the issue.** It changes the same templates and may change the golden files. Whichever merges second
  takes the next version number and compares with the golden files on `main`.
- **System documentation.** `Modules.Documents.md`, `Host.md` (scope), `Contracts.md` (the allow-list), `Web.md`.

---

## Not in this change

- Correcting the addresses of customers already migrated, and any parsing of old address text.
- Address line 2 and region for vendors and contacts.
- The rest of #339: the seller's city in the e-arve (the issue snapshot keeps the seller's address as one line), what to
  do when a party has no city, and `PayToAccount` on credit notes.
- The region in e-invoices, and the electronic address rule of a buyer whose country differs from its VAT number's.
- Sealing the buyer in the e-invoice request event.
- A logo per template, per language or per document type; the logo in e-mail texts, reports and the web app's header; its
  position and size as settings; cleaning hidden information out of the image.

## Not verified

Nothing was built or run for this spec. The tests must prove that the PDF stays valid PDF/A-3b with a transparent PNG
(CL32), and that the long `src` stays inside the template engine's output limit (by calculation at most about 2.1
million of 5 million characters). The e-arve was compared with the writer's code, not with the XSD.
