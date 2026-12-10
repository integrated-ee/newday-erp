# Migration off — no component creates the kernel schema (#643)

**Goal.** A deployment migrates the database beforehand as the owner role (`NewDayDatabase.MigrateAsync`, the
`NewDay.Server migrate` job) and runs the server as the app role with `Database:MigrateOnStartup` off. Then the server
must never create or upgrade a table itself, or the app role would own tables wherever the job had not run yet. Today
`EventSubscriber` migrates the kernel schema on its first poll whatever the setting, and every module worker that
follows events (inventory and production costing, documents, email, inbox hand-on, e-invoicing, tax filing) starts one
at host start.

**Status.** Decided by the orchestrator, 9 Dec 2026 (delegation of 5 Nov; logged on #194). Touches the database-roles
security model: Villem reviews it with the PR. No change to what a host with migration on does.

**Issues.** #643; found on #630 (#549), whose number series index works around it by waiting for a kernel read.

Notation as in `docs/specs/slice-1.md`: **Given** state · **When** a host starts or a call · **Then** the outcome.
"Migration off" means `Database:MigrateOnStartup=false` (the kernel's `PostgresKernelOptions.MigrateOnFirstUse` false);
"migration on" is the default.

## Decisions

1. **The kernel makes the subscriber.** `PostgresKernel.Subscriber(string name)` returns an `EventSubscriber` for the
   kernel's database, catalog and personal-data keys that follows the kernel's migration setting, as
   `PostgresKernel.ReadModels` does for the projector. Before its first delivery it waits on the kernel's start check
   (the same one every kernel read passes: with migration on it migrates on first use; with it off it checks that the
   schema is current and otherwise throws, creating nothing).
2. **The constructor states it.** `EventSubscriber`'s constructor gains `bool migrateOnFirstUse = true` (the default
   keeps tests and tools that build a subscriber on their own database working). With false it never calls
   `KernelSchema.MigrateAsync`.
3. **Workers use the kernel's subscriber.** No code under `src/` outside `NewDay.Kernel` constructs `EventSubscriber`
   directly; every host worker calls `kernel.Subscriber(name)`. An architecture test enforces it.
4. **Waiting is retrying.** With migration off and the schema missing or old, a poll throws before it reads anything.
   The workers' loops already catch it, log it and back off; they keep trying until the schema exists or the host
   stops. The host does not fail to start because of it (today's behaviour; whether it should is open question 1).

## Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| MO1 | An empty database the server's role could create tables in (a superuser); migration off; dev seed off; SMTP and PDF renderer configured so the email and documents workers run | A host with every shipped module (`NewDay.Server.Distribution.Modules()`) starts, answers `/health`, and runs until every event-following worker (inventory and production costing, documents, email, both inbox hand-ons, e-invoicing send, tax filing, number series index) has logged its refused poll (the kernel's "run the migration first (NewDay.Server migrate)"), then stops | No `kernel_schema_version`, no `identity.tenants`, no relation in any non-system schema, and no schema besides `public` and the system schemas |
| MO2 | An empty database; migration on | A host with every shipped module starts and an event is committed (`company.create` through the host's kernel: in Testing the dev seed commits no kernel event) | The kernel schema exists; a subscriber of a module worker has delivered (its `subscriber_position` row exists) — as before |
| MO3 | An empty database; a kernel with `MigrateOnFirstUse` false | `kernel.Subscriber("x").PollAsync(...)` | Throws `InvalidOperationException` naming the migration (`NewDay.Server migrate`); no table exists afterwards; the handler was not called |
| MO4 | MO3's database after `KernelSchema.MigrateAsync` (as the owner), and a command committed | The same subscriber polls again | Delivers the event: waiting ends once the schema exists, without a new subscriber |
| MO5 | An empty database; a kernel with `MigrateOnFirstUse` true | `kernel.Subscriber("x").PollAsync(...)` | The schema is created and the poll returns 0, as `new EventSubscriber(...)` did before |
| MO6 | `new EventSubscriber(dataSource, catalog, "x", migrateOnFirstUse: false)` on an empty database | `PollAsync` | Throws; no table exists afterwards |
| MO7 | The assemblies under `src/` | The architecture test | Only `NewDay.Kernel` constructs `EventSubscriber` |
| MO8 | An app-role host on a migrated database (the existing `A_host_running_as_the_app_role_…` scenario) with every shipped module | Start, health, sign-in, stop | As today; every table is still the owner's |

## Not covered here

- The personal-data key store creates `personal_data_key` in the separate keys database on first use, whatever the
  setting. It is a different database with its own role question; it is listed for Villem (open question 2).
- Tenant-to-database routing (#266).

## Open questions for Villem

1. With migration off and the schema missing, should the host fail to start (fail fast) instead of its workers
   retrying with a logged error? Today they retry; this spec keeps that.
2. Should the keys database's table also be created only by the migration job when migration is off?
