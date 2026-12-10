import { localize, interpolate } from './index';
import { en, et, MESSAGES } from './messages';

// Slice 1: labels exist in Estonian and English. A missing or empty string shows a blank button
// to one of the two audiences; a placeholder renamed in one language prints "{name}" literally.

const placeholders = (s: string) => [...s.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort();

describe('UI messages', () => {
  it('et and en have exactly the same keys', () => {
    expect(Object.keys(et).sort()).toEqual(Object.keys(en).sort());
    expect(Object.keys(MESSAGES).sort()).toEqual(['en', 'et']);
  });

  it('no string is empty in either language', () => {
    for (const [locale, messages] of Object.entries(MESSAGES)) {
      for (const [key, value] of Object.entries(messages)) {
        expect(value.trim(), `${locale}.${key}`).not.toBe('');
      }
    }
  });

  it('placeholders are identical per key', () => {
    for (const key of Object.keys(en) as (keyof typeof en)[]) {
      expect(placeholders(et[key]), key).toEqual(placeholders(en[key]));
    }
  });
});

describe('slice-1 polish messages', () => {
  // [SCENARIO] The agreed wording for the preview that waits for required fields and for a value the
  // server says is required. `form.required` stays the asterisk's "required"; the field message is a
  // separate key so the two cannot drift into each other.
  it.each([
    ['preview.incomplete', 'Fill in the required fields to see the journal lines.', 'Täida kohustuslikud väljad, et näha kandeid.'],
    ['form.valueRequired', 'Required.', 'Kohustuslik väli.'],
  ])('%s: en "%s", et "%s"', (key, english, estonian) => {
    expect((en as Record<string, string>)[key], `en.${key}`).toBe(english);
    expect((et as Record<string, string>)[key], `et.${key}`).toBe(estonian);
  });

  it('form.required is unchanged (the required-field marker)', () => {
    expect(en['form.required']).toBe('required');
    expect(et['form.required']).toBe('kohustuslik');
  });
});

describe('localize', () => {
  it('returns the label in the requested language', () => {
    expect(localize({ et: 'Nimi', en: 'Name' }, 'et')).toBe('Nimi');
    expect(localize({ et: 'Nimi', en: 'Name' }, 'en')).toBe('Name');
  });

  it('falls back to the other language, then to ""', () => {
    expect(localize({ et: '', en: 'Name' }, 'et')).toBe('Name');
    expect(localize({ et: 'Nimi', en: '' }, 'en')).toBe('Nimi');
    expect(localize({ et: '', en: '' }, 'en')).toBe('');
    expect(localize(undefined, 'et')).toBe('');
  });
});

describe('interpolate', () => {
  it('fills placeholders and leaves unknown ones visible', () => {
    expect(interpolate('Remove line {n}', { n: 2 })).toBe('Remove line 2');
    expect(interpolate('Hello {who}', {})).toBe('Hello {who}');
  });
});
