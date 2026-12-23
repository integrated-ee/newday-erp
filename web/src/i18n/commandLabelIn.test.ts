import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { commandLabelIn } from './serverText';

// docs/specs/explain-palette-et.md E35 (#1022): a history, an approval or a notice names the kernel's own commands and
// events and the internal ones by their label, though no form or tool offers them.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

describe('the label of a command (E35)', () => {
  it.each([
    ['period.open', 'Open period', 'Ava periood'],
    ['schedule.record-run', 'Record schedule run', 'Registreeri ajakava käivitus'],
    ['period.close', 'Close period', 'Sulge periood'],
  ])('%s is named in both languages', (name, english, estonian) => {
    expect(commandLabelIn(catalog, name, 'en')).toBe(english);
    expect(commandLabelIn(catalog, name, 'et')).toBe(estonian);
  });

  it('a command that is only named is not offered', () => {
    expect(catalog.commands.map((c) => c.name)).not.toContain('period.open');
  });

  it('a name the server does not know, and an older server, show the contract name', () => {
    expect(commandLabelIn(catalog, 'partner.unknown', 'en')).toBe('partner.unknown');
    expect(commandLabelIn({ version: '0', commands: [], queries: [] }, 'period.open', 'en')).toBe('period.open');
  });
});

describe('the label of an event (E35)', () => {
  it.each([
    ['period.opened', 'Period opened', 'Periood avatud'],
    ['sales.invoice-posted', 'Sales invoice posted', 'Müügiarve kinnitatud'],
  ])('%s is in the event labels', (name, english, estonian) => {
    expect(catalog.events?.filter((e) => e.name === name).map((e) => e.label)).toEqual([{ en: english, et: estonian }]);
  });
});
