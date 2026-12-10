import type { Company } from '../api/client';
import type { Locale } from '../contracts/types';

// The company list as the app shows and picks from it (docs/specs/company-archive.md section 6, CA49, CA56-CA58).

/** Whether the list says the company is archived; a row without the flag (an older server) is active. */
export function isArchived(company: Company): boolean {
  return company.archived === true;
}

/**
 * The companies by name: the one order the app makes itself, whatever order the list arrives in (CA57). The switcher
 * shows it, and the first active company and the first archived company are the first of it. Locale-aware and
 * case-insensitive, numbers by value ("Company 2" before "Company 10"); equal names by id, so the order is stable.
 */
export function byName(companies: readonly Company[], locale: Locale): Company[] {
  const collator = new Intl.Collator(locale, { sensitivity: 'base', numeric: true });
  return [...companies].sort((a, b) => collator.compare(a.name, b.name) || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
}

/** The first active company by name, leaving out `except`; undefined when there is none. */
export function firstActive(companies: readonly Company[], locale: Locale, except?: string): Company | undefined {
  return byName(companies, locale).find((c) => !isArchived(c) && c.id !== except);
}

/**
 * The company the app is in (CA56-CA58): the remembered one when it is in the list, archived or not, so a reload never
 * moves the person out of the company they chose; otherwise the first active company by name; with no active company,
 * the first archived one by name. Undefined only for an empty list.
 */
export function currentCompany(companies: readonly Company[], remembered: string | null, locale: Locale): Company | undefined {
  const chosen = remembered === null ? undefined : companies.find((c) => c.id === remembered);
  return chosen ?? firstActive(companies, locale) ?? byName(companies, locale)[0];
}
