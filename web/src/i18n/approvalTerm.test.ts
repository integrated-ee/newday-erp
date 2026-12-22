import { readdirSync, readFileSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { et } from './messages';

// #887: what waits for a person's approval "ootab kinnitamist" (kinnitama, kinnitus) in every Estonian text; never the
// other word (heaks kiitma, heakskiit), and never the same thing as "ootab kinnitust". The C# sources have the same rule
// in tests/NewDay.Architecture.Tests/ApprovalTermTests.cs.

const OTHER_WORDS = [
  /heaks(\s+\p{L}+){0,2}\s*-?kii?[dt]/iu,
  /\bkii?[dt]\p{L}*\s+(\p{L}+\s+){0,3}heaks/iu,
  /\boo[dt]a\p{L}*\s+(\p{L}+\s+){0,3}kinnitust/iu,
  /\bkinnitust\s+(\p{L}+\s+){0,3}oo[dt]a/iu,
];

/** Texts where the other word is right, such as a term of an authority: the text's key or path, and why. None so far. */
const EXCEPTIONS: Readonly<Record<string, string>> = {};

const wrong = (texts: readonly (readonly [string, string])[]) =>
  texts.filter(([where, text]) => !(where in EXCEPTIONS) && OTHER_WORDS.some((w) => w.test(text))).map(([where, text]) => `${where}: ${text}`);

/** Every `et` text of a JSON value, with its path. */
function estonianTexts(value: unknown, path = ''): [string, string][] {
  if (typeof value !== 'object' || value === null) return [];
  return Object.entries(value).flatMap(([key, child]) => (key === 'et' && typeof child === 'string' ? [[path, child] as [string, string]] : estonianTexts(child, `${path}/${key}`)));
}

/** The app's own files, without its tests and generated types: some Estonian texts stand beside the code. */
function sources(folder: string): string[] {
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    const path = join(folder, entry.name);
    if (entry.isDirectory()) return entry.name === 'test' || entry.name === 'generated' ? [] : sources(path);
    return /\.tsx?$/.test(entry.name) && !/\.test\.tsx?$/.test(entry.name) ? [path] : [];
  });
}

describe('#887 one Estonian term for an approval', () => {
  it('the rule finds the other words, and lets kinnitamine and kinnitus pass', () => {
    const other = [
      'Ootab heakskiitu',
      'kui inimene selle heaks kiidab',
      'heaks kiitmata',
      'heaks ei kiidetud',
      'Kiida taotlus heaks',
      'Agent kiitis selle heaks',
      'ootab juba kinnitust',
      'ootab veel inimese kinnitust',
      'Oota kinnitust',
      'oodata kinnitust',
      'võib kinnitust oodata',
    ];
    for (const text of other) {
      expect(OTHER_WORDS.some((w) => w.test(text)), text).toBe(true);
    }
    for (const text of ['Ootab kinnitamist', 'ootab veel inimese kinnitamist', 'See kinnitus ei oota enam', 'Kinnitust taotletud', 'Palu kinnitust teiselt inimeselt.', 'Kinnitatud']) {
      expect(OTHER_WORDS.some((w) => w.test(text)), text).toBe(false);
    }
  });

  it('in the web catalogue', () => {
    expect(wrong(Object.entries(et))).toEqual([]);
    expect(et['each.waiting']).toMatch(/^Ootab kinnitamist: /);
  });

  it('in the texts of the generated contracts (labels, options, hints, errors)', () => {
    const texts = estonianTexts(JSON.parse(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
    expect(texts.length).toBeGreaterThan(1000);
    expect(wrong(texts)).toEqual([]);
  });

  it('in the texts written beside the code', () => {
    const root = resolve(process.cwd(), 'src');
    const lines = sources(root).flatMap((file) => readFileSync(file, 'utf-8').split('\n').map((line, i) => [`${relative(root, file)}:${i + 1}`, line] as const));
    expect(lines.length).toBeGreaterThan(1000);
    expect(wrong(lines)).toEqual([]);
  });
});
