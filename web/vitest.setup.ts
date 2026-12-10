import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterEach } from 'vitest';

// findBy* and waitFor give up after 1 s by default. Local CI runs the web tests while the .NET suites load every core of
// the laptop, and a render that takes a little longer then failed tests that pass alone (E43 "Send by email", HK80;
// #502). A longer wait changes no assertion: a test whose element never appears still fails, only later. It stays below
// the per-test timeout set in vite.config.ts.
configure({ asyncUtilTimeout: 4000 });

afterEach(() => {
  cleanup();
  window.localStorage.clear();
  window.sessionStorage.clear();
});
