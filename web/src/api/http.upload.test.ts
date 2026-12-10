import { ApiError, COMPANY_HEADER, HttpApiClient } from './http';

// Spec docs/specs/file-upload.md (#371) "How it fits together", FU1-FU4, FU7, FU22: HttpApiClient.uploadAttachmentContent
// sends the file as the multipart field `file` to POST /attachments/content with the token and the company header,
// reports upload progress (so it uses XMLHttpRequest: fetch has no upload progress), resolves the stored content or the
// route's typed refusal, and rejects on transport failures. XMLHttpRequest is replaced by a scripted fake.

type Listener = (event: Record<string, unknown>) => void;

class FakeTarget {
  private readonly listeners = new Map<string, Listener[]>();

  addEventListener(type: string, listener: Listener) {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  removeEventListener(type: string, listener: Listener) {
    this.listeners.set(type, (this.listeners.get(type) ?? []).filter((l) => l !== listener));
  }

  fire(type: string, event: Record<string, unknown> = {}) {
    const self = this as unknown as Record<string, unknown>;
    const handler = self[`on${type}`];
    const full = { type, target: this, currentTarget: this, ...event };
    if (typeof handler === 'function') (handler as Listener).call(this, full);
    for (const listener of this.listeners.get(type) ?? []) listener.call(this, full);
  }
}

class FakeXhr extends FakeTarget {
  static last: FakeXhr | null = null;

  readonly upload = new FakeTarget();
  method = '';
  url = '';
  headers: Record<string, string> = {};
  body: unknown = undefined;
  status = 0;
  readyState = 0;
  responseType: XMLHttpRequestResponseType = '';
  response: unknown = null;
  responseText = '';
  withCredentials = false;
  timeout = 0;
  private responseHeaders: Record<string, string> = {};

  constructor() {
    super();
    FakeXhr.last = this;
  }

  open(method: string, url: string) {
    this.method = method;
    this.url = url;
    this.readyState = 1;
  }

  setRequestHeader(name: string, value: string) {
    this.headers[name.toLowerCase()] = value;
  }

  getResponseHeader(name: string) {
    return this.responseHeaders[name.toLowerCase()] ?? null;
  }

  getAllResponseHeaders() {
    return Object.entries(this.responseHeaders)
      .map(([k, v]) => `${k}: ${v}\r\n`)
      .join('');
  }

  send(body: unknown) {
    this.body = body;
  }

  abort() {
    this.fire('abort');
  }

  /** The upload has sent `loaded` of `total` bytes. */
  progress(loaded: number, total: number) {
    this.upload.fire('progress', { loaded, total, lengthComputable: true });
  }

  /** The server answers. */
  respond(status: number, body: unknown) {
    this.status = status;
    this.responseText = body === undefined ? '' : JSON.stringify(body);
    this.response = this.responseType === 'json' ? (body ?? null) : this.responseText;
    this.responseHeaders = { 'content-type': 'application/json' };
    this.readyState = 4;
    this.fire('readystatechange');
    this.fire('load');
    this.fire('loadend');
  }

  /** The network fails. */
  fail() {
    this.status = 0;
    this.readyState = 4;
    this.fire('readystatechange');
    this.fire('error');
    this.fire('loadend');
  }
}

const file = () => new File([new Uint8Array([0x25, 0x50, 0x44, 0x46, 0x2d])], 'invoice-a-1001.pdf', { type: 'application/pdf' });

function client(onUnauthorized = vi.fn()) {
  const fetch = vi.fn<typeof globalThis.fetch>(async () => new Response('{}', { status: 500 }));
  return { api: new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok-1', onUnauthorized, fetch }), onUnauthorized, fetch };
}

/** Starts the upload and waits until the fake request was sent. */
async function start(api: HttpApiClient, onProgress?: (sent: number, total: number) => void) {
  FakeXhr.last = null;
  const pending = api.uploadAttachmentContent(file(), 'co-1', onProgress);
  await vi.waitFor(() => {
    if (!FakeXhr.last || FakeXhr.last.body === undefined) throw new Error('not sent yet');
  });
  return { pending, xhr: FakeXhr.last! };
}

beforeEach(() => {
  vi.stubGlobal('XMLHttpRequest', FakeXhr);
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('HttpApiClient.uploadAttachmentContent', () => {
  it('POSTs the file as the multipart field "file" to /attachments/content with the token and the company', async () => {
    const { api } = client();
    const { pending, xhr } = await start(api);

    expect(xhr.method).toBe('POST');
    expect(xhr.url).toBe('/api/attachments/content');
    expect(xhr.headers['authorization']).toBe('Bearer tok-1');
    expect(xhr.headers[COMPANY_HEADER.toLowerCase()]).toBe('co-1');
    expect(xhr.body).toBeInstanceOf(FormData);
    const sent = (xhr.body as FormData).get('file');
    expect(sent).toBeInstanceOf(File);
    expect((sent as File).name).toBe('invoice-a-1001.pdf');
    // The browser sets the multipart boundary itself; a hand-set Content-Type would break it.
    expect(xhr.headers['content-type']).toBeUndefined();

    xhr.respond(201, { sha256: 'a'.repeat(64), length: 5, mediaType: 'application/pdf', fileName: 'invoice-a-1001.pdf', duplicate: false });
    await pending;
  });

  it('reports the upload\'s progress as bytes sent of the total', async () => {
    const { api } = client();
    const onProgress = vi.fn();
    const { pending, xhr } = await start(api, onProgress);

    xhr.progress(50, 100);
    xhr.progress(100, 100);

    expect(onProgress).toHaveBeenNthCalledWith(1, 50, 100);
    expect(onProgress).toHaveBeenLastCalledWith(100, 100);
    xhr.respond(201, { sha256: 'a'.repeat(64), length: 5, mediaType: 'application/pdf', fileName: 'invoice-a-1001.pdf', duplicate: false });
    await pending;
  });

  it('201 resolves the stored content (FU1); 200 a duplicate (FU2)', async () => {
    const { api } = client();
    let started = await start(api);
    started.xhr.respond(201, { sha256: 'a'.repeat(64), length: 5, mediaType: 'application/pdf', fileName: 'invoice-a-1001.pdf', duplicate: false });
    expect(await started.pending).toEqual({ ok: true, content: { sha256: 'a'.repeat(64), length: 5, mediaType: 'application/pdf', fileName: 'invoice-a-1001.pdf', duplicate: false } });

    started = await start(api);
    started.xhr.respond(200, { sha256: 'a'.repeat(64), length: 5, mediaType: 'application/pdf', fileName: 'copy.pdf', duplicate: true });
    expect(await started.pending).toEqual({ ok: true, content: { sha256: 'a'.repeat(64), length: 5, mediaType: 'application/pdf', fileName: 'copy.pdf', duplicate: true } });
  });

  it.each([
    [413, 'attachment.too-large', 'The file is larger than 50 MB.'],
    [415, 'attachment.type-not-allowed', 'This type of file cannot be attached. Attach a PDF, an image (PNG, JPEG or TIFF), XML or CSV.'],
    [400, 'attachment.empty', 'The file is empty.'],
  ])('%i resolves the route\'s typed refusal %s (FU3, FU4)', async (status, code, message) => {
    const { api } = client();
    const { pending, xhr } = await start(api);

    xhr.respond(status, { errors: [{ code, message, field: 'file', rule: null, suggestion: null, args: null }] });

    expect(await pending).toEqual({ ok: false, error: expect.objectContaining({ code, field: 'file', message }) });
  });

  it('403 (no documents.write) resolves the refusal too, naming the scope (FU7)', async () => {
    const { api } = client();
    const { pending, xhr } = await start(api);

    xhr.respond(403, { errors: [{ code: 'auth.missing-scope', message: 'The token lacks documents.write.', field: null, rule: 'documents.write', suggestion: null, args: null }] });

    expect(await pending).toEqual({ ok: false, error: expect.objectContaining({ code: 'auth.missing-scope', rule: 'documents.write' }) });
  });

  it('401 tells the shell to sign in and rejects', async () => {
    const { api, onUnauthorized } = client();
    const { pending, xhr } = await start(api);

    xhr.respond(401, { errors: [{ code: 'auth.unauthenticated', message: 'Sign in.' }] });

    await expect(pending).rejects.toMatchObject({ status: 401 });
    await expect(pending).rejects.toBeInstanceOf(ApiError);
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
  });

  it('a network failure and a 500 without typed errors reject (the screen offers "Try again", FU27)', async () => {
    const { api } = client();
    let started = await start(api);
    started.xhr.fail();
    await expect(started.pending).rejects.toBeInstanceOf(ApiError);

    started = await start(api);
    started.xhr.respond(500, undefined);
    await expect(started.pending).rejects.toMatchObject({ status: 500 });
  });
});
