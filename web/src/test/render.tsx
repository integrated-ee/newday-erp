import type { ReactElement } from 'react';
import { render } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { I18nProvider } from '../i18n';
import type { Locale } from '../contracts/types';

/**
 * Renders inside the I18nProvider with a fixed UI language and returns a user-event session. The provider is a wrapper,
 * so `rerender` keeps it.
 */
export function renderIn(ui: ReactElement, locale: Locale = 'en') {
  const user = userEvent.setup();
  const utils = render(ui, { wrapper: ({ children }) => <I18nProvider locale={locale}>{children}</I18nProvider> });
  return { user, ...utils };
}
