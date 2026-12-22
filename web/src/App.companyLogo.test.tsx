import { render, screen } from '@testing-library/react';
import { Outlet } from 'react-router';
import { App } from './App';
import type { AppConfig } from './config';

// Spec docs/specs/invoice-logo-and-address.md CL34 (#503): the app opens the company logo page at /setup/company-logo.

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
vi.mock('./company/CompanyLogoPage', () => ({ CompanyLogoPage: () => <h1>The logo page</h1> }));

afterEach(() => {
  window.history.replaceState(null, '', '/');
});

it('CL34: /setup/company-logo opens the company logo page', async () => {
  window.history.replaceState(null, '', '/setup/company-logo');
  render(<App config={{ mock: true, apiBaseUrl: '/api' } as AppConfig} />);

  expect(await screen.findByRole('heading', { name: 'The logo page' })).toBeInTheDocument();
});
