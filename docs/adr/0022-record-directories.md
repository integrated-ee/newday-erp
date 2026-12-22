# ADR 0022: Record directories (a handler can go through every record of a company)

Status: accepted for #70 (spec `docs/specs/slice-4/period-close.md`, PC30–PC35). Date: 2026-12-01.

**Context.** The period close asks every module for the close steps that are not done (`period.close-blockers`). The
projects module must report every project whose `project.post-wip` as of the period end would post (PC30–PC35). A
handler or provider reads streams by key and cannot list a category, and a project is a versioned record: creating it
emits no event (services J11 says exactly that), so no synchronous projection can fold it into a per-company list. A
fixed-price project whose plan line is dated in the month has earned WIP without a single event (PC35, FIX-1). Saving
a second record (a company list) in `project.create` would change what the command writes (J11 asserts one record and
no events), and listing a category from a handler would need a new kind of read with its own locking (phantoms).

**Decision.**

1. **`IModuleBuilder.RecordDirectory(category, recordCategory, group)`.** The kernel keeps a row
   `{category}/{group(record)}` of type `RecordKeys(keys)` listing the stream keys of the records of `recordCategory`
   in the group, in ordinal order. A record's key is added in the commit that saves its **first** version; later
   versions do not touch the row (records are never deleted: master data is blocked, not removed). The row's version is
   the number of keys. `group` is pure (the projects module groups by the company part of the key).
2. **It is a synchronous projection category that no event folds.** It is registered in the same table of categories,
   so handlers cannot write it, `Get` reads it with a version read, the PostgreSQL kernel locks it exclusively when a
   plan writes it (the overlay lists it in the plan's projected rows), and a decision that read it conflicts with a
   concurrent create like two writers of one stream (K4).
3. **Both kernels and the rebuild go through one place.** The overlay (`OverlayStateView.Save`) adds the key when it
   saves version 1, so simulate and later steps of the plan see it; the in-memory kernel (`StoreVersion`, also used by
   its replay) and the PostgreSQL commit (`Project`) fold it from committed state; `KernelRebuild.Streams` and
   `KernelRebuild.RecordDirectoryRows` build the rows from the records, which is order-independent by construction
   (sorted keys, version = count), so a rebuild gives identical rows.
4. **Existing databases.** A directory registered on a database with records is built on first use like a newly
   registered synchronous projection (#271): its rows come from the stored records of the category, under the same
   ACCESS EXCLUSIVE lock on `stream`.

**Consequences.** Creating two projects of one company at the same time now conflicts on the directory row and one is
rerun (they did not conflict before); creating projects is rare enough. A close that read the directory reruns when a
project is created meanwhile, which is what the close needs. The row grows with the company's records of the category
and is rewritten on every create; for projects that is small. Another module that needs to go through all of its
records (inventory items for "cost pending") registers its own directory.

**Rolling deploys.** A directory is a synchronous projection, so it has the same limitation as every other one: while
app servers of the version before the directory and of the version with it run side by side, an old server creates
records without adding them to the row, and a close decided on a new server could miss them. So the two must not run
side by side, and since #826 the live release sees to it (ADR 0023 item 7): it asks the new version what its first start
would build and stops the old server first when that is anything. Where they did overlap, run
`NewDay.Server rebuild-projections` after the last old server has stopped: `RebuildProjectionsAsync` rebuilds the rows
from the records (spec period-close PC38, decision 16).
