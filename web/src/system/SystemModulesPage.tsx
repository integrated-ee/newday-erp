import { useCallback, useEffect, useState, type ReactElement } from 'react';
import { Link } from 'react-router';
import {
  isSystemClient,
  type SystemClient,
  type SystemCompanyPack,
  type SystemModules,
  type SystemPackAutoUpdate,
  type SystemPackStatus,
  type SystemText,
} from '../api/system';
import type { CommandResult, EventMeta, Locale, TypedError } from '../contracts/types';
import { useI18n, type MessageKey } from '../i18n';
import { localizeError } from '../i18n/serverText';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { oneId, outcomeOf, spendsIds, useBoundIds } from '../views/commandIds';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { ScrollBox } from '../widgets/ScrollBox';
import { DecisionRules } from './DecisionRules';
import { SecondPerson } from './SecondPerson';

/*
 * Setup → System and modules (spec docs/specs/system-modules.md §5, #408): the core version, the installed modules and
 * what they provide, and for the selected company its country, active localizations, country packs (with the update
 * preview) and extension points. Route `/setup/system`, page view `system.modules` (page `system-modules`). Every member
 * sees the page; the pack update is offered only when `permitted('countrypack.apply')`, and the server stays the judge.
 * Everything shown is the server's answer (SystemOverview); the page computes no status of its own.
 *
 * Automatic additive updates (spec docs/specs/auto-pack-updates.md §7, #505): each pack row shows the server's status
 * (Needs confirmation, Automatic update refused, ...), and an unread automatic update has a notice under the packs table
 * (role="status") with what was added, what waits, Mark as read (`countrypack.acknowledge-update`, its own permission) and
 * a link to the activity log of the worker's runs.
 *
 * The second person (spec docs/specs/second-person-setting.md decision 9, #1107): whether the company needs one, with Change
 * for whoever may run `policy.set-second-person` (SecondPerson.tsx).
 *
 * Decision rules (spec docs/specs/rule-bindings.md §6, #549): under the extension points, the company's decision rules
 * and who answers each, with Change (rule-binding.set) when permitted (DecisionRules).
 */

/** The command that applies or updates a country pack. */
const APPLY_PACK = 'countrypack.apply';

/** The command that marks the notice of an automatic pack update as read. */
const ACKNOWLEDGE_UPDATE = 'countrypack.acknowledge-update';

/** The worker's command, for the activity log link of the notice. */
const APPLY_ADDITIONS = 'countrypack.apply-additions';

/** The activity log of the pack update worker's runs. */
const ACTIVITY_OF_UPDATES = `/views/activity.list?${new URLSearchParams({ actorKind: 'system', command: APPLY_ADDITIONS }).toString()}`;

/** A text in the UI language, English when it has none. */
function textIn(value: SystemText | undefined, locale: Locale, fallback: string): string {
  return value?.[locale] || value?.en || fallback;
}

type Read = { status: 'loading' } | { status: 'loaded'; answer: SystemModules } | { status: 'failed' };

/** A pack update being previewed: the payload simulated (and executed as is), and what the simulation answered. */
type Preview = {
  pack: string;
  /** The pack's applied version when the preview was asked for (null when not applied). */
  before: number | null;
  payload: { commandId: string; packCode: string };
  result: CommandResult | null;
  errors: TypedError[];
  busy: boolean;
  /** Set when Apply got no answer: the command may or may not have run, so Apply sends the same payload again. */
  noAnswer: boolean;
};

export function SystemModulesPage(): ReactElement {
  const session = useSession();
  const { t } = useI18n();
  useDocumentTitle(t('system.title'));
  const client = isSystemClient(session.client) ? session.client : null;
  return (
    <div className="page">
      <h1 className="page-title">{t('system.title')}</h1>
      {client ? (
        <SystemModulesView client={client} />
      ) : (
        <p className="notice notice-danger" role="alert">
          {t('system.failed')}
        </p>
      )}
    </div>
  );
}

function SystemModulesView({ client }: { client: SystemClient }) {
  const { t, locale } = useI18n();
  const { company, catalog, permitted, client: api } = useSession();
  const [read, setRead] = useState<Read>({ status: 'loading' });
  const [preview, setPreview] = useState<Preview | null>(null);
  const [done, setDone] = useState<string | null>(null);
  /** The update a policy rule held for a person's approval (#812): its approval id; nothing was applied yet. */
  const [waiting, setWaiting] = useState<string | null>(null);
  const [acknowledging, setAcknowledging] = useState<string | null>(null);
  const [acknowledgeErrors, setAcknowledgeErrors] = useState<TypedError[]>([]);
  // The same update (or acknowledgement) sent again while it waits for approval, or after no answer, is the same
  // command, with the same id (#812, commandIds.ts).
  const applyIds = useBoundIds(oneId);
  const acknowledgeIds = useBoundIds(oneId);

  const load = useCallback(
    (signal?: AbortSignal) =>
      client.getSystemModules(company.id, signal).then(
        (answer) => {
          setRead({ status: 'loaded', answer });
          return answer;
        },
        (error: unknown) => {
          if (error instanceof DOMException && error.name === 'AbortError') return null;
          setRead({ status: 'failed' });
          return null;
        },
      ),
    [client, company.id],
  );

  useEffect(() => {
    const abort = new AbortController();
    setRead({ status: 'loading' });
    setPreview(null);
    setDone(null);
    setWaiting(null);
    void load(abort.signal);
    return () => abort.abort();
  }, [load]);

  async function startUpdate(pack: SystemCompanyPack) {
    const payload = { commandId: applyIds.for(pack.code), packCode: pack.code };
    const base = { pack: pack.code, before: pack.appliedVersion, payload, noAnswer: false };
    setDone(null);
    setWaiting(null);
    setPreview({ ...base, result: null, errors: [], busy: true });
    try {
      const result = await api.simulate(APPLY_PACK, payload, company.id);
      const refused = result.status === 'refused';
      if (refused && spendsIds(result.errors)) applyIds.spend(pack.code);
      setPreview({ ...base, result: refused ? null : result, errors: refused ? result.errors : [], busy: false });
    } catch {
      setPreview(null);
      setRead({ status: 'failed' });
    }
  }

  async function apply() {
    if (!preview || preview.busy) return;
    const current = preview;
    setPreview({ ...current, busy: true });
    let result: CommandResult;
    try {
      // The same payload as the simulation (the same commandId): a retried Apply is the same command.
      applyIds.send(current.pack);
      result = await api.execute(APPLY_PACK, current.payload, company.id);
      applyIds.settle(current.pack, outcomeOf(result), result.approvalId);
    } catch {
      // No answer: the command may or may not have run. The preview stays with the same payload, so Apply sends the
      // same command id again and the server answers the first run instead of applying twice.
      setPreview({ ...current, busy: false, noAnswer: true });
      return;
    }

    if (result.status === 'refused') {
      setPreview({ ...current, result: null, errors: result.errors, busy: false, noAnswer: false });
      return;
    }

    if (result.status === 'pending-approval') {
      // Held for approval (#812): its proposal records countrypack.applied, but nothing was applied yet.
      setPreview(null);
      setWaiting(result.approvalId ?? '');
      return;
    }

    setPreview(null);
    const answer = await load();
    const reread = answer?.company?.packs.find((p) => p.code === current.pack)?.appliedVersion ?? null;
    const recorded = appliedVersionIn(result);
    // Say the pack moved only when it did: the execution recorded countrypack.applied, or the read shows a newer version.
    const moved = recorded !== null || (reread !== null && (current.before === null || reread > current.before));
    const version = reread ?? recorded;
    if (moved && version !== null) setDone(t('system.appliedDone', { code: current.pack, version }));
  }

  async function acknowledge(pack: SystemCompanyPack, auto: SystemPackAutoUpdate) {
    if (acknowledging !== null) return;
    setAcknowledging(pack.code);
    setAcknowledgeErrors([]);
    try {
      const key = JSON.stringify([pack.code, auto.version]);
      const result = await api.execute(ACKNOWLEDGE_UPDATE, { commandId: acknowledgeIds.send(key), packCode: pack.code, version: auto.version }, company.id);
      acknowledgeIds.settle(key, outcomeOf(result), result.approvalId);
      if (result.status === 'refused') setAcknowledgeErrors(result.errors);
      // Held for approval (#812): not acknowledged yet; the notice says where it waits.
      if (result.status === 'pending-approval') setWaiting(result.approvalId ?? '');
      await load();
    } catch {
      setRead({ status: 'failed' });
    } finally {
      setAcknowledging(null);
    }
  }

  if (read.status === 'loading') return <p className="muted">{t('app.loading')}</p>;
  if (read.status === 'failed') {
    return (
      <p className="notice notice-danger" role="alert">
        {t('system.failed')}
      </p>
    );
  }

  const { answer } = read;
  const titleOf = (module: string) => textIn(answer.modules.find((m) => m.code === module)?.title, locale, module);
  const pointTitle = (code: string) => textIn(answer.extensionPoints.find((p) => p.code === code)?.title, locale, code);
  const mayApply = permitted?.(APPLY_PACK) === true;
  const mayAcknowledge = permitted?.(ACKNOWLEDGE_UPDATE) === true;
  // A refusal notice says the update still waits; once the pack is up to date (a person applied it) it is moot.
  const notices = (answer.company?.packs ?? []).flatMap((pack) =>
    pack.autoUpdate && !pack.autoUpdate.acknowledged && !(pack.autoUpdate.refused.length > 0 && pack.status === 'up-to-date')
      ? [{ pack, auto: pack.autoUpdate }]
      : [],
  );

  return (
    <>
      {done && (
        <p className="notice notice-success" role="status">
          {done}
        </p>
      )}
      {waiting !== null && <ApprovalNotice approvalId={waiting || undefined} />}

      <ScrollBox>
        <table className="grid">
          <caption>{t('system.core')}</caption>
          <thead>
            <tr>
              <th scope="col">
                <span className="visually-hidden">{t('system.item')}</span>
              </th>
              <th scope="col">
                <span className="visually-hidden">{t('system.value')}</span>
              </th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <th scope="row">{t('system.version')}</th>
              <td>{answer.core.version}</td>
            </tr>
            <tr>
              <th scope="row">{t('system.commit')}</th>
              <td>{answer.core.commit ?? '—'}</td>
            </tr>
            <tr>
              <th scope="row">{t('system.kernelSchema')}</th>
              <td>{answer.core.kernelSchemaVersion}</td>
            </tr>
            <tr>
              <th scope="row">{t('system.contractVersion')}</th>
              <td>{answer.core.contractVersion}</td>
            </tr>
          </tbody>
        </table>
      </ScrollBox>

      <ScrollBox>
        <table className="grid">
          <caption>{t('system.modules')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('system.module')}</th>
              <th scope="col">{t('system.kind')}</th>
              <th scope="col">{t('system.version')}</th>
              <th scope="col">{t('system.provides')}</th>
            </tr>
          </thead>
          <tbody>
            {answer.modules.map((module) => (
              <tr key={module.code}>
                <td title={textIn(module.description, locale, '')}>
                  {textIn(module.title, locale, module.code)} <code className="muted">{module.code}</code>
                </td>
                <td>{t(KIND_KEYS[module.kind])}</td>
                <td>{module.version}</td>
                <td>{module.provides.map((p) => textIn(p.title, locale, p.point)).join('; ')}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </ScrollBox>

      {answer.company && (
        <section>
          <h2>{t('system.company', { name: company.name })}</h2>
          <p>{t('system.country', { country: answer.company.country })}</p>
          <p>
            {t('system.localization', {
              titles: answer.company.localizations.length > 0 ? answer.company.localizations.map(titleOf).join(', ') : t('system.none'),
            })}
          </p>

          {answer.company.packs.length === 0 ? (
            <p className="empty">{t('system.noPack', { country: answer.company.country })}</p>
          ) : (
            <ScrollBox>
              <table className="grid">
                <caption>{t('system.packs')}</caption>
                <thead>
                  <tr>
                    <th scope="col">{t('system.pack')}</th>
                    <th scope="col">{t('system.applied')}</th>
                    <th scope="col">{t('system.latest')}</th>
                    <th scope="col">{t('system.status')}</th>
                  </tr>
                </thead>
                <tbody>
                  {answer.company.packs.map((pack) => (
                    <tr key={pack.code}>
                      <td title={pack.name}>{pack.code}</td>
                      <td className="numeric">{pack.appliedVersion ?? '—'}</td>
                      <td className="numeric">{pack.latestVersion ?? '—'}</td>
                      <td>
                        {t(statusOf(pack))}
                        {pack.updateAvailable && mayApply && (
                          <>
                            {' '}
                            <button type="button" className="btn btn-small" disabled={preview?.busy === true} onClick={() => void startUpdate(pack)}>
                              {t(pack.appliedVersion === null ? 'system.applyPack' : 'system.updatePack')}
                            </button>
                          </>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </ScrollBox>
          )}

          {acknowledgeErrors.length > 0 && (
            <div className="notice notice-danger" role="alert">
              {acknowledgeErrors.map((error, i) => (
                <p key={`${error.code}-${i}`}>{localizeError(error, catalog.messages, locale).message}</p>
              ))}
            </div>
          )}

          {notices.map(({ pack, auto }) => (
            <div key={pack.code} className="notice notice-info" role="status">
              {noticeLines(pack, auto, t, locale, (code) => localizeError({ code, message: code }, catalog.messages, locale).message).map((line) => (
                <p key={line}>{line}</p>
              ))}
              <div className="actions">
                {mayAcknowledge && (
                  <>
                    <button type="button" className="btn btn-small" disabled={acknowledging !== null} onClick={() => void acknowledge(pack, auto)}>
                      {t('system.markRead')}
                    </button>{' '}
                  </>
                )}
                <Link to={ACTIVITY_OF_UPDATES}>{t('system.activityLog')}</Link>
              </div>
            </div>
          ))}

          {preview && preview.errors.length > 0 && (
            <div className="notice notice-danger" role="alert">
              {preview.errors.map((error, i) => (
                <p key={`${error.code}-${i}`}>{localizeError(error, catalog.messages, locale).message}</p>
              ))}
            </div>
          )}

          {preview?.result && (
            <section className="panel" aria-label={t('system.preview')}>
              <h3>{t('system.preview')}</h3>
              <ul>
                {eventGroups(preview.result, catalog.events ?? [], locale).map((group) => (
                  <li key={group.type}>
                    {group.label} × {group.count}
                  </li>
                ))}
              </ul>
              {preview.noAnswer && (
                <p className="notice notice-warning" role="alert">
                  {t('system.noAnswer')}
                </p>
              )}
              <div className="actions">
                <button type="button" className="btn btn-primary" disabled={preview.busy} onClick={() => void apply()}>
                  {t('system.apply')}
                </button>{' '}
                <button type="button" className="btn" disabled={preview.busy} onClick={() => setPreview(null)}>
                  {t('system.cancel')}
                </button>
              </div>
            </section>
          )}

          <ScrollBox>
            <table className="grid">
              <caption>{t('system.points')}</caption>
              <thead>
                <tr>
                  <th scope="col">{t('system.point')}</th>
                  <th scope="col">{t('system.provider')}</th>
                </tr>
              </thead>
              <tbody>
                {answer.company.extensionPoints.map((point) => (
                  <tr key={point.point}>
                    <td title={point.point}>{pointTitle(point.point)}</td>
                    <td>
                      {point.providers.length === 0
                        ? t('system.noProvider')
                        : point.providers.map((p) => `${textIn(p.title, locale, p.module)} (${p.module})`).join('; ')}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </ScrollBox>

          {/* An answer from before decision rules (#549) has none. */}
          {(answer.company.rules ?? []).length > 0 && <DecisionRules rules={answer.company.rules} onChanged={() => void load()} />}
        </section>
      )}

      <SecondPerson required={answer.secondPersonRequired} onChanged={() => void load()} />
    </>
  );
}

const KIND_KEYS: Readonly<Record<SystemModules['modules'][number]['kind'], MessageKey>> = {
  module: 'system.kindModule',
  localization: 'system.kindLocalization',
  plugin: 'system.kindPlugin',
};

/** The status of a pack as the server answered it (system-modules §5, auto-pack-updates §7). */
const STATUS_KEYS: Readonly<Record<SystemPackStatus, MessageKey>> = {
  'up-to-date': 'system.upToDate',
  'not-applied': 'system.notApplied',
  'update-available': 'system.updateAvailable',
  'needs-confirmation': 'system.needsConfirmation',
  'update-refused': 'system.updateRefused',
};

function statusOf(pack: SystemCompanyPack): MessageKey {
  return STATUS_KEYS[pack.status];
}

type Translate = (key: MessageKey, values?: Record<string, string | number>) => string;

/**
 * The lines of the notice of an automatic update (AP62, AP63): what happened, what was added (each command's label in
 * the UI language, × its count), what waits now; or, for a refusal, its reasons (a code's catalogue text, the code when
 * it has none) and that nothing was changed.
 */
function noticeLines(pack: SystemCompanyPack, auto: SystemPackAutoUpdate, t: Translate, locale: Locale, reasonText: (code: string) => string): string[] {
  if (auto.refused.length > 0) {
    const reasons = auto.refused.map((r) => reasonText(r.code)).filter((text, i, all) => all.indexOf(text) === i);
    return [t('system.autoRefused', { code: pack.code, version: auto.version, reasons: reasons.join('; ') })];
  }

  const lines = [t('system.autoUpdated', { code: pack.code, from: auto.fromVersion, version: auto.version })];
  if (auto.added.length > 0) {
    lines.push(t('system.autoAdded', { items: auto.added.map((a) => `${textIn(a.label, locale, a.command)} × ${a.count}`).join(', ') }));
  }
  if (auto.heldCount > 0) {
    lines.push(t(auto.heldCount === 1 ? 'system.autoHeldOne' : 'system.autoHeld', { count: auto.heldCount }));
  }
  return lines;
}

/** The simulated events grouped by type, in first-seen order, with the catalogue's label (the type when it has none). */
function eventGroups(result: CommandResult, events: readonly EventMeta[], locale: Locale) {
  const groups: { type: string; label: string; count: number }[] = [];
  for (const event of result.events) {
    const group = groups.find((g) => g.type === event.type);
    if (group) {
      group.count += 1;
    } else {
      const label = events.find((e) => e.name === event.type)?.label;
      groups.push({ type: event.type, label: label?.[locale] || label?.en || event.type, count: 1 });
    }
  }
  return groups;
}

/** The version the execution's `countrypack.applied` event recorded, when it says. */
function appliedVersionIn(result: CommandResult): number | null {
  const version = result.events.find((e) => e.type === 'countrypack.applied')?.data.version;
  return typeof version === 'number' ? version : null;
}
