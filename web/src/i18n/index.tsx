import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import type { Locale, LocalizedText } from '../contracts/types';
import { MESSAGES, type MessageKey } from './messages';

export type { MessageKey } from './messages';

const STORAGE_KEY = 'newday.locale';

export interface I18n {
  locale: Locale;
  setLocale: (locale: Locale) => void;
  /** A shell string, with `{name}` placeholders filled from `vars`. */
  t: (key: MessageKey, vars?: Record<string, string | number>) => string;
  /** A metadata label in the current language, falling back to the other one. */
  text: (value: LocalizedText | undefined) => string;
}

/** Fills `{name}` placeholders. */
export function interpolate(template: string, vars?: Record<string, string | number>): string {
  if (!vars) return template;
  return template.replace(/\{(\w+)\}/g, (match, name: string) => (name in vars ? String(vars[name]) : match));
}

/** A metadata label in `locale`, falling back to the other language, then to "". */
export function localize(value: LocalizedText | undefined, locale: Locale): string {
  if (!value) return '';
  return value[locale] || value[locale === 'et' ? 'en' : 'et'] || '';
}

/** The stored choice, else Estonian when the browser prefers it, else English. */
export function initialLocale(): Locale {
  try {
    const stored = window.localStorage.getItem(STORAGE_KEY);
    if (stored === 'et' || stored === 'en') return stored;
  } catch {
    // storage unavailable (private mode); fall through
  }
  const preferred = typeof navigator !== 'undefined' ? navigator.language : 'en';
  return preferred.toLowerCase().startsWith('et') ? 'et' : 'en';
}

const I18nContext = createContext<I18n | null>(null);

export function I18nProvider({ locale: fixed, children }: { locale?: Locale; children: ReactNode }) {
  const [locale, setLocaleState] = useState<Locale>(() => fixed ?? initialLocale());

  const setLocale = useCallback((next: Locale) => {
    setLocaleState(next);
    try {
      window.localStorage.setItem(STORAGE_KEY, next);
    } catch {
      // ignore
    }
  }, []);

  useEffect(() => {
    document.documentElement.lang = locale;
  }, [locale]);

  const value = useMemo<I18n>(
    () => ({
      locale,
      setLocale,
      t: (key, vars) => interpolate(MESSAGES[locale][key], vars),
      text: (label) => localize(label, locale),
    }),
    [locale, setLocale],
  );

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18n {
  const value = useContext(I18nContext);
  if (!value) throw new Error('useI18n must be used inside I18nProvider');
  return value;
}
