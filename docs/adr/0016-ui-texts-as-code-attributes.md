# ADR 0016: UI texts as C# attributes on code constants

Status: accepted for #241–#244 (spec `docs/specs/explain-palette-et.md`, open question 3). Date: 2026-11-30.

## Context

Refusals, next steps, explain facts and command keywords must read in the UI language (Estonian first, English as
the base). The texts belong to stable codes (`period.not-open`, `tax.rate`) that the modules own, and design rule 5
forbids a second hand-written definition of a contract. The web app, the MCP tools and the server's own explain
labels must agree on one text per code and language.

## Decision

1. **The text sits on the code's constant.** `[Text("en", …)]` / `[Text("et", …)]` for an error's message or a
   fact's label, `[NextStep(…)]` for an error's next step, `[FactKind(…)]` and `[FactValue(…)]` for facts,
   `[Keywords(…)]` on command records. A code declared twice must carry the same texts; better, it is declared once
   (the tax line facts live in finance's `TaxFacts`; sales and purchasing keep text-less aliases).
2. **Generated, never copied.** The contract generator collects them into `messages` of `contracts/ui-metadata.json`
   and `GET /contracts`. Server code that states a label in English reads it with `CodeTexts.Of(owner, code)`, so
   REST and MCP clients see the same label as the catalogue.
3. **Placeholders are named, typed and checked.** `{name}` or `{name:kind}` (`date`, `number`, `amount`, `command`,
   `scope`), filled from `TypedError.args` (invariant text). A part in square brackets is optional and shown only
   when the error has every argument it names (`Account[ {account}] does not exist.`), so one text serves raise
   sites that know a value and those that do not, and a next step can name the first open date only when there is
   one. The generator rejects an optional part that names no placeholder and texts whose languages disagree on the
   placeholders or on the optional parts (their order and the placeholders of each); tests require an en
   and an et text for every error and fact code, and an en and et next step for every code raised with a
   suggestion.
4. **Screens show the catalogue, in every language.** The server's `message` stays English and technical, for logs
   and agents; a screen shows it only when the code has no catalogue text or the error lacks an argument the text
   needs. English included: the server's wording may name ids, tokens or scopes (decision 11 of the spec forbids
   those on screen). The refusals people meet most carry their values as arguments, so the catalogue text stays
   specific. A catalogue next step likewise wins over the suggestion's reason in every language.

## Limits

- **Every language is compiled into the core and the modules.** Adding or correcting a language means a new build
  of the module that owns the code, not a translation file.
- **A localization module cannot contribute translations yet.** `Localization.EE` can ship postings, tax and
  e-invoicing, but not the Estonian texts of finance's or sales' codes; those sit in the owning module's source.
  Design rule 8 (country-neutral core) is about behaviour, and Estonian here is a UI language, not a country, but a
  third UI language would still need edits across every module.
- **Partner (WebAssembly) modules** cannot carry .NET attributes; their codes have no catalogue entry and screens fall
  back to the server message.

## The way out

The catalogue's shape (`messages.errors[code].message[lang]`) does not depend on where the texts come from. When a
third language or partner modules need texts, add a text source next to the attributes: an
`IModuleBuilder.Texts(language, entries)` registration (or a resource file per module and language) that the
generator merges into the same catalogue, with the same placeholder checks and the same completeness tests. The
attributes stay as the English and Estonian source; nothing in the web app or the wire format changes.
