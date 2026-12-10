import { act, screen } from '@testing-library/react';
import type { ReactElement } from 'react';
import type { Principal } from '../api/client';
import type { ActorRef } from '../contracts/types';
import { deferred } from '../test/fixtures';
import { renderIn } from '../test/render';
import { ActorName } from './ActorName';
import { cachedResolver, PrincipalProvider, usePrincipal, type PrincipalResolver } from './principals';

// Villem supervises people and agents from History and Explain. "a2" and "b1" are ids a person cannot
// read; the screen must say "Dev Accountant" and "Agent · MCP client for Dev Accountant" (visual
// language: agent work looks like normal work, marked only by the neutral "Agent" tag with its name).
// Names come from GET /principals/{id}; until one arrives, or when it cannot be found, the id is shown
// exactly as before, so nothing ever renders blank.

const devAccountant: Principal = { id: 'a2', kind: 'person', name: 'Dev Accountant', email: 'accountant@dev', onBehalfOf: null };
const mcpClient: Principal = { id: 'b1', kind: 'agent', name: 'MCP client', email: null, onBehalfOf: null };
const bankImport: Principal = { id: 'p1', kind: 'plugin', name: 'Bank import', email: null, onBehalfOf: null };

const person: ActorRef = { kind: 'person', id: 'a2' };
const agent: ActorRef = { kind: 'agent', id: 'b1' };

/** A resolver answering from a fixed directory; unknown ids are "not found". */
function directory(...principals: Principal[]) {
  return vi.fn<PrincipalResolver>(async (id) => principals.find((p) => p.id === id) ?? null);
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

function renderActor(ui: ReactElement, resolve?: PrincipalResolver, locale: 'en' | 'et' = 'en') {
  return renderIn(resolve ? <PrincipalProvider resolve={resolve}>{ui}</PrincipalProvider> : ui, locale);
}

describe('cachedResolver', () => {
  it('concurrent calls for one id share one request', async () => {
    // [SCENARIO] A History table of 50 changes by the same person must not send 50 identical requests.
    const pending = deferred<Principal | null>();
    const fetch = vi.fn((_id: string) => pending.promise);
    const resolve = cachedResolver(fetch);
    const first = resolve('a2');
    const second = resolve('a2');
    expect(fetch, 'two concurrent calls for one id must share one request').toHaveBeenCalledTimes(1);
    pending.resolve(devAccountant);
    await expect(first).resolves.toEqual(devAccountant);
    await expect(second).resolves.toEqual(devAccountant);
  });

  it('a found principal is cached: a later call does not ask again', async () => {
    const fetch = vi.fn(async (_id: string) => devAccountant);
    const resolve = cachedResolver(fetch);
    await resolve('a2');
    await expect(resolve('a2')).resolves.toEqual(devAccountant);
    expect(fetch, 'a principal already found must come from the cache').toHaveBeenCalledTimes(1);
  });

  it('different ids are asked separately', async () => {
    const fetch = vi.fn(async (id: string) => (id === 'a2' ? devAccountant : mcpClient));
    const resolve = cachedResolver(fetch);
    await expect(resolve('a2')).resolves.toEqual(devAccountant);
    await expect(resolve('b1')).resolves.toEqual(mcpClient);
    expect(fetch.mock.calls.map(([id]) => id)).toEqual(['a2', 'b1']);
  });

  it('not found (null) is cached too', async () => {
    // [SCENARIO] A 404 is an answer, not a failure: a deleted or foreign principal must not be asked
    // for again on every render.
    const fetch = vi.fn(async (_id: string) => null);
    const resolve = cachedResolver(fetch);
    await expect(resolve('gone')).resolves.toBeNull();
    await expect(resolve('gone')).resolves.toBeNull();
    expect(fetch, 'a 404 must be cached like a found principal').toHaveBeenCalledTimes(1);
  });

  it('a rejected fetch resolves null and is not cached: the next call asks again', async () => {
    // [SCENARIO] A network blip must not leave ids on screen for the rest of the session, and must
    // not break the History table with an unhandled rejection.
    const fetch = vi.fn<(id: string) => Promise<Principal | null>>();
    fetch.mockRejectedValueOnce(new Error('network down')).mockResolvedValueOnce(devAccountant);
    const resolve = cachedResolver(fetch);
    await expect(resolve('a2'), 'a failed fetch must resolve null, not reject').resolves.toBeNull();
    await expect(resolve('a2'), 'after a failure the next call must ask again').resolves.toEqual(devAccountant);
    expect(fetch).toHaveBeenCalledTimes(2);
  });
});

function Probe({ actor }: { actor: ActorRef | null | undefined }) {
  const principal = usePrincipal(actor);
  return <span data-testid="probe">{principal === undefined ? 'undefined' : principal === null ? 'null' : principal.name}</span>;
}

describe('usePrincipal', () => {
  it('undefined without a provider', () => {
    renderIn(<Probe actor={person} />);
    expect(screen.getByTestId('probe')).toHaveTextContent('undefined');
  });

  it('undefined while loading, then the principal', async () => {
    const pending = deferred<Principal | null>();
    renderActor(<Probe actor={person} />, async () => pending.promise);
    expect(screen.getByTestId('probe'), 'while the request runs the principal must be undefined').toHaveTextContent('undefined');
    await act(async () => pending.resolve(devAccountant));
    expect(screen.getByTestId('probe')).toHaveTextContent('Dev Accountant');
  });

  it('null when not found', async () => {
    renderActor(<Probe actor={{ kind: 'person', id: 'gone' }} />, directory(devAccountant));
    expect(await screen.findByText('null'), 'a principal that does not exist must be null, not undefined').toBeInTheDocument();
  });

  it('a system actor is never resolved', async () => {
    const resolve = directory(devAccountant);
    renderActor(<Probe actor={{ kind: 'system', id: 'a2' }} />, resolve);
    await settle();
    expect(resolve, 'system actors have no principal to look up').not.toHaveBeenCalled();
  });

  it('no actor: nothing is resolved', async () => {
    const resolve = directory(devAccountant);
    renderActor(<Probe actor={null} />, resolve);
    await settle();
    expect(resolve).not.toHaveBeenCalled();
  });
});

describe('ActorName with a PrincipalProvider: people', () => {
  it('a person shows their name, with their email as the title', async () => {
    // [SCENARIO] Two people can share a name; the email on hover says which one it was.
    const { container } = renderActor(<ActorName actor={person} />, directory(devAccountant));
    const name = await screen.findByText('Dev Accountant');
    expect(name.closest('[title]'), 'the name must sit inside an element titled with the email').toHaveAttribute('title', 'accountant@dev');
    expect(container, 'the id must not be shown once the name is known').not.toHaveTextContent('a2');
  });

  it('a person with an empty name shows their email', async () => {
    renderActor(<ActorName actor={person} />, directory({ ...devAccountant, name: '' }));
    expect(await screen.findByText('accountant@dev'), 'without a name the email must be shown').toBeInTheDocument();
  });

  it('a person without an email has no title', async () => {
    const { container } = renderActor(<ActorName actor={person} />, directory({ ...devAccountant, email: null }));
    await screen.findByText('Dev Accountant');
    expect(container.querySelector('[title]'), 'no email, no title').toBeNull();
  });

  it('without a provider: the id, exactly as before', () => {
    renderIn(<ActorName actor={person} />);
    expect(screen.getByText('a2')).toBeInTheDocument();
  });

  it('while the name is loading: the id', () => {
    renderActor(<ActorName actor={person} />, () => new Promise<Principal | null>(() => {}));
    expect(screen.getByText('a2'), 'until the name arrives the id must be shown, never a blank').toBeInTheDocument();
  });

  it('not found: the id', async () => {
    renderActor(<ActorName actor={{ kind: 'person', id: 'gone' }} />, directory(devAccountant));
    await settle();
    expect(screen.getByText('gone')).toBeInTheDocument();
  });
});

describe('ActorName with a PrincipalProvider: agents and plugins', () => {
  it('an agent acting for a person: "Agent · MCP client for Dev Accountant"', async () => {
    // [SCENARIO] The neutral Agent tag carries the agent's name; "for" names the person it acted for,
    // so Villem sees whose authority the agent used.
    const { container } = renderActor(<ActorName actor={agent} onBehalfOf={person} />, directory(devAccountant, mcpClient));
    expect(await screen.findByText('Agent · MCP client'), 'the tag must name the agent').toBeInTheDocument();
    await screen.findByText(/for Dev Accountant/);
    expect(container).toHaveTextContent('Agent · MCP client for Dev Accountant');
    expect(container, 'no id may remain once both are resolved').not.toHaveTextContent(/\b(a2|b1)\b/);
  });

  it('Estonian: "Agent · MCP client" and "Dev Accountant nimel"', async () => {
    const { container } = renderActor(<ActorName actor={agent} onBehalfOf={person} />, directory(devAccountant, mcpClient), 'et');
    expect(await screen.findByText('Agent · MCP client')).toBeInTheDocument();
    await screen.findByText(/Dev Accountant nimel/);
    expect(container).toHaveTextContent('Agent · MCP client Dev Accountant nimel');
  });

  it('without the onBehalfOf prop, the agent principal\'s own onBehalfOf names the person', async () => {
    // [SCENARIO] An agent registered to act for one person carries that person; the change itself may
    // not repeat it, and the screen must still say for whom it acted.
    const { container } = renderActor(<ActorName actor={agent} />, directory({ ...mcpClient, onBehalfOf: devAccountant }));
    await screen.findByText('Agent · MCP client');
    await screen.findByText(/for Dev Accountant/);
    expect(container).toHaveTextContent('Agent · MCP client for Dev Accountant');
  });

  it('unresolved agent: today\'s "Agent · b1" and "for a2"', () => {
    const { container } = renderIn(<ActorName actor={agent} onBehalfOf={person} />);
    expect(screen.getByText('Agent · b1')).toBeInTheDocument();
    expect(container).toHaveTextContent('Agent · b1 for a2');
  });

  it('agent not found: the id stays in the tag', async () => {
    const { container } = renderActor(<ActorName actor={agent} onBehalfOf={person} />, directory(devAccountant));
    await screen.findByText(/for Dev Accountant/);
    expect(screen.getByText('Agent · b1'), 'an agent that cannot be found keeps its id').toBeInTheDocument();
    expect(container).toHaveTextContent('Agent · b1 for Dev Accountant');
  });

  it('a plugin shows "Plugin · {name}"', async () => {
    renderActor(<ActorName actor={{ kind: 'plugin', id: 'p1' }} />, directory(bankImport));
    expect(await screen.findByText('Plugin · Bank import')).toBeInTheDocument();
  });

  it('unresolved plugin: "Plugin · p1" as today', () => {
    renderIn(<ActorName actor={{ kind: 'plugin', id: 'p1' }} />);
    expect(screen.getByText('Plugin · p1')).toBeInTheDocument();
  });
});

describe('ActorName: system', () => {
  it('a system actor is shown as today and never asks the resolver', async () => {
    // [SCENARIO] System actors (migrations, schedulers) are not principals; asking for them would be a
    // pointless 404 per row.
    const resolve = directory(devAccountant);
    renderActor(<ActorName actor={{ kind: 'system', id: 'migration' }} />, resolve);
    await settle();
    expect(screen.getByText('System · migration')).toBeInTheDocument();
    expect(resolve, 'a system actor must never be resolved').not.toHaveBeenCalled();
  });
});
