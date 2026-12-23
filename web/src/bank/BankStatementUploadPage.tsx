import { useId, useRef, useState } from 'react';
import { StatementUploadError, type BankClient, type StatementUpload, type StatementUploadLine, type StatementUploadResult } from '../api/bank';
import type { TypedError } from '../contracts/types';
import { formatDate } from '../format/date';
import { formatDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import { ErrorDisplay } from '../widgets';
import { ScrollBox } from '../widgets/ScrollBox';
import { useProposedByText } from './proposedByDisplay';

// Spec docs/specs/bank-web.md §6 (BW64-BW69, #370): the statement upload page. Picking a file sends it once as a
// simulation (POST /bank/statements?simulate=true) and shows per statement what it would import; Import sends the same
// file without simulate; Discard sends nothing. Amounts are the server's exact decimal text, written in the UI language.

export interface BankStatementUploadPageProps {
  /** Uploads (and simulates) statement files. */
  client: BankClient;
  companyId: string;
  /** Opens a record, e.g. an imported statement (`bank-statement`, `{bankAccount}:{statementId}`). */
  onOpenRecord: (entity: string, id: string) => void;
}

type State =
  | { step: 'empty' }
  | { step: 'sending' }
  | { step: 'preview'; file: File; upload: StatementUpload }
  | { step: 'importing'; file: File; upload: StatementUpload }
  | { step: 'imported'; upload: StatementUpload }
  | { step: 'refused'; errors: TypedError[] }
  | { step: 'failed' };

/** `/bank/statements/upload`: pick a camt.053 file, see what it would import, then import or discard it. */
export function BankStatementUploadPage({ client, companyId, onOpenRecord }: BankStatementUploadPageProps) {
  const { t } = useI18n();
  const titleId = useId();
  const fileId = useId();
  const [state, setState] = useState<State>({ step: 'empty' });
  // A new input after Discard, so the same file can be picked again.
  const [inputKey, setInputKey] = useState(0);
  const sent = useRef(0);

  const fail = (error: unknown, request: number) => {
    if (request !== sent.current) return;
    setState(error instanceof StatementUploadError && error.errors.length > 0 ? { step: 'refused', errors: error.errors } : { step: 'failed' });
  };

  const pick = (file: File | undefined) => {
    if (!file) return;
    const request = ++sent.current;
    setState({ step: 'sending' });
    client.uploadBankStatement(file, file.name, companyId, { simulate: true }).then(
      (upload) => {
        if (request === sent.current) setState({ step: 'preview', file, upload });
      },
      (error: unknown) => fail(error, request),
    );
  };

  const importFile = () => {
    if (state.step !== 'preview') return;
    const { file, upload } = state;
    const request = ++sent.current;
    setState({ step: 'importing', file, upload });
    client.uploadBankStatement(file, file.name, companyId, { simulate: false }).then(
      (imported) => {
        if (request === sent.current) setState({ step: 'imported', upload: imported });
      },
      (error: unknown) => fail(error, request),
    );
  };

  const discard = () => {
    sent.current++;
    setState({ step: 'empty' });
    setInputKey((k) => k + 1);
  };

  const upload = state.step === 'preview' || state.step === 'importing' || state.step === 'imported' ? state.upload : null;
  const importable = upload?.statements.some((s) => s.preview !== null) ?? false;

  return (
    <div className="page bank-upload">
      <h1 id={titleId} className="page-title">
        {t('bank.upload.title')}
      </h1>
      <div className="field">
        <label className="field-label" htmlFor={fileId}>
          {t('bank.upload.file')}
        </label>
        <input
          key={inputKey}
          id={fileId}
          className="input"
          type="file"
          disabled={state.step === 'sending' || state.step === 'importing'}
          onChange={(e) => pick(e.target.files?.[0])}
        />
      </div>
      {state.step === 'sending' && <p className="muted">{t('app.loading')}</p>}
      {state.step === 'refused' && <ErrorDisplay errors={state.errors} />}
      {state.step === 'failed' && (
        <p className="notice notice-danger" role="alert">
          {t('bank.upload.failed')}
        </p>
      )}
      {upload?.statements.map((statement) => <StatementSection key={`${statement.iban}:${statement.statementId}`} statement={statement} onOpenRecord={onOpenRecord} />)}
      {(state.step === 'preview' || state.step === 'importing') && (
        <div className="form-actions">
          <button type="button" className="button button-primary" disabled={!importable || state.step === 'importing'} onClick={importFile}>
            {t('bank.upload.import')}
          </button>
          <button type="button" className="button" disabled={state.step === 'importing'} onClick={discard}>
            {t('bank.upload.discard')}
          </button>
        </div>
      )}
    </div>
  );
}

/** One statement of the file: what it would import (or did), or why not. */
function StatementSection({ statement, onOpenRecord }: { statement: StatementUploadResult; onOpenRecord: (entity: string, id: string) => void }) {
  const { t, locale } = useI18n();
  const headingId = useId();
  const name = `${statement.bankAccount ?? statement.iban} ${statement.statementId}`;
  const preview = statement.preview;
  const recordId = statement.bankAccount === null ? null : `${statement.bankAccount}:${statement.statementId}`;
  const amount = (value: string) => formatDecimal(value, locale);

  return (
    <section className="card bank-upload-statement" aria-labelledby={headingId}>
      <h2 id={headingId} className="section-title">
        {name}
      </h2>
      {statement.committed && recordId !== null && (
        <p className="notice notice-success">
          <span>{t('bank.upload.imported')}</span>{' '}
          <a
            href={`/records/bank-statement/${encodeURIComponent(recordId)}`}
            onClick={(e) => {
              // A plain click opens the record in the app; a modified click keeps the browser's own behaviour.
              if (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
              e.preventDefault();
              onOpenRecord('bank-statement', recordId);
            }}
          >
            {name}
          </a>
        </p>
      )}
      {statement.errors.length > 0 && <ErrorDisplay errors={statement.errors} variant="inline" />}
      {preview && (
        <>
          <dl className="facts">
            <div>
              <dt>{t('bank.upload.period')}</dt>
              <dd>{`${formatDate(preview.fromDate, locale)} – ${formatDate(preview.toDate, locale)}`}</dd>
            </div>
            <div>
              <dt>{t('bank.upload.opening')}</dt>
              <dd className="numeric">{`${amount(preview.openingBalance)} ${preview.currency}`}</dd>
            </div>
            <div>
              <dt>{t('bank.upload.closing')}</dt>
              <dd className="numeric">{`${amount(preview.closingBalance)} ${preview.currency}`}</dd>
            </div>
          </dl>
          <ScrollBox className="table-scroll" label={t('bank.upload.lines')}>
            <table className="grid">
              <thead>
                <tr>
                  <th scope="col">{t('bank.upload.date')}</th>
                  <th scope="col" className="numeric">
                    {t('bank.upload.amount')}
                  </th>
                  <th scope="col">{t('bank.upload.counterparty')}</th>
                  <th scope="col">{t('bank.upload.description')}</th>
                  <th scope="col">{t('bank.upload.proposal')}</th>
                </tr>
              </thead>
              <tbody>
                {preview.lines.map((line) => (
                  <tr key={line.line}>
                    <td>{formatDate(line.bookingDate, locale)}</td>
                    <td className="numeric">{amount(line.amount)}</td>
                    <td>{line.counterpartyName ?? ''}</td>
                    <td>{[line.reference, line.remittanceText].filter((x): x is string => !!x).join(' · ')}</td>
                    <td>
                      <Proposal line={line} />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </ScrollBox>
        </>
      )}
    </section>
  );
}

/**
 * What the line would get: a duplicate note, the payment to link, or the proposed party and its open items; and who
 * would propose it (docs/specs/bank-entry-rules.md BER16), the fixed texts translated.
 */
function Proposal({ line }: { line: StatementUploadLine }) {
  const { t, locale } = useI18n();
  const proposedBy = useProposedByText();
  if (line.duplicateOf) return <span className="muted">{t('bank.upload.duplicate')}</span>;
  const proposal = line.proposal;
  if (!proposal) return <span className="muted">—</span>;
  const what = proposal.paymentNo
    ? t('bank.upload.linkPayment', { payment: proposal.paymentNo })
    : [line.proposalPartyName, proposal.applications.map((a) => (a.amount === null ? a.documentNo : `${a.documentNo} ${formatDecimal(a.amount, locale)}`)).join(', ')]
        .filter((x): x is string => !!x)
        .join(': ');
  return (
    <span>
      {what}
      {line.proposedBy && <span className="line-marker">{t('bank.upload.proposedBy', { who: proposedBy(line.proposedBy) })}</span>}
    </span>
  );
}
