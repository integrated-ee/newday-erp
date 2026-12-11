import { useState } from 'react';
import { screen, waitFor } from '@testing-library/react';
import { ApiError } from '../api/http';
import type { QueryMeta } from '../contracts/types';
import { deferred, fakeClient } from '../test/fixtures';
import { BLANK, DOOR, MRP10_ROWS, requirementsQuery, requirementsView, searchPlanning } from '../test/planningFixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import type { ListParams } from './listParams';
import type { LookupOption } from '../widgets/types';

// docs/specs/planning.md MRP81 (#492) on the Material requirements grid, with the two web capabilities the plan grids
// need: filter-pickers.md section 7 (FP71-FP74: an item picker that takes several values, sent as one comma-separated
// parameter) and list-usability-2.md section 5 (LV81-LV83: no request and "Fill in {field} to see this." until the
// required filters are filled in).
//
// The chips of a multi-value picker: each chosen value shows as a chip labelled by its option's label, with a button
// named "Remove {label}" (et "Eemalda {label}") that removes it (erratum PE14, SIGNATURES.md).

type Client = ReturnType<typeof fakeClient>;

function planClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) => searchPlanning(entity, text));
  client.queryPage.mockImplementation(async () => ({ rows: MRP10_ROWS, nextAfter: null }));
  return client;
}

const sent = (c: Client) => c.queryPage.mock.calls.map((call) => ({ ...(call[2] ?? {}) }));
const lastSent = (c: Client) => ({ ...(c.queryPage.mock.calls.at(-1)?.[2] ?? {}) });
const picker = (name: RegExp) => screen.getByRole('combobox', { name });
const ITEM = /^(Item|Kaup)$/;
const LOCATION = /^(Location|Ladu)$/;
/** Lets pending effects and fetches run, so "no request was sent" is checked after they would have been. */
const settle = () => new Promise((r) => setTimeout(r, 50));

function Page({ client, initial = {}, onParams, query = requirementsQuery }: { client: Client; initial?: ListParams; onParams: (p: ListParams) => void; query?: QueryMeta }) {
  const [params, setParams] = useState<ListParams>(initial);
  return (
    <GridViewRenderer
      query={query}
      view={requirementsView}
      client={client}
      companyId="co-1"
      currency="EUR"
      onOpen={vi.fn()}
      params={params}
      onParamsChange={(p) => {
        onParams(p);
        setParams(p);
      }}
    />
  );
}

function render(initial: ListParams = {}, client = planClient(), locale: 'en' | 'et' = 'en') {
  const onParams = vi.fn<(p: ListParams) => void>();
  const utils = renderIn(<Page client={client} initial={initial} onParams={onParams} />, locale);
  return { ...utils, client, onParams };
}

async function pick(user: ReturnType<typeof renderIn>['user'], name: RegExp, text: string, option: RegExp) {
  await user.clear(picker(name));
  await user.type(picker(name), text);
  await user.click(await screen.findByRole('option', { name: option }));
}

describe('LV81-LV83: the required filters', () => {
  it('LV81: with no parameters no list request is sent and the grid says to fill in Item', async () => {
    const { client } = render();

    expect(await screen.findByText('Fill in Item to see this.')).toBeInTheDocument();
    await settle();
    expect(client.queryPage).not.toHaveBeenCalled();
  });

  it('LV81 in Estonian: Selle nägemiseks täida Kaup.', async () => {
    const { client } = render({}, planClient(), 'et');

    expect(await screen.findByText('Selle nägemiseks täida Kaup.')).toBeInTheDocument();
    await settle();
    expect(client.queryPage).not.toHaveBeenCalled();
  });

  it('LV82: after DOOR it asks for Location and still sends nothing; after PLANT one request from page 1', async () => {
    const { user, client } = render();
    await screen.findByText('Fill in Item to see this.');

    await pick(user, ITEM, 'DOOR', /DOOR/);
    expect(await screen.findByText('Fill in Location to see this.')).toBeInTheDocument();
    await settle();
    expect(client.queryPage).not.toHaveBeenCalled();

    await pick(user, LOCATION, 'PLANT', /PLANT/);
    await waitFor(() => expect(client.queryPage).toHaveBeenCalledTimes(1));
    expect(lastSent(client)).toEqual({ itemNo: 'DOOR', locationCode: 'PLANT' });
    expect(client.queryPage.mock.calls[0]?.[3]).toBeUndefined();
    expect(screen.queryByText('Fill in Location to see this.')).not.toBeInTheDocument();
  });

  it('LV83: Clear filters clears both, shows the text of LV81 again and sends no request', async () => {
    const { user, client } = render({ itemNo: 'DOOR', locationCode: 'PLANT' });
    await screen.findByText('SO-1/1');
    const calls = client.queryPage.mock.calls.length;

    await user.click(screen.getByRole('button', { name: 'Clear filters' }));

    expect(await screen.findByText('Fill in Item to see this.')).toBeInTheDocument();
    await settle();
    expect(client.queryPage.mock.calls.length).toBe(calls);
    expect(screen.queryByText('SO-1/1')).not.toBeInTheDocument();
  });
});

describe('MRP81: Material requirements', () => {
  it('shows MRP10\'s rows with status as its option label and the planning date', async () => {
    render({ itemNo: 'DOOR', locationCode: 'PLANT' });

    for (const document of ['SO-1/1', 'MO-1/1', 'P-1/1', 'P-2/1']) {
      expect(await screen.findByText(document)).toBeInTheDocument();
    }
    expect(screen.getAllByText('Proposed').length).toBeGreaterThanOrEqual(3);
    expect(screen.getAllByText('Covered').length).toBeGreaterThanOrEqual(1);
    expect(screen.getAllByText('2026-12-07').length).toBeGreaterThanOrEqual(1);
    expect(screen.queryByText('proposed')).not.toBeInTheDocument();
  });

  it('in Estonian the status options read Ettepanekuga and Kaetud and the planning date shows as 07.12.2026', async () => {
    render({ itemNo: 'DOOR', locationCode: 'PLANT' }, planClient(), 'et');

    await screen.findByText('SO-1/1');
    expect(screen.getAllByText('07.12.2026').length).toBeGreaterThanOrEqual(1);
    expect(screen.getAllByText('Kaetud').length).toBeGreaterThanOrEqual(1);
    expect(screen.getAllByText('Ettepanekuga').length).toBeGreaterThanOrEqual(3);
  });
});

describe('FP71-FP74: an item picker that takes several values', () => {
  it('FP71: DOOR, then BLANK, then DOOR again: chips DOOR and BLANK; itemNo=DOOR, then DOOR,BLANK; the third pick adds nothing', async () => {
    const { user, client, onParams } = render({ locationCode: 'PLANT' });
    await screen.findByText('Fill in Item to see this.');

    await pick(user, ITEM, 'DOOR', /DOOR/);
    await waitFor(() => expect(lastSent(client)).toEqual({ itemNo: 'DOOR', locationCode: 'PLANT' }));

    await pick(user, ITEM, 'BLANK', /BLANK/);
    await waitFor(() => expect(lastSent(client)).toEqual({ itemNo: 'DOOR,BLANK', locationCode: 'PLANT' }));
    const calls = client.queryPage.mock.calls.length;

    await pick(user, ITEM, 'DOOR', /DOOR/);
    await settle();
    expect(client.queryPage.mock.calls.length).toBe(calls);
    expect(onParams).toHaveBeenLastCalledWith(expect.objectContaining({ itemNo: 'DOOR,BLANK', locationCode: 'PLANT' }));
    expect(screen.getByRole('button', { name: 'Remove DOOR' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Remove BLANK' })).toBeInTheDocument();
    expect(sent(client).map((s) => s['itemNo'])).toEqual(['DOOR', 'DOOR,BLANK']);
  });

  it('FP72: removing DOOR sends itemNo=BLANK; removing BLANK drops the parameter and the required-filter text shows', async () => {
    const { user, client, onParams } = render({ itemNo: 'DOOR,BLANK', locationCode: 'PLANT' });
    await screen.findByRole('button', { name: 'Remove DOOR' });

    await user.click(screen.getByRole('button', { name: 'Remove DOOR' }));
    await waitFor(() => expect(lastSent(client)).toEqual({ itemNo: 'BLANK', locationCode: 'PLANT' }));
    const calls = client.queryPage.mock.calls.length;

    await user.click(screen.getByRole('button', { name: 'Remove BLANK' }));
    expect(await screen.findByText('Fill in Item to see this.')).toBeInTheDocument();
    await settle();
    expect(client.queryPage.mock.calls.length).toBe(calls);
    expect(onParams.mock.calls.at(-1)?.[0]).not.toHaveProperty('itemNo');
  });

  it('PE14: in Estonian the chip remove buttons are named Eemalda {label}', async () => {
    const { user, client } = render({ itemNo: 'DOOR,BLANK', locationCode: 'PLANT' }, planClient(), 'et');

    await user.click(await screen.findByRole('button', { name: 'Eemalda DOOR' }));

    await waitFor(() => expect(lastSent(client)).toEqual({ itemNo: 'BLANK', locationCode: 'PLANT' }));
    expect(screen.getByRole('button', { name: 'Eemalda BLANK' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Eemalda DOOR' })).not.toBeInTheDocument();
  });

  it('FP73: after a reload both values are sent at once, the chips show the labels once the lookup answers, an unknown value shows itself', async () => {
    const client = planClient();
    const labels = deferred<LookupOption[]>();
    client.lookup.mockImplementation(async (entity, text) => (entity === 'item' && text === 'DOOR' ? labels.promise : searchPlanning(entity, text)));

    render({ itemNo: 'DOOR,NOPE', locationCode: 'PLANT' }, client);

    await waitFor(() => expect(client.queryPage).toHaveBeenCalled());
    expect(client.queryPage.mock.calls[0]?.[2]).toEqual({ itemNo: 'DOOR,NOPE', locationCode: 'PLANT' });

    labels.resolve([DOOR, BLANK]);
    expect(await screen.findByRole('button', { name: 'Remove DOOR' })).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Remove NOPE' })).toBeInTheDocument();
    expect(client.lookup.mock.calls.filter((c) => c[0] === 'item' && c[1] === 'DOOR')).toHaveLength(1);
    expect(client.lookup.mock.calls.filter((c) => c[0] === 'item' && c[1] === 'NOPE')).toHaveLength(1);
  });

  it('FP74: the server\'s query.parameter-invalid for 21 items shows as the list\'s error and the chips stay', async () => {
    const twentyOne = Array.from({ length: 21 }, (_, i) => `I-${i + 1}`).join(',');
    const client = planClient();
    client.queryPage.mockImplementation(async () => {
      throw new ApiError('itemNo takes at most 20 values.', 400, 'query.parameter-invalid');
    });

    render({ itemNo: twentyOne, locationCode: 'PLANT' }, client);

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Remove I-1' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Remove I-21' })).toBeInTheDocument();
    expect(client.queryPage.mock.calls[0]?.[2]).toEqual({ itemNo: twentyOne, locationCode: 'PLANT' });
  });
});

describe('LV87-LV88 (#544): Planning date (single-date filter)', () => {
  it('LV87-LV88: entering a planning date sends asOf=yyyy-MM-dd and clearing it removes asOf', async () => {
    const { user, client, onParams } = render({ itemNo: 'DOOR', locationCode: 'PLANT' });
    await screen.findByText('SO-1/1');

    const dateInput = screen.getByRole('textbox', { name: 'Planning date' });
    await user.type(dateInput, '2026-12-15');
    await user.tab();

    await waitFor(() => expect(lastSent(client)).toEqual({ itemNo: 'DOOR', locationCode: 'PLANT', asOf: '2026-12-15' }));
    expect(onParams).toHaveBeenLastCalledWith({ itemNo: 'DOOR', locationCode: 'PLANT', asOf: '2026-12-15' });

    await user.clear(dateInput);
    await user.tab();

    await waitFor(() => expect(lastSent(client)).toEqual({ itemNo: 'DOOR', locationCode: 'PLANT' }));
    expect(onParams).toHaveBeenLastCalledWith({ itemNo: 'DOOR', locationCode: 'PLANT' });
  });

  it('in Estonian the single-date filter is labelled Planeerimise kuupäev and accepts dd.mm.yyyy', async () => {
    const { user, client } = render({ itemNo: 'DOOR', locationCode: 'PLANT' }, planClient(), 'et');
    await screen.findByText('SO-1/1');

    const dateInput = screen.getByRole('textbox', { name: 'Planeerimise kuupäev' });
    await user.type(dateInput, '15.12.2026');
    await user.tab();

    await waitFor(() => expect(lastSent(client)).toEqual({ itemNo: 'DOOR', locationCode: 'PLANT', asOf: '2026-12-15' }));
  });
});
