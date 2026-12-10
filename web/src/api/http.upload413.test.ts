import { HttpApiClient } from './http';

// Review of #371 (spec file-upload FU3, FU24): a 413 without the route's JSON body (a proxy's page, or the server's own
// request limit) is the same refusal as the route's attachment.too-large, never a "Could not upload" with a retry that
// cannot succeed.

class SmallXhr {
  static last: SmallXhr | null = null;
  readonly upload = { addEventListener: () => {} };
  status = 0;
  responseText = '';
  private readonly listeners = new Map<string, (() => void)[]>();
  sent = false;

  constructor() {
    SmallXhr.last = this;
  }

  open() {}
  setRequestHeader() {}
  addEventListener(type: string, listener: () => void) {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }
  send() {
    this.sent = true;
  }
  respond(status: number, text: string) {
    this.status = status;
    this.responseText = text;
    for (const listener of this.listeners.get('load') ?? []) listener();
  }
}

beforeEach(() => vi.stubGlobal('XMLHttpRequest', SmallXhr));
afterEach(() => vi.unstubAllGlobals());

async function answer(status: number, text: string) {
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: vi.fn() });
  SmallXhr.last = null;
  const pending = api.uploadAttachmentContent(new File([new Uint8Array(4)], 'big.pdf'), 'co-1');
  await vi.waitFor(() => {
    if (!SmallXhr.last?.sent) throw new Error('not sent');
  });
  SmallXhr.last!.respond(status, text);
  return pending;
}

describe('HttpApiClient.uploadAttachmentContent: 413 without a typed body', () => {
  it.each([
    ['an HTML page', '<html><body>413 Request Entity Too Large</body></html>'],
    ['an empty body', ''],
  ])('%s resolves attachment.too-large', async (_case, text) => {
    expect(await answer(413, text)).toEqual({ ok: false, error: { code: 'attachment.too-large', field: 'file', message: 'The file is larger than 50 MB.' } });
  });

  it('a 502 page from a proxy still rejects (Try again may help)', async () => {
    await expect(answer(502, '<html>Bad gateway</html>')).rejects.toMatchObject({ status: 502 });
  });
});
