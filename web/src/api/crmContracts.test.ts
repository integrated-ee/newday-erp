import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// CRM spec (docs/specs/slice-2/crm.md) R46-R48 on the REAL generated contracts: contacts, opportunities,
// interactions and quotes are forms generated from contracts/ui-metadata.json (design rule 5). A new
// record's id is drawn by the client per intent (like commandId), never typed or picked; references are
// pickers of the CRM lookups; a quote's lines are the sales invoice lines; the invoice takes the quote.

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}
function field(c: CommandMeta, name: string): FieldMeta {
  const f = c.fields.find((x) => x.name === name);
  if (!f) throw new Error(`${c.name} has no field ${name}; it has ${c.fields.map((x) => x.name).join(', ')}`);
  return f;
}

describe('real contracts: the CRM commands are there, in both languages', () => {
  it.each([
    'contact.create',
    'contact.update',
    'contact.link-party',
    'crm.create-opportunity',
    'crm.move-opportunity',
    'crm.win-opportunity',
    'crm.lose-opportunity',
    'crm.log-interaction',
    'crm.complete-task',
    'crm.define-pipeline',
    'sales.create-quote',
    'sales.issue-quote',
    'sales.accept-quote',
    'sales.decline-quote',
  ])('%s has an en and an et title and every field is labelled in both', (name) => {
    const c = command(name);
    expect(c.label.en?.trim(), `${name} needs an English title`).toBeTruthy();
    expect(c.label.et?.trim(), `${name} needs an Estonian title`).toBeTruthy();
    for (const f of c.fields.filter((x) => x.name !== 'commandId')) {
      expect(f.label.en?.trim(), `${name}.${f.name} needs an English label`).toBeTruthy();
      expect(f.label.et?.trim(), `${name}.${f.name} needs an Estonian label`).toBeTruthy();
    }
  });
});

describe('real contracts: the new record\'s id is drawn by the client, never typed', () => {
  it.each([
    ['contact.create', 'contactId'],
    ['crm.create-opportunity', 'opportunityId'],
    ['crm.log-interaction', 'interactionId'],
    ['sales.create-quote', 'quoteId'],
  ])('%s: %s is a hidden client-generated id, not a lookup of existing records', (name, member) => {
    // [SCENARIO] As customer.create's customerId (#207): shown as a reference, the form would ask the person
    // to pick an existing record in order to create a new one.
    const id = field(command(name), member);
    expect(id.type, `${name}.${member} must be a client-generated id`).toBe('id');
    expect(id.hints?.hidden, 'a person never types the new id').toBe(true);
    expect(id.reference).toBeUndefined();
  });

  it.each([
    ['crm.move-opportunity', 'opportunityId', 'opportunity'],
    ['sales.issue-quote', 'quoteId', 'sales-quote'],
    ['crm.complete-task', 'interactionId', 'interaction'],
  ])('%s: %s stays a reference to the existing %s', (name, member, entity) => {
    expect(field(command(name), member)).toMatchObject({ type: 'reference', reference: { entity } });
  });
});

describe('real contracts: CRM pickers', () => {
  it('a person\'s company and an opportunity\'s contact are pickers of contact', () => {
    expect(field(command('contact.create'), 'companyContactId')).toMatchObject({ type: 'reference', reference: { entity: 'contact' } });
    expect(field(command('crm.create-opportunity'), 'contactId')).toMatchObject({ type: 'reference', reference: { entity: 'contact' }, required: true });
  });

  it('a stage is a picker of the current pipeline (crm-stage)', () => {
    expect(field(command('crm.move-opportunity'), 'stage')).toMatchObject({ type: 'reference', reference: { entity: 'crm-stage' }, required: true });
  });

  it('contact.create: the kind is a choice of company or person', () => {
    const kind = field(command('contact.create'), 'kind');
    expect(kind.type).toBe('enum');
    expect(kind.options?.map((o) => o.value).sort()).toEqual(['company', 'person']);
  });

  it('crm.log-interaction: the kind is call, meeting, email or task', () => {
    const kind = field(command('crm.log-interaction'), 'kind');
    expect(kind.options?.map((o) => o.value).sort()).toEqual(['call', 'email', 'meeting', 'task']);
  });
});

describe('real contracts: a quote has the sales invoice lines and the invoice takes the quote', () => {
  it('sales.create-quote lines have exactly the fields of sales.post-invoice lines', () => {
    // [SCENARIO] "Reuse the sales line model": one line model, so a quote's lines become the invoice's unchanged.
    const quoteLines = field(command('sales.create-quote'), 'lines').fields?.map((f) => f.name);
    const invoiceLines = field(command('sales.post-invoice'), 'lines').fields?.map((f) => f.name);
    expect(quoteLines).toEqual(invoiceLines);
    expect(quoteLines).toContain('taxCategory');
  });

  it('sales.create-quote: customer is a picker and the dates are required', () => {
    const quote = command('sales.create-quote');
    expect(field(quote, 'customerId')).toMatchObject({ type: 'reference', reference: { entity: 'customer' }, required: true });
    expect(field(quote, 'quoteDate').required).toBe(true);
    expect(field(quote, 'validUntil').required).toBe(true);
  });

  it('sales.post-invoice: quoteId is an optional picker of sales-quote', () => {
    expect(field(command('sales.post-invoice'), 'quoteId')).toMatchObject({ type: 'reference', reference: { entity: 'sales-quote' }, required: false });
  });
});
