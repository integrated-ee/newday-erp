import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useI18n } from '../i18n';
import { LookupWidget, type LookupOption } from '../widgets';
import { foldTyped as fold, nameWithCode } from '../widgets/foldTyped';
import type { LookupWidgetProps } from '../widgets/types';

export type CodeLookupProps = Omit<LookupWidgetProps, 'value' | 'search' | 'searchKey'> & {
  /** A picked option, or a plain prefilled code. */
  value: unknown;
  /** What the codes are codes of: an `Intl.DisplayNames` type, e.g. `region`. */
  codesOf: string;
  /** Every code of the lookup: the server's list is the only one. */
  load: () => Promise<LookupOption[]>;
};

/** The browser's name of a code in a language, or undefined when it has none. */
function namer(locale: string, codesOf: string): (code: string) => string | undefined {
  try {
    const names = new Intl.DisplayNames([locale], { type: codesOf as Intl.DisplayNamesType, fallback: 'none' });
    return (code) => {
      try {
        return names.of(code);
      } catch {
        return undefined; // not a code of this type
      }
    };
  } catch {
    return () => undefined; // a type this browser does not know
  }
}

/**
 * A picker of standard codes, e.g. countries (#1014): the server says which codes there are, the browser names them in the
 * UI language, and both the name and the code find one. A code without a name shows alone. A stored code that is not on the
 * server's list stays as it is, with a note under the field.
 */
export function CodeLookup({ value, codesOf, load, help, ...rest }: CodeLookupProps) {
  const { t, locale } = useI18n();
  const code = value && typeof value === 'object' ? (value as LookupOption).id : typeof value === 'string' ? value : '';
  const [codes, setCodes] = useState<ReadonlySet<string> | null>(null);
  const nameOf = useMemo(() => namer(locale, codesOf), [locale, codesOf]);

  // The list is read once per form; a failed read is forgotten, so the next search asks again.
  const pending = useRef<Promise<string[]> | null>(null);
  const latest = useRef(load);
  latest.current = load;
  const all = useCallback(() => {
    pending.current ??= latest.current().then(
      (options) => {
        const ids = options.map((o) => o.id);
        setCodes(new Set(ids));
        return ids;
      },
      (error: unknown) => {
        pending.current = null;
        throw error;
      },
    );
    return pending.current;
  }, []);
  useEffect(() => {
    all().catch(() => {});
  }, [all]);

  const search = async (text: string) => {
    const typed = fold(text);
    const collator = new Intl.Collator(locale);
    // The code typed in full first, then names that begin with the text, then the rest.
    const rank = (o: LookupOption) => (fold(o.id) === typed ? 0 : fold(o.label).startsWith(typed) ? 1 : 2);
    return (await all())
      .map((id): LookupOption => {
        const name = nameOf(id);
        return name ? { id, label: name, detail: id } : { id, label: id };
      })
      .filter((o) => fold(o.label).includes(typed) || fold(o.id).startsWith(typed) || fold(nameWithCode(o.label, o.id)) === typed)
      .sort((a, b) => rank(a) - rank(b) || collator.compare(a.label, b.label));
  };

  const known = codes?.has(code) ? nameOf(code) : undefined;
  const unlisted = code !== '' && codes !== null && !codes.has(code);
  return (
    <LookupWidget
      {...rest}
      value={code === '' ? null : { id: code, label: known ? nameWithCode(known, code) : code }}
      help={unlisted ? t('widget.codeNotListed', { code }) : codesOf === 'region' ? t('widget.typeNameOrCode') : help}
      search={search}
      searchKey={locale}
    />
  );
}
