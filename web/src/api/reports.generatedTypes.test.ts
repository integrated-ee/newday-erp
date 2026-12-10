import { spawnSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

// docs/specs/generated-module-routes.md GR27-GR28 (#376): the report client's types come from the OpenAPI generated
// from the C# records (design rule 5: one contract), not from a second, hand-written definition. These tests read the
// sources as text, so they guard against a hand-written type coming back in any form a reviewer would miss.
// (Tests run from web/.)

const web = process.cwd();
const reportsPath = resolve(web, 'src/api/reports.ts');
const generatedPath = resolve(web, 'src/api/generated/openapi.ts');
const scriptPath = resolve(web, 'scripts/generate-contracts.mjs');
const openApi = JSON.parse(readFileSync(resolve(web, '../contracts/openapi.json'), 'utf-8')) as {
  paths: Record<string, unknown>;
  components: { schemas: Record<string, unknown> };
};

/** The wire shapes of the report routes the web reads (reports.ts today declares each by hand). */
const WIRE_TYPES = [
  'ReportCatalogEntry',
  'ReportCatalogKind',
  'ReportText',
  'DimensionFilter',
  'PartyRef',
  'ReportCellRef',
  'ReportCellQuery',
  'ReportCell',
  'ReportResultColumn',
  'ReportResultRow',
  'ReportChecks',
  'ReportResult',
  'CellAccountTotal',
  'CellLine',
  'CellExplanation',
  'GlDetailLine',
  'GlDetailAccount',
  'GlDetailPage',
  'AgedBucket',
  'AgedItem',
  'AgedParty',
  'ControlAccountCheck',
  'AgedReport',
];

/** The report schemas and paths the generated module must carry (GR20, GR21). */
const REPORT_SCHEMAS = ['ReportCatalogEntry', 'ReportResult', 'GlDetailPage', 'AgedReport', 'CellExplanation', 'PreviewReportRequest', 'ExplainReportCellRequest'];
const REPORT_PATHS = ['/reports', '/reports/run/{code}', '/reports/gl-detail', '/reports/aged/{kind}', '/reports/preview', '/reports/explain'];

/** The source without comments, so a name in a doc comment is not mistaken for a declaration. */
function code(path: string): string {
  return readFileSync(path, 'utf-8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

/** Every .ts/.tsx file under a folder, skipping generated/ and node_modules. */
function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return name === 'generated' || name === 'node_modules' ? [] : sources(path);
    return /\.(ts|tsx)$/.test(name) ? [path] : [];
  });
}

/** The right-hand side of `type Name = ...;` (up to the statement's end), or undefined when there is no such alias. */
function aliasOf(text: string, name: string): string | undefined {
  const match = new RegExp(`\\btype\\s+${name}\\b[^=]*=([\\s\\S]*?);`).exec(text);
  return match?.[1];
}

describe('GR27: the report client uses the generated types', () => {
  const text = code(reportsPath);

  it('imports from the generated OpenAPI module', () => {
    // [SCENARIO] reports.ts reads its record shapes from web/src/api/generated/openapi.ts.
    expect(text, 'reports.ts must import its types from ./generated/openapi').toMatch(/from\s+['"]\.\/generated\/openapi(\.ts)?['"]/);
  });

  it.each(WIRE_TYPES)('declares %s by no interface of its own', (name) => {
    // [SCENARIO] An interface is a second definition of a contract (design rule 5).
    expect(text).not.toMatch(new RegExp(`\\binterface\\s+${name}\\b`));
  });

  it.each(WIRE_TYPES)('declares %s by no object literal or string-literal union of its own', (name) => {
    // [SCENARIO] `type X = { ... }` and `type X = 'a' | 'b'` are hand-written contracts too; an alias of the generated
    // types (e.g. `type ReportResult = Exact<Schemas['ReportResult']>`) is what the spec asks for.
    const alias = aliasOf(text, name);
    if (alias === undefined) return;
    expect(alias.trim(), `${name} must not be an object type written by hand`).not.toMatch(/^\{/);
    expect(alias.trim(), `${name} must not be a union of string literals written by hand`).not.toMatch(/^\|?\s*['"]/);
  });

  it('exports the names the report pages use, as aliases of the generated types', () => {
    // [SCENARIO] The pages keep importing ReportResult, GlDetailPage, AgedReport, CellExplanation and ReportCatalogEntry
    // from ./reports; each is now an alias that mentions the generated module's types.
    for (const name of ['ReportResult', 'GlDetailPage', 'AgedReport', 'CellExplanation', 'ReportCatalogEntry']) {
      const alias = aliasOf(text, name);
      expect(alias, `reports.ts must export ${name} as an alias of a generated type`).toBeDefined();
      expect(alias, `${name} must refer to the generated schemas`).toMatch(/\b(components|operations|paths|Schemas?|Wire|Generated)\b/);
    }
  });

  it('no other web source declares a report wire record as an interface', () => {
    // [SCENARIO] Moving the hand-written interfaces to another file would pass the tests above; this one fails it.
    const offenders = sources(resolve(web, 'src')).flatMap((path) => {
      const body = code(path);
      return WIRE_TYPES.filter((name) => new RegExp(`\\binterface\\s+${name}\\b`).test(body)).map((name) => `${relative(web, path)}: ${name}`);
    });
    expect(offenders).toEqual([]);
  });
});

describe('GR28: the generated module is generated and up to date', () => {
  it('exists and says it is generated and must not be edited', () => {
    expect(existsSync(generatedPath), 'web/src/api/generated/openapi.ts must exist').toBe(true);
    const head = readFileSync(generatedPath, 'utf-8').slice(0, 600).toLowerCase();
    expect(head).toMatch(/generated/);
    expect(head).toMatch(/do not (edit|make direct changes)/);
  });

  it('carries every report schema and route of contracts/openapi.json', () => {
    // [SCENARIO] The report routes are in the checked-in OpenAPI (GR20) and therefore in the generated module.
    for (const schema of REPORT_SCHEMAS) expect(Object.keys(openApi.components.schemas), `contracts/openapi.json must have ${schema}`).toContain(schema);
    for (const path of REPORT_PATHS) expect(Object.keys(openApi.paths), `contracts/openapi.json must have ${path}`).toContain(path);

    const generated = existsSync(generatedPath) ? readFileSync(generatedPath, 'utf-8') : '';
    for (const schema of REPORT_SCHEMAS) expect(generated, `the generated module must name ${schema}`).toMatch(new RegExp(`\\b${schema}\\b`));
    for (const path of REPORT_PATHS) expect(generated, `the generated module must name ${path}`).toContain(`"${path}"`);
  });

  it('holds only the declared endpoints with an operation and the schemas they reach', () => {
    // [SCENARIO] GR28 (amended after review): not the whole 1.4 MB document, so a command change never touches this
    // file. The allowed set is computed from contracts/openapi.json: the paths whose operation has x-operation, and every
    // schema reachable from them through $ref.
    const generated = existsSync(generatedPath) ? readFileSync(generatedPath, 'utf-8') : '';
    expect(generated, 'the generated module must exist').not.toBe('');

    type Operation = { 'x-operation'?: string };
    const declared = Object.entries(openApi.paths)
      .filter(([, item]) => Object.values(item as Record<string, Operation>).some((op) => typeof op?.['x-operation'] === 'string'))
      .map(([path]) => path);
    expect(declared).toEqual(expect.arrayContaining(REPORT_PATHS));

    const reachable = new Set<string>();
    const visit = (node: unknown): void => {
      if (Array.isArray(node)) return node.forEach(visit);
      if (node === null || typeof node !== 'object') return;
      for (const [key, value] of Object.entries(node)) {
        if (key === '$ref' && typeof value === 'string' && value.startsWith('#/components/schemas/')) {
          const name = value.slice('#/components/schemas/'.length);
          if (!reachable.has(name)) {
            reachable.add(name);
            visit(openApi.components.schemas[name]);
          }
        } else visit(value);
      }
    };
    declared.forEach((path) => visit(openApi.paths[path]));
    for (const schema of REPORT_SCHEMAS) expect(reachable.has(schema), `${schema} is reached from the report paths`).toBe(true);

    const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const asKey = (name: string) => new RegExp(`^\\s*["']?${escape(name)}["']?\\??:`, 'm');
    const undeclaredPaths = Object.keys(openApi.paths).filter((path) => !declared.includes(path));
    expect(undeclaredPaths).toEqual(expect.arrayContaining(['/records/{entity}/{id}', '/api/identity/invitations/{invitationId}/link']));
    for (const path of undeclaredPaths) expect(generated, `${path} has no x-operation, so it is not generated`).not.toMatch(asKey(path));
    const unreached = Object.keys(openApi.components.schemas).filter((name) => !reachable.has(name));
    expect(unreached).toEqual(expect.arrayContaining(['CommandResult', 'PlanRequest', 'account.create']));
    for (const name of unreached) expect(generated, `${name} is not reached from a declared path, so it is not generated`).not.toMatch(asKey(name));
  });

  it('is exactly what the generator makes from contracts/openapi.json (--check)', () => {
    // [SCENARIO] A record change regenerates contracts/openapi.json (the C# drift test) and then this module; a stale
    // or hand-edited module fails here, like the C# drift test fails a stale contracts/ file.
    expect(existsSync(scriptPath), 'web/scripts/generate-contracts.mjs must exist').toBe(true);
    const run = spawnSync(process.execPath, [scriptPath, '--check'], { cwd: web, encoding: 'utf-8', timeout: 120_000 });
    expect(run.status, `generate-contracts --check must pass:\n${run.stdout}\n${run.stderr}`).toBe(0);
  }, 150_000);
});
