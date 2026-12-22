import { HttpApiClient } from '../api/http';

/*
 * A server that cannot read (503 `read.not-available`), behind the real HTTP client: the report pages and the VAT return
 * pages say so in the UI language instead of "could not load" (#95).
 */

/** The contract's text of the refusal; the message in the server's body is another one. */
export const UNAVAILABLE = { en: 'The server cannot read data right now.', et: 'Server ei saa praegu andmeid lugeda.' } as const;

/** A client whose every request is refused like that. The answer also names a time to wait. */
export function unavailableServer(): HttpApiClient {
  const error = { code: 'read.not-available', message: 'Reading is not available on this server: no kernel is configured.', field: null, rule: 'kernel-installed', suggestion: null, args: null };
  const fetch = async () => new Response(JSON.stringify({ errors: [error] }), { status: 503, headers: { 'Content-Type': 'application/json', 'Retry-After': '10' } });
  return new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch });
}
