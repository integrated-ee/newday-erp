import { useEffect, useState } from 'react';
import type { ApiClient } from '../api/client';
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
 * that has none, or whose e-invoice this person may not read.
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
  const [found, setFound] = useState<RecordData | null>(null);
  useEffect(() => {
    if (!reads) return;
    let live = true;
    setFound(null);
    client.getRecord(OUTBOUND, `${entity}:${escaped(record.id)}`, companyId).then(
      (eInvoice) => live && setFound(eInvoice),
      () => {},
    );
    return () => {
      live = false;
    };
  }, [reads, client, entity, record.id, companyId, refreshed]);

  const already = alreadySent(entity === OUTBOUND ? record : reads ? found : null);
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
