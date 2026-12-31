import * as Dialog from '@radix-ui/react-dialog';
import { useState, type ReactElement } from 'react';
import { useI18n } from '../i18n';
import { localizeError } from '../i18n/serverText';
import { useSession } from '../shell/session';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ScrollBox } from '../widgets/ScrollBox';
import { WarningList } from '../widgets/WarningList';
import { useSimulatedChange } from './simulatedChange';

/*
 * Whether the company needs a second person, on Setup → System and modules (spec docs/specs/second-person-setting.md
 * decision 9, #1107). *Change* is offered only when `permitted('policy.set-second-person')` (never for an agent) and opens
 * the form of the command: the opposite value, a required reason, the preview with its warning, then the commit.
 */

/** The command that says whether a second person is needed. */
const SET_SECOND_PERSON = 'policy.set-second-person';

/** The most characters of a reason. */
const REASON_MAX_LENGTH = 1000;

/** The row, with Change when permitted; `onChanged` re-reads the page. */
export function SecondPerson({ required, onChanged }: { required: boolean; onChanged: () => void }): ReactElement {
  const { t } = useI18n();
  const { permitted } = useSession();
  const [editing, setEditing] = useState(false);

  return (
    <>
      <ScrollBox>
        <table className="grid">
          <caption>{t('system.approvals')}</caption>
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
              <th scope="row">{t('system.secondPerson')}</th>
              <td>
                {t(required ? 'system.secondPersonRequired' : 'system.secondPersonNotNeeded')}
                {permitted?.(SET_SECOND_PERSON) === true && (
                  <>
                    {' '}
                    <button type="button" className="btn btn-small" onClick={() => setEditing(true)}>
                      {t('system.change')}
                    </button>
                  </>
                )}
              </td>
            </tr>
          </tbody>
        </table>
      </ScrollBox>
      {editing && (
        <SecondPersonDialog
          required={!required}
          onClose={() => setEditing(false)}
          onApplied={() => {
            setEditing(false);
            onChanged();
          }}
        />
      )}
    </>
  );
}

/** The form of policy.set-second-person: `required` is the value it saves. */
function SecondPersonDialog({ required, onClose, onApplied }: { required: boolean; onClose: () => void; onApplied: () => void }): ReactElement {
  const { t, locale } = useI18n();
  const { catalog, commandLabel } = useSession();
  // The value is the one the form was opened with: a page read again behind it does not turn it round.
  const [value] = useState(required);
  const [reason, setReason] = useState('');
  const { step, edited, simulate, apply } = useSimulatedChange(SET_SECOND_PERSON, { required: value, provenance: { reason: reason.trim() } }, onApplied);

  return (
    <Dialog.Root open onOpenChange={(open) => !open && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="dialog" aria-describedby={undefined}>
          <Dialog.Title className="dialog-title">{commandLabel?.(SET_SECOND_PERSON) ?? SET_SECOND_PERSON}</Dialog.Title>
          <form
            onSubmit={(e) => {
              e.preventDefault();
              void simulate();
            }}
          >
            <label className="field">
              <span className="field-label">{t('system.secondPerson')}</span>
              <input {...NO_AUTOFILL} type="text" value={t(value ? 'system.secondPersonRequired' : 'system.secondPersonNotNeeded')} readOnly />
            </label>
            <label className="field">
              <span className="field-label">{t('system.reason')}</span>
              <input {...NO_AUTOFILL} type="text" required value={reason} maxLength={REASON_MAX_LENGTH} onChange={(e) => edited(() => setReason(e.target.value))} />
            </label>

            {step.errors.length > 0 && (
              <div className="notice notice-danger" role="alert">
                {step.errors.map((error, i) => (
                  <p key={`${error.code}-${i}`}>{localizeError(error, catalog.messages, locale).message}</p>
                ))}
                {step.errors.some((error) => error.code === 'kernel.recent-sign-in-required') && <p>{t('system.signInAgain')}</p>}
              </div>
            )}
            {step.result && (
              <>
                <WarningList warnings={step.result.warnings} />
                <p className="notice notice-info" role="status">
                  {t('system.ruleSimulated')}
                </p>
              </>
            )}
            {step.noAnswer && (
              <p className="notice notice-warning" role="alert">
                {t('system.ruleNoAnswer')}
              </p>
            )}

            <div className="actions">
              <button type="submit" className="btn" disabled={step.busy}>
                {t('system.simulate')}
              </button>{' '}
              <button type="button" className="btn btn-primary" disabled={step.busy || !step.result} onClick={() => void apply()}>
                {t('system.apply')}
              </button>{' '}
              <Dialog.Close asChild>
                <button type="button" className="btn" disabled={step.busy}>
                  {t('system.cancel')}
                </button>
              </Dialog.Close>
            </div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
