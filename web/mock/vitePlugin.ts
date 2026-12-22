import type { IncomingMessage, ServerResponse } from 'node:http';
import type { Connect, Plugin } from 'vite';
import { MockServer } from './handlers.ts';

function readBody(req: IncomingMessage): Promise<string> {
  return new Promise((resolve, reject) => {
    let data = '';
    req.setEncoding('utf8');
    req.on('data', (chunk: string) => (data += chunk));
    req.on('end', () => resolve(data));
    req.on('error', reject);
  });
}

function middleware(server: MockServer): Connect.NextHandleFunction {
  return (req: IncomingMessage, res: ServerResponse, next: Connect.NextFunction) => {
    const url = req.url ?? '';
    if (!url.startsWith('/api/')) {
      next();
      return;
    }
    readBody(req)
      .then((body) => {
        const headers: Record<string, string | undefined> = {};
        for (const [key, value] of Object.entries(req.headers)) headers[key.toLowerCase()] = Array.isArray(value) ? value[0] : value;
        const response = server.handle({ method: req.method ?? 'GET', url: url.slice('/api'.length), headers, body });
        res.statusCode = response.status;
        for (const [name, value] of Object.entries(response.headers ?? {})) res.setHeader(name, value);
        if (response.text !== undefined) {
          res.end(response.text);
          return;
        }
        if (response.body === null) {
          res.end();
          return;
        }
        res.setHeader('Content-Type', 'application/json; charset=utf-8');
        res.end(JSON.stringify(response.body));
      })
      .catch((error: unknown) => {
        res.statusCode = 500;
        res.setHeader('Content-Type', 'application/json; charset=utf-8');
        res.end(JSON.stringify({ code: 'mock.error', message: String(error) }));
      });
  };
}

/** Serves the mock API under /api on the Vite dev and preview servers (mode "mock" or NEWDAY_MOCK=1). */
export function mockApiPlugin(): Plugin {
  const server = new MockServer();
  return {
    name: 'newday-mock-api',
    configureServer(dev) {
      dev.middlewares.use(middleware(server));
    },
    configurePreviewServer(preview) {
      preview.middlewares.use(middleware(server));
    },
  };
}
