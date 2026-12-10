import type { ConfigEnv, UserConfig } from 'vite';
import config from '../../vite.config.ts';
import { adaptCatalog } from '../api/adapt';
import { isLocalPath } from '../auth/auth';
import { contractCatalog } from '../test/fixtures';
import { usableViews } from './session';

// Review fixes: dev sign-in never ships, untrusted views never reach the shell, sign-in never
// redirects off-site, and the palette finds "new customer" with the generated metadata too.

type ConfigFn = (env: ConfigEnv) => UserConfig;

describe('vite config', () => {
  it('refuses a production build with the mock API (dev sign-in must never ship)', () => {
    expect(() => (config as ConfigFn)({ command: 'build', mode: 'mock' })).toThrow(/dev sign-in/);
  });

  it('builds normally without the mock', () => {
    const built = (config as ConfigFn)({ command: 'build', mode: 'production' });
    expect(built.define).toEqual({ __NEWDAY_MOCK__: 'false' });
  });
});

describe('usableViews', () => {
  it('keeps valid views and drops null, malformed and half-labelled ones', () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    const valid = { id: 'customer.list', version: 1, kind: 'grid', title: { en: 'Customers', et: 'Kliendid' }, query: 'customer.list' };
    const views = usableViews([null, 5, valid, { ...valid, id: 'x', title: { en: 'Only English' } }, { ...valid, id: 'y', query: 'nope' }], contractCatalog);
    expect(views.map((v) => v.id)).toEqual(['customer.list']);
    expect(warn).toHaveBeenCalledTimes(4);
    warn.mockRestore();
  });
});

describe('isLocalPath', () => {
  it.each([
    ['/', true],
    ['/commands/customer.create', true],
    ['//evil.example', false],
    ['/\\evil.example', false],
    ['https://evil.example/', false],
    ['', false],
    [undefined, false],
  ])('%j → %s', (path, expected) => {
    expect(isLocalPath(path)).toBe(expected);
  });
});

describe('adaptCatalog keywords', () => {
  // Changed for #199 (spec ui-hints UH25): "new" / "uus" were added to every <entity>.create by its name. They now come
  // only from [Keywords] on the C# record (each shipped create command has them, UH35); the adapter adds nothing.
  it('adds no words to <entity>.create commands when the metadata has none', () => {
    const catalog = adaptCatalog({ commands: [{ name: 'customer.create', labels: { en: 'Create customer', et: 'Loo klient' }, fields: [] }] });
    expect(catalog.commands[0]!.keywords).toBeUndefined();
  });
});
