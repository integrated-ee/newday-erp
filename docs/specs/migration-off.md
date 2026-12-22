# Migration off — no component creates the kernel schema (#643)

**Goal.** A deployment migrates the database beforehand as the owner role (`NewDayDatabase.MigrateAsync`, the
`NewDay.Server migrate` job) and runs the server as the app role with `Database:MigrateOnStartup` off. Then the server
must never create or upgrade a table itself, or the app role would own tables wherever the job had not run yet. Today
`EventSubscriber` migrates the kernel schema on its first poll whatever the setting, and every module worker that
follows events (inventory and production costing, documents, email, inbox hand-on, e-invoicing, tax filing) starts one
at host start.

**Status.** Decided by the orchestrator, 9 Dec 2026 (delegation of 5 Nov; logged on #194). Touches the database-roles
security model: Villem reviews it with the PR. No change to what a host with migration on does.

**Issues.** #643, #666 (amendment below); found on #630 (#549), whose number series index works around it by waiting for a kernel read.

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
   stops. In Development and Testing the host still starts (today's behaviour); elsewhere it fails to start
   (decision 5, Villem 9 Dec 2026, #666).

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

## Amendment: strict migration off (#666)

**Status.** Villem decided both open questions of the first batch on 9 Dec 2026 (#666, from #648). The choices his
decisions do not settle are taken the stricter way and marked *(stricter, for Villem)*; the PR lists them.

### Decisions

5. **Outside Development and Testing the host fails at start (Villem, 9 Dec 2026).** With migration off, before any
   hosted service starts (the web server and every worker included), the host checks that the database is migrated:
   the kernel schema is current (`KernelSchema.InstalledVersionAsync`), the identity tables exist (`identity.tenants`),
   the e-invoicing poll lease table exists, and with it the module's other tables (`receiver`, `receiver_sync` and
   `send_wait`; orchestrator, 22 Dec 2026, #84), and the personal-data key store exists, is not owned by the server's role
   and the server's role may read and write it (decision 7). If anything is
   missing the host does not start: `StartAsync` throws `DatabaseNotMigratedException` (an
   `InvalidOperationException`) whose message is the error text below, and the same text is logged at Critical. The
   check reads only catalogs and version rows; it creates, alters or grants nothing.
   - *Which environments.* The rule is decided by `IHostEnvironment.EnvironmentName` only, compared as ASP.NET Core
     compares names (case-insensitively, no trimming): exactly `Development` or `Testing` keep retrying; every other
     name fails, `Production`, `Staging`, an unset name (ASP.NET Core's default is `Production`) and any made-up name
     included. This is the rule of #449 (`OneTenantPerDatabase.IsDevelopmentLike`). *(stricter, for Villem: Staging
     and unknown names fail too, not only `Production`.)*
   - *Cannot be skipped.* The check runs in the hosts' starting phase (`IHostedLifecycleService.StartingAsync`), which
     completes for every lifecycle service before any `StartAsync` begins, so `HostOptions.ServicesStartConcurrently`
     (the host configuration key `servicesStartConcurrently`) does not let a worker or the web server start ahead of
     it. No configuration key turns it off. With migration on it does not run (the server migrates itself); without
     `ConnectionStrings:newday` there is no database and it does not run either. Guardrails the review checks: no
     other `IHostedLifecycleService` touches the database in `StartingAsync`, and no hosted service's constructor does
     database I/O (every hosted service is constructed before `StartingAsync`).
   - *Start timeout.* If `HostOptions.StartupTimeout` is shorter than the wait below, the start fails with the host's
     `OperationCanceledException` instead; either way the host does not start.
   - *Unreachable database.* Only these count as unreachable and are retried: socket and timeout errors, `57P03`
     (cannot connect now) and `53300` (too many connections). Then the check retries every few seconds for up to
     `Database:StartWaitSeconds` (default 180, the `migrate` job's own wait; 0 means one try) and fails the start with
     the same exception, naming the unreachable database. *(stricter, for Villem: an unknown state fails closed, as
     the tenancy guard does, instead of starting and retrying.)* Everything else fails at once, without waiting: a
     missing database (`3D000`) is its "does not exist" item; a failed sign-in (`28P01`, `28000`) and a refused
     connect (`42501`) are their own items (below). A database that is reachable but not migrated fails at once.
6. **Development and Testing keep retrying (Villem, 9 Dec 2026).** With migration off the same check runs there
   once (it never waits), logs one Warning with the same text when something is missing (or the database cannot be
   reached), and the host starts; the workers retry with their logged warnings as today (decision 4). Nothing is created.
7. **The key store is the migration job's (Villem, 9 Dec 2026).** With migration off, the server only checks that the
   key database and its `personal_data_key` table exist and never creates either, on first use or at start, in any
   environment.
   - `PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse)`: with `false`, the first use runs
     `PostgresPersonalDataKeyStore.EnsureCurrentAsync` instead of creating; a missing database or table throws
     `InvalidOperationException` naming the migration (`NewDay.Server migrate`) and the call does nothing else; once
     the job has run, the same instance works (no restart). `Open(connectionString)` keeps creating (migration on).
   - The host opens the store with `createOnFirstUse` = `Database:MigrateOnStartup`. Every default store in
     `NewDay.Kernel` follows the migration setting of whoever opens it: the internal `PersonalDataProtector.DefaultKeys`
     gains `createOnFirstUse`, used by `PostgresKernel` (its `MigrateOnFirstUse`, the
     connection-string constructor included), `ReadModelProjector` and `EventSubscriber` (their `migrateOnFirstUse`).
   - `PostgresPersonalDataKeyStore.MigrateAsync(ownerConnectionString)` creates the key database when it is missing
     (connecting to the server's `postgres` database, as today's first use does) and the table, safe to run
     repeatedly and concurrently.
   - `NewDayDatabase.MigrateAsync(owner, appRole, keysConnectionString)` (new overload; the existing
     `MigrateAsync(owner, appRole)` uses the default key database `{owner database}_keys` on the owner's server)
     migrates the key store as well, after the tenant database. With an app role it creates or updates the role on
     the key server too (same name and password; the same statement as on the tenant server, so a separate server
     works) and grants it only: `CONNECT` on the key database, `USAGE` on its `public` schema, `SELECT, INSERT,
     UPDATE` on `personal_data_key`. It revokes `CREATE` on that `public` schema, and `CONNECT` and `TEMPORARY` on the
     key database, from `PUBLIC` and (`CREATE`, `TEMPORARY`) from the role (the key database is ours alone). *(stricter, for Villem: no `DELETE` and no
     `TRUNCATE`: the store never deletes, erasure writes a tombstone.)*
   - *Always.* The revokes from `PUBLIC` on the key database (`CONNECT`, `TEMPORARY`, `CREATE` on `public`) are made
     with or without an app role, where the job may make them.
   - *Existing installations.* Before this change the server created the key store itself, so on every installation
     so far the app role owns `personal_data_key` (and possibly the key database or its `public` schema). The job
     checks the owners of the key database, of its `public` schema and of `personal_data_key`; for each that the app
     role owns it takes ownership in one transaction: `GRANT <app role> TO current_user`, `ALTER … OWNER TO
     current_user`, `REVOKE <app role> FROM current_user` (the owner created the app role, so it may do this). Only
     if that is refused does it stop, with an error naming the object and its owner, granting nothing. Then it
     revokes what the app role must not have (above), whatever was granted before (e.g. `infra/live`'s `dbinit`
     `CREATE` on `public`). Without an app role the job takes over nothing.
   - *Order and verification.* The takeover runs before the key table is created (creating needs `CREATE` on a
     `public` the app role may own). After the grants and revokes, in the same transaction, the job checks the app
     role's effective rights: no `CREATE` on the key database's `public`, no `TEMPORARY` on the key database (except `PUBLIC`'s default on a key
     database the job does not own, MO24c; a `TEMPORARY` granted to the role or a role it belongs to is always a leftover), no
     `DELETE` or `TRUNCATE` on `personal_data_key`, and `SELECT, INSERT, UPDATE` held. A leftover right (for example one
     granted by another role, which a `REVOKE` by the job cannot remove) stops the job with an error naming the right
     and the database. A refusal on the key database leaves the tenant database's grants of the same run in place
     (rerunning is safe); the error says so.
   - *Managed servers.* The job accepts an existing key database whoever owns it (on Azure the platform creates it,
     owned by a group role). It needs ownership of it or the grant option, and `CREATE` on its `public`; it creates
     the database only when it is missing, which needs `CREATEDB`. A missing privilege stops the job with an error
     naming the database and the privilege (never a connection string).
   - *One role lock.* Roles are shared by the whole server but advisory locks are per database: the job runs the key
     database step while it still holds the tenant database's role lock, and takes the same lock in the key database
     too, so concurrent jobs never update the role row at the same time.
   - `NewDay.Server migrate` reads the owner's connection to the key database from `Migrate:KeysConnectionString`
     (the job's own key; the server's `PersonalData:KeysConnectionString` is the app role's, and the two must not be
     confused when apps share settings); empty means the default `{database}_keys` on the owner's server. The job
     refuses when that connection's user is `Database:AppRole`.
8. **The message.** The text names what is missing and never a connection string, user or password. The logged
   inner exception of an unreachable database may carry the server's host and port (Npgsql's text), never a password;
   the sign-in and connect items carry no inner exception (PostgreSQL's text names the user). A permission error while
   the check reads (for example no `USAGE` on the `identity` schema) is reported as the matching item, never as a raw
   database error. The job refuses a key connection that names the tenant database itself, or names no user.

### Error text

Logged and thrown in English (the base language; host start errors are not localised at run time). The Estonian text
is the operator documentation's (`docs/system/components/Host.md`).

- en: `The database is not migrated for this server: {missing}. Database:MigrateOnStartup is off, so the server
  creates no tables or databases itself. Run the migration first (NewDay.Server migrate), then start the server
  again.`
- et: `Andmebaas pole selle serveri jaoks migreeritud: {missing}. Database:MigrateOnStartup on välja lülitatud, seega
  server ise tabeleid ega andmebaase ei loo. Käivita kõigepealt migratsioon (NewDay.Server migrate) ja seejärel
  server uuesti.`

`{missing}` is a `; `-separated list of these items, in this order (only those that apply):

| Item | en | et |
| --- | --- | --- |
| unreachable | `the database {name} cannot be reached` | `andmebaasiga {name} ei saa ühendust` |
| tenant database missing | `the database {name} does not exist` | `andmebaasi {name} pole` |
| kernel schema missing | `the kernel schema does not exist` | `kerneli skeemi pole` |
| kernel schema old | `the kernel schema is version {installed}, this server needs {current}` | `kerneli skeem on versioonis {installed}, see server vajab versiooni {current}` |
| kernel schema newer | `the kernel schema is version {installed}, newer than this server ({current})` | `kerneli skeem on versioonis {installed}, uuem kui see server ({current})` |
| identity | `the identity tables do not exist` | `identiteedi tabeleid pole` |
| e-invoicing | `the e-invoicing poll lease table does not exist` | `e-arvete päringulukkude tabelit pole` |
| e-invoicing, a later table (#84; only when the poll lease table exists, one item each) | `the table {table} does not exist` | `tabelit {table} pole` |
| key database | `the personal-data key database {name} does not exist` | `isikuandmete võtmete andmebaasi {name} pole` |
| sign-in | `the server's role cannot sign in to {name}` | `serveri roll ei saa andmebaasi {name} sisse logida` |
| connect | `the server's role may not connect to {name}` | `serveri rollil pole õigust andmebaasiga {name} ühenduda` |
| key table | `the personal-data key table does not exist` | `isikuandmete võtmete tabelit pole` |
| key table owner | `the personal-data key table is owned by the server's role` | `isikuandmete võtmete tabel kuulub serveri rollile` |
| key table rights | `the server's role cannot read and write the personal-data key table` | `serveri roll ei saa isikuandmete võtmete tabelit lugeda ja kirjutada` |

`{name}` is the database name only. The rights item is `has_table_privilege(current_user, 'personal_data_key',
'SELECT, INSERT, UPDATE')` false. `DatabaseNotMigratedException.Missing` holds the items (English).

### Public signatures

```csharp
namespace NewDay.Host;
public sealed class DatabaseNotMigratedException : InvalidOperationException
{
    public IReadOnlyList<string> Missing { get; }   // the {missing} items, English
}
public static partial class NewDayDatabase
{
    public static Task MigrateAsync(NpgsqlDataSource owner, DatabaseAppRole? appRole = null, CancellationToken cancellationToken = default);
    public static Task MigrateAsync(NpgsqlDataSource owner, DatabaseAppRole? appRole, string? keysConnectionString, CancellationToken cancellationToken = default);
    /// Throws DatabaseNotMigratedException listing every missing item; creates nothing.
    public static Task EnsureMigratedAsync(NpgsqlDataSource database, string keysConnectionString, CancellationToken cancellationToken = default);
}
public static partial class NewDayHost
{
    public const string StartWaitSecondsKey = "Database:StartWaitSeconds";
}

namespace NewDay.Kernel.Postgres;
public sealed class PostgresPersonalDataKeyStore
{
    public static PostgresPersonalDataKeyStore Open(string connectionString);                         // creates on first use
    public static PostgresPersonalDataKeyStore Open(string connectionString, bool createOnFirstUse);
    public static Task MigrateAsync(string ownerConnectionString, CancellationToken cancellationToken = default);
    public static Task EnsureCurrentAsync(string connectionString, CancellationToken cancellationToken = default);
}
public static class KernelSchema
{
    public static Task<int?> InstalledVersionAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default); // null: no kernel schema
}
```

### Scenarios

"Deployed" means an environment other than Development and Testing. Tests in any environment other than
Development, Testing and Staging configure Entra ID: the host refuses those without it in `UseNewDayIdentity`
(before start), so a `DatabaseNotMigratedException` from `StartAsync` proves this check. "Job" is `NewDayDatabase.MigrateAsync` as
the owner with an app role.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MO9 | An empty database the server's role could create tables and databases in (a superuser); migration off; environment `Production` | The host starts | `StartAsync` throws `DatabaseNotMigratedException`; its message contains `NewDay.Server migrate` and the kernel, identity, e-invoicing and key database items; no table, no non-system schema, and no key database exist afterwards; no request was served (the check ran before the web server started) |
| MO10 | As MO9 with the environment `Staging`, `production`, `Prod-EU`, or unset (no `--environment`, no `ASPNETCORE_ENVIRONMENT`/`DOTNET_ENVIRONMENT`) | The host starts | Fails as MO9 |
| MO11 | As MO9 with `--servicesStartConcurrently=true` and every shipped module | The host starts | Fails as MO9; no worker logged a poll and nothing was created |
| MO12 | A database the job migrated, then as the owner one piece removed: the identity schema dropped / the poll lease table dropped / the key table dropped / the key database dropped / `kernel_schema_version` set to an older version / the key table's ownership given to the app role / the app role's rights on the key table revoked / the app role's `CONNECT` on the key database revoked | A `Production` host as the app role with migration off starts | Fails with exactly that item in `Missing`, and the matching text in the message; nothing is created or changed (the removed piece is still missing, the version row unchanged) |
| MO13 | The tenant database's port closed (nothing listening); `Production`; `Database:StartWaitSeconds=1` | The host starts | Fails within a few seconds with the unreachable item naming the database first (an item for the default key database on the same server may follow); no password or connection string in the message or the logs |
| MO14 | A database the job migrated (key store included); `Production` (Entra configured) and `Staging`; the app role; migration off | Start, `/health`, stop | Starts; health OK; every table in the tenant and key databases is the owner's |
| MO15 | An empty database (superuser); migration off; environment `Development` and `Testing` (and `testing`) | The host starts and runs until a worker logged its refused poll | Starts; exactly one Warning from the check with the error text; `/health` answers; nothing created, no key database |
| MO16 | Migration on (default); an empty database; `Development` and `Testing` | The host starts and a `company.create` commits | As today: the kernel schema and identity tables exist (self-migration unchanged); the key store is still created on first personal-data use as today (not asserted after `company.create`); no start-check warning |
| MO17 | A database the job migrated (key store included); the app role; migration off; `Testing` | A command that seals a person's personal data is committed through the host (REST as the dev admin), then the subject's data is read back (export or the record) | Succeeds; a `personal_data_key` row exists for the subject; every table in both databases is still the owner's; as the app role, `DELETE FROM personal_data_key`, `CREATE TABLE` in the key database's `public` and `CREATE TEMP TABLE` are refused |
| MO18 | A tenant database the job migrated, but its key database missing (dropped as the owner); `Testing`; the app role; migration off | The host starts; a personal-data command is sent | The host starts (decision 6) with the Warning naming the key database; the command fails, the error naming the migration; the key database still does not exist |
| MO19 | `PostgresPersonalDataKeyStore.Open(cs, createOnFirstUse: false)` on a missing database, then on an existing database without the table | `GetOrCreateAsync`, `FindAsync`, the synchronous lookup | Each throws `InvalidOperationException` naming `NewDay.Server migrate`; neither the database nor the table exists afterwards |
| MO20 | MO19's store, then `PostgresPersonalDataKeyStore.MigrateAsync` as the owner | The same instance is used again | It works: a key is created and found |
| MO21 | `new PostgresKernel(connectionString, catalog, options with MigrateOnFirstUse = false)` on a migrated tenant database whose default key database is missing; and `new EventSubscriber(..., migrateOnFirstUse: false)` without explicit keys likewise | A command that seals personal data | Fails naming the migration; the key database is not created |
| MO22 | `Open(cs)` (create on first use) on a missing database | First use | As today: the database and table are created |
| MO23 | An empty cluster | `NewDayDatabase.MigrateAsync(owner, role)` twice, and twice concurrently; and the overload with a key connection string naming another database | The key database (default `{db}_keys`, or the named one) and its table exist, owned by the owner; the role has exactly `CONNECT` on it, `USAGE` on its `public`, `SELECT, INSERT, UPDATE` on `personal_data_key`, no `CREATE` on `public`, no `TEMPORARY` |
| MO24 | A key database the app role created as before this change (the app role owns `personal_data_key`; `CREATE` granted to it on `public`), the owner a non-superuser that created the app role | The job | The owner now owns the table; the app role has exactly MO23's rights (no `CREATE` on `public`); a host as the app role in `Staging` starts (MO14) |
| MO24b | As MO24, but the server refuses the takeover (the owner role is `NOINHERIT`, so with the membership it still may not `ALTER … OWNER`; on PostgreSQL 16+ a role that creates another is already its member, so a circular grant cannot be set up) | The job | Fails with an error naming `personal_data_key` and its owner; no grant or revoke was applied |
| MO24e | A key database owned by the app role (its `public` too, as `pg_database_owner`), without `personal_data_key`; the owner created the app role and has `CREATEDB` | The job | The owner owns the key database and the table; the app role has exactly MO23's rights |
| MO24f | A key database owned by a platform role that granted the app role `CREATE` on `public` itself (the job's revoke cannot remove it) | The job | Fails with an error naming the `CREATE` right on `public` and the key database |
| MO24g | As MO24f, but the platform role grants the app role `TEMPORARY` on the key database directly (`PUBLIC` keeps its default) | The job | Fails with an error naming `TEMPORARY` and the key database |
| MO24c | A non-superuser owner without `CREATEDB`, and a key database that already exists, owned by another role that granted the owner `CREATE` on its `public` and the grant option on the database (Azure-like) | The job | Succeeds: table created; the app role's own rights as MO23 (PUBLIC's default rights on a database the job does not own stay as they are: only the database's owner can revoke them, and the job does not fail on it). With the key database missing instead: fails naming the database and `CREATEDB` |
| MO24d | The job run without an app role (owner only) | Then a `Staging` host as an app role created separately with only tenant-database grants | Fails to start with the connect item (the job always revokes `CONNECT` from `PUBLIC`) |
| MO25 | `NewDay.Server migrate` with `Migrate:KeysConnectionString` set (owner on another database) | The job runs | That database gets the store and grants; the default `{db}_keys` is not created. With its user equal to `Database:AppRole`, the job refuses before changing anything |
| MO12b | A database the job migrated, then the app role's `USAGE` on the `identity` schema revoked | A `Production` host as the app role starts | Fails with `DatabaseNotMigratedException` whose items include the identity item; no raw `PostgresException` |
| MO26 | A migrated tenant database; the key database's connection points at a closed port; `Production`; `Database:StartWaitSeconds=1` | The host starts | Fails with the unreachable item naming the key database |
| MO27 | A wrong password for the server's role; `Production`; `Database:StartWaitSeconds=60` | The host starts | Fails at once (well under 60 s) with the sign-in item for the tenant database first (the default key database's may follow) |
| MO28 | No `ConnectionStrings:newday`; `Production` with Entra configured; migration off | The host starts | Starts (no database, no check) as today |

## Not covered here

- Tenant-to-database routing (#266).
- Whether the server's role owning tables in the tenant database should also fail the start (only the key table is
  checked here; open question 4, #673).
- Infra: `dev` and `live` run `Staging`, so they now fail at start until `migrate` has run: the deploy must run the
  job before the server first starts (`infra/dev` starts the server first today; `infra/live` orders it, #668). The
  first `migrate` after this change takes over the app-owned key table (decision 7); `infra/live`'s `dbinit` job and
  its `CREATE` grant go (the job revokes it).

## Open questions for Villem

1. ~~Fail fast?~~ Decided 9 Dec 2026: decisions 5 and 6.
2. ~~Key store created only by the job?~~ Decided 9 Dec 2026: decision 7.
3. The *(stricter, for Villem)* choices above: Staging and unknown environment names fail; an unreachable database
   fails the start after `Database:StartWaitSeconds`; the app role gets no `DELETE` on the key table; the key
   database's `CONNECT` is revoked from `PUBLIC`; the job's key connection has its own key `Migrate:KeysConnectionString`.
4. Should the start check also fail when the server's role owns any table in the tenant database (not only the key
   table)? Recommendation: yes, as a follow-up (#673).
