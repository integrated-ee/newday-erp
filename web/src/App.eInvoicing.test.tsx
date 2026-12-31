import { render, screen } from '@testing-library/react';
import { Outlet } from 'react-router';
import { App } from './App';
import type { AppConfig } from './config';

// Spec docs/specs/e-invoice-channel-seams.md ES94 (#84): the app opens the e-invoicing setup at /setup/e-invoicing.

vi.mock('./auth/AuthProvider', async (original) => ({
  ...(await original<typeof import('./auth/AuthProvider')>()),
  AuthProvider: ({ children }: { children: unknown }) => children,
  RequireAuth: ({ children }: { children: unknown }) => children,
}));
vi.mock('./shell/session', async (original) => ({
  ...(await original<typeof import('./shell/session')>()),
  SessionProvider: ({ children }: { children: unknown }) => children,
}));
vi.mock('./shell/AppFrame', () => ({ AppFrame: () => <Outlet /> }));
vi.mock('./company/EInvoicingPage', () => ({ EInvoicingPage: () => <h1>The e-invoicing page</h1> }));

afterEach(() => {
  window.history.replaceState(null, '', '/');
});

it('ES94: /setup/e-invoicing opens the e-invoicing setup', async () => {
  window.history.replaceState(null, '', '/setup/e-invoicing');
  render(<App config={{ mock: true, apiBaseUrl: '/api' } as AppConfig} />);

  expect(await screen.findByRole('heading', { name: 'The e-invoicing page' })).toBeInTheDocument();
});
