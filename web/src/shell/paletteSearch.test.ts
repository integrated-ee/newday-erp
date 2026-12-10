import { foldText, searchPalette, type PaletteItem } from './paletteSearch';

// Spec U1/U2: the command palette is how people start everything ("new customer" -> the customer
// form). Search is structured, no AI (design doc, "Palette"). Estonian users type Estonian words
// even with the UI in English, and often without diacritics on a foreign keyboard.

const createCustomer: PaletteItem = {
  id: 'customer.create',
  kind: 'command',
  label: { en: 'Create customer', et: 'Loo klient' },
  keywords: { en: ['new customer'], et: ['uus klient'] },
  detail: 'customer.create',
};
const customersView: PaletteItem = {
  id: 'view.customers',
  kind: 'view',
  label: { en: 'Customers', et: 'Kliendid' },
};
const postInvoice: PaletteItem = {
  id: 'sales.post-invoice',
  kind: 'command',
  label: { en: 'Post sales invoice', et: 'Kinnita müügiarve' },
  keywords: { en: ['new invoice'], et: ['uus arve'] },
  detail: 'sales.post-invoice',
};
const salesView: PaletteItem = { id: 'view.sales', kind: 'view', label: { en: 'Sales', et: 'Müük' } };
const salesReport: PaletteItem = { id: 'view.sales-report', kind: 'view', label: { en: 'Sales report', et: 'Müügiaruanne' } };
const acme: PaletteItem = { id: 'company.acme', kind: 'company', label: { en: 'Acme OÜ', et: 'Acme OÜ' } };

const items = [createCustomer, customersView, postInvoice, salesView, salesReport, acme];
const ids = (list: PaletteItem[]) => list.map((i) => i.id);

describe('foldText', () => {
  it('lowercases and strips Estonian diacritics', () => {
    expect(foldText('Õun Ärge Öö Ülo Šokk Žürii')).toBe('oun arge oo ulo sokk zurii');
    expect(foldText('MÜÜK')).toBe('muuk');
  });
});

describe('searchPalette', () => {
  it('"new customer" finds Create customer through its keywords and nothing else', () => {
    // U2. Every token must prefix a word: "new" prefixes no word of "Customers", so the view is
    // not a match at all, and Create customer is the only - therefore first - result.
    expect(ids(searchPalette(items, 'new customer', 'en'))).toEqual(['customer.create']);
  });

  it('"customer" ranks the Customers view first because its label starts with the query', () => {
    // Ranking rule 1 beats input order: Create customer comes earlier in the list but its label
    // only contains the token.
    expect(ids(searchPalette(items, 'customer', 'en'))).toEqual(['view.customers', 'customer.create']);
  });

  it('Estonian keywords match while the UI is in English', () => {
    expect(ids(searchPalette(items, 'uus klient', 'en'))).toEqual(['customer.create']);
  });

  it('matches word prefixes ("kliend" finds Kliendid)', () => {
    // Decision 8a tier 5: "kliend" (6 letters) is one substitution from the whole word "klient" (Loo klient), so
    // Create customer is found too, after Kliendid, which matches by prefix.
    expect(ids(searchPalette(items, 'kliend', 'et'))).toEqual(['view.customers', 'customer.create']);
  });

  it('ignores diacritics in both directions', () => {
    expect(ids(searchPalette(items, 'muuk', 'et'))).toContain('view.sales');
    expect(ids(searchPalette(items, 'MÜÜK', 'et'))).toContain('view.sales');
    expect(ids(searchPalette(items, 'acme ou', 'en'))).toEqual(['company.acme']);
  });

  it('every token must prefix some word ("cust cre")', () => {
    expect(ids(searchPalette(items, 'cust cre', 'en'))).toEqual(['customer.create']);
  });

  it('a token that matches nothing excludes the item', () => {
    expect(searchPalette(items, 'customer zzz', 'en')).toEqual([]);
  });

  // E30 (decision 8a) replaces the earlier "ustomer finds nothing" (infix was a follow-up, open question 1).
  it('E30: "ustomer" finds Create customer and Customers inside the word, in input order', () => {
    expect(ids(searchPalette(items, 'ustomer', 'en'))).toEqual(['customer.create', 'view.customers']);
  });

  it('E30: "customer" still ranks the Customers view first', () => {
    expect(ids(searchPalette(items, 'customer', 'en'))).toEqual(['view.customers', 'customer.create']);
  });

  it('E30: "us" finds neither (too short to match inside a word)', () => {
    expect(searchPalette(items, 'us', 'en')).toEqual([]);
    expect(searchPalette([createCustomer, customersView], 'us', 'et')).toEqual([]);
  });

  it.each(['', '   '])('empty query %j returns all items in input order', (query) => {
    expect(searchPalette(items, query, 'en')).toEqual(items);
  });

  it('matches on the id and the detail (contract names)', () => {
    // Power users type contract names straight from the docs.
    expect(ids(searchPalette(items, 'customer.cr', 'en'))).toEqual(['customer.create']);
    expect(ids(searchPalette(items, 'post-inv', 'en'))).toEqual(['sales.post-invoice']);
  });

  it('ranks: label starts with query, then current-locale label/keywords contain all tokens, then the rest; ties keep input order', () => {
    const invoicesView: PaletteItem = { id: 'view.invoices', kind: 'view', label: { en: 'Invoices', et: 'Arved' } };
    const ledger: PaletteItem = {
      id: 'view.ledger',
      kind: 'view',
      label: { en: 'Ledger', et: 'Pearaamat' },
      keywords: { en: ['invoice postings'] },
    };
    const otherLocaleOnly: PaletteItem = {
      id: 'view.other',
      kind: 'view',
      label: { en: 'Receivables', et: 'Invoice nõuded' },
    };
    const postsInvoices: PaletteItem = {
      id: 'view.post',
      kind: 'view',
      label: { en: 'Post invoices', et: 'Kinnita arved' },
    };
    const invoicesArchive: PaletteItem = {
      id: 'view.archive',
      kind: 'view',
      label: { en: 'Invoice archive', et: 'Arhiiv' },
    };
    const list = [otherLocaleOnly, ledger, postsInvoices, invoicesView, invoicesArchive];
    expect(ids(searchPalette(list, 'invoice', 'en'))).toEqual([
      'view.invoices', // tier 1, input order
      'view.archive', // tier 1
      'view.ledger', // tier 2 (keywords), input order
      'view.post', // tier 2 (label)
      'view.other', // tier 3: only the Estonian label matches
    ]);
  });

  it('ranking uses the current locale label', () => {
    // "loo" starts the Estonian label of Create customer; "sales" starts two English labels and
    // only appears inside the third.
    expect(ids(searchPalette(items, 'loo', 'et'))[0]).toBe('customer.create');
    expect(ids(searchPalette([salesReport, salesView, postInvoice], 'sales', 'en'))).toEqual([
      'view.sales-report',
      'view.sales',
      'sales.post-invoice',
    ]);
  });

  it('does not mutate its input', () => {
    const copy = [...items];
    searchPalette(items, 'customer', 'en');
    expect(items).toEqual(copy);
  });
});

// Decision 8a (#243 follow-up): a query word also matches inside a word (3+ letters) and with one typo (5+ letters,
// optimal string alignment distance 1 against some beginning of a word). Prefix tiers 1-3 rank first, then (4)
// prefix-or-inside, then (5) some word needed a typo; ties keep input order.
describe('searchPalette: inside words and one typo (decision 8a)', () => {
  const view = (id: string, en: string, et: string, extra: Partial<PaletteItem> = {}): PaletteItem => ({
    id,
    kind: 'view',
    label: { en, et },
    ...extra,
  });

  describe('E32: invoices, not inventory', () => {
    const invoices = view('view.invoices', 'Invoices', 'Arved');
    const archive = view('view.invoice-archive', 'Invoice archive', 'Arvete arhiiv');
    const inventory = view('view.inventory', 'Inventory', 'Laoseis');
    const list = [invoices, inventory, archive];

    it('"invoic" finds the two invoice items and not Inventory', () => {
      expect(ids(searchPalette(list, 'invoic', 'en'))).toEqual(['view.invoices', 'view.invoice-archive']);
    });

    it('"invoce" finds the invoice items by one missing letter and not Inventory (two edits away)', () => {
      expect(ids(searchPalette(list, 'invoce', 'en'))).toEqual(['view.invoices', 'view.invoice-archive']);
    });
  });

  describe('E33: prefix before typo; 4-letter words are never corrected', () => {
    const saldes = view('view.saldes', 'Saldes', 'Saldes');
    const sales = view('view.sales', 'Sales', 'Müük');

    it('"sales" against Saldes then Sales (input order) ranks the prefix match Sales first, the typo Saldes after', () => {
      expect(ids(searchPalette([saldes, sales], 'sales', 'en'))).toEqual(['view.sales', 'view.saldes']);
    });

    it('"sael" (one swap from "sale") finds nothing', () => {
      const sale = view('view.sale', 'Sale', 'Müük');
      expect(searchPalette([saldes, sales, sale], 'sael', 'en')).toEqual([]);
    });
  });

  describe('inside a word', () => {
    const salesInvoices = view('view.sales-invoices', 'Sales invoices', 'Müügiarved');
    const taxRate = view('view.tax-rate', 'Tax rate', 'Käibemaksumäär');

    it('a 3-letter word matches inside a word ("arv" finds Müügiarved)', () => {
      expect(ids(searchPalette([salesInvoices], 'arv', 'et'))).toEqual(['view.sales-invoices']);
    });

    it('the spec examples: "arve" finds Müügiarved, "maks" finds Käibemaksumäär, diacritics ignored', () => {
      expect(ids(searchPalette([salesInvoices, taxRate], 'arve', 'et'))).toEqual(['view.sales-invoices']);
      expect(ids(searchPalette([salesInvoices, taxRate], 'maks', 'et'))).toEqual(['view.tax-rate']);
      expect(ids(searchPalette([salesInvoices, taxRate], 'MÄÄR', 'et'))).toEqual(['view.tax-rate']);
    });

    it('a 2-letter word never matches inside ("ar" does not find Müügiarve)', () => {
      const item = view('view.invoice', 'Sales invoice', 'Müügiarve');
      expect(searchPalette([item], 'ar', 'et')).toEqual([]);
      expect(searchPalette([item], 'ar', 'en')).toEqual([]);
    });

    it('every query word must still match: one word inside, another matching nothing excludes the item', () => {
      expect(searchPalette([salesInvoices], 'arve zzz', 'et')).toEqual([]);
    });

    it('one word by prefix and another inside a word is found', () => {
      expect(ids(searchPalette([salesInvoices], 'sales arve', 'en'))).toEqual(['view.sales-invoices']);
    });

    it('matches inside a word of the id and of the detail', () => {
      const byId = view('purchase.post-invoice', 'Book bill', 'Kirjenda');
      const byDetail = view('view.x', 'Book bill', 'Kirjenda', { detail: 'customer.create' });
      expect(ids(searchPalette([byId, byDetail], 'chase', 'en'))).toEqual(['purchase.post-invoice']);
      expect(ids(searchPalette([byId, byDetail], 'stomer', 'en'))).toEqual(['view.x']);
    });

    it('matches inside a keyword of the other language', () => {
      const item = view('view.y', 'Documents', 'Dokumendid', { keywords: { et: ['kreeditarved'] } });
      expect(ids(searchPalette([item], 'arved', 'en'))).toEqual(['view.y']);
    });
  });

  describe('one typo', () => {
    const invoices = view('view.invoices', 'Invoices', 'Arved');

    it.each([
      ['inovice', 'two neighbouring letters swapped'],
      ['invoize', 'one letter wrong'],
      ['invoce', 'one letter missing'],
      ['invoicce', 'one letter extra'],
      ['inovi', 'a 5-letter word, swapped, against a beginning of the word'],
    ])('"%s" (%s) finds Invoices', (query) => {
      expect(ids(searchPalette([invoices], query, 'en'))).toEqual(['view.invoices']);
    });

    it('a 4-letter word is never corrected ("inov" does not find Invoices)', () => {
      expect(searchPalette([invoices], 'inov', 'en')).toEqual([]);
    });

    it('two edits are too many', () => {
      expect(searchPalette([invoices], 'imvoize', 'en')).toEqual([]); // two wrong letters
      expect(searchPalette([invoices], 'ivnoce', 'en')).toEqual([]); // a swap and a missing letter
    });

    it('a typo against the id or the detail is found', () => {
      const byDetail = view('view.z', 'Book bill', 'Kirjenda', { detail: 'customer.create' });
      expect(ids(searchPalette([byDetail], 'custmer', 'en'))).toEqual(['view.z']);
    });

    it('a typo against a keyword of either language is found', () => {
      const item = view('view.k', 'Documents', 'Dokumendid', { keywords: { et: ['käibemaks'] } });
      expect(ids(searchPalette([item], 'kaibemask', 'en'))).toEqual(['view.k']);
    });

    it('a multi-word query with one typo word and one prefix word is found', () => {
      const item = view('view.si', 'Sales invoices', 'Müügiarved');
      expect(ids(searchPalette([item], 'sales inovice', 'en'))).toEqual(['view.si']);
    });

    it('in tier 5 a 5+ letter word reaches words sharing its first letters but the last ("invoc" reaches "invoke")', () => {
      const invoke = view('view.invoke', 'Invoke hook', 'Käivita');
      expect(ids(searchPalette([invoke], 'invoc', 'en'))).toEqual(['view.invoke']);
    });
  });

  describe('ranking: tiers 4 and 5 after tiers 1-3, ties keep input order', () => {
    const tier1 = view('t1', 'Invoice list', 'Arvete loend');
    const tier2 = view('t2', 'Ledger', 'Pearaamat', { keywords: { en: ['invoice postings'] } });
    const tier3 = view('t3', 'Receivables', 'Invoice nõuded');
    const tier4 = view('t4', 'Salesinvoices', 'Müügiarved');
    const tier5 = view('t5', 'Invoce book', 'Raamat');

    it('a single query word reaching each tier ranks them 1, 2, 3, 4, 5 whatever the input order', () => {
      expect(ids(searchPalette([tier5, tier4, tier3, tier2, tier1], 'invoice', 'en'))).toEqual(['t1', 't2', 't3', 't4', 't5']);
      expect(ids(searchPalette([tier1, tier5, tier3, tier4, tier2], 'invoice', 'en'))).toEqual(['t1', 't2', 't3', 't4', 't5']);
    });

    it('ties in tier 4 keep input order', () => {
      const a = view('a', 'Salesinvoices', 'Müügiarved');
      const b = view('b', 'Purchaseinvoices', 'Ostuarved');
      expect(ids(searchPalette([a, b], 'invoice', 'en'))).toEqual(['a', 'b']);
      expect(ids(searchPalette([b, a], 'invoice', 'en'))).toEqual(['b', 'a']);
    });

    it('ties in tier 5 keep input order', () => {
      const a = view('a', 'Invoce book', 'Raamat');
      const b = view('b', 'Invoise file', 'Fail');
      expect(ids(searchPalette([a, b], 'invoice', 'en'))).toEqual(['a', 'b']);
      expect(ids(searchPalette([b, a], 'invoice', 'en'))).toEqual(['b', 'a']);
    });

    it('a query that needs a typo for one word ranks in tier 5 even if its other word is a label prefix', () => {
      // "sales" prefixes both labels. "invoce" prefixes y's Estonian keyword (tier 3) but needs a typo for x
      // ("invoices"), so x is tier 5 and ranks after y despite coming first in the input.
      const x = view('x', 'Sales invoices', 'Müügiarved');
      const y = view('y', 'Sales', 'Müük', { keywords: { et: ['invoceread'] } });
      expect(ids(searchPalette([x, y], 'sales invoce', 'en'))).toEqual(['y', 'x']);
    });

    it('an inside-word match ranks after a match by prefix of any word (tier 3 before tier 4)', () => {
      const inside = view('inside', 'Kreeditarved', 'Kreeditarved');
      const otherLocale = view('other', 'Credit memos', 'Arve kreedit');
      expect(ids(searchPalette([inside, otherLocale], 'arve', 'en'))).toEqual(['other', 'inside']);
    });
  });
});
