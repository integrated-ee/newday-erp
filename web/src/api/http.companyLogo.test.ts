import { ApiError, COMPANY_HEADER, HttpApiClient } from './http';

// Spec docs/specs/invoice-logo-and-address.md increment B (#503): the client of POST and GET /documents/logo. Unlike
// `download` and `uploadAttachmentContent` it takes 202 as an answer (CL36b) and reads the typed error of a 500 (CL35a,
// CL6d). It may use fetch or XMLHttpRequest: both are answered by the same script here.

interface Sent {
  method: string;
  url: string;
  headers: Record<string, string>;
  body: unknown;
}

interface Answer {
  status: number;
  body?: string | Uint8Array<ArrayBuffer>;
  type?: string;
}

let sent: Sent[] = [];
let answer: Answer | 'network' = { status: 500 };

const fetchFake = vi.fn<typeof globalThis.fetch>(async (input, init) => {
  sent.push({ method: init?.method ?? 'GET', url: String(input), headers: Object.fromEntries(new Headers(init?.headers).entries()), body: init?.body });
  if (answer === 'network') throw new TypeError('Failed to fetch');
  return new Response(answer.body ?? null, { status: answer.status, headers: { 'content-type': answer.type ?? 'application/json' } });
});

class FakeXhr extends EventTarget {
  upload = new EventTarget();
  status = 0;
  readyState = 0;
  responseType = '';
  response: unknown = null;
  responseText = '';
  private readonly request: Sent = { method: '', url: '', headers: {}, body: undefined };

  open(method: string, url: string) {
    this.request.method = method;
    this.request.url = url;
  }

  setRequestHeader(name: string, value: string) {
    this.request.headers[name.toLowerCase()] = value;
  }

  getResponseHeader(name: string) {
    return name.toLowerCase() === 'content-type' && answer !== 'network' ? (answer.type ?? 'application/json') : null;
  }

  getAllResponseHeaders() {
    return '';
  }

  send(body: unknown) {
    this.request.body = body;
    sent.push(this.request);
    queueMicrotask(() => {
      const failed = answer === 'network';
      if (answer !== 'network') {
        this.status = answer.status;
        this.responseText = typeof answer.body === 'string' ? answer.body : '';
        this.response = this.responseType === 'json' ? JSON.parse(this.responseText || 'null') : this.responseText;
      }
      this.readyState = 4;
      this.dispatchEvent(new Event(failed ? 'error' : 'load'));
      this.dispatchEvent(new Event('loadend'));
    });
  }
}

const logo = () => new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], 'logo.png', { type: 'image/png' });

const onUnauthorized = vi.fn();

const api = () => new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok-1', onUnauthorized, fetch: fetchFake });

const refusal = (code: string, field: string | null = 'file') => JSON.stringify({ errors: [{ code, message: 'The server says no.', field, rule: null, suggestion: null, args: null }] });

const uploaded = { sha256: 'a'.repeat(64), length: 4, mediaType: 'image/png', width: 400, height: 120 };

beforeEach(() => {
  sent = [];
  onUnauthorized.mockClear();
  vi.stubGlobal('XMLHttpRequest', FakeXhr);
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('HttpApiClient.uploadCompanyLogo', () => {
  it('POSTs the file as the multipart field "file" with the token and the company', async () => {
    answer = { status: 200, body: JSON.stringify({ ...uploaded, changed: true, approvalId: null }) };

    expect(await api().uploadCompanyLogo(logo(), 'co-1')).toEqual({ ok: true, uploaded: { ...uploaded, changed: true, approvalId: null } });

    expect(sent).toHaveLength(1);
    expect([sent[0]!.method, sent[0]!.url]).toEqual(['POST', '/api/documents/logo']);
    expect(sent[0]!.headers['authorization']).toBe('Bearer tok-1');
    expect(sent[0]!.headers[COMPANY_HEADER.toLowerCase()]).toBe('co-1');
    // The browser writes the multipart boundary itself.
    expect(sent[0]!.headers['content-type']).toBeUndefined();
    expect(((sent[0]!.body as FormData).get('file') as File).name).toBe('logo.png');
  });

  it('CL36b: 202 is an answer: the change waits for the approval it names', async () => {
    answer = { status: 202, body: JSON.stringify({ ...uploaded, changed: false, approvalId: 'ap-1' }) };

    expect(await api().uploadCompanyLogo(logo(), 'co-1')).toEqual({ ok: true, uploaded: { ...uploaded, changed: false, approvalId: 'ap-1' } });
  });

  it.each([
    [400, 'company-logo.empty'],
    [403, 'company-logo.needs-person'],
    [413, 'company-logo.too-large'],
    [415, 'company-logo.type-not-allowed'],
    [422, 'company-logo.unreadable'],
    [500, 'company-logo.content-damaged'],
    [503, 'upload.busy'],
  ])('CL37: %i resolves the refusal %s', async (status, code) => {
    answer = { status, body: refusal(code) };

    expect(await api().uploadCompanyLogo(logo(), 'co-1')).toEqual({ ok: false, error: expect.objectContaining({ code, field: 'file' }) });
  });

  it('a network failure and a 500 without a typed error reject; 401 tells the shell', async () => {
    answer = 'network';
    await expect(api().uploadCompanyLogo(logo(), 'co-1')).rejects.toThrow(/^(?!Not implemented)/);
    answer = { status: 500, body: '<html>oops</html>', type: 'text/html' };
    await expect(api().uploadCompanyLogo(logo(), 'co-1')).rejects.toBeInstanceOf(ApiError);
    answer = { status: 401, body: refusal('auth.unauthenticated', null) };
    await expect(api().uploadCompanyLogo(logo(), 'co-1')).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
  });
});

describe('HttpApiClient.getCompanyLogo', () => {
  it('GETs the picture with the token and the company', async () => {
    answer = { status: 200, body: new Uint8Array([1, 2, 3]), type: 'image/png' };

    const read = await api().getCompanyLogo('co-1');

    expect([sent[0]!.method, sent[0]!.url]).toEqual(['GET', '/api/documents/logo']);
    expect(sent[0]!.headers['authorization']).toBe('Bearer tok-1');
    expect(sent[0]!.headers[COMPANY_HEADER.toLowerCase()]).toBe('co-1');
    expect(read.ok && read.logo?.size).toBe(3);
  });

  it('404 company-logo.not-set is "no logo"', async () => {
    answer = { status: 404, body: refusal('company-logo.not-set', null) };

    expect(await api().getCompanyLogo('co-1')).toEqual({ ok: true, logo: null });
  });

  it('CL35a: a 500 keeps its code, so the page can say that the picture cannot be read', async () => {
    answer = { status: 500, body: refusal('company-logo.content-damaged', null) };

    expect(await api().getCompanyLogo('co-1')).toEqual({ ok: false, error: expect.objectContaining({ code: 'company-logo.content-damaged' }) });
  });

  it('any other failure is never "no logo": another 404 or a 500 without a code rejects or is a refusal', async () => {
    for (const other of [{ status: 404, body: '<html>', type: 'text/html' }, { status: 502, body: '' }] satisfies Answer[]) {
      answer = other;
      await expect(api().getCompanyLogo('co-1')).rejects.toBeInstanceOf(ApiError);
    }
  });
});

describe('HttpApiClient.getWaitingCompanyLogo (#920)', () => {
  it('GETs the picture of the approval with the token and the company', async () => {
    answer = { status: 200, body: new Uint8Array([1, 2, 3]), type: 'image/png' };

    const read = await api().getWaitingCompanyLogo('ap/1', 'co-1');

    expect([sent[0]!.method, sent[0]!.url]).toEqual(['GET', '/api/documents/logo/approvals/ap%2F1']);
    expect(sent[0]!.headers['authorization']).toBe('Bearer tok-1');
    expect(sent[0]!.headers[COMPANY_HEADER.toLowerCase()]).toBe('co-1');
    expect(read.ok && read.logo?.size).toBe(3);
  });

  it.each(['approval.not-pending', 'approval.not-found'])('CL46: 404 %s means that nothing waits any more', async (code) => {
    answer = { status: 404, body: refusal(code, 'approvalId') };

    expect(await api().getWaitingCompanyLogo('ap-1', 'co-1')).toEqual({ ok: true, logo: null });
  });

  it.each([
    [500, 'company-logo.content-damaged'],
    [403, 'auth.not-permitted'],
  ])('%i keeps its code %s', async (status, code) => {
    answer = { status, body: refusal(code, null) };

    expect(await api().getWaitingCompanyLogo('ap-1', 'co-1')).toEqual({ ok: false, error: expect.objectContaining({ code }) });
  });

  it('an answer without a typed error and a network failure reject; 401 tells the shell', async () => {
    answer = { status: 404, body: '<html>', type: 'text/html' };
    await expect(api().getWaitingCompanyLogo('ap-1', 'co-1')).rejects.toBeInstanceOf(ApiError);
    answer = 'network';
    await expect(api().getWaitingCompanyLogo('ap-1', 'co-1')).rejects.toThrow('Failed to fetch');
    answer = { status: 401, body: refusal('auth.unauthenticated', null) };
    await expect(api().getWaitingCompanyLogo('ap-1', 'co-1')).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
  });
});
