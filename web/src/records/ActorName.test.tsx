import { renderIn } from '../test/render';
import type { Principal } from '../api/client';
import { ActorName } from './ActorName';
import { cachedResolver, PrincipalProvider } from './principals';

/*
 * Spec docs/specs/approval-review-card.md, decision 8 with RVA41 (#116), written with the implementation: whoever has a name
 * chose it, so what cannot be seen in it is shown as its code wherever it stands.
 */

const RLO = String.fromCodePoint(0x202e);
const FILLER = String.fromCodePoint(0x3164);
const person: Principal = { id: 'p-1', kind: 'person', name: `Mari${RLO} Maasikas`, email: `mari${FILLER}@example.com`, onBehalfOf: null };
const known: Record<string, Principal> = { 'p-1': person, 'a-1': { id: 'a-1', kind: 'agent', name: `Agent${FILLER}`, email: null, onBehalfOf: person } };

it.each([
  ['a person', { kind: 'person', id: 'p-1' }, 'Mari[U+202E] Maasikas'],
  ['an agent, and the person it acts for', { kind: 'agent', id: 'a-1' }, 'Agent · Agent[U+3164] for Mari[U+202E] Maasikas'],
  ['one that is not known', { kind: 'person', id: `p-2${RLO}` }, 'p-2[U+202E]'],
] as const)('%s', async (_, actor, shown) => {
  const { container } = renderIn(
    <PrincipalProvider resolve={cachedResolver(async (id: string) => known[id] ?? null)}>
      <ActorName actor={actor} />
    </PrincipalProvider>,
  );
  await vi.waitFor(() => expect(container).toHaveTextContent(shown));
  const titled = container.querySelector('[title]');
  if (titled) expect(titled).toHaveAttribute('title', 'mari[U+3164]@example.com');
});
