/*
 * What a request holds and what its approval writes, by their contracts (spec docs/specs/approval-review-card.md, decision
 * 7, RV26, RVA9, RVA40; #116): the members in their order, what each is called, the words of a fixed value and the kind of
 * record an id names. All of it comes from the catalogue, so a new command needs nothing here; what the catalogue does not
 * know keeps its contract name.
 */
import type { ContractCatalog, ContractSchema, FieldMeta, Locale, LocalizedText } from '../contracts/types';

type Texts = Partial<LocalizedText>;

/** A stored command, an event or a record as its contract describes it. */
export interface Contract {
  /** Undefined for one the catalogue does not know, such as a command of a module that is gone. */
  schema: ContractSchema | undefined;
  /** Whether it is the product's own: only then may a member borrow the label of a like-named field. */
  own: boolean;
  module: string | undefined;
  /** Whether it is a command: only of one is it told what it leaves empty (RVA38). */
  command: boolean;
  /** Whether it is a command that makes something new, as far as its contract alone can say (`mayClear`). */
  makesNew?: boolean;
  label?: Texts;
}

const UNKNOWN: Contract = { schema: undefined, own: false, module: undefined, command: false };

/**
 * The kinds of record that a new one only names: who it is for, what it is about and where it is booked. A command that names a
 * record of any other kind may be working on that record (`mayClear`).
 */
const ONLY_NAMED: ReadonlySet<string> = new Set([
  ...['customer', 'vendor', 'contact', 'person', 'project', 'resource', 'resource-role', 'item', 'location', 'calendar', 'crm-stage', 'country'],
  ...['bank-account', 'currency', 'tax-category', 'posting-account'],
  ...['customer-posting-group', 'vendor-posting-group', 'product-posting-group', 'resource-posting-group'],
]);

/** What the fields of one name are called and hold, over the product's own commands. */
interface Named {
  labels: { texts: Texts; module: string }[];
  options: Map<string, Texts>;
  /** How many of them name a record of this entity. */
  references: Map<string, number>;
}

/** The contracts of one catalogue, indexed once. */
export class Contracts {
  private readonly commands = new Map<string, Contract>();
  private readonly events = new Map<string, Contract>();
  private readonly records = new Map<string, Contract>();
  /** What a record is called, by its stream category: the kinds of record, and what is no kind of its own (#1027). */
  private readonly categories = new Map<string, Texts>();
  private readonly named = new Map<string, Named>();
  /** What nobody sends, but a person approves or needs the right to. */
  private readonly others: Readonly<Record<string, Texts>>;

  private constructor(catalog: ContractCatalog) {
    this.others = catalog.messages?.commands ?? {};
    for (const { name, label, module, partner, schema, fields } of catalog.commands) {
      const own = !partner;
      const whole = schema ?? schemaOfFields(fields);
      this.commands.set(name, { label, schema: whole, module, own, command: true, makesNew: own && makesNew(name, whole) });
      // A module's words are its own: they never name what the product writes.
      if (own) {
        this.learn(whole, module);
        this.learnOptions(fields);
      }
    }
    for (const { name, label, module, partner, schema } of catalog.events ?? []) this.events.set(name, { label, module, schema, own: !partner, command: false });
    for (const [category, label] of Object.entries(catalog.messages?.records ?? {})) this.categories.set(category, label);
    for (const { stream, label } of catalog.records ?? []) if (stream) this.categories.set(stream, label);
    for (const { entity, fields } of catalog.records ?? []) this.records.set(entity, { schema: schemaOfFields(fields), module: undefined, own: true, command: false });
  }

  private static readonly known = new WeakMap<ContractCatalog, Contracts>();

  static of(catalog: ContractCatalog): Contracts {
    let contracts = Contracts.known.get(catalog);
    if (!contracts) Contracts.known.set(catalog, (contracts = new Contracts(catalog)));
    return contracts;
  }

  command = (name: string): Contract => this.commands.get(name) ?? UNKNOWN;
  event = (type: string): Contract => this.events.get(type) ?? UNKNOWN;
  record = (entity: string | undefined): Contract => (entity === undefined ? undefined : this.records.get(entity)) ?? { ...UNKNOWN, own: true };

  /** What a command or an event is called; its contract name when the catalogue does not know it. */
  commandLabel = (name: string, locale: Locale): string => textOf(this.commands.get(name)?.label ?? this.others[name], locale) ?? name;
  eventLabel = (type: string, locale: Locale): string => textOf(this.events.get(type)?.label, locale) ?? type;

  /** What a record is called, by its key `category/id`; its stream category when the catalogue does not name it. */
  recordLabel(key: string, locale: Locale): string {
    const category = key.split('/')[0]!;
    return textOf(this.categories.get(category), locale) ?? category;
  }

  /**
   * What a member is called: its own label in the reader's language; else, as only commands have labels in every language,
   * what the commands call a field of its name that says the same in English, when they agree (RVA40); else its own English
   * one, else its contract name.
   */
  label(name: string, schema: ContractSchema | undefined, contract: Contract, locale: Locale): string {
    const texts = schema?.['x-labels'];
    return texts?.[locale] || (contract.own && texts?.en ? this.borrowed(name, texts.en, contract.module, locale) : undefined) || textOf(texts, locale) || name;
  }

  /** One English word can be two things (a tax rate, an exchange rate), so a word is taken only when nothing contradicts it. */
  private borrowed(name: string, english: string, module: string | undefined, locale: Locale): string | undefined {
    const said = gist(english);
    const same = (this.named.get(name)?.labels ?? []).filter(({ texts }) => texts[locale] && gist(texts.en) === said);
    // What the commands of the same module say comes before what the others do.
    const near = same.filter((label) => label.module === module);
    const words = new Set((near.length > 0 ? near : same).map(({ texts }) => texts[locale]));
    return words.size === 1 ? [...words][0] : undefined;
  }

  /**
   * Whether what a stored command leaves empty may be a value that is there now, which it would clear (RVA50). It may not when
   * the command makes something new and names no record that is being worked on, such as a draft, an order or a bank entry. What
   * the contracts do not say counts as such a record: the approver is told once too often rather than once too little.
   */
  mayClear({ makesNew, schema }: Contract, value: Record<string, unknown>): boolean {
    const known = schema?.properties ?? {};
    return !makesNew || Object.entries(value).some(([name, held]) => held !== null && !(Object.hasOwn(known, name) && onlyNames(name, known[name]!)));
  }

  /** The words of one of the fixed values of a member; undefined for a free text, and for a value without words. */
  option(name: string, value: string, schema: ContractSchema | undefined, contract: Contract, locale: Locale): string | undefined {
    const words = textOf(schema?.['x-options']?.[value], locale);
    if (words || !contract.own || !(schema?.enum ?? schema?.items?.enum)?.includes(value)) return words;
    return textOf(this.named.get(name)?.options.get(value), locale);
  }

  /**
   * The kind of record whose id a member holds: what its contract says, else what like-named fields of commands say most
   * often. A wrong guess finds no record, and the id is shown.
   */
  reference(name: string, schema: ContractSchema | undefined, contract: Contract): string | undefined {
    const said = schema?.['x-reference'];
    if (said !== undefined || !contract.own) return said !== undefined && this.records.has(said) ? said : undefined;
    let best: [string, number] | undefined;
    for (const found of this.named.get(name)?.references ?? []) if (this.records.has(found[0]) && (!best || found[1] > best[1])) best = found;
    return best?.[0];
  }

  private nameOf(name: string): Named {
    let named = this.named.get(name);
    if (!named) this.named.set(name, (named = { labels: [], options: new Map(), references: new Map() }));
    return named;
  }

  private learn(schema: ContractSchema | undefined, module: string): void {
    for (const [name, member] of Object.entries(schema?.properties ?? {})) {
      const named = this.nameOf(name);
      const texts = member['x-labels'];
      if (texts) named.labels.push({ texts, module });
      const entity = member['x-reference'];
      if (entity !== undefined) named.references.set(entity, (named.references.get(entity) ?? 0) + 1);
      this.learn(member, module);
      this.learn(member.items, module);
    }
  }

  /** The metadata has the words of some fixed values with the fields of the form only. */
  private learnOptions(fields: readonly FieldMeta[]): void {
    for (const field of fields) {
      const { options } = this.nameOf(field.name);
      for (const { value, label } of field.options ?? []) if (!options.has(value)) options.set(value, label);
      this.learnOptions(field.fields ?? []);
    }
  }
}

/**
 * What draws the id of something new but also takes the place of what is there: an invitation cancels the one of the same e-mail
 * that waits, so what it leaves empty may be what that one held.
 */
const REPLACES: ReadonlySet<string> = new Set(['identity.invite-person']);

/**
 * Whether a command of the product makes something new by its contract: it draws the id of what it makes, or its name says that
 * it creates or posts something, as a payment is. What it creates cannot be there already, and what is posted is never changed
 * (design rule 4). "Record" alone does not say it: a follow-up that is recorded again is the same one.
 */
function makesNew(name: string, { properties = {} }: ContractSchema): boolean {
  if (Object.hasOwn(properties, 'expectedVersion') || REPLACES.has(name)) return false;
  return /^payment\.record-|\.(create|post)(-|$)/.test(name) || Object.values(properties).some((member) => member['x-new-id']);
}

/** Whether a member of a command names nothing that is there already, or only what a new record names. */
function onlyNames(name: string, member: ContractSchema): boolean {
  const one = member.items ?? member;
  if (name === 'commandId' || one['x-new-id']) return true;
  const entity = one['x-reference'] ?? member['x-reference'];
  return !/version$/i.test(name) && (entity === undefined ? one.format !== 'uuid' : ONLY_NAMED.has(entity));
}

/** What an English label says, without what does not change it: capitals, full stops and the word "id". */
const gist = (label = ''): string =>
  label
    .toLowerCase()
    .replaceAll('.', '')
    .split(/\s+/)
    .filter((word) => word !== '' && word !== 'id')
    .join(' ');

/** A field of a command's form, with its label and the words of its fixed values. */
export const fieldOf = (catalog: ContractCatalog, command: string, field: string): FieldMeta | undefined =>
  catalog.commands.find((c) => c.name === command)?.fields.find((f) => f.name === field);

/** The text in the language, else in the other one; undefined when there is none. */
export const textOf = (texts: Texts | undefined, locale: Locale): string | undefined => texts?.[locale] || texts?.[locale === 'et' ? 'en' : 'et'] || undefined;

/** Fields of a page or a form as a schema: the catalogue describes records, and on an older server commands, by these alone. */
function schemaOfFields(fields: readonly FieldMeta[]): ContractSchema {
  return { type: 'object', properties: Object.fromEntries(fields.map((field) => [field.name, schemaOfField(field)])) };
}

const SHAPES: Partial<Record<FieldMeta['type'], (field: FieldMeta) => ContractSchema>> = {
  money: () => ({ type: 'number', 'x-money': true }),
  decimal: ({ scale }) => ({ type: 'number', ...(scale === undefined ? {} : { 'x-scale': scale }) }),
  integer: () => ({ type: 'integer' }),
  boolean: () => ({ type: 'boolean' }),
  date: () => ({ type: 'string', format: 'date' }),
  lines: ({ fields = [] }) => ({ type: 'array', items: schemaOfFields(fields) }),
  object: ({ fields = [] }) => schemaOfFields(fields),
};

function schemaOfField(field: FieldMeta): ContractSchema {
  return {
    ...(SHAPES[field.type]?.(field) ?? { type: 'string' }),
    'x-labels': field.label,
    ...(field.reference ? { 'x-reference': field.reference.entity } : {}),
    ...(field.options ? { enum: field.options.map((o) => o.value), 'x-options': Object.fromEntries(field.options.map((o) => [o.value, o.label])) } : {}),
    ...(field.nullClears ? { 'x-null-clears': true } : {}),
  };
}
