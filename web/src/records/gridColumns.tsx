import { ProposedByText } from '../bank/proposedByDisplay';
import type { ExplainTarget, FieldMeta, LocalizedText } from '../contracts/types';
import { useI18n } from '../i18n';
import type { GridColumn } from '../widgets';
import { Tag } from '../widgets';
import { WarningTexts, warningsOf } from '../widgets/WarningList';
import { ExplainableAmount } from './ExplainableAmount';
import { usePrincipal } from './principals';
import { explainTargetFor } from './recordModel';

/** Opens the explain panel for a target, with the words for what is explained. */
export type OpenExplain = (target: ExplainTarget, title: string) => void;

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);

/** A source of a row's evidence (`{ kind, id, label }`, e.g. the activity log's sources). */
type SourceReference = { kind: string; id: string; label?: string | null };

const isSourceReference = (v: unknown): v is SourceReference => isObject(v) && typeof v.kind === 'string' && typeof v.id === 'string';

/**
 * A source as the composed text it was read as before agent-redaction decision 6: `{kind}:{id} ({label})`, without the
 * label when the reader does not see it (null for a redacted reader).
 */
const sourceText = (s: SourceReference) => (s.label ? `${s.kind}:${s.id} (${s.label})` : `${s.kind}:${s.id}`);

/** The grid kind of a field: money and numbers right-aligned, dates formatted, everything else text. */
export function gridKind(field: FieldMeta): GridColumn['kind'] {
  if (field.type === 'money') return 'money';
  if (field.type === 'integer' || field.type === 'decimal') return 'number';
  if (field.type === 'date') return 'date';
  return 'text';
}

/**
 * A link to another record inside a grid cell: the address for a new tab, a plain click opens it in the app. The row never
 * also handles the click (it may explain the line or open its own record).
 */
function RecordLink({
  entity,
  id,
  children,
  open,
  tabIndex,
}: {
  entity: string;
  id: string;
  children: string;
  open: (entity: string, id: string) => void;
  /** -1 inside an interactive grid, whose rows are the Tab stops (Grid sets it, LU57). */
  tabIndex?: number;
}) {
  return (
    <a
      href={`/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`}
      {...(tabIndex !== undefined ? { tabIndex } : {})}
      onClick={(e) => {
        e.stopPropagation();
        if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey) return; // the browser's: a new tab or window
        e.preventDefault();
        open(entity, id);
      }}
      onAuxClick={(e) => e.stopPropagation()}
    >
      {children}
    </a>
  );
}

const textOf = (value: unknown): string => (typeof value === 'string' ? value : typeof value === 'number' ? String(value) : '');

/**
 * Grid columns for fields. A money field with an explain hint renders an ExplainableAmount per row
 * (Explain from a report cell, #119); `rowTitle` names the row in the panel title ("Total — SI-1").
 * With `openRecord` and `records`, a cell links to another record of a type the app has: a `reference` field (a journal
 * line's account) to the record it names, and a field with the `link` hint (an account's journal line's document number,
 * spec general-journal-ui GJU53) to the record whose entity and id are in two other fields of the row; a row whose entity
 * field is empty, or names no record type, shows plain text. A text field with a document explain hint is a button that
 * explains that document; a principal column (`hints.actor`) shows the principal's name and tags an agent; a record
 * column (`hints.recordLink`) links to the record (spec provenance-and-activity-log PV79); a warnings column
 * (`hints.warnings`, any query) lists each warning's localized text (spec command-warnings CW95).
 */
export function fieldColumns(
  fields: readonly FieldMeta[],
  options: {
    text: (label: LocalizedText | undefined) => string;
    currency?: string;
    openExplain?: OpenExplain;
    rowTitle?: (row: Record<string, unknown>) => string;
    /** Opens the record a `reference` or `link` cell names (spec general-journal-ui GJU53); without it those cells are text. */
    openRecord?: (entity: string, id: string) => void;
    /** The row as the server sent it (before option values became labels); the shown row when not given. */
    raw?: (row: Record<string, unknown>) => Record<string, unknown>;
    /** The record types: which a link may open, and a record column's label. */
    records?: readonly { entity: string; label?: LocalizedText }[];
    /** Opens a record of a record column (a plain click); without it the link is followed. */
    onOpenRecord?: (entity: string, id: string) => void;
    /** The label of a principal kind (e.g. `agent` → "AI agent") from the kind column's options, or undefined. */
    kindLabel?: (kindField: string, kind: string) => string | undefined;
  },
): GridColumn[] {
  const known = (entity: unknown): entity is string => typeof entity === 'string' && entity !== '' && (options.records ?? []).some((r) => r.entity === entity);
  const rawOf = options.raw ?? ((row: Record<string, unknown>) => row);
  return fields.map((field) => {
    const label = options.text(field.label);
    const column: GridColumn = {
      key: field.name,
      label,
      kind: gridKind(field),
      ...(field.type === 'money' && field.scale !== undefined ? { scale: field.scale } : {}),
      ...(field.type === 'money' && options.currency ? { currency: options.currency } : {}),
    };
    const openRecord = options.openRecord;
    const link = field.hints?.link;
    if (openRecord && link) {
      column.render = (row) => {
        const shown = textOf(row[field.name]);
        const entity = row[link.entityField];
        const id = textOf(row[link.idField]);
        return shown && id && known(entity) ? (
          <RecordLink entity={entity} id={id} open={openRecord}>
            {shown}
          </RecordLink>
        ) : (
          shown
        );
      };
      // A cell that is plain text (RV-1, no record) still activates its row (explains the line); the link stops its own.
      column.ownClicks = true;
      return column;
    }
    const entity = field.reference?.entity;
    if (openRecord && field.type === 'reference' && known(entity)) {
      column.render = (row) => {
        const shown = textOf(row[field.name]);
        const id = textOf(row[referenceIdKey(field.name)]) || shown;
        return shown ? (
          <RecordLink entity={entity} id={id} open={openRecord}>
            {shown}
          </RecordLink>
        ) : (
          ''
        );
      };
      column.ownClicks = true;
      return column;
    }
    const hint = field.hints?.explain;
    const open = options.openExplain;
    if (field.type === 'money' && hint && open) {
      column.render = (row) => {
        const value = typeof row[field.name] === 'string' ? (row[field.name] as string) : '';
        const target = explainTargetFor(hint, String(row.id ?? ''), row);
        if (!target) return value;
        const title = options.rowTitle?.(row);
        return (
          <ExplainableAmount
            value={value}
            label={label}
            scale={field.scale ?? 2}
            onExplain={() => open(target, title ? `${label} — ${title}` : label)}
          />
        );
      };
    } else if (hint?.kind === 'document' && open) {
      // A document number explains that document (the activity log's Document column).
      column.render = (row) => {
        const value = typeof row[field.name] === 'string' ? (row[field.name] as string) : '';
        const target = value ? explainTargetFor(hint, String(row.id ?? ''), rawOf(row)) : null;
        if (!target) return value;
        return (
          <button type="button" className="explain-amount" onClick={() => open(target, `${label} ${value}`)}>
            {value}
          </button>
        );
      };
    } else if (field.hints?.actor) {
      const kindField = field.hints.actor.kindField;
      column.render = (row) => {
        const raw = rawOf(row);
        const id = typeof raw[field.name] === 'string' ? (raw[field.name] as string) : '';
        const kind = typeof raw[kindField] === 'string' ? (raw[kindField] as string) : '';
        return id ? <ActorCell id={id} kind={kind} tag={options.kindLabel?.(kindField, kind)} /> : '';
      };
    } else if (field.name === 'proposedBy') {
      // Who proposed a bank match (docs/specs/bank-entry-rules.md BER70): the fixed texts translated, a title as it is.
      column.render = (row) => {
        const raw = rawOf(row)[field.name];
        return typeof raw === 'string' && raw !== '' ? <ProposedByText value={raw} /> : '';
      };
    } else if (field.hints?.warnings) {
      // A member listing warnings (`[Warnings]`, spec command-warnings CW35/CW95): each warning's text in the UI language.
      column.render = (row) => <WarningTexts warnings={warningsOf(rawOf(row)[field.name])} />;
    } else if (field.hints?.recordLink) {
      column.render = (row) => {
        const raw = rawOf(row)[field.name];
        const value = typeof raw === 'string' ? raw : '';
        const slash = value.indexOf('/');
        if (slash <= 0 || slash === value.length - 1) return value;
        const entity = value.slice(0, slash);
        const id = value.slice(slash + 1);
        const meta = options.records?.find((r) => r.entity === entity);
        const name = `${meta?.label ? options.text(meta.label) : entity} ${id}`;
        return (
          <a
            href={`/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`}
            onClick={(e) => {
              if (!options.onOpenRecord || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
              e.preventDefault();
              options.onOpenRecord(entity, id);
            }}
          >
            {name}
          </a>
        );
      };
    }
    return column;
  });
}

/**
 * A principal in a grid cell: its name once resolved (the id until then), and for an agent a tag, so its row stands
 * out by more than colour (spec provenance-and-activity-log PV79).
 */
function ActorCell({ id, kind, tag }: { id: string; kind: string; tag: string | undefined }) {
  const { t } = useI18n();
  const actorKind = kind === 'agent' || kind === 'plugin' || kind === 'system' ? kind : 'person';
  const principal = usePrincipal({ id, kind: actorKind });
  const name = principal ? principal.name || principal.email || principal.id : id;
  return (
    <span className="actor">
      <span>{name}</span>
      {kind === 'agent' && (
        <>
          {' '}
          <Tag tone="accent">{tag ?? t('tag.agent')}</Tag>
        </>
      )}
    </span>
  );
}

/** The key under which `displayRows` keeps the id of a reference it shows by its label. */
const referenceIdKey = (name: string) => `${name}#id`;

/**
 * Rows for display: enum values become their option label, references their label (the id kept beside it for a link);
 * money and numbers stay exact strings.
 */
export function displayRows(fields: readonly FieldMeta[], rows: readonly Record<string, unknown>[], text: (label: LocalizedText | undefined) => string) {
  return rows.map((row) => {
    const shown: Record<string, unknown> = { ...row };
    for (const field of fields) {
      const value = row[field.name];
      if (field.type === 'enum' && typeof value === 'string') {
        const option = field.options?.find((o) => o.value === value);
        if (option) shown[field.name] = text(option.label);
      } else if (field.type === 'reference' && isObject(value)) {
        shown[field.name] = typeof value.label === 'string' ? value.label : String(value.id ?? '');
        if (typeof value.id === 'string') shown[referenceIdKey(field.name)] = value.id;
      } else if (field.type === 'lines' && Array.isArray(value) && value.every(isSourceReference)) {
        shown[field.name] = value.map(sourceText).join(', ');
      }
    }
    return shown;
  });
}
