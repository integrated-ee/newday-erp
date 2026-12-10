import { isBankClient } from '../api/bank';
import { useI18n } from '../i18n';
import { useOpenRecord } from '../shell/pages';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { BankStatementUploadPage } from './BankStatementUploadPage';

/** `/bank/statements/upload` (spec bank-web BW64): the upload page on the session's client and company. */
export function BankStatementUploadRoute() {
  const { t } = useI18n();
  const { client, company } = useSession();
  const onOpenRecord = useOpenRecord();
  useDocumentTitle(t('bank.upload.title'));
  if (!isBankClient(client)) {
    return (
      <div className="page">
        <h1 className="page-title">{t('bank.upload.title')}</h1>
        <p className="notice notice-warning">{t('bank.upload.failed')}</p>
      </div>
    );
  }

  return <BankStatementUploadPage client={client} companyId={company.id} onOpenRecord={onOpenRecord} />;
}
