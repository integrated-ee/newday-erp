import type { Principal } from '../api/client';
import type { ActorRef } from '../contracts/types';
import { visible } from '../format/visible';
import { useI18n } from '../i18n';
import { Tag } from '../widgets';
import { usePrincipal } from './principals';

/** A person's name as shown: the display name, or the email when there is no name. */
const personName = (p: Principal) => visible(p.name || p.email || p.id);

/**
 * Who did something (ADR 0009 items 1–3): a person by name, with the email as the title; an agent as
 * the neutral tag "Agent · {name}" and, when it acted for someone, "for {person}" (visual language:
 * agent work looks like normal work); a plugin as "Plugin · {name}". Names come from the principal
 * read; until one arrives, or when it cannot be found, the id is shown. A name is chosen by whoever
 * has it, so what cannot be seen in it is shown as its code (`visible`).
 */
export function ActorName({ actor, onBehalfOf }: { actor: ActorRef | null; onBehalfOf?: ActorRef | null }) {
  const { t } = useI18n();
  const principal = usePrincipal(actor);
  const owner = usePrincipal(onBehalfOf ?? null);
  if (!actor) return null;
  const name = principal ? personName(principal) : visible(actor.id);
  const who =
    actor.kind === 'agent' ? (
      <Tag>
        {t('tag.agent')} · {name}
      </Tag>
    ) : actor.kind === 'system' ? (
      <span>{actor.id ? `${t('actor.system')} · ${visible(actor.id)}` : t('actor.system')}</span>
    ) : actor.kind === 'plugin' ? (
      <Tag>
        {t('actor.plugin')} · {name}
      </Tag>
    ) : principal?.email ? (
      <span title={visible(principal.email)}>{name}</span>
    ) : (
      <span>{name}</span>
    );

  // For whom: the change's own onBehalfOf, else the agent's registered owner.
  const forWhom =
    onBehalfOf && onBehalfOf.id !== actor.id
      ? owner
        ? personName(owner)
        : visible(onBehalfOf.id)
      : !onBehalfOf && actor.kind === 'agent' && principal?.onBehalfOf
        ? personName(principal.onBehalfOf)
        : null;
  return (
    <span className="actor">
      {who}
      {forWhom && <span className="actor-for"> {t('history.onBehalfOf', { name: forWhom })}</span>}
    </span>
  );
}
