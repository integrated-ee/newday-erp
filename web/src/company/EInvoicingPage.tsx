import * as Dialog from '@radix-ui/react-dialog';
import { useCallback, useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import type { CommandResult, TypedError } from '../contracts/types';
import { formatDateTime } from '../format/date';
import { useI18n, type MessageKey } from '../i18n';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { oneId, outcomeOf, useBoundIds } from '../views/commandIds';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { ErrorDisplay } from '../widgets/ErrorDisplay';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { useReturnFocus } from '../widgets/useReturnFocus';

/*
 * Setup → E-invoicing (spec docs/specs/e-invoice-channel-seams.md, decision 24, ES94, #84): the one row of
 * `e-invoice.channel-status`, and Connect and Disconnect at the operator. Both are only requests: the server asks the operator
 * afterwards, so the page never says more than what it read. What the operator wrote is shown as plain text, never as a link.
 */

const STATUS = 'e-invoice.channel-status';
const CONNECT = 'e-invoice.connect-channel';
const DISCONNECT = 'e-invoice.disconnect-channel';
const SET_UP = 'e-invoice.set-up';

type Command = typeof CONNECT | typeof DISCONNECT;

/** What the person is asked about. `number`: the registration number to end, when it is not the one on the company card. */
interface Asking {
  command: Command;
  number?: string;
}

interface Connection {
  connected: boolean;
  sendOnly: boolean;
  pending: string | null;
  detail: string | null;
  confirmBy: string | null;
  error: string | null;
  /** Connected in another environment than the channel has now: that says nothing here. */
  connectedElsewhere?: boolean;
  /** The registration number that is connected; with `connectedForAnotherNumber` it is not the one on the company card. */
  registrationNumber?: string | null;
  connectedForAnotherNumber?: boolean;
}

interface ChannelStatus {
  channel: string;
  environment: string;
  connection: Connection | null;
  confirmationMissing: boolean | null;
  registerSyncedAt: string | null;
  registerCount: number | null;
  registerError: string | null;
  ownCompanyListed: boolean | null;
  waitingCount: number;
  waitingSince: string | null;
  waitingError: string | null;
  /** Whether the channel can receive at all; not known without its description. */
  receives?: boolean | null;
  /** The registration number on the company card now. */
  registrationNumber?: string | null;
}

type Read = { status: 'loading' } | { status: 'failed' } | { status: 'none' } | { status: 'loaded'; row: ChannelStatus; stale?: boolean };

const ENVIRONMENTS: Readonly<Record<string, MessageKey>> = {
  local: 'eInvoicing.environment.local',
  test: 'eInvoicing.environment.test',
  live: 'eInvoicing.environment.live',
};

/** Where a request goes, in words: the person decides about this service, and the request names it. */
const SERVICES: Readonly<Record<string, MessageKey>> = {
  local: 'eInvoicing.service.local',
  test: 'eInvoicing.service.test',
  live: 'eInvoicing.service.live',
};

const named = (name: string, number: string | null | undefined) => (number ? `${name}, ${number}` : name);

export function EInvoicingPage(): React.JSX.Element {
  const { t } = useI18n();
  const { company } = useSession();
  useDocumentTitle(t('eInvoicing.title'));
  return (
    <div className="page">
      <h1 className="page-title">{t('eInvoicing.title')}</h1>
      <EInvoicingView key={company.id} />
    </div>
  );
}

function EInvoicingView() {
  const { t } = useI18n();
  const { client, company, permitted } = useSession();
  const [read, setRead] = useState<Read>({ status: 'loading' });
  const [asking, setAsking] = useState<Asking | null>(null);
  /** The approval a policy rule held the last request for: the operator is not asked yet. */
  const [approval, setApproval] = useState<string | null>(null);
  // Only the last reading that was started counts.
  const reading = useRef(0);

  const load = useCallback(async () => {
    const mine = ++reading.current;
    const answer = await client.query(STATUS, company.id).then(
      ([row]): Read => (row ? { status: 'loaded', row: row as unknown as ChannelStatus } : { status: 'none' }),
      (): Read => ({ status: 'failed' }),
    );
    // A reading that fails later keeps what was read before, and with it an open dialog and its error.
    if (mine === reading.current) setRead((before) => (answer.status === 'failed' && before.status === 'loaded' ? { ...before, stale: true } : answer));
  }, [client, company.id]);

  useEffect(() => {
    void load();
    return () => {
      reading.current++;
    };
  }, [load]);

  if (read.status === 'loading') return <p className="muted">{t('app.loading')}</p>;
  if (read.status === 'failed') {
    return (
      <p className="notice notice-danger" role="alert">
        {t('eInvoicing.failed')}
      </p>
    );
  }
  if (read.status === 'none') {
    return (
      <p>
        {t('eInvoicing.notSetUp')} {(permitted?.(SET_UP) ?? true) && <Link to={`/commands/${SET_UP}`}>{t('eInvoicing.setUp')}</Link>}
      </p>
    );
  }

  const { connection } = read.row;
  const pending = connection?.pending != null;
  const other = connection?.connectedForAnotherNumber ? connection.registrationNumber : null;
  const offered = ([CONNECT, DISCONNECT] as const).filter((command) => connection !== null && (permitted?.(command) ?? true));
  return (
    <>
      {approval !== null && <ApprovalNotice approvalId={approval} />}
      {read.stale && (
        <p className="notice notice-warning" role="status">
          {t('eInvoicing.failed')}
        </p>
      )}
      <Status row={read.row} />
      {(offered.length > 0 || pending) && (
        <div className="form-actions">
          {offered.map((command) => (
            <button
              key={command}
              type="button"
              className={command === CONNECT && !connection?.connected ? 'button button-primary' : 'button'}
              disabled={pending}
              onClick={() => setAsking({ command })}
            >
              {t(command === CONNECT ? 'eInvoicing.connect' : 'eInvoicing.disconnect')}
            </button>
          ))}
          {other && offered.includes(DISCONNECT) && (
            <button type="button" className="button" disabled={pending} onClick={() => setAsking({ command: DISCONNECT, number: other })}>
              {t('eInvoicing.endOther')}
            </button>
          )}
          {pending && (
            <button type="button" className="button" onClick={() => void load()}>
              {t('eInvoicing.checkAgain')}
            </button>
          )}
        </div>
      )}
      <RequestDialog
        asking={asking}
        row={read.row}
        onClose={() => setAsking(null)}
        onReread={load}
        onAccepted={(result) => {
          setAsking(null);
          setApproval(result.status === 'pending-approval' ? (result.approvalId ?? '') : null);
          void load();
        }}
      />
    </>
  );
}

function Status({ row }: { row: ChannelStatus }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const time = (value: string) => formatDateTime(value, locale, company.timeZone ?? undefined);
  const environment = ENVIRONMENTS[row.environment];
  const { connection } = row;
  return (
    <div className="card">
      {row.confirmationMissing === true && (
        <p className="notice notice-warning" role="alert">
          {t('eInvoicing.confirmationMissing')}
        </p>
      )}
      {connection?.pending != null && <p role="status">{t(connection.pending === 'disconnect' ? 'eInvoicing.disconnectPending' : 'eInvoicing.connectPending')}</p>}
      <dl className="vat-period-facts">
        <dt>{t('eInvoicing.company')}</dt>
        <dd>{named(company.name, row.registrationNumber)}</dd>
        <dt>{t('eInvoicing.channel')}</dt>
        <dd>{row.channel}</dd>
        <dt>{t('eInvoicing.environment')}</dt>
        <dd>{environment ? t(environment) : row.environment}</dd>
        <dt>{t('eInvoicing.connection')}</dt>
        <dd>{t(connection === null ? 'eInvoicing.notNeeded' : connection.connected ? 'eInvoicing.connected' : 'eInvoicing.notConnected')}</dd>
        {connection?.connectedForAnotherNumber && (
          <>
            <dt>{t('eInvoicing.otherNumber')}</dt>
            <dd>{t('eInvoicing.connectedForAnotherNumber', { number: connection.registrationNumber ?? '' })}</dd>
          </>
        )}
        {connection?.connectedElsewhere && (
          <>
            <dt>{t('eInvoicing.earlier')}</dt>
            <dd>{t('eInvoicing.connectedElsewhere')}</dd>
          </>
        )}
        {connection?.connected && (
          <>
            <dt>{t('eInvoicing.use')}</dt>
            <dd>{t(connection.sendOnly ? 'eInvoicing.useSend' : 'eInvoicing.useBoth')}</dd>
          </>
        )}
        {connection?.detail && (
          <>
            <dt>{t('eInvoicing.detail')}</dt>
            <dd>{connection.detail}</dd>
          </>
        )}
        {connection?.confirmBy && (
          <>
            <dt>{t('eInvoicing.confirmBy')}</dt>
            <dd>{time(connection.confirmBy)}</dd>
          </>
        )}
        {connection?.error && (
          <>
            <dt>{t('eInvoicing.lastError')}</dt>
            <dd>{connection.error}</dd>
          </>
        )}
        {row.registerSyncedAt && (
          <>
            <dt>{t('eInvoicing.register')}</dt>
            <dd>{t('eInvoicing.registerRead', { count: String(row.registerCount ?? 0), time: time(row.registerSyncedAt) })}</dd>
          </>
        )}
        {row.ownCompanyListed != null && (
          <>
            <dt>{t('eInvoicing.listed')}</dt>
            <dd>{t(row.ownCompanyListed ? 'eInvoicing.yes' : 'eInvoicing.no')}</dd>
          </>
        )}
        {row.registerError && (
          <>
            <dt>{t('eInvoicing.registerError')}</dt>
            <dd>{row.registerError}</dd>
          </>
        )}
        <dt>{t('eInvoicing.waiting')}</dt>
        <dd>{row.waitingCount}</dd>
        {row.waitingSince && (
          <>
            <dt>{t('eInvoicing.waitingSince')}</dt>
            <dd>{time(row.waitingSince)}</dd>
          </>
        )}
        {row.waitingError && (
          <>
            <dt>{t('eInvoicing.waitingError')}</dt>
            <dd>{row.waitingError}</dd>
          </>
        )}
      </dl>
      {row.receives === false && <p className="muted">{t('eInvoicing.cannotReceive')}</p>}
    </div>
  );
}

interface RequestDialogProps {
  asking: Asking | null;
  row: ChannelStatus;
  onClose: () => void;
  onReread: () => Promise<void>;
  onAccepted: (result: CommandResult) => void;
}

/** Asks for the reason, says what the request means, and sends it. */
function RequestDialog({ asking, ...rest }: RequestDialogProps) {
  const returnFocus = useReturnFocus(asking !== null);
  const busy = useRef(false);
  // Kept while the page is open, not only the dialog: the same request sent again after no answer is the same command.
  const ids = useBoundIds(oneId);
  return (
    <Dialog.Root open={asking !== null} onOpenChange={(open) => !open && !busy.current && rest.onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="dialog dialog-sm" onCloseAutoFocus={returnFocus}>
          {asking !== null && <RequestForm key={`${asking.command} ${asking.number ?? ''}`} asking={asking} busyRef={busy} ids={ids} {...rest} />}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

function RequestForm({
  asking,
  row,
  busyRef,
  ids,
  onReread,
  onAccepted,
}: Omit<RequestDialogProps, 'asking' | 'onClose'> & { asking: Asking; busyRef: React.RefObject<boolean>; ids: ReturnType<typeof useBoundIds<string>> }) {
  const { t } = useI18n();
  const { client, company } = useSession();
  const [reason, setReason] = useState('');
  const [wantsSendOnly, setSendOnly] = useState(true);
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<TypedError[]>([]);
  const [noAnswer, setNoAnswer] = useState(false);
  const id = useId();
  const { command } = asking;
  const connects = command === CONNECT;
  // The one to end stays the one the person chose, also when the state was read again meanwhile.
  const number = asking.number ?? row.registrationNumber;
  // There is one connection per channel: connecting takes the place of one for another number, whose agreement goes on.
  const replaced = connects && row.connection?.connectedForAnotherNumber ? row.connection.registrationNumber : null;
  const { channel, environment } = row;
  const service = SERVICES[environment];
  const sendOnly = wantsSendOnly || row.receives === false;

  async function send(event: FormEvent) {
    event.preventDefault();
    const why = reason.trim();
    if (why === '' || busyRef.current) return;
    busyRef.current = true;
    setBusy(true);
    setErrors([]);
    setNoAnswer(false);
    // A company without a number names none on purpose: left out, it would mean whatever the card has by then.
    const content = { ...(connects ? { sendOnly } : {}), environment, registrationNumber: number ?? '', provenance: { reason: why } };
    const key = JSON.stringify([command, content]);
    try {
      const result = await client.execute(command, { commandId: ids.send(key), ...content }, company.id);
      ids.settle(key, outcomeOf(result), result.approvalId);
      if (result.status !== 'refused') {
        busyRef.current = false;
        onAccepted(result);
        return;
      }
      // What the page shows may be why it was refused: it is read again before the person can send again.
      setErrors(result.errors);
      await onReread();
    } catch {
      // It may have arrived: the page shows what the server knows before the person can send again.
      await onReread();
      setNoAnswer(true);
    }
    busyRef.current = false;
    setBusy(false);
  }

  return (
    <form className="dialog-form" noValidate onSubmit={(event) => void send(event)}>
      <Dialog.Title className="dialog-title">{t(connects ? 'eInvoicing.connectTitle' : 'eInvoicing.disconnectTitle', { channel })}</Dialog.Title>
      <Dialog.Description className="dialog-text">{t(connects ? 'eInvoicing.connectText' : 'eInvoicing.disconnectText')}</Dialog.Description>
      <p>
        {t('eInvoicing.company')}: {named(company.name, number)}
      </p>
      <p>{service ? t(service) : `${t('eInvoicing.environment')}: ${environment}`}</p>
      {replaced && <p className="notice notice-warning">{t('eInvoicing.connectReplaces', { number: replaced })}</p>}
      {connects && (
        <label>
          <input {...NO_AUTOFILL} type="checkbox" checked={sendOnly} disabled={busy || row.receives === false} onChange={(e) => setSendOnly(e.target.checked)} /> {t('eInvoicing.sendOnly')}
        </label>
      )}
      <div className="field">
        <label className="field-label" htmlFor={id}>
          {t('form.reason')}
        </label>
        <input {...NO_AUTOFILL} id={id} type="text" className="input" value={reason} disabled={busy} required onChange={(e) => setReason(e.target.value)} />
      </div>
      {errors.length > 0 && <ErrorDisplay errors={errors} />}
      {noAnswer && (
        <p className="notice notice-danger" role="alert">
          {t('form.requestFailed')}
        </p>
      )}
      <div className="dialog-actions">
        <Dialog.Close className="button" disabled={busy}>
          {t('form.cancel')}
        </Dialog.Close>
        <button type="submit" className="button button-primary" disabled={busy || reason.trim() === ''}>
          {t(connects ? 'eInvoicing.connect' : 'eInvoicing.disconnect')}
        </button>
      </div>
    </form>
  );
}
