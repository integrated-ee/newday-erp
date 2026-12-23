/*
 * What a request holds and what its approval writes, for a person to read (spec docs/specs/approval-review-card.md,
 * decisions 6 to 9; #116): any JSON value by its contract, each member by its label, an id by the name of what it stands for.
 *
 * Every text here may come from outside the company. It is only text: never markup, set apart from the words around it, with
 * a code in place of each character that cannot be seen. The only links are those the app makes from a record's type and id.
 */
import { createContext, useContext, useRef, useState } from 'react';
import { Link } from 'react-router';
import type { Company } from '../api/client';
import { isNumber, numberText } from '../api/exactJson';
import type { ActorRef, ContractCatalog, ContractSchema, Locale, RecordData, RecordMeta } from '../contracts/types';
import { formatDate, formatDateTime } from '../format/date';
import { formatDecimal, isCanonicalDecimal, trimDecimal } from '../format/decimal';
import { visible } from '../format/visible';
import { useI18n } from '../i18n';
import { ActorName } from '../records/ActorName';
import { usePrincipal, useResolved, type Resolver } from '../records/principals';
import { recordPath, recordTitle } from '../records/recordModel';
import { ScrollBox } from '../widgets/ScrollBox';
import type { Contract, Contracts } from './labels';

/** What every part of a card needs to show a value. */
export interface Card {
  catalog: ContractCatalog;
  contracts: Contracts;
  records: readonly RecordMeta[];
  company: Company;
  companies: readonly Company[];
  /** Reads a record by `{entity}/{id}`, each once for the whole card. */
  readRecord: Resolver<RecordData>;
  /** What a command is called; its contract name when nobody says. */
  commandLabel: (command: string) => string;
}

export const CardContext = createContext<Card | null>(null);

export function useCard(): Card {
  const card = useContext(CardContext);
  if (!card) throw new Error('A part of the approval card stands outside a card.');
  return card;
}

/* ---------- Text ---------- */

/** The most characters of a text, commands, plain values of a list and rows of a table that are shown at once (decision 9). */
export const MOST = { characters: 300, commands: 20, values: 20, rows: 50 };

/**
 * Shows the first `most` of something long, and a button that says how many there are and shows the rest. The first thing
 * that was hidden then takes the focus, since the button is gone.
 */
export function useCut(count: number, most: number) {
  const { t } = useI18n();
  const [all, setAll] = useState(false);
  const pressed = useRef(false);
  const cut = count > most && !all;
  return {
    /** How many to show. */
    shown: cut ? most : count,
    /** What the item in this place needs to take the focus. */
    item: (place: number) =>
      all && place === most
        ? {
            tabIndex: -1,
            ref: (element: HTMLElement | null) => {
              if (element && pressed.current) element.focus();
              pressed.current = false;
            },
          }
        : {},
    button: cut && (
      <button
        type="button"
        className="button button-small show-all"
        onClick={() => {
          pressed.current = true;
          setAll(true);
        }}
      >
        {t('card.showAll', { count })}
      </button>
    ),
  };
}

/** A text of the request or of a record, as it was typed. */
export function Said({ text }: { text: string }) {
  // By whole characters, so that none is cut in two.
  const characters = text.length > MOST.characters ? Array.from(text) : [text];
  const cut = useCut(characters.length, MOST.characters);
  return (
    <>
      <bdi className="said">
        {visible(characters.slice(0, MOST.characters).join(''))}
        {cut.shown > MOST.characters && <span {...cut.item(MOST.characters)}>{visible(characters.slice(MOST.characters).join(''))}</span>}
      </bdi>
      {cut.button && <> {cut.button}</>}
    </>
  );
}

/** Says that there is nothing, where a blank would look like an omission (T40). */
export function Empty() {
  return <span className="muted">{useI18n().t('card.empty')}</span>;
}

/* ---------- Values ---------- */

export const isObject = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null && !Array.isArray(value) && !isNumber(value);

/** Whether there is nothing to read: no value, an empty list, or a text of blanks. */
export function isNothing(value: unknown): boolean {
  if (typeof value === 'string') return visible(value).trim() === '';
  if (Array.isArray(value)) return value.length === 0;
  return value === null || value === undefined || (isObject(value) && Object.keys(value).length === 0);
}

/** One member of a stored command, an event or a record. */
export interface Member {
  name: string;
  value: unknown;
  schema: ContractSchema | undefined;
  contract: Contract;
  /** The contract of the command that the value is sent to, when that describes it: the arguments of a schedule's step. */
  sentTo?: Contract;
  /** What is left empty in the value is named under the fields of its command, and has no row (RVA38). */
  named?: boolean;
}

/**
 * Whether a command leaves a member empty and its contract does not say what that does, so the card tells it (decision 7,
 * RVA38). A member that the contract marks (`x-null-clears`) is cleared by a null and kept when it is not there.
 */
function leftEmpty(value: Record<string, unknown>, name: string, member: ContractSchema): boolean {
  if (member['x-null-clears']) return false;
  return Object.hasOwn(value, name) ? value[name] === null : [member.type].flat().includes('null');
}

/**
 * The members of an object in the order of its contract, which the database does not keep, then those it does not know. What a
 * command leaves empty is a member too, unless it is `named` under the fields.
 */
export function membersOf(value: Record<string, unknown>, schema: ContractSchema | undefined, contract: Contract, contracts: Contracts, named = false): Member[] {
  const known = schema?.properties ?? {};
  const names = [
    ...Object.keys(known).filter((name) => (contract.command && leftEmpty(value, name, known[name]!) ? !named : Object.hasOwn(value, name))),
    ...Object.keys(value).filter((name) => !Object.hasOwn(known, name)),
  ];
  return names.map((name) => {
    const sentTo = name === 'arguments' && typeof value.command === 'string' ? contracts.command(value.command) : undefined;
    return {
      name,
      value: Object.hasOwn(value, name) ? value[name] : null,
      schema: Object.hasOwn(known, name) ? known[name] : undefined,
      contract,
      named,
      ...(sentTo ? { sentTo } : {}),
    };
  });
}

/** The way to each member that a command leaves empty, also in an object of it. The rows of a list say it themselves. */
export function emptyIn(value: Record<string, unknown>, schema: ContractSchema | undefined): (readonly [name: string, schema: ContractSchema])[][] {
  return Object.entries(schema?.properties ?? {}).flatMap(([name, member]) => {
    const inside = Object.hasOwn(value, name) ? value[name] : undefined;
    if (isObject(inside)) return emptyIn(inside, member).map((way) => [[name, member] as const, ...way]);
    return leftEmpty(value, name, member) ? [[[name, member] as const]] : [];
  });
}

/** What a member is called. */
export function useLabel(): (member: Pick<Member, 'name' | 'schema' | 'contract'>) => string {
  const { locale } = useI18n();
  const { contracts } = useCard();
  return ({ name, schema, contract }) => visible(contracts.label(name, schema, contract, locale));
}

/** The members of an object, each by its label. */
export function Fields({ members }: { members: readonly Member[] }) {
  const label = useLabel();
  if (members.length === 0) return <Empty />;
  return (
    <dl className="record-fields">
      {members.map((member) => (
        <div key={member.name} className="record-field" data-wide={isObject(member.value) || (Array.isArray(member.value) && member.value.some(isObject)) || undefined}>
          <dt>{label(member)}</dt>
          <dd>
            <Value {...member} />
          </dd>
        </div>
      ))}
    </dl>
  );
}

interface CommandFieldsProps {
  value: Record<string, unknown>;
  contract: Contract;
  /** The members that are not shown here. */
  leaveOut?: (member: Member) => boolean;
}

/**
 * A stored command by its contract: its fields, and in one line under them the names of those it leaves empty (T58), since a
 * value that is there now may be cleared; one that makes something new has none to clear (T61, RVA50).
 */
export function CommandFields({ value, contract, leaveOut = () => false }: CommandFieldsProps) {
  const { t } = useI18n();
  const { contracts } = useCard();
  const label = useLabel();
  const members = membersOf(value, contract.schema, contract, contracts, true).filter((member) => !leaveOut(member));
  const empty = emptyIn(value, contract.schema)
    // The version that a change expects its record to have is no value of the record.
    .filter(([first]) => !(contract.own && first?.[0] === 'expectedVersion'))
    .map((way) => way.map(([name, schema]) => label({ name, schema, contract })).join(' · '));
  // A module names its fields itself, so the names are set apart from the sentence.
  const [before = '', after = ''] = t(contracts.mayClear(contract, value) ? 'card.leftEmpty' : 'card.leftEmptyNew').split('{fields}');
  return (
    <>
      {(members.length > 0 || Object.keys(value).length === 0) && <Fields members={members} />}
      {empty.length > 0 && (
        <p>
          {before}
          <bdi>{empty.join(', ')}</bdi>
          {after}
        </p>
      )}
    </>
  );
}

const UUID = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

/** One value, by what its contract says of it; as the server wrote it where the contract says nothing. */
export function Value(member: Member) {
  const { t, locale } = useI18n();
  const { contracts, company, companies, commandLabel } = useCard();
  const { name, value, schema, contract, sentTo, named } = member;
  if (sentTo && isObject(value)) return <CommandFields value={value} contract={sentTo} />;
  if (isNothing(value)) return <Empty />;
  if (typeof value === 'boolean') return t(value ? 'widget.yes' : 'widget.no');
  if (isNumber(value)) return numberShown(numberText(value), schema, locale);
  if (Array.isArray(value)) return value.every(isObject) ? <Rows {...member} items={value} /> : <Values {...member} items={value} />;
  if (isActor(value)) return <ActorName actor={value} />;
  if (isObject(value)) return <Fields members={membersOf(value, schema, contract, contracts, named)} />;

  const text = String(value);
  const words = contracts.option(name, text, schema, contract, locale);
  if (words !== undefined) return words;
  if (name === 'command') return <Said text={commandLabel(text)} />;
  if (schema?.format === 'uuid' || UUID.test(text)) {
    const known = companies.find((c) => c.id === text.toLowerCase());
    if (known) return <Said text={known.name} />;
    if (schema?.['x-reference'] === 'person' || /personId$/i.test(name)) return <PersonName id={text} />;
    // Nothing has the id of what a command creates yet.
    const entity = schema?.['x-new-id'] ? undefined : contracts.reference(name, schema, contract);
    if (entity) return <RecordName entity={entity} id={text} />;
  }
  if (schema?.format === 'date' || schema?.format === 'date-time') {
    const when = schema.format === 'date' ? formatDate(text, locale) : formatDateTime(text, locale, company.timeZone ?? undefined);
    // A date is never broken over two lines; what is none is a text like any other.
    return /^[\d.: -]{8,16}$/.test(when) ? <span className="nowrap">{when}</span> : <Said text={when} />;
  }
  return <Said text={text} />;
}

/** Money with at least two decimals, another decimal its contract knows without trailing zeros; any other number as the server wrote it. */
export function numberShown(text: string, schema: ContractSchema | undefined, locale: Locale): string {
  if (!isCanonicalDecimal(text)) return text;
  if (schema?.['x-money']) return formatDecimal(text, locale, Math.max(2, text.split('.')[1]?.length ?? 0));
  const shown = schema?.['x-scale'] === undefined ? text : trimDecimal(text);
  // A whole number may be a year: its digits are not grouped.
  return shown.includes('.') ? formatDecimal(shown, locale) : shown;
}

const KINDS: readonly unknown[] = ['person', 'agent', 'plugin', 'system'];

/** Who did something, as events write it. */
const isActor = (value: unknown): value is ActorRef => isObject(value) && Object.keys(value).length === 2 && typeof value.id === 'string' && KINDS.includes(value.kind);

function PersonName({ id }: { id: string }) {
  const person = usePrincipal({ kind: 'person', id });
  return <Said text={person?.name || person?.email || id} />;
}

/** The title of a record: undefined while it is looked for, "" when the reader cannot read it or records of its kind have no page. */
export function useTitle(entity: string | undefined, id: string): string | undefined {
  const { records, readRecord } = useCard();
  const meta = records.find((r) => r.entity === entity);
  const record = useResolved(readRecord, meta ? `${entity}/${id}` : null);
  if (!meta || record === null) return '';
  return record && recordTitle(meta, record);
}

/**
 * The record an id stands for by its title, with a link to its page; when it cannot be read, the `title` that is known of it,
 * else the id (decision 6). One that the approval will have `made` is not looked for: another may have its number by then.
 */
export function RecordName({ entity, id, title, made = false }: { entity: string; id: string; title?: string; made?: boolean }) {
  const found = useTitle(made ? undefined : entity, id);
  if (!found) return found === undefined && !title ? <span className="muted">…</span> : <Said text={title || id} />;
  return (
    <Link to={recordPath(entity, id)}>
      <bdi>{visible(found)}</bdi>
    </Link>
  );
}

/** What a contract says of one item of a list; the words and the kind of record of plain values stand with the list itself. */
export const itemOf = (list: ContractSchema | undefined): ContractSchema | undefined =>
  list && { ...list.items, 'x-options': list['x-options'], 'x-reference': list['x-reference'] };

type List<T> = Omit<Member, 'value'> & { items: readonly T[] };

/** A list of plain values, one under the other. */
function Values({ items, name, schema, contract }: List<unknown>) {
  const cut = useCut(items.length, MOST.values);
  const one = itemOf(schema);
  return (
    <>
      <ul className="value-list">
        {items.slice(0, cut.shown).map((value, i) => (
          <li key={i} {...cut.item(i)}>
            <Value name={name} value={value} schema={one} contract={contract} />
          </li>
        ))}
      </ul>
      {cut.button}
    </>
  );
}

/** Whether a value stands in a table: a list of objects there is no table of its own, which nobody could read on a phone. */
export const InTable = createContext(false);

/** A list of objects. */
function Rows({ items, name, schema, contract }: List<Record<string, unknown>>) {
  const { contracts } = useCard();
  const label = useLabel();
  const inTable = useContext(InTable);
  const cut = useCut(items.length, inTable ? MOST.values : MOST.rows);
  const rows = items.map((item) => membersOf(item, schema?.items, contract, contracts));
  if (inTable) {
    return (
      <>
        <ul className="value-list">
          {rows.slice(0, cut.shown).map((row, i) => (
            <li key={i} {...cut.item(i)}>
              <Fields members={row} />
            </li>
          ))}
        </ul>
        {cut.button}
      </>
    );
  }

  // The columns are those of all rows, also the ones that are cut.
  const cells = rows.map((row) => new Map(row.map((m) => [m.name, m])));
  const all = new Map(cells.flatMap((row) => [...row]));
  const columns = [...new Set([...Object.keys(schema?.items?.properties ?? {}), ...all.keys()])].flatMap((column) => all.get(column) ?? []);
  const filled = rows.flat().filter((m) => m.value !== null);
  const numbers = new Set(filled.filter((m) => isNumber(m.value)).map((m) => m.name));
  const words = new Set(filled.filter((m) => !isNumber(m.value)).map((m) => m.name));
  const align = (column: string) => (numbers.has(column) && !words.has(column) ? 'right' : undefined);
  return (
    <InTable.Provider value={true}>
      <ScrollBox>
        <table className="grid">
          <caption className="visually-hidden">{label({ name, schema, contract })}</caption>
          <thead>
            <tr>
              {columns.map((column) => (
                <th key={column.name} scope="col" data-align={align(column.name)}>
                  {label(column)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {cells.slice(0, cut.shown).map((row, i) => (
              <tr key={i} {...cut.item(i)}>
                {columns.map(({ name: column }) => (
                  <td key={column} data-align={align(column)}>
                    {row.has(column) ? <Value {...row.get(column)!} /> : <Empty />}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </ScrollBox>
      {cut.button}
    </InTable.Provider>
  );
}
