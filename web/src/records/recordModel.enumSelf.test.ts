import uiMetadata from '../../../contracts/ui-metadata.json';
import { adaptCatalog } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import { buildPayload } from '../views/formValues';
import { lockedFieldsFor, prefillFor } from './recordModel';

describe('prefillFor when $self targets an enum field (PR #701 review)', () => {
  it('prefills and serializes tax-treatment-mapping Edit with plain enum treatment string', () => {
    const contracts = adaptCatalog(uiMetadata);
    const meta = contracts.records?.find((r) => r.entity === 'tax-treatment-mapping');
    const command = contracts.commands.find((c) => c.name === 'tax.set-treatment-mapping');
    expect(meta).toBeDefined();
    expect(command).toBeDefined();

    const edit = meta!.actions?.find((a) => a.command === 'tax.set-treatment-mapping');
    expect(edit).toBeDefined();

    const record = {
      entity: 'tax-treatment-mapping',
      id: 'eu',
      stream: 'tax.treatment-mapping/eu',
      version: 1,
      values: {
        treatment: 'eu',
        rows: [
          { direction: 'sales', category: 'STD', effectiveCategory: 'EU-SVC', productGroup: 'SERVICES' },
        ],
      },
    };

    const prefilled = prefillFor(edit!, command!, meta!, record, '2026-12-10');
    expect(prefilled.treatment).toBe('eu');
    expect(lockedFieldsFor(edit!, prefilled)).toContain('treatment');

    const payload = buildPayload(command!, prefilled, {});
    expect(payload.treatment).toBe('eu');

    const wire = JSON.parse(serializeCommand(command!, payload)) as Record<string, unknown>;
    expect(wire.treatment).toBe('eu');
    expect(wire.rows).toEqual([
      { direction: 'sales', category: 'STD', effectiveCategory: 'EU-SVC', productGroup: 'SERVICES' },
    ]);
  });
});
