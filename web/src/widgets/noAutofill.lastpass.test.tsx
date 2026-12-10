import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

// docs/specs/ui-permissions.md U85 (#217): checked by hand in Villem's Chrome on 2 Dec 2026, the current LastPass
// extension ignores data-lpignore. Next to the focused field it injects a div[data-lastpass-icon-root] (the icon) and a
// div[data-lastpass-root] (the autofill popup), each with an inline `display: initial !important`, so a stylesheet
// cannot hide them by display. One rule in the web app's global stylesheet hides both by visibility instead:
//   [data-lastpass-icon-root], [data-lastpass-root] { visibility: hidden !important; }
// The token service's sign-in and invitation pages are served by the API host, not by this stylesheet (U78 unchanged).

const src = resolve(process.cwd(), 'src');
const appCssPath = join(src, 'styles', 'app.css');
const appCss = readFileSync(appCssPath, 'utf-8');

const ICON = '[data-lastpass-icon-root]';
const POPUP = '[data-lastpass-root]';

interface CssRule {
  selectors: string[];
  declarations: Map<string, string>;
}

/** The innermost `selectors { declarations }` blocks of a stylesheet (also those inside @media), comments removed. */
function styleRules(css: string): CssRule[] {
  const text = css.replace(/\/\*[\s\S]*?\*\//g, '');
  return [...text.matchAll(/([^{}]+)\{([^{}]*)\}/g)].map(([, selectorText, body]) => ({
    selectors: selectorText!
      .split(',')
      .map((s) => s.trim().replace(/\s+/g, ' '))
      .filter((s) => s.length > 0),
    declarations: new Map(
      body!
        .split(';')
        .map((d) => d.trim())
        .filter((d) => d.includes(':'))
        .map((d) => {
          const colon = d.indexOf(':');
          const value = d
            .slice(colon + 1)
            .trim()
            .replace(/\s*!\s*important$/i, ' !important')
            .replace(/\s+/g, ' ')
            .toLowerCase();
          return [d.slice(0, colon).trim().toLowerCase(), value] as const;
        }),
    ),
  }));
}

/** True when the selector targets exactly that attribute, on any element or on a div. */
const targets = (selector: string, attribute: string) => selector === attribute || selector === `div${attribute}`;

/** An element as LastPass injects it: the attribute, and display forced inline with !important. */
function injected(attribute: 'data-lastpass-icon-root' | 'data-lastpass-root'): HTMLDivElement {
  const div = document.createElement('div');
  div.setAttribute(attribute, '');
  div.setAttribute('style', 'display: initial !important; position: absolute;');
  document.body.appendChild(div);
  return div;
}

describe('U85: the elements LastPass injects are hidden by the global stylesheet', () => {
  afterEach(() => {
    document.head.querySelectorAll('style[data-test-app-css]').forEach((s) => s.remove());
    document.body.replaceChildren();
  });

  it('app.css has one rule whose selector list covers the icon and the popup, and it sets visibility: hidden !important', () => {
    const lastPassRules = styleRules(appCss).filter((rule) => rule.selectors.some((s) => s.includes('data-lastpass')));
    expect(lastPassRules, 'exactly one rule in app.css mentions data-lastpass').toHaveLength(1);
    const rule = lastPassRules[0]!;
    expect(
      rule.selectors.some((s) => targets(s, ICON)),
      `the selector list ${JSON.stringify(rule.selectors)} must cover ${ICON}`,
    ).toBe(true);
    expect(
      rule.selectors.some((s) => targets(s, POPUP)),
      `the selector list ${JSON.stringify(rule.selectors)} must cover ${POPUP}`,
    ).toBe(true);
    expect(rule.declarations.get('visibility'), 'visibility, not display: LastPass sets display inline with !important').toBe(
      'hidden !important',
    );
  });

  it('no other web source mentions data-lastpass: the rule lives once, in src/styles/app.css', () => {
    const sources = (dir: string): string[] =>
      readdirSync(dir).flatMap((entry) => {
        const path = join(dir, entry);
        if (statSync(path).isDirectory()) return sources(path);
        return /\.(ts|tsx|css)$/.test(entry) && !/\.test\.(ts|tsx)$/.test(entry) ? [path] : [];
      });
    const writers = sources(src)
      .filter((path) => readFileSync(path, 'utf-8').includes('data-lastpass'))
      .map((path) => relative(src, path).replaceAll('\\', '/'));
    expect(writers).toEqual(['styles/app.css']);
  });

  it('in the DOM, the injected icon and popup compute to visibility hidden despite their inline display !important', () => {
    const icon = injected('data-lastpass-icon-root');
    const popup = injected('data-lastpass-root');
    const field = document.createElement('input');
    document.body.appendChild(field);

    // Precondition: without the stylesheet they are visible, so the assertions below are about app.css.
    expect(getComputedStyle(icon).visibility, 'precondition: the icon is visible without app.css').toBe('visible');
    expect(getComputedStyle(popup).visibility, 'precondition: the popup is visible without app.css').toBe('visible');

    const style = document.createElement('style');
    style.setAttribute('data-test-app-css', '');
    style.textContent = appCss;
    document.head.appendChild(style);

    expect(getComputedStyle(icon).visibility, 'the LastPass icon').toBe('hidden');
    expect(getComputedStyle(popup).visibility, 'the LastPass autofill popup').toBe('hidden');
    expect(getComputedStyle(field).visibility, 'a business field next to them stays visible').toBe('visible');
  });
});
