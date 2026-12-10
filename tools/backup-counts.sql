-- The checks of a local backup (#369): exact row counts of every table and, where the ledger lives, a trial balance
-- per company and account and the ledger invariants. tools/backup-local.sh runs it in the dump's own snapshot and
-- copies this file into the backup; tools/restore-local.sh runs that copy on the restored database. Both outputs
-- must be identical.
select 'table|' || table_schema || '.' || table_name || '|' ||
       (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', table_schema, table_name), false, true, '')))[1]::text
from information_schema.tables
where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema')
order by table_schema, table_name;

select to_regclass('public.journal_line') is not null and to_regclass('public.journal_entry') is not null as has_ledger \gset
\if :has_ledger
-- Trial balance: one line per company and account (a line on the wrong account changes it).
select 'balance|' || e.company || '|' || l.account || '|' || trim_scale(sum(l.amount))
from public.journal_line l join public.journal_entry e on e.id = l.entry_id
group by e.company, l.account
order by e.company, l.account;
-- Every entry sums to zero, and so does the ledger (CLAUDE.md invariant), compared as numbers, not as text.
select 'ledger|lines|' || count(*) || '|balanced|' || (coalesce(sum(amount), 0) = 0) || '|unbalanced_entries|' ||
       (select count(*) from (select entry_id from public.journal_line group by entry_id having sum(amount) <> 0) u)
from public.journal_line;
\endif
