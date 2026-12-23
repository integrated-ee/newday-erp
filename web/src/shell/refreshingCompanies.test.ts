import type { CommandResult } from '../contracts/types';
import { fakeClient, result } from '../test/fixtures';
import { refreshingCompanies } from './session';

/*
 * Spec docs/specs/approval-review-card.md, increment A2 (#116), written with the implementation: when a person approves a
 * command that changes the company list, the list is read again as when they had sent it themselves (company-time-zone W8,
 * company-archive section 6). Once, however many there are, and as the archive when it is among them: it decides where the
 * app goes next.
 */

async function changedAfter(command: string, fields: Partial<CommandResult>): Promise<[string, string][]> {
  const changed: [string, string][] = [];
  const client = fakeClient();
  client.execute.mockResolvedValue(result({ status: 'committed', ...fields }));
  await refreshingCompanies(client, (...of) => changed.push(of)).execute(command, {}, 'demo');
  return changed;
}

it.each<[string, string, Partial<CommandResult>, string | null]>([
  ['sent by the person', 'company.archive', {}, 'company.archive'],
  ['approved with a request', 'approval.approve', { alsoRan: ['company.set-time-zone'] }, 'company.set-time-zone'],
  ['approved in an archived company', 'approval.approve', { alsoRan: ['company.unarchive'] }, 'company.unarchive'],
  ['two of them in one request', 'approval.approve', { alsoRan: ['company.set-time-zone', 'company.archive'] }, 'company.archive'],
  ['nothing of the kind', 'approval.approve', { alsoRan: ['customer.create'] }, null],
  ['no other command', 'approval.approve', {}, null],
  ['held for approval itself', 'company.archive', { status: 'pending-approval' }, null],
])('%s', async (_, command, fields, told) => {
  expect(await changedAfter(command, fields)).toEqual(told === null ? [] : [[told, 'demo']]);
});
