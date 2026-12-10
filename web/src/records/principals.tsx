import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import type { Principal } from '../api/client';
import type { ActorRef } from '../contracts/types';

/** Finds a principal by id; null when it cannot be found (or the request failed). Never rejects. */
export type PrincipalResolver = (id: string) => Promise<Principal | null>;

/**
 * A resolver that asks `fetch` once per id (ADR 0009 item 2): concurrent calls share one request;
 * found principals and "not found" (null) are cached for the session; a rejected fetch is not cached
 * (the next call asks again) and resolves null, so a network blip never breaks a table.
 */
export function cachedResolver(fetch: (id: string) => Promise<Principal | null>): PrincipalResolver {
  const cache = new Map<string, Promise<Principal | null>>();
  return (id) => {
    const known = cache.get(id);
    if (known) return known;
    const pending = fetch(id).then(
      (found) => found,
      () => {
        cache.delete(id);
        return null;
      },
    );
    cache.set(id, pending);
    return pending;
  };
}

const PrincipalContext = createContext<PrincipalResolver | null>(null);

/** Makes principal names available to `ActorName` (the session provides one per signed-in session). */
export function PrincipalProvider({ resolve, children }: { resolve: PrincipalResolver; children: ReactNode }) {
  return <PrincipalContext.Provider value={resolve}>{children}</PrincipalContext.Provider>;
}

/**
 * The principal of an actor once resolved: undefined while loading or without a provider, null when it
 * was not found. System actors are not principals and are never resolved.
 */
export function usePrincipal(actor: ActorRef | null | undefined): Principal | null | undefined {
  const resolve = useContext(PrincipalContext);
  const id = actor && actor.kind !== 'system' && actor.id ? actor.id : null;
  const [state, setState] = useState<{ id: string; principal: Principal | null } | null>(null);

  useEffect(() => {
    if (!resolve || !id) return;
    let live = true;
    void resolve(id).then((principal) => {
      if (live) setState({ id, principal });
    });
    return () => {
      live = false;
    };
  }, [resolve, id]);

  if (!resolve || !id) return undefined;
  return state && state.id === id ? state.principal : undefined;
}
