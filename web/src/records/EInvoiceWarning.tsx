import { useEffect, useState } from 'react';
import type { ApiClient } from '../api/client';
import { ApiError } from '../api/http';
import type { RecordData, RecordMeta } from '../contracts/types';
import { useI18n } from '../i18n';
import { WarningList } from '../widgets/WarningList';

// docs/specs/e-invoice-channel-seams.md decision 29, ES64a (#84): the operator already had an invoice with this number. Normally
// that follows a crash; it can also be another system's invoice, and then the customer never got this one.

const OUTBOUND = 'outbound-e-invoice';
const DOCUMENTS = new Set(['sales-invoice', 'sales-credit-memo']);

/** The states of an attempt the operator accepted; one that is pending or failed says nothing about what the customer got. */
const SENT = new Set(['sent', 'delivered', 'receiver-rejected', 'unconfirmed']);

/** As the server escapes a document number in the record's id (.NET `Uri.EscapeDataString`, which also escapes these five). */
const escaped = (no: string) => encodeURIComponent(no).replace(/[!'()*]/g, (c) => `%${c.charCodeAt(0).toString(16).toUpperCase()}`);

/** The latest attempt that was sent (the record lists them newest first), when the operator already had the message. */
function alreadySent(eInvoice: RecordData | null): { detail: string | null } | null {
  const attempts = eInvoice?.values.attempts;
  if (!Array.isArray(attempts)) return null;
  const latest = (attempts as Record<string, unknown>[]).find((a) => SENT.has(String(a.status)));
  if (latest?.alreadySent !== true) return null;
  return { detail: typeof latest.detail === 'string' && latest.detail !== '' ? latest.detail : null };
}

/**
 * The warning on a sales invoice's or credit memo's page, and on its outgoing e-invoice's own, with the operator's words as plain
 * text. The document's record does not have the attempts, so they are read from its e-invoice. Nothing is shown for a document
 * that has none (404), or whose e-invoice this person may not read (403). Any other failure keeps what was last read for the same
 * document, or says that it could not be checked, since a missing warning would look like all is well.
 */
export function EInvoiceWarning({
  entity,
  record,
  records,
  client,
  companyId,
  refreshed,
}: {
  entity: string;
  record: RecordData;
  records: readonly RecordMeta[];
  client: ApiClient;
  companyId: string;
  /** Changes when the page read its record again. */
  refreshed: number;
}) {
  const { t } = useI18n();
  const reads = DOCUMENTS.has(entity) && records.some((r) => r.entity === OUTBOUND);
  const id = `${entity}:${escaped(record.id)}`;
  const key = `${companyId}/${id}`;
  const [read, setRead] = useState<{ key: string; found: RecordData | null | 'failed' } | null>(null);
  useEffect(() => {
    if (!reads) return;
    let live = true;
    client.getRecord(OUTBOUND, id, companyId).then(
      (found) => live && setRead({ key, found }),
      (error: unknown) => {
        if (!live) return;
        const nothing = error instanceof ApiError && (error.status === 403 || error.status === 404);
        setRead((last) => (nothing ? { key, found: null } : last?.key === key ? last : { key, found: 'failed' }));
      },
    );
    return () => {
      live = false;
    };
  }, [reads, client, id, key, companyId, refreshed]);

  const found = reads && read?.key === key ? read.found : null;
  if (found === 'failed') {
    return (
      <p className="notice notice-warning" role="status">
        {t('eInvoice.notChecked')}
      </p>
    );
  }
  const already = alreadySent(entity === OUTBOUND ? record : found);
  if (!already) return null;
  const { detail } = already;
  return (
    <WarningList
      warnings={[{ code: 'e-invoice.already-sent', message: t('eInvoice.alreadySent') }]}
      title={null}
      link={() => detail && t('eInvoice.operatorSaid', { detail })}
    />
  );
}
