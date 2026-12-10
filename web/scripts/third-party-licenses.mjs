#!/usr/bin/env node
// Writes dist/third-party-licenses.txt: the licence and notice files of every npm package the web app ships (#658).
// MIT, BSD and Apache-2.0 ask for their text in every copy, and the web image serves dist/, so the texts go with it.
//
//   node scripts/third-party-licenses.mjs    (the last step of `npm run build`, after `vite build` empties dist/)
//
// What ships is the production packages of package-lock.json (not dev, not devOptional), the same list
// tools/third-party-notices.py puts in THIRD-PARTY-NOTICES.md and checks against the allowed licences. The texts are
// read from node_modules, so `npm ci` must have run; that is why this runs at build time and not in that check.
// A package that ships no licence file gets the MIT text with the author from its package.json when it names MIT;
// any other licence without a file stops the build, so that a person adds its text.
import { existsSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const web = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const out = join(web, 'dist', 'third-party-licenses.txt');
// Same pattern as tools/third-party-notices.py; keep the two in step.
const licenceFile = /^(licen[cs]e|copying|notice|third[-_]?party[-_]?notices?)([-_][a-z0-9]+)?(\.(txt|md|markdown|rtf))?$/i;
// Code-point order, so the output does not depend on the machine's locale.
const byCodePoint = (a, b) => (a < b ? -1 : a > b ? 1 : 0);
const rule = '='.repeat(100);

// The MIT text as SPDX publishes it, without the placeholder copyright line: the same as tools/licences/MIT.txt,
// repeated here because the web image's build context does not include tools/.
const MIT = `MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
USE OR OTHER DEALINGS IN THE SOFTWARE.
`;

const normalise = (text) =>
  text.replace(/^﻿/, '').replace(/\r\n?/g, '\n').split('\n').map((l) => l.trimEnd()).join('\n')
    .replace(/^\n+|\n+$/g, '') + '\n';

const author = (pkg) => {
  const a = pkg.author;
  if (!a) return '';
  return typeof a === 'string' ? a.replace(/\s*<[^>]*>/, '') : a.name ?? '';
};

const lock = JSON.parse(readFileSync(join(web, 'package-lock.json'), 'utf8'));
const entries = new Map(); // heading key -> { heading, text, packages }
const failures = [];
const skipped = [];
let count = 0;

const add = (heading, text, id) => {
  const key = `${heading}\n${text}`; // the same text under the same heading once
  if (!entries.has(key)) entries.set(key, { heading, text, packages: [] });
  entries.get(key).packages.push(id);
};

for (const [path, entry] of Object.entries(lock.packages).sort(([a], [b]) => byCodePoint(a, b))) {
  if (!path || entry.dev || entry.devOptional) continue;
  const dir = join(web, path);
  if (!existsSync(dir)) {
    // A platform-specific optional package not installed here: named, so the file says what it leaves out.
    if (entry.optional) { skipped.push(path); continue; }
    failures.push(`${path} is not installed: run npm ci first`);
    continue;
  }
  count++;
  const name = path.split('node_modules/').pop();
  const id = `${name} ${entry.version}`;
  const files = readdirSync(dir)
    .filter((f) => licenceFile.test(f) && statSync(join(dir, f)).isFile())
    .sort((a, b) => byCodePoint(a.toLowerCase(), b.toLowerCase()));
  for (const f of files) add(f, normalise(readFileSync(join(dir, f), 'utf8')), id);
  if (files.some((f) => /^(licen[cs]e|copying)/i.test(f))) continue;
  if (entry.license !== 'MIT') {
    failures.push(`${id} ships no licence file and names ${JSON.stringify(entry.license)}: add its text here`);
    continue;
  }
  // No licence file: the MIT text unchanged, with the author as package.json gives it (not a copyright line).
  const pkg = JSON.parse(readFileSync(join(dir, 'package.json'), 'utf8'));
  const who = author(pkg) ? `author in its package.json: ${author(pkg)}` : 'no author in its package.json';
  add(`no licence file in the package; MIT as its package.json names (${who})`, MIT, id);
}

if (failures.length) {
  for (const f of failures) console.error(`third-party-licenses: ${f}`);
  process.exit(1);
}

const lines = [
  'Third-party licences: the New Day ERP web app',
  '',
  'New Day ERP is licensed under the GNU Affero General Public License, version 3 only (LICENSE.txt, next to this',
  'file). The web app ships the npm packages below, each under its own licence. This file holds their licence and',
  'notice files, each distinct text once with the packages that ship it; THIRD-PARTY-NOTICES.md in the repository',
  'lists every package and its licence.',
  '',
  `Written by web/scripts/third-party-licenses.mjs when the web app is built: ${count} packages.`,
  ...(skipped.length ? [`Optional packages not installed on the build machine, so not included: ${skipped.join(', ')}.`] : []),
  '',
];
const sorted = [...entries.values()].sort((a, b) =>
  byCodePoint(a.packages[0].toLowerCase(), b.packages[0].toLowerCase()) || byCodePoint(a.heading, b.heading));
for (const { heading, text, packages } of sorted) lines.push(rule, `${heading} of: ${packages.join(', ')}`, rule, '', text);
writeFileSync(out, lines.join('\n'));
console.log(`third-party-licenses: wrote dist/third-party-licenses.txt (${count} packages, ${entries.size} texts)`);
