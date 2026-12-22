# ADR 0015: List indexes — paged lists and lookups, open items per party

Status: accepted for #256 and #251 (spec `docs/specs/paged-read-models.md`). Date: 2026-11-10. Decisions by the
orchestrator under the delegation of 5 Nov (logged on #194); Villem reviews them afterwards. Amends ADR 0008 (item 3
"lists read a whole category and sort in memory", and the lookup row "contains").

1. **One mechanism: a list index derived from committed states** (spec open question 1). A module registers
   `IModuleBuilder.ListIndex<TState>(name, version, category, entries)` (version 1 when left out): a pure function from a stream (or record, or keyed
   synchronous projection row) and its state to `ListIndexEntry(partition, sortKey)` entries. The category may be
   any module's. Master data are records and publish no events (ADR 0006 item 4), and an event-keyed read model
   row cannot move when a sort key changes (a rename, a settlement whose event lacks the due date), so the index
   follows states, not events. The catalog refuses a name not shaped like a contract name, a name registered twice
   (naming both modules), a category nobody registers and a `TState` other than the category's state type.
2. **Written in the commit, never by a simulation.** Both kernels move a state's entries whenever they store the
   state (event fold, synchronous projection row, record save): in memory in `InMemoryKernel.Put`, in PostgreSQL in
   the commit batch (delete the stream's entries, insert the new ones). Simulate commits nothing, so it writes
   nothing. The plan runner checks the entries of every state a step changes and refuses the step
   `kernel.invalid-index-key` (rule `index-key-valid`) for an empty partition or sort key, a NUL character, half a
   character (a lone surrogate, which has no UTF-8 and so cannot be stored in PostgreSQL), or the same entry twice:
   simulate and execute run the same check, and the plan writes nothing (L8). PostgreSQL folds a synchronous
   projection row at commit from its committed state, which a concurrent commit may have changed since phase 1; the
   commit checks the entries of the rows it would write again and, if one is now invalid, decides again on the locked
   view, where the plan runner refuses it the same way. `ListKeys` never makes such a key: it cuts names on a
   character boundary and turns a lone surrogate into U+FFFD.
3. **PostgreSQL schema 4.** Table `list_index_entry (index_name, partition COLLATE "C", sort_key COLLATE "C",
   category, key COLLATE "C")` with primary key `(index_name, partition, sort_key, key)`, so a page is one bounded
   range of the key (cursor as a row comparison, prefix as `[prefix, prefix + U+10FFFF)`), joined to `stream` for the
   state; an index on `(category, key)` serves the commit's delete; a check refuses an empty partition or sort key.
   Table `list_index` records the indexes built with their category and definition version; table `sync_projection`
   the synchronous projection categories folded from the event log. Entries of different states never conflict
   (L11). Schema 4 follows Entra's 3 (#261); a database at 3 migrates on the kernel's next start, and the migration
   drops the rows of the scheduler's old asynchronous read model `schedule.runs` (item 12).
4. **Existing databases, new and changed indexes are built once on first use.** When the kernel starts
   (`CreateAsync` or the first call) it compares the catalog with `sync_projection` and `list_index`, under an
   advisory lock so two kernels starting together build once:
   - a synchronous projection category never folded (a database from before schema 4, or a module that adds one), or
     one marked for a refold (`sync_projection.built_at = '-infinity'`, set by kernel schema 16 for every category so
     the first start refolds them under the no-row-for-nothing rule, #627; recording the fold clears the mark), is
     folded from the event log and recorded, under the same locks as `RebuildProjectionsAsync` (`stream` ACCESS
     EXCLUSIVE, `event` EXCLUSIVE: commits and reads wait), so the rows a list index lists exist before the index
     is built;
   - a list index never built, built over another category or at another definition version, or over a category just
     folded, is built from the stored states of its category under `LOCK TABLE stream IN SHARE MODE` (commits wait,
     reads go on) and recorded with its version;
   - a list index keyed by the company collation (docs/specs/list-usability-2.md section 7, #327) records in
     `list_index.category` what it was built from as `{category}|collation:{fingerprint}`, the fingerprint being
     `ModuleCatalog.CollationFingerprint` (the `company.collation` providers in order: module, type, and the names and
     versions of the collations each declares); with no provider installed it records the bare category, as every index
     built before. A different recorded value (a pack or refining module installed or removed, a collation at a new
     version) rebuilds the index like a new definition version, so written keys equal an in-memory replay. The
     fingerprint moves to its own column with the next kernel schema migration;
   - indexes and categories the catalog no longer has are forgotten (an index's entries are deleted), so registering
     them again builds them again rather than trusting entries the commits in between did not keep.

   An index's entries function is part of its definition: a change to what it lists raises its version
   (`ListIndex(name, version, …)`), and the next start rebuilds it; `RebuildProjectionsAsync` rebuilds the stream rows
   and every index (L7), exactly as a changed fold does. **Adding, changing or removing an index or a synchronous
   projection needs a deploy without mixed versions**: an old kernel still running beside a new one keeps writing
   entries by its own definition (or none), and a kernel that does not know an index deletes its entries when it
   starts. The live release sees to it for what a version adds or changes (#826, ADR 0023 item 7), not yet for what
   it removes (#877). **Size:** the first-use build reads the states of a category and writes their entries 1,000 states
   at a time (since #122), inside one transaction that keeps commits waiting; the fold of a new synchronous projection
   still holds the whole event log in memory.
5. **Order is code point order** (`ListIndexOrder`): the UTF-8 byte order of PostgreSQL's `COLLATE "C"`, so both
   kernels give identical pages and cursors (L9). It equals ordinal order except that characters above U+FFFF sort
   after U+E000–U+FFFF. Rows of equal sort key are ordered by stream key; descending reverses both.
6. **Cursors** (`ListIndexCursor`): `i1.` plus base64url of `{sort key length}:{sort key}{stream key}`, URL- and
   header-safe; anything `Encode` did not make (QueryPaging's `k1.` cursors included, and a forged one holding a NUL
   character, which no key holds) is a `FormatException`, 400 `query.invalid-paging` (L5, L28).
7. **Keys are the module's** (`ListKeys` helps): partitions `{company}` and `{company}|{filter}:{value}` (a GUID value
   in its one `D` form, so `?customerId=` matches in any case and in any GUID notation, braces or no hyphens; other
   values lower-cased); names upper-cased invariant and cut at 100 characters on a character boundary (open question 7:
   ordinal after upper-casing, not Estonian alphabetical order); dates `yyyy-MM-dd`; document numbers as their text
   before the trailing digits, a separator (U+0001, below every other character) and the digits zero-padded to 19
   (SI-9 before SI-10). Lists: customers and vendors by name, accounts by number, currencies by code; sales and
   purchase documents by posting date then number, read newest first; open items by due date then number.
8. **CRM orders** (open question 3): contacts by name; interactions (occurred, or due) and quotes (quote date, then
   number and revision) newest first; opportunities by expected close date, latest first, then name A to Z (the key
   holds the days to the last date, `ListKeys.DateDescending`, and is read ascending, so the name is not reversed
   too). An opportunity carries no creation date and an index entry cannot read the pipeline's stage order (another
   record), so "newest" is the latest expected close date. Asserted in `CrmListOrderTests`.
9. **Two filters** (open question 5): the list reads the narrower filter's partition and checks the other on each
   row: O(rows of that filter), not O(page). CRM lists name their filters narrowest first.
10. **Lookups match prefixes** (open question 2, amends ADR 0008's "contains" and narrows chart-of-accounts A17): an
    option matches when its id starts with the text, or the text from one of its label or detail word starts does
    (words split at spaces and punctuation), case-insensitive. A lookup index lists each option under `{company}` at
    its display key and under `{company}|words` at its upper-cased id and the text from each word start; a search is
    a prefix read of the words (a few pages at most, each state once), shown in display order. A multi-word search
    ("customer 59") matches because a word start runs to the end of the text. `LookupDefinition.Match`, which the
    setup lookups still use over their small categories, matches the same way. **Which options come back:** the
    first `limit` matching options in word-key order (the text from the matching word start), then sorted for
    display; with more than `limit` matches they are not necessarily the alphabetically first `limit` options, and
    since a search reads at most 4 pages of word keys, an option listed under many matching keys can leave fewer than
    `limit` options although more match. Accepted: a picker narrows as the user types (spec L24).
11. **Open items** (#251, open questions 4 and 8): one index, partitions `{company}|status:{status}` and
    `…|party:{id}`, by due date then number; a settlement, unapply or reversal changes the item's state and so moves
    it in the same commit. The unfiltered `open-item.list` shows open items (amends Y81); `status=closed` and
    `status=reversed` read their own partitions. The settlement picker lists open items only, company-wide;
    party-scoped pickers need lookup filters (a follow-up).
12. **The schedule run list** (open question 6) reads a synchronous projection `schedule.run-row` (one row per
    recorded occurrence, replacing the asynchronous read model `schedule.runs`) through the list index
    `schedule.run-list`, per company and per schedule, newest first. On a database with run history from before this
    change the kernel's first start folds `schedule.run-row` from the recorded `ScheduleRunRecorded` events and then
    builds the run list (item 4), so the history shows at once; the schema 4 migration drops the orphaned
    `schedule.runs` rows. `schedule.list`, the setup lookups and the tenant-wide `company.list` still read their small
    categories whole.

## Amendment for the global search (#122)

Spec `docs/specs/global-search.md`, decisions 1 and 3.

13. **The name prefix `search.` is the kernel's.** A module declares a search source (`IModuleBuilder.Search`), and the
    kernel registers the list index `search.{entity}` over the source's category and builds its entries from the source's
    card. The catalog refuses a module's own list index with that prefix. The definition version of such an index is
    `GlobalSearch.LayoutVersion × 1000 + version of the source`, so a change of the layout or of the card rebuilds it at
    the next start (item 4); a source's version is 1 to 999, so it never reaches the next layout's. At a rebuild a state
    whose entries would hold a person's text is left out of that index and logged; start goes on.
