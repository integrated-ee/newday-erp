import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';

// docs/specs/agent-redaction.md AR61 (#576): the generated contracts carry the new optional members, and no hand-written
// type repeats them (design rule 5). The web is a person and gets no `redacted` itself (decision 12). The generated web
// types (src/api/generated/openapi.ts) are not checked here: the generator emits only routes declared with `x-operation`
// and the schemas they reach (generated-module-routes GR28), and none of those reaches RecordResponse, HistoryResponse or
// CommandResult, the schemas that carry `redacted`.

const openApi = JSON.parse(readFileSync(resolve(process.cwd(), '../contracts/openapi.json'), 'utf-8')) as {
  components: { schemas: Record<string, { properties?: Record<string, { type?: unknown; items?: { type?: unknown } }>; required?: string[] }> };
};
const uiMetadata = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const handWritten = readFileSync(resolve(process.cwd(), 'src/contracts/types.ts'), 'utf-8');

describe('AR61: the generated contracts of agent redaction', () => {
  it('RecordResponse has an optional redacted: string[]', () => {
    const record = openApi.components.schemas['RecordResponse'];
    expect(record?.properties?.['redacted']).toBeDefined();
    expect(record?.properties?.['redacted']?.items?.type).toBe('string');
    expect(record?.required ?? []).not.toContain('redacted');
  });

  it('the UI metadata flags untrusted fields', () => {
    expect(uiMetadata).toContain('"untrusted": true');
  });

  it('no hand-written type declares redacted', () => {
    expect(handWritten).not.toMatch(/\bredacted\??:/);
  });
});
