// Shared givens of docs/specs/command-warnings.md section 9 (#324): the real warnings the web shows, with the real
// message catalogue (contracts/ui-metadata.json), so the texts the tests expect are the catalogue's, quoted exactly.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, ContractCatalog, MessageCatalog, TypedError } from '../contracts/types';

export const realCatalog: ContractCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

/** The real message catalogue, for `ServerTextContext.Provider`. */
export const realMessages: MessageCatalog = (() => {
  if (!realCatalog.messages) throw new Error('the real metadata has no messages');
  return realCatalog.messages;
})();

export function realCommand(name: string): CommandMeta {
  const c = realCatalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

/** CW70: `payment.bank-rate-deviates` on `bankAmount`, rate 1.25 against 1.0832; the code has no next step. */
export const rateWarning: TypedError = {
  code: 'payment.bank-rate-deviates',
  message: 'The amount in the account currency implies a rate of 1.25, more than 10% away from the rate 1.0832 valid on the posting date; check the amount.',
  field: 'bankAmount',
  rule: 'bank-amount-near-rate',
  args: { rate: '1.25', tableRate: '1.0832' },
  suggestion: null,
};

export const rateText = {
  en: 'The amount in the account currency implies a rate of 1.25, more than 10% away from the rate 1.0832 valid on the posting date; check the amount.',
  et: 'Summa konto valuutas annab kursiks 1.25, mis erineb kande kuupäeval kehtivast kursist 1.0832 rohkem kui 10%; kontrolli summat.',
} as const;

/** `customer.duplicate-vat-number` naming another customer by `number` (and id). */
export function vatDuplicate(number: string): TypedError {
  return {
    code: 'customer.duplicate-vat-number',
    message: `Another customer (${number}) already has this VAT number.`,
    field: 'vatNumber',
    rule: 'unique-vat-number',
    args: { number, customerId: number },
    suggestion: null,
  };
}

/** `customer.duplicate-registration-number` naming another customer by `number` (and id). */
export function registrationDuplicate(number: string): TypedError {
  return {
    code: 'customer.duplicate-registration-number',
    message: `Another customer (${number}) already has this registration number.`,
    field: 'registrationNumber',
    rule: 'unique-registration-number',
    args: { number, customerId: number },
    suggestion: null,
  };
}

export const vatDuplicateText = {
  en: (number: string) => `Another customer (${number}) already has this VAT number.`,
  et: (number: string) => `Selle KMKR numbriga klient on juba olemas: ${number}.`,
};

export const registrationDuplicateText = {
  en: (number: string) => `Another customer (${number}) already has this registration number.`,
  et: (number: string) => `Selle registrikoodiga klient on juba olemas: ${number}.`,
};

export const duplicateNextStep = { en: 'Check that this is not the same customer.', et: 'Kontrolli, et see pole sama klient.' } as const;

/** An element's text with runs of white space made one space, trimmed. */
export function flat(element: Element | null | undefined): string {
  return (element?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

/** The live region (`role="status"`) that holds the warning list, or undefined when none does. */
export function warningRegion(root: ParentNode, heading: string): HTMLElement | undefined {
  return Array.from(root.querySelectorAll<HTMLElement>('[role="status"]')).find(
    (el) => (el.matches('.notice.notice-warning') || el.querySelector('.notice.notice-warning') !== null) && flat(el).includes(heading),
  );
}
