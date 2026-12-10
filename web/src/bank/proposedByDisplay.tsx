import { useI18n } from '../i18n';
import { usePrincipal } from '../records/principals';

// docs/specs/bank-entry-rules.md *Reads and web*, the Labels table and erratum BERE4 (#549). The server sends
// `proposedBy` as one English text: "Built-in rule", "External: {source}", or the bound provider's title. The web
// translates the two fixed texts and shows a provider's title as it is. `proposedByActor` is a principal id, named
// through GET /principals/{id} (the session's principal directory), or shown as the id when it has no name.

/** The server's text of a proposal by the built-in rule. */
export const builtInRuleText = 'Built-in rule';

/** The prefix of the server's text of an outside proposal. */
export const externalPrefix = 'External: ';

/** The `proposedBy` text in the UI language: the fixed texts translated, a provider's title as it is. */
export function useProposedByText(): (value: string) => string {
  const { t } = useI18n();
  return (value) =>
    value === builtInRuleText
      ? t('bank.proposedBy.builtIn')
      : value.startsWith(externalPrefix) && value.length > externalPrefix.length
        ? t('bank.proposedBy.external', { source: value.slice(externalPrefix.length) })
        : value;
}

/** Who proposed, as shown (see `useProposedByText`). */
export function ProposedByText({ value }: { value: string }) {
  return <>{useProposedByText()(value)}</>;
}

/** Who saved an outside proposal: the principal's name (or email), or its id until or unless the directory names it. */
export function ProposedByActorName({ id }: { id: string }) {
  const principal = usePrincipal({ kind: 'person', id });
  const name = principal ? principal.name || principal.email || id : id;
  return <span>{name}</span>;
}
