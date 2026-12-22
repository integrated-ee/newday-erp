# File upload in the web; attachments on purchase invoices, credit memos and vendors

**Goal.** A person keeps the source document with the entry. On every record that has attachments they add files
with a button or by dropping them, see each file's progress, are told at once when a file is too large or of a type
we do not keep, and remove a file they attached by mistake. Purchase invoices, purchase credit memos and vendors get
attachments, and the purchase invoice form takes the vendor's PDF before posting, so the posted invoice carries it.
Uploaded bytes are never trusted: the server decides the type from the bytes, cleans the name, keeps them in the
caller's company only, and serves every file as a sandboxed download.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry your choices. From the gap review of 2 Dec
2026 (gap 4). Extends `docs/specs/slice-2/documents.md` (D28–D33 attachments and the content store, D43 downloads,
D49 the Attachments tab, decisions 11 and 16) and `docs/specs/slice-4/inbound-channels.md` (media types from the
bytes, file names, IN30–IN33 uploads). Personal data: `docs/specs/slice-4/personal-data.md` (stored files are
increment 2).

**Issue.** #371 (upload files in the web; attachments on purchase invoices, credit memos, vendors and journals).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or call · **Then** events,
records or a typed error (`code`, field). Company "Demo OÜ" with the Estonian pack, the modules finance, sales,
purchasing, documents. Vendor V; PI-1 = purchases P21 (vendor invoice A-1001), PC-1 = P42. Files: **P1** = `%PDF-1.7`
plus a body (a PDF by its signature); **G1** = a PNG; **J1** = a JPEG; **T1** = a TIFF; **X1** = a UBL `Invoice`
XML; **C1** = `date;amount\n2026-11-05;10.00\n`; **Z1** = a ZIP (`PK\x03\x04…`); **E1** = an executable (`MZ…`);
**S1** = `<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>`; **H1** =
`<!DOCTYPE html><html><body><script>alert(1)</script></body></html>`; **H2** = the well-formed
`<html xmlns="http://www.w3.org/1999/xhtml"><body/></html>`. `sha(x)` is the lowercase hex SHA-256 of x. "The limit"
is 52,428,800 bytes (50 MiB), the length `attachment.add` already accepts (D30).

## How it fits together

- **Two steps, one contract.** Bytes are stored by a route; linking them to a record stays the command
  `attachment.add` (D28). The web, MCP agents and services do the same two calls, so there is one way to attach a file
  and it is simulatable like any command.
- **`POST /attachments/content`** (multipart field `file`, company in `X-Company-Id`): the documents module's upload
  route. It authorizes the operation `attachment.upload` like a command (scope `documents.write`, the scope of
  `attachment.add`; a role in the named company), reads at most the limit, decides the media type from the bytes
  (`AttachmentUploads.Detect`; the declared `Content-Type` and the extension are never trusted), cleans the file name
  (`AttachmentUploads.FileName`), and puts the bytes into the content store of the caller's company
  (`ContentStore.PutAsync`, write-once, D32/D32a). It writes **no event and no inbox item** and links nothing: the
  response is the content reference the caller then names in `attachment.add`:
  `{ sha256, length, mediaType, fileName, duplicate }` (201 when the company did not have these bytes, 200 with
  `duplicate: true` when it did).
- **Allowed types** (`AttachmentUploads.Detect`, built on the inbox's `InboundMediaTypes.Detect`):
  `application/pdf`, `image/png`, `image/jpeg`, `image/tiff`, `application/xml`, `text/csv`. Refused: anything else
  (archives and Office files, executables, unknown bytes) **and HTML and SVG even when they parse as XML or text**:
  XML whose root element's local name is `svg` or `html` (any case, any prefix), XML that names the XHTML
  (`http://www.w3.org/1999/xhtml`) or SVG (`http://www.w3.org/2000/svg`) namespace anywhere (a browser runs script
  in such elements wherever they sit), **XML with a document type declaration** (`<!DOCTYPE`: a DTD can default an
  `xmlns` attribute to the XHTML or SVG namespace without the bytes naming it), and text whose first non-blank
  character is `<` (HTML that is not XML). **Prefixes do not hide the start:** content is judged by what follows any
  leading Unicode whitespace (any `White_Space` character, not only ASCII blanks) and any number of U+FEFF
  characters (a byte-order mark and extra ones); if that is `<`, the content is judged as XML (or as HTML that is not
  XML) by the rules above, never as CSV.
- **File names.** Cleaned like inbound names (IN42, inbound decision 11): path parts dropped, control and Unicode
  format characters (bidirectional overrides) removed, runs of dots folded to one, at most 255 characters keeping the
  extension; no usable name gives `upload`. When the name's extension is not one of the detected type's
  (`.pdf`; `.png`; `.jpg`, `.jpeg`; `.tif`, `.tiff`; `.xml`; `.csv`, `.txt`; case-insensitive) the type's first
  extension is appended (`report.html` holding a PDF becomes `report.html.pdf`). The result is always a name
  `attachment.add` accepts.
- **`attachment.add` with source `upload`** additionally refuses a media type outside the allowed list
  (`attachment.media-type-not-allowed`, field `mediaType`), so no caller can link an uploaded file under `text/html` or
  `image/svg+xml`. It also refuses a **file name with a Unicode format character** (category Cf, e.g. U+202E
  RIGHT-TO-LEFT OVERRIDE, U+200B, U+FEFF), `attachment.file-name-invalid` (field `fileName`), so a name cannot disguise
  its extension (`invoice\u202Efdp.exe`); before this change D30 refused only control characters, path parts and `..`.
  The route's cleaned names never contain one (FU6). Other sources are unchanged in this change (`rendered` is the
  worker's PDF; `email`, `import` keep D30's rules).
- **Downloads** (`GET /attachments/{id}/content`, D43) stay as they are and are pinned for every type: the stored
  media type when it is in the allowed list, else `application/octet-stream`; always `Content-Disposition:
  attachment` with the file name (`filename*` for non-ASCII); `Content-Security-Policy: sandbox; default-src 'none'`;
  `X-Content-Type-Options: nosniff`. Nothing a person uploaded is ever rendered by the browser from our origin; the
  PDF viewer (D46) shows a blob fetched with the token.
- **The web.** `DocumentsClient` gains `uploadAttachmentContent(file, companyId, onProgress?)` (XMLHttpRequest, so
  upload progress is reported) returning `{ ok: true, content }` or `{ ok: false, error }` (the route's typed error).
  The Attachments tab (D49) gains upload and remove when the person may run `attachment.add` / `attachment.remove`
  (the record view's permitted commands, ui-permissions); upload needs **both** `attachment.add` and the route's
  operation `attachment.upload` permitted (`GET /me/commands` lists the operation like a command; a role may grant one
  without the other), and the client can upload. Files are uploaded **one after
  another**, in the order chosen; each upload that succeeds is linked at once with `attachment.add` (its own new
  command id, kept for a retry). A file over the limit is refused in the browser before anything is sent, with the
  same code and text as the server's refusal.
- **The purchase invoice form.** A form view may say `"attachments": true` (views as data; the shipped
  `purchase.invoice` view does). Such a form, given a documents client that can upload, has a "Source documents"
  section: files are uploaded as soon as they are chosen (step one), and linked with `attachment.add` **right after the
  posting commits**, to the stream of the first event of the result whose record type has `attachments` (for a
  purchase invoice `purchasing.invoice/{company}:PI-n`). Not one plan: the number, and so the record's stream, is drawn
  by the posting, and a plan cannot name an earlier step's result (open question 4).
- **No orphan attachments.** `attachment.add` runs only after a committed posting. A posting that is refused or never
  sent links nothing; its uploaded bytes stay in the company's store unlinked, like every blob (the store never
  deletes, D32): no record lists them, and they can only be read through an attachment id. A committed posting whose
  attachment fails is told to the person with "Try again" (the same command id, so a retry never links twice); the
  posting is never repeated.

## 1. The upload route (`POST /attachments/content`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FU1 | — | Upload P1 declared `application/octet-stream` as `invoice-a-1001.pdf` | 201 `{ sha256: sha(P1), length, mediaType: "application/pdf", fileName: "invoice-a-1001.pdf", duplicate: false }`. No event, no inbox item, no attachment: the attachments of every record are unchanged |
| FU2 | FU1 | Upload P1 again as `copy.pdf` | 200, `duplicate: true`, the same `sha256`, `fileName: "copy.pdf"` |
| FU3 | — | Upload 52,428,801 bytes; exactly 52,428,800 bytes of a PDF | 413 `attachment.too-large` (`file`), nothing stored; the second 201 |
| FU4 | — | Upload Z1 declared `application/pdf` as `a.pdf`; E1; S1 as `a.svg` (`image/svg+xml`); H1 as `a.html` (`text/html`); H2 as `a.xml`; an empty file; a request with no `file` field | 415 `attachment.type-not-allowed` (`file`) five times; 400 `attachment.empty` (`file`); 400 `attachment.no-file` (`file`). Nothing stored |
| FU4a | — | Upload `<?xml version="1.0"?><!DOCTYPE doc [<!ATTLIST doc xmlns CDATA "http://www.w3.org/1999/xhtml">]><doc><script>alert(1)</script></doc>`; any other XML with a `<!DOCTYPE`; S1 and H1 behind U+00A0, U+2003, U+3000 or U+2028; S1 behind two or three U+FEFF | 415 `attachment.type-not-allowed` (`file`) every time; nothing stored. X1 behind the same prefixes is still `application/xml`; C1 (which does not start with `<`) is still `text/csv` |
| FU5 | — | Upload G1, J1, T1, X1, C1 | 201 with `image/png`, `image/jpeg`, `image/tiff`, `application/xml`, `text/csv` |
| FU6 | — | Upload P1 named `../../etc/in\u202Evoice.pdf`; `C:\scans\a.pdf`; `a\u0000b.pdf`; blank; `report.html`; G1 named `scan`; J1 named `photo.JPG`, `photo.jpeg`; C1 named `rows.txt`; P1 named 300 × `a` + `.pdf` | `invoice.pdf`; `a.pdf`; `ab.pdf`; `upload.pdf`; `report.html.pdf`; `scan.png`; `photo.JPG`, `photo.jpeg` (unchanged); `rows.txt`; 255 characters ending `.pdf` |
| FU7 | — | No token; a token without `documents.write`; no `X-Company-Id` | 401; 403 `auth.missing-scope` (rule `documents.write`); 400 `auth.company-required`. Nothing stored |
| FU8 | Companies A and B; the caller may work in both | Upload G1 with `X-Company-Id` B; then, in A, `attachment.add` of that hash to a record of A; and in B to a record of B | Both commit (the handler cannot see the store, documents decision 11); A's attachment downloads as 404 (A's store does not have the bytes), B's downloads G1 byte for byte |

## 2. Linking and downloading

| # | Given | When | Then |
| --- | --- | --- | --- |
| FU10 | PI-1; FU1 | `attachment.add` record `purchasing.invoice/{company}:PI-1` with FU1's sha256, length, file name and media type, source `upload`; then `GET /attachments/{id}/content` | `attachment.added`; `attachment.list` for that record lists it (source `upload`, added by the caller); the download is P1 byte for byte, `Content-Type: application/pdf`, `Content-Disposition: attachment` naming `invoice-a-1001.pdf`, `Content-Security-Policy: sandbox; default-src 'none'`, `X-Content-Type-Options: nosniff` |
| FU11 | SI-1 | `attachment.add` source `upload` with media type `text/html`, `image/svg+xml`, `application/zip`, `application/octet-stream`; with each allowed type | Refused `attachment.media-type-not-allowed` (`mediaType`) four times; each allowed type commits. Simulate equals commit |
| FU12 | G1, X1 and C1 uploaded and attached; C1's hash also attached (source `import`) as `x.html` with media type `text/html` | Download each | `image/png`, `application/xml`, `text/csv`, and `application/octet-stream` for the `text/html` one; every one `Content-Disposition: attachment`, the sandbox policy and `nosniff` |
| FU13 | FU10 | `attachment.remove` it, reason "wrong file" | As D31: `attachment.removed`; the list no longer shows it; the bytes stay in the store |
| FU14 | SI-1 | `attachment.add` source `upload` with file name `invoice\u202Efdp.pdf`, `a\u200Bb.pdf`, `\uFEFFa.pdf`; the same names with source `import` | Refused `attachment.file-name-invalid` (`fileName`) three times (a change to D30's rule, for uploads); with `import` accepted as before. Simulate equals commit |

## 3. Attachments on purchase documents and vendors

| # | Given | When | Then |
| --- | --- | --- | --- |
| FU15 | The shipped modules | Generate the UI metadata | Records `vendor`, `purchase-invoice` and `purchase-credit-memo` have `attachments: true` and no `document`. `customer`, `sales-invoice`, `sales-credit-memo`, `project-entry` and `inbound-e-invoice` keep theirs |
| FU16 | PI-1 posted and credited by PC-1; vendor V | `attachment.add` (P1, source `upload`) to `purchasing.invoice/{company}:PI-1`, `purchasing.credit-memo/{company}:PC-1` and `purchasing.vendor/{company}:{V}` | Each commits on that record's attachments stream; `attachment.list` filtered by each record lists only its own |
| FU17 | The shipped views | Read `purchase.invoice` | A form view with `"attachments": true`. The web's `validateView` accepts `attachments: true` on a form view and refuses it on a grid view or as anything but a boolean (`view.invalid-shape` at `attachments`) |

## 4. The Attachments tab (web)

The tab of D49, on any record with `meta.attachments`. "Permitted" = the command is among the record view's commands
(the person's permitted commands, ui-permissions U60–U66).

| # | Given | When | Then |
| --- | --- | --- | --- |
| FU20 | A record with attachments; `attachment.add` and `attachment.upload` permitted; a client that can upload | Open the Attachments tab | Above the table a drop zone with "Drop files here to attach them" (et "Lohista failid siia, et need lisada"), the button "Add files" (et "Lisa failid") and the hint "PDF, PNG, JPEG, TIFF, XML or CSV, up to 50 MB each." (et "PDF, PNG, JPEG, TIFF, XML või CSV, igaüks kuni 50 MB."). Without `attachment.add` permitted, without `attachment.upload` permitted, or with a client that cannot upload: the list only, as D49 (nothing happens on a drop either) |
| FU21 | FU20 | Choose `a.pdf` and `b.png` with "Add files" | `uploadAttachmentContent` for `a.pdf`, then (after it finished) for `b.png`; after each, `attachment.add` with `record` = the record's stream, the **server's** sha256, length, file name and media type (never the browser's), source `upload`, a new command id each; the list is read again and shows both; per file a status "{stored file name} attached." (et "{stored file name} on lisatud.") |
| FU22 | FU20 | A file is uploading (half of it sent) | A progress bar named "Uploading a.pdf" (et "Laadin üles: a.pdf") at 50 %; gone when the file is attached |
| FU23 | FU20 | Drag two files over the tab; drop them | While dragging, the drop zone is highlighted; dropping uploads and attaches them as FU21. Without `attachment.add` permitted nothing happens on a drop |
| FU24 | FU20 | Choose `big.pdf` of 52,428,801 bytes and `a.pdf` | No request for `big.pdf`: an alert "big.pdf: The file is larger than 50 MB." (et from the catalogue: "big.pdf: Fail on suurem kui 50 MB."); `a.pdf` is uploaded and attached |
| FU25 | FU20 | The route refuses `x.zip` (`attachment.type-not-allowed`) | An alert "x.zip: {the refusal's text}" (in Estonian from the catalogue); no `attachment.add` for it; the other files go on |
| FU26 | FU20 | Choose the same file twice | The second `attachment.add` is refused `attachment.duplicate`: "a.pdf: The record already has this file." (et "a.pdf: Kirjel on see fail juba olemas."); the list shows it once |
| FU27 | FU20 | The upload fails (network, 5xx); or `attachment.add` fails (network) | "Could not upload a.pdf." (et "Faili a.pdf üleslaadimine ebaõnnestus.") with "Try again" (et "Proovi uuesti"), which uploads again; a failed `attachment.add` is retried with **the same command id** |
| FU28 | Rows `SI-1.pdf` (rendered) and `contract.pdf` (upload); `attachment.remove` permitted | Activate "Remove contract.pdf" (et "Eemalda contract.pdf"); enter the reason "wrong file"; "Remove" | A dialog "Remove attachment" (et "Eemalda manus") saying "contract.pdf is removed from this record. The file itself is kept." (et "contract.pdf eemaldatakse kirjelt. Fail ise säilib."), an optional "Reason" (et "Põhjus"), "Remove" (et "Eemalda") and "Cancel" (et "Loobu"); Remove executes `attachment.remove` { record, attachmentId, reason, a new command id } and reads the list again. Cancel executes nothing. No Remove for rendered rows; none at all without `attachment.remove` permitted |
| FU29 | FU20 | Keyboard only | "Add files" is a button in the tab order; Enter or Space opens the file chooser (the drop zone is never the only way); each "Remove …" is a button in the tab order; the dialog takes the focus and gives it back to the button; progress and results are announced (`role="status"`, refusals `role="alert"`) |

## 5. The purchase invoice form (web)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FU35 | The `purchase.invoice` form (`attachments: true`) with a documents client that can upload; `attachment.add` and `attachment.upload` permitted | Open it | A section "Source documents" (et "Algdokumendid") with "Add files" and the drop zone. A form view without `attachments`, no client that can upload, or either operation not permitted: no such section |
| FU36 | FU35 | Choose `invoice.pdf` | Uploaded at once, with its progress bar; then listed as "invoice.pdf" with "Remove invoice.pdf". While an upload runs, the post button is disabled |
| FU37 | FU36; the form filled | Post | `purchase.post-invoice` commits (event on `purchasing.invoice/{company}:PI-1`, number PI-1); **then** `attachment.add` with record `purchasing.invoice/{company}:PI-1`, the server's content values, source `upload`; only then the form lands on PI-1 (`onLanding`, ui-polish U50) |
| FU38 | FU36 | Post; refused (e.g. `purchase-invoice.duplicate-vendor-invoice`) | No `attachment.add`; `invoice.pdf` stays listed; after correcting, a committed post attaches it once |
| FU39 | FU36 | Post commits; `attachment.add` is refused or fails | The form does not land: an alert "PI-1 was posted, but invoice.pdf could not be attached: {reason}" (et "PI-1 on kinnitatud, kuid faili invoice.pdf ei õnnestunud lisada: {reason}") with "Try again", which runs `attachment.add` again with the same command id; the posting is never sent again; after the retry succeeds the form lands on PI-1 |
| FU40 | FU36 | "Remove invoice.pdf", then post | Nothing is attached; no call is made for the removal (the bytes stay unlinked in the store) |
| FU41 | FU36 | The live preview simulates the posting | Only `purchase.post-invoice` is simulated; nothing is uploaded or attached by the preview |
| FU42 | FU35 | Choose `invoice.pdf`, then the same bytes again (as `copy.pdf`, or `invoice.pdf` again); post | The second is recognised by its `sha256` (the route's answer) and not listed twice (a status "invoice.pdf is already in the list."; et "invoice.pdf on juba loendis."); after the commit **one** `attachment.add`, and no `attachment.duplicate` refusal is ever shown for the form's own file |
| FU43 | FU35 | An upload failed (network) or was refused (`attachment.type-not-allowed`, too large) and its file is still listed with its alert | The post button is disabled, with the note "Remove or retry the files that could not be uploaded." (et "Eemalda või laadi uuesti failid, mida ei õnnestunud üles laadida."); "Remove {name}" on the failed file, or a successful "Try again", enables it. Nothing is posted while the person may think a file is attached that is not |
| FU44 | FU39 | "Try again" is refused again (a lasting refusal, e.g. `attachment.record-invalid`) | The alert stays and offers "Open PI-1" (et "Ava PI-1"), which goes to the posted invoice (`onLanding`, as FU37), where the file can be added on its Attachments tab (FU21); the posting is never sent again |

## 6. Personal data

Files are stored as they arrive, **in plaintext**, in the company's folder of the content store; the file name and
media type are in `attachment.added`, also plaintext (file names are untrusted free text, like line descriptions, and
are not in the personal-data inventory). **What erasure does with them today: nothing.** `person-data.erase`
(personal-data, increment 1) seals and shreds members of events, records and read models; it does not open, re-encrypt
or delete stored files, rendered PDFs or attachment file names, and unlinked bytes (FU40) are not reached either. That
is why the UI does not offer the erase action until increment 2 seals stored files with the person's document key
(personal-data open question 4). An uploaded vendor invoice of a natural person (a sole trader) therefore keeps that
person's data readable to anyone who may read the invoice's attachments, after an erasure as before it.

**Temporary copies.** Before the bytes reach the blob store, ASP.NET may buffer an upload to a temporary file on the
server (the form reader spills a multipart body above its memory threshold to the temp folder). The file is deleted at
the end of the request, but a crash or a kill of the process before then can leave it on disk, in plaintext, outside
the content store and outside anything erasure or retention knows about. The route keeps no other copy. Cleaning the
temp folder at start-up, or streaming the upload into the content store without buffering, is noted for increment 2.

## Invariants (property tests)

- **Cleaned names are always attachable:** for any declared name (any Unicode, any length, path parts, control and
  format characters) and any allowed type, `AttachmentUploads.FileName` gives a name that `attachment.add` accepts,
  that ends with an extension of the type, has no `/`, `\`, `..`, control or format character, is at most 255
  characters, and cleaning it again changes nothing.
- **Detection is total and closed:** for any bytes `AttachmentUploads.Detect` returns one of the allowed types or
  null, never throws, and never returns a type for bytes that start like HTML or SVG (`<svg`, `<html`,
  `<!DOCTYPE html`, any case) after any prefix of Unicode whitespace and U+FEFF characters (in any order and number)
  or an XML declaration, nor for XML with a document type declaration.
- **Simulate equals commit** for `attachment.add` with the new refusal; **replay** rebuilds identical attachment state
  (unchanged, D-invariants).
- **Idempotent retries:** a retried `attachment.add` with the same command id links once (kernel).

## Tests

| Scenarios | File |
| --- | --- |
| FU4–FU6, FU11, FU16, invariants | `tests/NewDay.Modules.Documents.Tests/AttachmentUploadRuleTests.cs` |
| FU1–FU8, FU10–FU13, FU15, FU16 (host, PostgreSQL) | `tests/NewDay.Host.Tests/AttachmentUploadHostTests.cs` |
| FU15, FU17, error texts (shipped contracts) | `tests/NewDay.Contracts.Tests/AttachmentUploadContractTests.cs` |
| FU20–FU29 | `web/src/records/AttachmentsPanel.upload.test.tsx` |
| FU35–FU41 | `web/src/views/FormRenderer.attachments.test.tsx` |
| the client's upload (FU1–FU4, FU7, FU22, FU27) | `web/src/api/http.upload.test.ts` |
| FU15, error texts (real contracts in the web) | `web/src/api/realContracts.attachments.test.ts` |
| FU17 (`validateView`) | `web/src/views/validateView.attachments.test.ts` |

Public stubs added with the tests (they throw or are types only): `AttachmentUploads` (`Route`, `Operation`,
`MaxBytes`, `Detect`, `FileName`) in the documents module; in the web `UploadedContent`, `UploadOutcome` and the optional
`DocumentsClient.uploadAttachmentContent`, `HttpApiClient.uploadAttachmentContent` (throws), `ViewDefinition.attachments`
and `FormRendererProps.documents`.

## Not in this change

- ~~The general journal record~~: done when #363 and #371 were integrated (`Attachments = true` on `general-journal`;
  FU15 covers it).
- Attachments on the purchase credit memo *form* (they are added on PC-n's record page); on sales quotes, contracts,
  projects, payments, bank statements.
- Picking an inbox item's file as an attachment (inbound "not in this increment"); carrying attachments from a
  proposal or e-invoice to the posted invoice.
- Preview of attachments other than the rendered PDF; image thumbnails.
- Office documents and ZIP archives, HEIC and WebP photos, e-mail files (`.eml`, `.msg`) (open question 3).
- Virus scanning; a retention sweep of unlinked bytes; encrypting stored files (personal-data increment 2).
- ~~Checking that the record named in `attachment.add` exists~~: done in #407, by the handler (documents decision 16;
  open question 7).
- An MCP tool for the upload: agents call the same HTTP route (as `POST /files`), then `attachment_add`.

## Open questions (choices made)

1. **A new route, not `POST /files`.** `POST /files` makes an inbox item (scope `inbox.write`, 25 MiB) that would sit
   in the inbox as `new` for every attachment. **Choice:** `POST /attachments/content` in the documents module, scope
   `documents.write` (operation `attachment.upload`, already covered by `attachment.*`), no event, no inbox item.
2. **Size limit 50 MiB** (52,428,800 bytes), the limit `attachment.add` already has, not the inbox's 25 MiB. The
   route raises its request-size limit for this route only.
3. **Allowed types** = the inbox's (PDF, PNG, JPEG, TIFF, XML, CSV) without `message/rfc822`. Office files and ZIP
   archives are refused (macros, archives we cannot look into), HEIC and WebP too (as inbound decision 7). Revisit when
   a pilot needs them. *Security choice: listed for Villem.*
4. **Attaching on the form after the posting, not in one plan.** `/plans` commits steps together, but
   `attachment.add` needs the record's stream, whose number the posting draws (gapless, P22: a preview number can
   change under concurrency); a plan step cannot name an earlier step's result. Alternatives: a member
   `attachments` on `purchase.post-invoice` (purchasing would write the documents module's stream, which it must not)
   or plan-step references in the kernel (a kernel change for one form). **Choice:** right after the commit, with
   per-file command ids and "Try again"; no orphan attachment can exist, unlinked bytes may.
5. **HTML and SVG refused at upload** even though the inbox's detection would call them XML or CSV, and downloads stay
   sandboxed attachments for every type. *Security choice: listed for Villem.*
6. **`attachment.add` refuses other media types, and file names with format characters, for `upload`** (FU11, FU14) (`attachment.media-type-not-allowed`). A change to an
   existing command's rules. One approved test did use another type with `upload`:
   `DocumentPropertyTests.Property_replay_rebuilds_identical_documents_and_attachments` linked `note.txt` as
   `text/plain`; it now links it as `text/csv` (an allowed type for `.txt`), which keeps what the property proves
   (replay rebuilds the attachment state). Changing it needs `villem-approved` on the PR. No shipped caller uses
   another type with `upload`.
7. **Record existence** is checked by the handler of `attachment.add` since #407 (PR #848), the same for REST, MCP, the
   web and simulate. The record's category must take attachments (rule `attachable-record`), and the record must exist
   as the plan sees it (rule `record-exists`); otherwise `attachment.record-not-found` (`record`, documents decision
   16). This spec first left the check out and proposed one in the REST gateway as the follow-up. Decision 4 still
   holds: the check cannot see that a number drawn in the same plan went to another posting's document (#856).
8. **One upload at a time** in the web, in the order chosen: progress is readable, the server is not swamped, and
   linking follows the same order.
9. **Remove asks for an optional reason** (the command's `reason` is optional).
10. **Post waits for uploads** (the button is disabled while one runs, and while a failed or refused file is still
    listed, FU43) rather than posting and attaching late. A file chosen twice on the form is linked once (FU42); after
    a commit whose link keeps being refused, the form offers the posted invoice (FU44).
11. **Extension appended, never replaced** (`report.html.pdf`): the person still recognizes the name, and the saved
    file never opens as HTML.

12. **Roles: upload needs `attachment.add` and `attachment.upload`.** The route is authorized as its own operation,
    so a role that may link files but not store new bytes (or the reverse) gets neither control, rather than a button
    that fails.
13. **Review of the implementation (2 Dec 2026):** XML with a DTD is refused (FU4a; a DTD can default an XHTML or SVG
    `xmlns`); Unicode whitespace and extra U+FEFF before `<` no longer make HTML or SVG pass as CSV (FU4a, invariant);
    Cf characters in uploaded names are refused (FU14, a change to D30's rule); temporary copies (§6); the form's
    duplicate, blocked-post and lasting-refusal behaviour (FU42–FU44).

## New error codes (en / et)

| Code | Field | en | et |
| --- | --- | --- | --- |
| `attachment.too-large` | `file` | The file is larger than 50 MB. | Fail on suurem kui 50 MB. |
| `attachment.type-not-allowed` | `file` | This type of file cannot be attached. Attach a PDF, an image (PNG, JPEG or TIFF), XML or CSV. | Sellist faili ei saa lisada. Lisa PDF, pilt (PNG, JPEG või TIFF), XML või CSV. |
| `attachment.empty` | `file` | The file is empty. | Fail on tühi. |
| `attachment.no-file` | `file` | Choose a file to upload. | Vali üleslaaditav fail. |
| `attachment.media-type-not-allowed` | `mediaType` | Files of this media type cannot be attached. | Selle meediatüübiga faile ei saa lisada. |

## Web labels (en / et)

| Key | en | et |
| --- | --- | --- |
| add files | Add files | Lisa failid |
| drop zone | Drop files here to attach them | Lohista failid siia, et need lisada |
| accepted | PDF, PNG, JPEG, TIFF, XML or CSV, up to 50 MB each. | PDF, PNG, JPEG, TIFF, XML või CSV, igaüks kuni 50 MB. |
| progress | Uploading {name} | Laadin üles: {name} |
| attached | {name} attached. | {name} on lisatud. |
| refused | {name}: {message} | {name}: {message} |
| upload failed | Could not upload {name}. | Faili {name} üleslaadimine ebaõnnestus. |
| try again | Try again | Proovi uuesti |
| remove button | Remove {name} | Eemalda {name} |
| remove dialog | Remove attachment | Eemalda manus |
| remove text | {name} is removed from this record. The file itself is kept. | {name} eemaldatakse kirjelt. Fail ise säilib. |
| reason | Reason | Põhjus |
| confirm / cancel | Remove / Cancel | Eemalda / Loobu |
| form section | Source documents | Algdokumendid |
| form attach failed | {number} was posted, but {name} could not be attached: {reason} | {number} on kinnitatud, kuid faili {name} ei õnnestunud lisada: {reason} |
| form already listed | {name} is already in the list. | {name} on juba loendis. |
| form blocked | Remove or retry the files that could not be uploaded. | Eemalda või laadi uuesti failid, mida ei õnnestunud üles laadida. |
| form open posted | Open {number} | Ava {number} |
