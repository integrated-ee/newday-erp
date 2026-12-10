import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta, RecordMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// Spec docs/specs/file-upload.md (#371) on the REAL generated contracts (contracts/ui-metadata.json, read as the browser
// reads GET /contracts): purchase documents and vendors show the Attachments tab (FU15); attachment.add and
// attachment.remove carry what the tab and the form send (FU21, FU28, FU37); the new refusals have texts in both
// languages, so an Estonian user never reads the server's English (FU24, FU25).

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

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
function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity}`);
  return r;
}

describe('real contracts: attachments on purchase documents and vendors (FU15)', () => {
  it.each(['vendor', 'purchase-invoice', 'purchase-credit-memo'])('%s has the Attachments tab and no rendered document', (entity) => {
    expect(record(entity).attachments).toBe(true);
    expect(record(entity).document).toBeUndefined();
  });

  it.each(['customer', 'sales-invoice', 'sales-credit-memo'])('%s keeps its Attachments tab', (entity) => {
    expect(record(entity).attachments).toBe(true);
  });
});

describe('real contracts: what the upload links and removes', () => {
  it('attachment.add takes the record stream, the content values the route answers and the source (default upload)', () => {
    const add = command('attachment.add');
    for (const name of ['record', 'sha256', 'fileName', 'mediaType']) expect(field(add, name), name).toMatchObject({ type: 'text', required: true });
    expect(field(add, 'length')).toMatchObject({ type: 'integer', required: true });
    expect(field(add, 'source').options?.map((o) => o.value)).toContain('upload');
  });

  it('attachment.remove takes the record, the attachment and an optional reason', () => {
    const remove = command('attachment.remove');
    expect(field(remove, 'record')).toMatchObject({ required: true });
    expect(field(remove, 'attachmentId')).toMatchObject({ required: true });
    expect(field(remove, 'reason')).toMatchObject({ required: false });
  });
});

describe('real contracts: the refusals of an upload in English and Estonian', () => {
  it.each([
    ['attachment.too-large', 'The file is larger than 50 MB.', 'Fail on suurem kui 50 MB.'],
    ['attachment.type-not-allowed', 'This type of file cannot be attached. Attach a PDF, an image (PNG, JPEG or TIFF), XML or CSV.', 'Sellist faili ei saa lisada. Lisa PDF, pilt (PNG, JPEG või TIFF), XML või CSV.'],
    ['attachment.empty', 'The file is empty.', 'Fail on tühi.'],
    ['attachment.no-file', 'Choose a file to upload.', 'Vali üleslaaditav fail.'],
    ['attachment.media-type-not-allowed', 'Files of this media type cannot be attached.', 'Selle meediatüübiga faile ei saa lisada.'],
  ])('%s', (code, en, et) => {
    expect(catalog.messages?.errors[code]?.message).toEqual({ en, et });
  });
});
