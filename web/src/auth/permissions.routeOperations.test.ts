import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { operationPermittedBy, permittedBy } from './permissions';

// docs/specs/file-upload.md decision 12 (#371): upload needs the route operation attachment.upload as well as
// attachment.add. GET /me/commands lists the operation like a command; it is in no catalogue, so the list alone decides.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

describe('operationPermittedBy', () => {
  it('attachment.upload is not a command of the catalogue, so permittedBy never offers it', () => {
    expect(catalog.commands.some((c) => c.name === 'attachment.upload')).toBe(false);
    expect(permittedBy(catalog.commands, [], ['attachment.add', 'attachment.upload'])('attachment.upload')).toBe(false);
  });

  it('a listed operation is permitted; an unlisted one is not', () => {
    expect(operationPermittedBy(['attachment.add', 'attachment.upload'])('attachment.upload')).toBe(true);
    expect(operationPermittedBy(['attachment.add'])('attachment.upload')).toBe(false);
    expect(operationPermittedBy([])('attachment.upload')).toBe(false);
  });

  it('without the server list no operation is offered', () => {
    expect(operationPermittedBy(null)('attachment.upload')).toBe(false);
  });
});
