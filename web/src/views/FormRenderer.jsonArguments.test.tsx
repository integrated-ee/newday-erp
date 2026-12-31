import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta } from '../contracts/types';
import { describedByText, fakeClient, refused } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// #1102: the schedule forms on the REAL contracts (contracts/ui-metadata.json). A step's Arguments are typed as JSON and
// go out as that JSON; a stored value is shown as JSON text and, unchanged, goes out as the same value.
const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const command = (name: string): CommandMeta => catalog.commands.find((c) => c.name === name)!;

type Client = ReturnType<typeof fakeClient>;

function renderForm(name: string, stepArguments: unknown, client: Client = fakeClient()) {
  const utils = renderIn(
    <FormRenderer
      command={command(name)}
      client={client}
      companyId="co-1"
      width={1440}
      currency="EUR"
      simulateDelay={0}
      initialValues={{
        code: 'NIGHTLY',
        name: 'Nightly run',
        steps: [{ command: 'sample.run', arguments: stepArguments }],
        recurrence: { cron: '0 3 * * *', timeZone: '' },
      }}
    />,
    'en',
  );
  return { client, ...utils };
}

const argumentsBox = () => screen.getByRole<HTMLInputElement | HTMLTextAreaElement>('textbox', { name: /^Arguments/ });

/** The body the HTTP client would send for the payload the form handed over. */
function sent(name: string, call: unknown[] | undefined): string {
  return serializeCommand(command(name), call![1] as Parameters<typeof serializeCommand>[1]);
}

async function submit(user: ReturnType<typeof renderIn>['user'], button: string, client: Client) {
  await user.click(screen.getByRole('button', { name: button }));
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
}

describe('schedule forms: the arguments of a step (#1102)', () => {
  it('Create schedule sends typed JSON as an object, in simulate and in execute', async () => {
    const { client, user } = renderForm('schedule.create', '');
    await user.click(argumentsBox());
    await user.paste('{"overwrite": true, "limit": 100.10}');
    await submit(user, 'Create schedule', client);

    const body = sent('schedule.create', client.execute.mock.calls[0]);
    expect(JSON.parse(body).steps).toEqual([{ command: 'sample.run', arguments: { overwrite: true, limit: 100.1 } }]);
    expect(body).toContain('100.10');
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    expect(JSON.parse(sent('schedule.create', client.simulate.mock.calls.at(-1))).steps[0].arguments).toEqual({ overwrite: true, limit: 100.1 });
  });

  it('text that is not JSON goes out as typed and the refusal is shown at the field', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(
      refused({ code: 'schedule.invalid-arguments', message: 'The arguments must be a JSON object.', field: 'steps[0].arguments', rule: null, suggestion: null } as Parameters<typeof refused>[0]),
    );
    const { user } = renderForm('schedule.create', '', client);
    await user.click(argumentsBox());
    await user.paste('{overwrite}');
    await submit(user, 'Create schedule', client);

    expect(JSON.parse(sent('schedule.create', client.execute.mock.calls[0])).steps[0].arguments).toBe('{overwrite}');
    await waitFor(() => expect(argumentsBox()).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(argumentsBox())).toContain('The arguments must be a JSON object.');
    expect(argumentsBox()).toHaveValue('{overwrite}');
  });

  it.each<[string, Record<string, unknown>]>([
    ['with members', { overwrite: true, days: 30, codes: ['A1', '007'], nested: { none: null } }],
    ['empty', {}],
  ])('Change schedule shows a stored object (%s) as JSON text and sends it unchanged', async (_, stored) => {
    const { client, user } = renderForm('schedule.update', stored);
    expect(JSON.parse(argumentsBox().value)).toEqual(stored);
    await submit(user, 'Change schedule', client);
    expect(JSON.parse(sent('schedule.update', client.execute.mock.calls[0])).steps).toEqual([{ command: 'sample.run', arguments: stored }]);
  });

  it('Change schedule sends an edited stored value as the new JSON', async () => {
    const { client, user } = renderForm('schedule.update', { overwrite: true });
    await user.clear(argumentsBox());
    await user.paste('{"overwrite": false}');
    await submit(user, 'Change schedule', client);
    expect(JSON.parse(sent('schedule.update', client.execute.mock.calls[0])).steps[0].arguments).toEqual({ overwrite: false });
  });
});
