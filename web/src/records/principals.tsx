import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import type { Principal } from '../api/client';
import type { ActorRef } from '../contracts/types';

/** Finds something by its id; null when it cannot be found (or the request failed). Never rejects. */
export type Resolver<T> = (id: string) => Promise<T | null>;

export type PrincipalResolver = Resolver<Principal>;

/**
 * A resolver that asks `fetch` once per id (ADR 0009 item 2): concurrent calls share one request; what was found and
 * "not found" (null) are kept as long as the resolver is; a rejected fetch is not kept (the next call asks again) and
 * resolves null, so a network blip never breaks a table.
 */
export function cachedResolver<T>(fetch: Resolver<T>): Resolver<T> {
  const cache = new Map<string, Promise<T | null>>();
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

/** What `resolve` finds for the id: undefined while it looks, and without a resolver or an id; null when it finds nothing. */
export function useResolved<T>(resolve: Resolver<T> | null, id: string | null): T | null | undefined {
  const [state, setState] = useState<{ id: string; found: T | null } | null>(null);

  useEffect(() => {
    if (!resolve || !id) return;
    let live = true;
    void resolve(id).then((found) => {
      if (live) setState({ id, found });
    });
    return () => {
      live = false;
    };
  }, [resolve, id]);

  return resolve && id && state?.id === id ? state.found : undefined;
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
  return useResolved(useContext(PrincipalContext), actor && actor.kind !== 'system' && actor.id ? actor.id : null);
}
