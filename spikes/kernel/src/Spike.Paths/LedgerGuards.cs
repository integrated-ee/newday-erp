namespace Spike.Paths;

/// <summary>
/// The Q5 ledger guards over <see cref="SharedSchema"/>'s journal tables, shared by every
/// event-sourced path so they are checked the same way: a deferred constraint trigger refusing
/// unbalanced or empty entries, a trigger refusing lines added to an entry another transaction
/// posted, and statement triggers refusing UPDATE, DELETE and TRUNCATE. A path adds
/// <see cref="AppendOnly"/> for its own event table.
/// </summary>
public static class LedgerGuards
{
    /// <summary>Name of the deferred constraint trigger, reported as the constraint of the refusal.</summary>
    public const string BalancedConstraint = "journal_entry_balanced";

    /// <summary>Reported when a line is added to an entry an earlier transaction posted.</summary>
    public const string ClosedConstraint = "journal_entry_closed";

    public const string Ddl = """
        -- Ledger tables are append-only. Statement-level, so it fires even when no row matches.
        CREATE FUNCTION ledger_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION '% is append-only: % refused', TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
        END $$;
        CREATE TRIGGER journal_entry_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON journal_entry
            FOR EACH STATEMENT EXECUTE FUNCTION ledger_append_only();
        CREATE TRIGGER journal_line_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON journal_line
            FOR EACH STATEMENT EXECUTE FUNCTION ledger_append_only();

        -- Each entry records the transaction that created it (64-bit, top-level, forced).
        ALTER TABLE journal_entry ADD COLUMN tx_id xid8 NOT NULL DEFAULT pg_current_xact_id();
        CREATE FUNCTION journal_entry_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            NEW.tx_id := pg_current_xact_id();
            RETURN NEW;
        END $$;
        CREATE TRIGGER journal_entry_stamp BEFORE INSERT ON journal_entry
            FOR EACH ROW EXECUTE FUNCTION journal_entry_stamp();

        -- An entry is closed once posted or checked: lines may be added only by the transaction
        -- that created the entry, and only until its balance check has run (it can run early under
        -- SET CONSTRAINTS ... IMMEDIATE). The check records the highest entry id it passed in this
        -- transaction; ids only grow, so every entry created later is still open. O(1) per line.
        CREATE FUNCTION journal_line_entry_open() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM journal_entry WHERE id = NEW.entry_id AND tx_id = pg_current_xact_id())
               OR NEW.entry_id <= coalesce(nullif(current_setting('ledger.checked_upto', true), '')::bigint, -1) THEN
                RAISE EXCEPTION 'journal entry % is closed (posted, or already checked); post a new entry instead', NEW.entry_id
                    USING ERRCODE = 'restrict_violation', CONSTRAINT = 'journal_entry_closed';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER journal_line_entry_open BEFORE INSERT ON journal_line
            FOR EACH ROW EXECUTE FUNCTION journal_line_entry_open();

        -- So every entry's lines come from its own transaction before its check, and checking each
        -- new entry once covers every line: it must have lines and sum to zero. Deferred to COMMIT,
        -- so lines may arrive in any order within the transaction.
        CREATE FUNCTION journal_entry_balanced() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_total numeric;
            v_lines int;
        BEGIN
            SELECT coalesce(sum(amount), 0), count(*) INTO v_total, v_lines FROM journal_line WHERE entry_id = NEW.id;
            IF v_lines = 0 OR v_total <> 0 THEN
                RAISE EXCEPTION 'journal entry % is not balanced: % lines summing to %', NEW.id, v_lines, v_total
                    USING ERRCODE = 'check_violation', CONSTRAINT = 'journal_entry_balanced';
            END IF;
            PERFORM set_config('ledger.checked_upto',
                greatest(NEW.id, coalesce(nullif(current_setting('ledger.checked_upto', true), '')::bigint, -1))::text, true);
            RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER journal_entry_balanced AFTER INSERT ON journal_entry
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION journal_entry_balanced();

        """;

    /// <summary>Makes <paramref name="table"/> refuse UPDATE, DELETE and TRUNCATE (needs <see cref="Ddl"/> first).</summary>
    public static string AppendOnly(string table) => $"""
        CREATE TRIGGER {table}_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON {table}
            FOR EACH STATEMENT EXECUTE FUNCTION ledger_append_only();
        """;
}
