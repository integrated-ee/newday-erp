using System.Globalization;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// The kernel's tables in a tenant database, created and upgraded by <see cref="MigrateAsync(NpgsqlDataSource, CancellationToken)"/>.
/// Only the kernel writes them (design rule 1).
/// <list type="table">
/// <item><term><c>event</c></term><description>The event store and transactional outbox: <c>position</c> (bigserial),
/// <c>tx_id</c> (xid8 of the writing transaction), <c>category</c>, <c>key</c>, <c>version</c>, <c>contract_name</c>,
/// <c>schema_version</c>, <c>data</c> (jsonb), <c>command_id</c>, <c>company</c>, <c>actor_id</c>, <c>actor_kind</c>,
/// <c>correlation_id</c>, <c>committed_at</c>. Unique per (category, key, version). Append-only.</description></item>
/// <item><term><c>stream</c></term><description>Projection rows: <c>category</c>, <c>key</c> (<c>COLLATE "C"</c> since schema 19, so a page of a category in code point order is a range of the primary key), <c>version</c>, <c>state</c> (jsonb).</description></item>
/// <item><term><c>plan_log</c>, <c>command_log</c></term><description>Committed plans and commands with their idempotency fingerprints (<c>step_no</c> from 1; <c>audit_record.step</c> counts from 0, as <see cref="AuditRecord.Step"/>). Append-only.</description></item>
/// <item><term><c>journal_entry</c></term><description><c>id</c> (bigserial), <c>tx_id</c> (forced to the inserting transaction),
/// <c>command_id</c>, <c>company</c>, <c>entry_no</c> (default 1), <c>posting_date</c>, <c>document_no</c>, <c>description</c>,
/// <c>currency</c>, <c>currency_decimals</c> (default 2), <c>committed_at</c> (default now), <c>closing</c> (default false: a closing
/// entry, docs/specs/year-end-close.md), <c>kind</c> (null, or the entry's kind as the posting module names it, ADR 0044; a
/// <c>CHECK</c> refuses a malformed one). Append-only.</description></item>
/// <item><term><c>journal_line</c></term><description><c>entry_id</c>, <c>line_no</c>, <c>account</c>, <c>amount</c>,
/// <c>global_dim_1</c> … <c>global_dim_4</c>, <c>dimension_set_id</c> (default 0), <c>ledger</c>, <c>vat_date</c>,
/// <c>source_amount</c>, <c>source_currency</c>, <c>source_decimals</c>, <c>description</c>, <c>party_kind</c>, <c>party_id</c>, <c>stock_item</c>, <c>stock_location</c> (both null or both set), <c>cost_object_kind</c>, <c>cost_object_id</c>, <c>earlier_sale</c> (default false). Append-only; lines may be
/// added only by the transaction that created their entry, before its balance check. A deferred constraint
/// trigger (<see cref="BalancedConstraint"/>) refuses at COMMIT an entry without lines or whose lines do not
/// sum to zero per ledger.</description></item>
/// <item><term><c>audit_record</c></term><description>One audit record per committed command (unique <c>command_id</c>), written in the commit transaction, with <c>warnings</c> (jsonb: the step's warnings, <c>[]</c> when none, NULL when committed before migration 13). Append-only.</description></item>
/// <item><term><c>number_series</c></term><description>Per company and code: <c>prefix</c>, <c>width</c>, <c>last_sequence</c>; the counter only moves forward.</description></item>
/// <item><term><c>subscriber_position</c></term><description>Each subscriber's cursor: <c>name</c>, <c>tx_id</c>, <c>position</c>.</description></item>
/// <item><term><c>record_version</c></term><description>The change log of versioned master data: every version of every record (<c>category</c>, <c>key</c>, <c>version</c>, <c>state</c>, <c>command_id</c>, <c>company</c>, <c>committed_at</c>); the current version is also the record's <c>stream</c> row. Append-only.</description></item>
/// <item><term><c>projection_row_version</c></term><description>Every version of the rows of the synchronous projections that keep their versions (ADR 0036): <c>category</c>, <c>key</c>, <c>version</c>, <c>state</c>; the current version is also the row's <c>stream</c> row. Append-only.</description></item>
/// <item><term><c>read_model</c>, <c>read_model_row</c></term><description>Asynchronous read models: each one's definition version, cursor and last error, and its rows (<c>model</c>, <c>key</c>, <c>data</c>).</description></item>
/// <item><term><c>list_index_entry</c>, <c>list_index</c></term><description>List indexes (<c>IModuleBuilder.ListIndex</c>): one row per entry of a state (<c>index_name</c>, <c>partition</c>, <c>sort_key</c>, <c>category</c>, <c>key</c>), written in the commit of the state; and the indexes built so far, with their category and definition version.</description></item>
/// <item><term><c>sync_projection</c></term><description>The synchronous projection categories folded from the event log so far (<c>category</c>, <c>built_at</c>); a category registered later, or one whose <c>built_at</c> is <c>-infinity</c> (marked for a refold, schemas 16 and 17), is folded on the kernel's first use.</description></item>
/// <item><term><c>account_period_balance</c></term><description>The balance projection (#303, ADR 0029): per <c>company</c>, <c>account</c>,
/// <c>period</c> (the first day of a calendar month), <c>global_dim_1</c> … <c>global_dim_4</c> and <c>closing</c> (the lines of closing
/// entries apart, #71), the <c>debit</c> and <c>credit</c>
/// movements of the primary ledger, kept in the commit of every posting. Derived from <c>journal_line</c> and rebuildable
/// (<see cref="PostgresKernel.RebuildAccountBalancesAsync"/>), so it has no append-only trigger.</description></item>
/// <item><term><c>journal_line_by_account</c></term><description>The G/L detail's keyset index (#303, ADR 0029): one row per primary-ledger
/// line (<c>company</c>, <c>account</c>, <c>posting_date</c>, <c>entry_id</c>, <c>line_no</c>), written with the line, so a page in account,
/// date, sequence, index order reads about its own lines; <c>journal_line</c> itself is unchanged. Append-only like the lines it indexes;
/// <see cref="PostgresKernel.RebuildAccountBalancesAsync"/>, run as the tables' owner, adds rows a line lacks and removes rows no line has.</description></item>
/// </list>
/// UPDATE, DELETE and TRUNCATE on the append-only tables (<c>event</c>, <c>plan_log</c>, <c>command_log</c>,
/// <c>journal_entry</c>, <c>journal_line</c>, <c>journal_line_by_account</c>, <c>audit_record</c>, <c>record_version</c>, <c>projection_row_version</c>) fail with SQLSTATE <c>23001</c> (restrict_violation).
/// The role the application runs as should not own these tables (an owner can disable triggers):
/// migrate with an owner role, then run the kernel with <see cref="PostgresKernelOptions.MigrateOnFirstUse"/> off.
/// </summary>
public static class KernelSchema
{
    /// <summary>The constraint name reported when an entry does not balance at COMMIT (SQLSTATE 23514, check_violation).</summary>
    public const string BalancedConstraint = "journal_entry_balanced";

    /// <summary>The constraint name reported when a line is added to an entry that is already posted or checked (SQLSTATE 23001).</summary>
    public const string ClosedEntryConstraint = "journal_entry_closed";

    /// <summary>The schema version <see cref="MigrateAsync(NpgsqlDataSource, CancellationToken)"/> brings a database to (the number of migrations).</summary>
    /// <remarks>The mark of the <c>pd2:</c> form (#811) is the last migration; merged after another one, only this number moves.</remarks>
    public const int CurrentVersion = 21;

    /// <summary>Serialises migrations of one database (an advisory lock key no stream or series hashes to in practice).</summary>
    private const long MigrationLock = 0x4E44_4B53_4348_454D; // "NDKSCHEM"

    /// <summary>The timeouts the transaction-counter catch-up turns off for its session while it runs (#430).</summary>
    private const string BurnTimeouts = "'statement_timeout', 'transaction_timeout'";

    private static readonly string[] Migrations =
    [
        // 1: event store, projections, idempotency logs, journal with its guards, number series, subscribers.
        """
        CREATE TABLE plan_log (
            plan_id uuid PRIMARY KEY,
            fingerprint text NOT NULL,
            tenant uuid NOT NULL,
            company uuid NOT NULL,
            actor_id text NOT NULL,
            actor_kind text NOT NULL,
            correlation_id uuid,
            committed_at timestamptz NOT NULL);

        CREATE TABLE command_log (
            command_id uuid PRIMARY KEY,
            plan_id uuid NOT NULL REFERENCES plan_log,
            step_no int NOT NULL,
            contract_name text NOT NULL,
            command jsonb NOT NULL,
            fingerprint text NOT NULL,
            numbers jsonb NOT NULL,
            committed_at timestamptz NOT NULL,
            UNIQUE (plan_id, step_no));

        -- tx_id orders delivery: subscribers read only below the oldest transaction still in flight.
        CREATE TABLE event (
            position bigserial PRIMARY KEY,
            tx_id xid8 NOT NULL DEFAULT pg_current_xact_id(),
            category text NOT NULL,
            key text NOT NULL,
            version bigint NOT NULL CHECK (version > 0),
            contract_name text NOT NULL,
            schema_version int NOT NULL DEFAULT 1,
            data jsonb NOT NULL,
            command_id uuid NOT NULL,
            company uuid NOT NULL,
            actor_id text NOT NULL,
            actor_kind text NOT NULL,
            correlation_id uuid,
            committed_at timestamptz NOT NULL,
            UNIQUE (category, key, version));
        CREATE INDEX event_delivery ON event (tx_id, position);
        CREATE INDEX event_command ON event (command_id);

        CREATE TABLE stream (
            category text NOT NULL,
            key text NOT NULL,
            version bigint NOT NULL,
            state jsonb,
            PRIMARY KEY (category, key));

        CREATE TABLE journal_entry (
            id bigserial PRIMARY KEY,
            tx_id xid8 NOT NULL DEFAULT pg_current_xact_id(),
            command_id uuid NOT NULL,
            company uuid NOT NULL,
            entry_no int NOT NULL DEFAULT 1,
            posting_date date NOT NULL,
            document_no text,
            description text,
            currency text NOT NULL,
            currency_decimals int NOT NULL DEFAULT 2,
            committed_at timestamptz NOT NULL DEFAULT clock_timestamp());
        CREATE INDEX journal_entry_command ON journal_entry (command_id);
        CREATE INDEX journal_entry_document ON journal_entry (company, document_no) WHERE document_no IS NOT NULL;
        CREATE INDEX journal_entry_date ON journal_entry (company, posting_date);

        CREATE TABLE journal_line (
            entry_id bigint NOT NULL REFERENCES journal_entry,
            line_no int NOT NULL,
            account text NOT NULL,
            amount numeric NOT NULL,
            global_dim_1 text,
            global_dim_2 text,
            global_dim_3 text,
            global_dim_4 text,
            dimension_set_id bigint NOT NULL DEFAULT 0,
            ledger text,
            vat_date date,
            source_amount numeric,
            source_currency text,
            source_decimals int,
            description text,
            party_kind text,
            party_id text,
            CHECK ((party_kind IS NULL) = (party_id IS NULL)),
            PRIMARY KEY (entry_id, line_no));
        CREATE INDEX journal_line_account ON journal_line (account);
        CREATE INDEX journal_line_party ON journal_line (party_kind, party_id) WHERE party_kind IS NOT NULL;

        -- One audit record per committed command, written in the commit transaction (ADR 0002 audit).
        CREATE TABLE audit_record (
            id bigserial PRIMARY KEY,
            command_id uuid NOT NULL UNIQUE,
            plan_id uuid NOT NULL,
            step int NOT NULL,
            command_name text NOT NULL,
            command jsonb NOT NULL,
            tenant uuid NOT NULL,
            company uuid NOT NULL,
            actor jsonb NOT NULL,
            on_behalf_of jsonb,
            correlation_id uuid,
            committed_at timestamptz NOT NULL,
            provenance jsonb NOT NULL,
            policy_decisions jsonb NOT NULL,
            reads jsonb NOT NULL,
            numbers jsonb NOT NULL);

        CREATE TABLE number_series (
            company uuid NOT NULL,
            code text NOT NULL,
            prefix text NOT NULL,
            width int NOT NULL,
            last_sequence bigint NOT NULL CHECK (last_sequence >= 0),
            PRIMARY KEY (company, code));

        CREATE TABLE subscriber_position (
            name text PRIMARY KEY,
            tx_id xid8 NOT NULL,
            position bigint NOT NULL,
            updated_at timestamptz NOT NULL);

        -- Append-only. Statement-level, so it fires even when no row matches.
        CREATE FUNCTION kernel_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION '% is append-only: % refused', TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
        END $$;
        CREATE TRIGGER event_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON event
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();
        CREATE TRIGGER plan_log_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON plan_log
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();
        CREATE TRIGGER command_log_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON command_log
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();
        CREATE TRIGGER journal_entry_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON journal_entry
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();
        CREATE TRIGGER journal_line_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON journal_line
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();
        CREATE TRIGGER audit_record_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON audit_record
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();

        -- An event's tx_id orders subscriber delivery, so it is always the inserting transaction's.
        CREATE FUNCTION event_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            NEW.tx_id := pg_current_xact_id();
            RETURN NEW;
        END $$;
        CREATE TRIGGER event_stamp BEFORE INSERT ON event
            FOR EACH ROW EXECUTE FUNCTION event_stamp();

        -- A series' counter only moves forward and its definition never changes: a last line of
        -- defence for gapless, unique numbers.
        CREATE FUNCTION number_series_forward() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW.company <> OLD.company OR NEW.code <> OLD.code OR NEW.prefix <> OLD.prefix OR NEW.width <> OLD.width
               OR NEW.last_sequence < OLD.last_sequence THEN
                RAISE EXCEPTION 'number series %/% may only move its last sequence forward', OLD.company, OLD.code
                    USING ERRCODE = 'restrict_violation';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER number_series_forward BEFORE UPDATE ON number_series
            FOR EACH ROW EXECUTE FUNCTION number_series_forward();
        CREATE TRIGGER number_series_no_delete BEFORE DELETE OR TRUNCATE ON number_series
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();

        -- Each entry records the transaction that created it (64-bit, top-level, forced).
        CREATE FUNCTION journal_entry_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            NEW.tx_id := pg_current_xact_id();
            RETURN NEW;
        END $$;
        CREATE TRIGGER journal_entry_stamp BEFORE INSERT ON journal_entry
            FOR EACH ROW EXECUTE FUNCTION journal_entry_stamp();

        -- An entry is closed once posted or checked: lines may be added only by the transaction that
        -- created the entry, and only until its balance check has run (which SET CONSTRAINTS ... IMMEDIATE
        -- can bring forward). The check records the highest entry id it passed in this transaction; ids
        -- only grow, so every entry created later is still open.
        CREATE FUNCTION journal_line_entry_open() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM journal_entry WHERE id = NEW.entry_id AND tx_id = pg_current_xact_id())
               OR NEW.entry_id <= coalesce(nullif(current_setting('newday.checked_upto', true), '')::bigint, -1) THEN
                RAISE EXCEPTION 'journal entry % is closed (posted, or already checked); post a new entry instead', NEW.entry_id
                    USING ERRCODE = 'restrict_violation', CONSTRAINT = 'journal_entry_closed';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER journal_line_entry_open BEFORE INSERT ON journal_line
            FOR EACH ROW EXECUTE FUNCTION journal_line_entry_open();

        -- So checking each new entry once covers every line: it must have lines and sum to zero per
        -- ledger. Deferred to COMMIT, so lines may arrive in any order within the transaction.
        CREATE FUNCTION journal_entry_balanced() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_lines int;
            v_ledger text;
            v_total numeric;
        BEGIN
            SELECT count(*) INTO v_lines FROM journal_line WHERE entry_id = NEW.id;
            IF v_lines = 0 THEN
                RAISE EXCEPTION 'journal entry % has no lines', NEW.id
                    USING ERRCODE = 'check_violation', CONSTRAINT = 'journal_entry_balanced';
            END IF;
            SELECT ledger, sum(amount) INTO v_ledger, v_total FROM journal_line WHERE entry_id = NEW.id
                GROUP BY ledger HAVING sum(amount) <> 0 LIMIT 1;
            IF FOUND THEN
                RAISE EXCEPTION 'journal entry % is not balanced: ledger % sums to %', NEW.id, coalesce(v_ledger, 'primary'), v_total
                    USING ERRCODE = 'check_violation', CONSTRAINT = 'journal_entry_balanced';
            END IF;
            PERFORM set_config('newday.checked_upto',
                greatest(NEW.id, coalesce(nullif(current_setting('newday.checked_upto', true), '')::bigint, -1))::text, true);
            RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER journal_entry_balanced AFTER INSERT ON journal_entry
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION journal_entry_balanced();
        """,

        // 2: versioned master data (the change log) and asynchronous read models (ADR 0006).
        """
        -- Every version of every master-data record; the current one is also the record's stream row.
        CREATE TABLE record_version (
            id bigserial UNIQUE,
            category text NOT NULL,
            key text NOT NULL,
            version bigint NOT NULL CHECK (version > 0),
            state jsonb NOT NULL,
            command_id uuid NOT NULL,
            company uuid NOT NULL,
            committed_at timestamptz NOT NULL,
            PRIMARY KEY (category, key, version));
        CREATE INDEX record_version_command ON record_version (command_id);
        CREATE TRIGGER record_version_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON record_version
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();

        -- Each read model's definition version and cursor (as subscriber_position), and its rows.
        CREATE TABLE read_model (
            name text PRIMARY KEY,
            version int NOT NULL,
            tx_id xid8 NOT NULL,
            position bigint NOT NULL,
            error text,
            updated_at timestamptz NOT NULL);

        CREATE TABLE read_model_row (
            model text NOT NULL,
            key text COLLATE "C" NOT NULL,
            data jsonb NOT NULL,
            PRIMARY KEY (model, key));
        """,

        // 3: how the person behind the actor proved who they are (the provider's amr), on every audit record (#46).
        """
        ALTER TABLE audit_record ADD COLUMN authentication_methods jsonb;
        """,

        // 4: list indexes (docs/specs/paged-read-models.md, ADR 0015). Entries are written in the commit of their state;
        // a page is one range of the primary key. list_index records which indexes (at which definition version) have
        // been built from the stream rows; sync_projection which synchronous projection categories have been folded from
        // the event log, so a category registered on a database with history is folded once before commits keep it.
        // The scheduler's run history moved from the asynchronous read model schedule.runs to the synchronous projection
        // schedule.run-row (folded from the log on first use), so the old read model's rows go.
        // list_index.category holds what an index was built from: its category, and for an index keyed by the company
        // collation (docs/specs/list-usability-2.md section 7, #327) `{category}|collation:{fingerprint}` while a collation
        // provider is installed (ModuleCatalog.CollationFingerprint; ADR 0015 item 4), then `|keys:{ListKeys.FormatVersion}`
        // (personal-data decision 13, #752). A different value rebuilds the index.
        """
        CREATE TABLE list_index_entry (
            index_name text NOT NULL,
            partition text COLLATE "C" NOT NULL,
            sort_key text COLLATE "C" NOT NULL,
            category text NOT NULL,
            key text COLLATE "C" NOT NULL,
            PRIMARY KEY (index_name, partition, sort_key, key),
            CHECK (partition <> '' AND sort_key <> ''));
        CREATE INDEX list_index_entry_stream ON list_index_entry (category, key);

        CREATE TABLE list_index (
            name text PRIMARY KEY,
            category text NOT NULL,
            version int NOT NULL CHECK (version > 0),
            built_at timestamptz NOT NULL);

        CREATE TABLE sync_projection (
            category text PRIMARY KEY,
            built_at timestamptz NOT NULL);

        DELETE FROM read_model_row WHERE model = 'schedule.runs';
        DELETE FROM read_model WHERE name = 'schedule.runs';
        """,

        // 5: which steps a sync reactor added, so a command retried in a new plan returns its follow-ups too (spec services J51).
        """
        ALTER TABLE command_log ADD COLUMN IF NOT EXISTS follow_up boolean NOT NULL DEFAULT false;
        """,

        // 6: personal data (#51, ADR 0024). Personal texts are sealed from here on, so a database with data written before
        // refuses to migrate (PersonalDataMigrationException). personal_data_reference: which commands named which subject
        // (their entries are the subject's books); erasure_log_head: the erasure log head this database last wrote;
        // erasure_log_pending: the entries an erasing commit is about to append; masked fingerprints compare retries that
        // name an erased subject on their other members only.
        """
        CREATE TABLE IF NOT EXISTS personal_data_reference (
            subject text NOT NULL,
            command_id uuid NOT NULL,
            PRIMARY KEY (subject, command_id));

        CREATE TABLE IF NOT EXISTS erasure_log_head (
            tenant uuid PRIMARY KEY,
            count bigint NOT NULL,
            hash text NOT NULL);

        CREATE TABLE IF NOT EXISTS erasure_log_pending (
            seq bigserial PRIMARY KEY,
            tenant uuid NOT NULL,
            subject text NOT NULL,
            key_kind text NOT NULL,
            command_id uuid NOT NULL,
            erased_at timestamptz NOT NULL);

        ALTER TABLE plan_log ADD COLUMN IF NOT EXISTS masked_fingerprint text;
        ALTER TABLE command_log ADD COLUMN IF NOT EXISTS masked_fingerprint text;
        """,

        // 7: the activity log (spec docs/specs/provenance-and-activity-log.md section 5, #368): a company's audit records
        // newest first, and by actor, on-behalf-of, command and commit time, each read O(page).
        """
        CREATE INDEX IF NOT EXISTS audit_record_company ON audit_record (company, id);
        CREATE INDEX IF NOT EXISTS audit_record_actor ON audit_record (company, (actor->>'id'), id);
        CREATE INDEX IF NOT EXISTS audit_record_on_behalf_of ON audit_record (company, (on_behalf_of->>'id'), id);
        CREATE INDEX IF NOT EXISTS audit_record_command_name ON audit_record (company, command_name, id);
        CREATE INDEX IF NOT EXISTS audit_record_committed_at ON audit_record (company, committed_at, id);
        """,

        // 8: the balance projection and the G/L detail's keyset index (#303, docs/specs/balance-projection.md, ADR 0029).
        // Both are derived from the journal and filled from it here, in the migration's transaction under its lock, so two
        // kernels starting together fill them once. A database taken back to an older version number (the tables are there)
        // migrates again: the projection is refilled from the journal, the index gets the rows its lines lack (it is
        // append-only, like the lines). The ledger tables are not changed. Stop every kernel of the old release before
        // migrating, or run PostgresKernel.RebuildAccountBalancesAsync afterwards: an old kernel posts no rows to either.
        """
        CREATE TABLE IF NOT EXISTS account_period_balance (
            company uuid NOT NULL,
            account text COLLATE "C" NOT NULL,
            period date NOT NULL CHECK (extract(day FROM period) = 1),
            global_dim_1 text COLLATE "C",
            global_dim_2 text COLLATE "C",
            global_dim_3 text COLLATE "C",
            global_dim_4 text COLLATE "C",
            debit numeric NOT NULL,
            credit numeric NOT NULL,
            CONSTRAINT account_period_balance_key UNIQUE NULLS NOT DISTINCT (company, account, period, global_dim_1, global_dim_2, global_dim_3, global_dim_4));
        CREATE INDEX IF NOT EXISTS account_period_balance_period ON account_period_balance (company, period);

        CREATE TABLE IF NOT EXISTS journal_line_by_account (
            company uuid NOT NULL,
            account text COLLATE "C" NOT NULL,
            posting_date date NOT NULL,
            entry_id bigint NOT NULL,
            line_no int NOT NULL,
            PRIMARY KEY (company, account, posting_date, entry_id, line_no));
        CREATE OR REPLACE TRIGGER journal_line_by_account_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON journal_line_by_account
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();

        -- "Known at" reads take out what committed after an instant; this index finds the newest commits. The journal
        -- position reads a company's entries newest first.
        CREATE INDEX IF NOT EXISTS journal_entry_committed ON journal_entry (company, committed_at);
        CREATE INDEX IF NOT EXISTS journal_entry_company_id ON journal_entry (company, id);

        DELETE FROM account_period_balance;
        INSERT INTO account_period_balance (company, account, period, global_dim_1, global_dim_2, global_dim_3, global_dim_4, debit, credit)
        SELECT e.company, l.account, date_trunc('month', e.posting_date)::date, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4,
               coalesce(sum(l.amount) FILTER (WHERE l.amount > 0), 0), coalesce(-sum(l.amount) FILTER (WHERE l.amount < 0), 0)
        FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
        WHERE l.ledger IS NULL
        GROUP BY e.company, l.account, date_trunc('month', e.posting_date)::date, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4;

        INSERT INTO journal_line_by_account (company, account, posting_date, entry_id, line_no)
        SELECT e.company, l.account, e.posting_date, l.entry_id, l.line_no
        FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
        WHERE l.ledger IS NULL
        ORDER BY e.company, l.account COLLATE "C", e.posting_date, l.entry_id, l.line_no
        ON CONFLICT DO NOTHING;
        """,

        // 9: the event log by command and position (#378, docs/specs/kernel-event-command-index.md). The source lookup (a
        // command's first event in the record categories) walks the command's events in position order and stops at the first
        // match, without a sort and without reading the rest of the command; category and key are included so it is an
        // index-only scan (decision 4: without them PostgreSQL 17 does not choose the index). It serves every
        // command_id = / = ANY read of event, so event_command (command_id) goes (decision 1). Built in the migration's
        // transaction, not CONCURRENTLY: a large event log is locked against writes while it builds.
        """
        CREATE INDEX IF NOT EXISTS event_command_position ON event (command_id, position) INCLUDE (category, key);
        DROP INDEX IF EXISTS event_command;
        """,

        // 10: the stock reference on journal lines (docs/specs/inventory.md, ADR 0032 item 3): the item and location an
        // inventory line's value belongs to, null on every other line, so explain totals an inventory account per item and
        // location. Nullable columns only: existing lines keep no reference, and the ledger rows are not changed. The pair
        // check is added NOT VALID (no scan under the ACCESS EXCLUSIVE lock) and then validated, which scans the ledger under
        // a lock that lets reads and inserts go on; every existing line has both columns null, so it holds.
        """
        ALTER TABLE journal_line ADD COLUMN IF NOT EXISTS stock_item text;
        ALTER TABLE journal_line ADD COLUMN IF NOT EXISTS stock_location text;
        DO $$ BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'journal_line_stock_pair') THEN
                ALTER TABLE journal_line ADD CONSTRAINT journal_line_stock_pair CHECK ((stock_item IS NULL) = (stock_location IS NULL)) NOT VALID;
            END IF;
        END $$;
        ALTER TABLE journal_line VALIDATE CONSTRAINT journal_line_stock_pair;
        """,

        // 11: the cost object and the earlier-sale flag on journal lines (docs/specs/manufacturing.md decision 15, MF185): a
        // WIP line names its production order so WIP is totalled per order; a cost adjustment line on cost of goods sold says
        // whether it adjusts a sale of an earlier period. Nullable columns and a constant default only: no table rewrite.
        """
        ALTER TABLE journal_line ADD COLUMN IF NOT EXISTS cost_object_kind text;
        ALTER TABLE journal_line ADD COLUMN IF NOT EXISTS cost_object_id text;
        ALTER TABLE journal_line ADD COLUMN IF NOT EXISTS earlier_sale boolean NOT NULL DEFAULT false;
        """,

        // 12: the versions of synchronous projection rows that keep them (ADR 0036, docs/specs/manufacturing.md MF233): a lot
        // row whose attributes are corrected keeps its earlier versions, while movements fold into it without a version read
        // (INV83). Append-only like the change log; a new table only.
        """
        CREATE TABLE IF NOT EXISTS projection_row_version (
            category text NOT NULL,
            key text NOT NULL,
            version bigint NOT NULL CHECK (version > 0),
            state jsonb,
            PRIMARY KEY (category, key, version));
        DROP TRIGGER IF EXISTS projection_row_version_append_only ON projection_row_version;
        CREATE TRIGGER projection_row_version_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON projection_row_version
            FOR EACH STATEMENT EXECUTE FUNCTION kernel_append_only();
        """,

        // 13: the warnings a committed command was accepted with (docs/specs/command-warnings.md, #324): a JSON array of
        // TypedError, [] when none; NULL for an audit record written before this migration (read as none). Nullable, no
        // default: no rewrite, the lock is brief; the table stays append-only.
        """
        ALTER TABLE audit_record ADD COLUMN IF NOT EXISTS warnings jsonb;
        """,

        // 14: explain by cost object (#515, ADR 0039): a balance filtered by a line's cost object (a production order's
        // reference) reads that object's lines only. A partial index; journal_line is unchanged and stays append-only.
        """
        CREATE INDEX IF NOT EXISTS journal_line_cost_object ON journal_line (cost_object_kind, cost_object_id) WHERE cost_object_kind IS NOT NULL;
        """,

        // 15: closing entries (docs/specs/year-end-close.md decision 18, #71, ADR 0040): the entry's closing mark, and the
        // closing key of the balance projection. Constant defaults: no existing row is updated or rewritten, every old entry
        // and row reads as not closing. The projection's unique key gains the mark (still NULLS NOT DISTINCT); journal_entry
        // stays append-only.
        """
        ALTER TABLE journal_entry ADD COLUMN IF NOT EXISTS closing boolean NOT NULL DEFAULT false;
        ALTER TABLE account_period_balance ADD COLUMN IF NOT EXISTS closing boolean NOT NULL DEFAULT false;
        ALTER TABLE account_period_balance DROP CONSTRAINT IF EXISTS account_period_balance_key;
        ALTER TABLE account_period_balance ADD CONSTRAINT account_period_balance_key
            UNIQUE NULLS NOT DISTINCT (company, account, period, global_dim_1, global_dim_2, global_dim_3, global_dim_4, closing);

        -- Run again over a database that already has closing entries (version 8's refill ran again, which knows no mark and
        -- would fold them into the not-closing rows), rebuild the projection by the mark. Migrations only run upwards, so
        -- every re-run of version 8 is followed by this one. A normal upgrade has no closing entry and rewrites nothing.
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM journal_entry WHERE closing) THEN
                DELETE FROM account_period_balance;
                INSERT INTO account_period_balance (company, account, period, global_dim_1, global_dim_2, global_dim_3, global_dim_4, closing, debit, credit)
                SELECT e.company, l.account, date_trunc('month', e.posting_date)::date, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4, e.closing,
                       coalesce(sum(l.amount) FILTER (WHERE l.amount > 0), 0), coalesce(-sum(l.amount) FILTER (WHERE l.amount < 0), 0)
                FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
                WHERE l.ledger IS NULL
                GROUP BY e.company, l.account, date_trunc('month', e.posting_date)::date, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4, e.closing;
            END IF;
        END $$;
        """,

        // 16: a synchronous projection writes no row for nothing (docs/specs/kernel-ids-audit.md section 3a, #627): every
        // synchronous projection category the kernel folded is marked for a refold (built_at -infinity), so the first start
        // after the upgrade refolds every registered category from the event log under the rule (the first-use build, ADR
        // 0015) and clears the mark. A row an earlier kernel wrote for a fold from nothing to null is gone afterwards, and the
        // stored state equals a replay at once. The rows stay, so a category no module registers any more is still found
        // and its rows removed at that start. Only the bookkeeping table's few rows change here; the rows are rewritten by
        // the build. Stop every instance before the upgrade: an instance of the earlier release does not refold.
        """
        UPDATE sync_projection SET built_at = '-infinity';
        """,

        // 17: planning.acceptance-orders hashes the set part of its key with SHA-256 (#680) so free-text sourceRef
        // values on hand-made orders never enter stream keys, locks or audit reads. Mark the category for a refold so
        // existing unhashed rows are replaced from the event log on first use.
        """
        UPDATE sync_projection SET built_at = '-infinity' WHERE category = 'planning.acceptance-orders';
        """,

        // 18: account_cost_object_balance (#538): O(1) primary-ledger balance per (company, account) split into lines
        // carrying a cost object (referenced) and lines without one (unreferenced), kept in the commit transaction of
        // every posting alongside account_period_balance so WIP reconciliation checks unreferenced WIP without scanning
        // journal_line.
        """
        CREATE TABLE IF NOT EXISTS account_cost_object_balance (
            company uuid NOT NULL,
            account text NOT NULL,
            referenced numeric NOT NULL,
            unreferenced numeric NOT NULL,
            PRIMARY KEY (company, account));
        DELETE FROM account_cost_object_balance;
        INSERT INTO account_cost_object_balance (company, account, referenced, unreferenced)
        SELECT e.company, l.account,
               coalesce(sum(l.amount) FILTER (WHERE l.cost_object_kind IS NOT NULL), 0),
               coalesce(sum(l.amount) FILTER (WHERE l.cost_object_kind IS NULL), 0)
        FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
        WHERE l.ledger IS NULL
        GROUP BY e.company, l.account;
        """,

        // 19: stream.key in the "C" collation (#426), as read_model_row.key and list_index_entry.key. The paged category
        // scan (ListStatesAsync) filters and orders by key COLLATE "C", and a list index page joins its "C" keys to stream;
        // with the key in the database's default collation neither could use the primary key (category, key), so every
        // page sorted the whole category and every list index page hashed the whole table. The order a reader sees does
        // not change: the scan was already "C", and equality is byte equality in both collations. The heap is not
        // rewritten (same bytes); the primary key is rebuilt under the ACCESS EXCLUSIVE lock of the ALTER.
        """
        ALTER TABLE stream ALTER COLUMN key TYPE text COLLATE "C";
        """,

        // 20: the kind of a journal entry (docs/specs/slice-2/payments.md section 6, #277, ADR 0044): an optional code the
        // posting module owns, e.g. payments.payment, that the kernel stores and gives no meaning. No default and no
        // backfill: the table is append-only and posted history is not rewritten, so every existing row stays NULL. Adding
        // a nullable column without a default rewrites no row, and the CHECK only reads the rows (all NULL) once. It is the
        // rule of JournalEntry's constructor: two or more dot-separated lowercase segments, at most 64 characters.
        """
        ALTER TABLE journal_entry ADD COLUMN IF NOT EXISTS kind text NULL;
        ALTER TABLE journal_entry DROP CONSTRAINT IF EXISTS journal_entry_kind_form;
        ALTER TABLE journal_entry ADD CONSTRAINT journal_entry_kind_form
            CHECK (kind IS NULL OR (kind ~ '^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$' AND length(kind) <= 64));
        """,

        // 21: a mark only (docs/specs/provenance-shared-key.md decision 14, #811): from this version a provenance text of
        // two or more people is stored in the pd2: form, which a kernel before it cannot read, so such a kernel refuses to
        // start on the database (EnsureKnown) instead of showing ciphertext as a reason. No table, column or row changes; a
        // migration runs a statement, so it is this comment.
        """
        COMMENT ON COLUMN audit_record.provenance IS 'Reason and source labels: as written, [erased], pd1: (sealed for one person) or pd2: (sealed once for two or more people, a key shared by them; docs/specs/provenance-shared-key.md, schema 21). Kernels before schema 21 cannot read pd2:.';
        """,
    ];

    /// <summary>The first schema version that seals personal data (#51).</summary>
    private const int PersonalDataVersion = 6;

    /// <summary>
    /// Creates or upgrades the kernel's tables up to <paramref name="toVersion"/> only (never down): what a database
    /// written by an earlier release holds, so upgrade tests can start from it (spec docs/specs/balance-projection.md,
    /// BP32). Otherwise as <see cref="MigrateAsync(NpgsqlDataSource, CancellationToken)"/>.
    /// </summary>
    /// <param name="dataSource">The tenant database.</param>
    /// <param name="toVersion">The version to stop at, 1 to <see cref="CurrentVersion"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="toVersion"/> is not 1 to <see cref="CurrentVersion"/>.</exception>
    public static Task MigrateToAsync(NpgsqlDataSource dataSource, int toVersion, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(toVersion, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(toVersion, Migrations.Length);
        return MigrateCoreAsync(dataSource, toVersion, DefaultMaxTransactionCatchUp, cancellationToken);
    }

    /// <summary>
    /// Creates or upgrades the kernel's tables. Safe to call concurrently and repeatedly; when the
    /// schema is current it runs no DDL, so a role that may not create tables can call it. First, also when the schema
    /// is current, it moves the server's transaction counter past the transaction ids stored in the kernel's tables
    /// (#430), running at most <see cref="DefaultMaxTransactionCatchUp"/> empty transactions; see
    /// <see cref="MigrateAsync(NpgsqlDataSource, long, CancellationToken)"/>.
    /// </summary>
    /// <param name="dataSource">The tenant database; to create or upgrade, a role that may own the kernel's tables.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">The database has a newer schema than this kernel knows.</exception>
    /// <exception cref="TransactionCounterBehindException">The counter is further behind than <see cref="DefaultMaxTransactionCatchUp"/>; nothing was changed.</exception>
    public static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default) =>
        MigrateCoreAsync(dataSource, Migrations.Length, DefaultMaxTransactionCatchUp, cancellationToken);

    /// <summary>
    /// The most empty transactions migration runs to move the server's transaction counter past the highest
    /// transaction id stored in the kernel's tables (#430): 50 million.
    /// </summary>
    public const long DefaultMaxTransactionCatchUp = 50_000_000;

    /// <summary>
    /// The highest limit <see cref="MigrateAsync(NpgsqlDataSource, long, CancellationToken)"/> takes: one billion empty
    /// transactions (about 40-50 GB of WAL), well short of the two billion at which transaction ids wrap around.
    /// </summary>
    public const long MaxTransactionCatchUpCeiling = 1_000_000_000;

    /// <summary>
    /// The kernel's tables that store a transaction id (<c>tx_id</c>, <c>xid8</c>), all of which migration moves the
    /// counter past (#430). A test checks the list against the migrated schema, so a new one cannot be forgotten.
    /// </summary>
    internal static readonly IReadOnlyList<string> TxIdTables = ["event", "journal_entry", "subscriber_position", "read_model"];

    /// <summary>
    /// As <see cref="MigrateAsync(NpgsqlDataSource, CancellationToken)"/>, with the most empty transactions it may run
    /// to move the server's transaction counter past the highest transaction id stored in the kernel's tables (#430:
    /// after <c>pg_restore</c> into a fresh cluster the counter may be behind the restored ids and cursors). When the
    /// counter is already ahead it runs none.
    /// </summary>
    /// <param name="dataSource">The tenant database; to create or upgrade, a role that may own the kernel's tables.</param>
    /// <param name="maxTransactionCatchUp">The most transactions to run, 0 to <see cref="MaxTransactionCatchUpCeiling"/>; <see cref="DefaultMaxTransactionCatchUp"/> by default.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="TransactionCounterBehindException">The counter is further behind than <paramref name="maxTransactionCatchUp"/>; nothing was changed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxTransactionCatchUp"/> is negative or over <see cref="MaxTransactionCatchUpCeiling"/>.</exception>
    public static Task MigrateAsync(NpgsqlDataSource dataSource, long maxTransactionCatchUp, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxTransactionCatchUp);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxTransactionCatchUp, MaxTransactionCatchUpCeiling);
        return MigrateCoreAsync(dataSource, Migrations.Length, maxTransactionCatchUp, cancellationToken);
    }

    /// <summary>
    /// Moves the transaction counter past the stored transaction ids (#430), then creates or upgrades the kernel's tables
    /// up to <paramref name="target"/>.
    /// </summary>
    private static async Task MigrateCoreAsync(NpgsqlDataSource dataSource, int target, long maxTransactionCatchUp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var installed = await VersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
        if (installed is { } known)
        {
            EnsureKnown(known);
        }

        // Before anything else writes, and also when the schema is current: a restored database has a current schema.
        await CatchUpTransactionCounterAsync(connection, maxTransactionCatchUp, cancellationToken).ConfigureAwait(false);
        if (installed >= target)
        {
            return;
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock($1)", cancellationToken, MigrationLock).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, transaction, """
            CREATE TABLE IF NOT EXISTS kernel_schema_version (
                version int PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT clock_timestamp())
            """, cancellationToken).ConfigureAwait(false);
        var current = await VersionAsync(connection, transaction, cancellationToken).ConfigureAwait(false) ?? 0;
        EnsureKnown(current);
        if (current is > 0 and < PersonalDataVersion && target >= PersonalDataVersion
            && await Sql.ScalarAsync(connection, transaction, "SELECT EXISTS (SELECT 1 FROM plan_log)", cancellationToken).ConfigureAwait(false) is true)
        {
            throw new PersonalDataMigrationException(
                $"The database's kernel schema is version {current} and it holds data written before personal data was sealed (#51); " +
                "there is no migration that seals it: recreate the database.");
        }
        for (var version = current + 1; version <= target; version++)
        {
            await Sql.ExecuteAsync(connection, transaction, Migrations[version - 1], cancellationToken).ConfigureAwait(false);
            // One row: the installed version (and when it was applied).
            await Sql.ExecuteAsync(connection, transaction, "DELETE FROM kernel_schema_version", cancellationToken).ConfigureAwait(false);
            await Sql.ExecuteAsync(connection, transaction, "INSERT INTO kernel_schema_version (version) VALUES ($1)", cancellationToken, version).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks, without changing anything, that the database's kernel schema is the one this kernel knows: what a kernel
    /// that does not migrate (<see cref="PostgresKernelOptions.MigrateOnFirstUse"/> off) needs before its first call.
    /// </summary>
    /// <param name="dataSource">The tenant database.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">The schema is missing, older or newer than <see cref="CurrentVersion"/>.</exception>
    public static async Task EnsureCurrentAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var installed = await VersionAsync(connection, null, cancellationToken).ConfigureAwait(false) ?? 0;
        EnsureKnown(installed);
        if (installed < CurrentVersion)
        {
            throw new InvalidOperationException(
                $"The database's kernel schema is version {installed}, older than this kernel ({CurrentVersion}), and the kernel does not migrate on first use; run the migration first (NewDay.Server migrate).");
        }
    }

    /// <summary>
    /// The installed kernel schema version, or null when the database has no kernel schema; reads only (the host's start
    /// check with migration off, docs/specs/migration-off.md decision 5).
    /// </summary>
    /// <param name="dataSource">The tenant database.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<int?> InstalledVersionAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await VersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>As <see cref="InstalledVersionAsync(NpgsqlDataSource, CancellationToken)"/>, on a connection the caller has open.</summary>
    /// <param name="connection">An open connection to the tenant database.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static Task<int?> InstalledVersionAsync(NpgsqlConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return VersionAsync(connection, null, cancellationToken);
    }

    /// <summary>
    /// The highest transaction id stored in the kernel's tables (<see cref="TxIdTables"/>, those that exist yet, each
    /// resolved with <c>to_regclass</c>) and the server's next transaction id, read in one snapshot; null when none of
    /// them holds a row. Assigns no transaction id.
    /// </summary>
    private static async Task<(ulong Highest, ulong Next)?> StoredAndNextTxIdAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var tables = new List<string>();
        await using (var list = Sql.Statement(connection, null,
            "SELECT t FROM unnest($1::text[]) WITH ORDINALITY AS u(t, n) WHERE to_regclass(t) IS NOT NULL ORDER BY n", (object)TxIdTables.ToArray()))
        await using (var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.Add(reader.GetString(0));
            }
        }

        if (tables.Count == 0)
        {
            return null;
        }

        // Each is an index scan (event: event_delivery) or one pass over a table; the names are the kernel's constants.
        var highest = string.Join(", ", tables.Select(t => $"(SELECT tx_id FROM {t} ORDER BY tx_id DESC LIMIT 1)"));
        await using var read = Sql.Statement(connection, null,
            $"SELECT (GREATEST({highest}))::text, pg_snapshot_xmax(pg_current_snapshot())::text");
        await using var row = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await row.ReadAsync(cancellationToken).ConfigureAwait(false);
        return row.IsDBNull(0)
            ? null
            : (ulong.Parse(row.GetString(0), CultureInfo.InvariantCulture), ulong.Parse(row.GetString(1), CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// #430: subscriber and read-model cursors hold raw transaction ids and delivery orders by <c>(tx_id, position)</c>, so
    /// after <c>pg_restore</c> into a server whose counter is behind the restored ids new events would sort before the
    /// cursors and never be delivered. When the server's next transaction id is not past the highest stored one, runs
    /// empty transactions (one <c>DO</c> loop, a <c>COMMIT</c> per id) until it is; refuses with
    /// <see cref="TransactionCounterBehindException"/>, changing nothing, when that takes more than
    /// <paramref name="maxTransactionCatchUp"/>. When the counter is ahead (the normal case) it only reads. Concurrent
    /// runs need no lock: each loop stops as soon as its own transaction's id reaches the target, so together they run
    /// at most one transaction past it each. A run that is interrupted leaves the counter part of the way; the next
    /// migration goes on from there.
    /// </summary>
    private static async Task CatchUpTransactionCounterAsync(NpgsqlConnection connection, long maxTransactionCatchUp, CancellationToken cancellationToken)
    {
        if (await StoredAndNextTxIdAsync(connection, cancellationToken).ConfigureAwait(false) is not { } found || found.Next > found.Highest)
        {
            return;
        }

        var (highest, next) = found;
        var gap = highest - next + 1;
        if (gap > (ulong)maxTransactionCatchUp)
        {
            throw new TransactionCounterBehindException(highest, next, maxTransactionCatchUp);
        }

        // Empty transactions write nothing but their commit record; synchronous commit is not needed for them (the next
        // synchronous commit flushes them, and a crash before it only means the next migration runs the rest again). The
        // settings are the session's until the burn ends, then back to the session's defaults; transaction_timeout only
        // where the server has it (PostgreSQL 17+).
        await Sql.ExecuteAsync(connection, null, $"""
            SELECT set_config('synchronous_commit', 'off', false), set_config(name, '0', false)
            FROM pg_settings WHERE name IN ({BurnTimeouts})
            """, cancellationToken).ConfigureAwait(false);
        try
        {
            var target = highest.ToString(CultureInfo.InvariantCulture);
            await using var burn = Sql.Statement(connection, null,
                $"DO $$ BEGIN WHILE pg_current_xact_id() < '{target}'::xid8 LOOP COMMIT; END LOOP; END $$");
            burn.CommandTimeout = 0;
            await burn.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (connection.State == System.Data.ConnectionState.Open)
            {
                await Sql.ExecuteAsync(connection, null,
                    $"SELECT set_config(name, reset_val, false) FROM pg_settings WHERE name IN ('synchronous_commit', {BurnTimeouts})",
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The installed schema version, or null when the kernel's tables do not exist yet.</summary>
    private static async Task<int?> VersionAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken) =>
        await Sql.ScalarAsync(connection, transaction, "SELECT to_regclass('kernel_schema_version') IS NOT NULL", cancellationToken).ConfigureAwait(false) is true
            ? (int)(await Sql.ScalarAsync(connection, transaction, "SELECT coalesce(max(version), 0) FROM kernel_schema_version", cancellationToken).ConfigureAwait(false))!
            : null;

    private static void EnsureKnown(int installed)
    {
        if (installed > Migrations.Length)
        {
            throw new InvalidOperationException(
                $"The database's kernel schema is version {installed}, newer than this kernel ({Migrations.Length}); run a kernel that knows it.");
        }
    }
}
