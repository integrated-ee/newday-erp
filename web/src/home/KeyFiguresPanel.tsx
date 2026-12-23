import { useCallback, useEffect, useId, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { formatDate } from '../format/date';
import { addDecimals, compareDecimals, isCanonicalDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import {
  keyFigureHref,
  type BalanceSheetFigures,
  type CashFigures,
  type KeyFigureLink,
  type KeyFigures,
  type KeyFiguresClient,
  type OpenItemFigures,
  type PeriodFigures,
  type ProfitAndLossFigures,
  type VatFigures,
  type WorkFigure,
} from '../api/keyFigures';
import { formatAmount } from '../records/ExplainableAmount';

/*
 * The key figures panel of the home page (spec docs/specs/home-key-figures.md §7, #403): one card per section the server
 * answered, each with a big figure, a short secondary line and the link behind it. The panel computes no amount: every
 * amount is the server's exact text, padded to 2 decimals and grouped as the reports group them; the one sum it shows
 * is equity + the result not yet closed to it (open question 7).
 */

export interface KeyFiguresPanelProps {
  client: KeyFiguresClient;
  companyId: string;
}

type Load =
  | { state: 'loading'; companyId: string }
  | { state: 'loaded'; companyId: string; figures: KeyFigures }
  | { state: 'failed'; companyId: string }
  | { state: 'hidden'; companyId: string };

const isForbidden = (error: unknown) => typeof error === 'object' && error !== null && (error as { status?: unknown }).status === 403;

/** The *Key figures* region: one card per section the server answered. */
export function KeyFiguresPanel({ client, companyId }: KeyFiguresPanelProps) {
  const { t } = useI18n();
  const headingId = useId();
  const [load, setLoad] = useState<Load>({ state: 'loading', companyId });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoad({ state: 'loading', companyId });
    client.keyFigures(companyId, {}, controller.signal).then(
      (figures) => !controller.signal.aborted && setLoad({ state: 'loaded', companyId, figures }),
      (error: unknown) => !controller.signal.aborted && setLoad({ state: isForbidden(error) ? 'hidden' : 'failed', companyId }),
    );
    return () => controller.abort();
  }, [client, companyId, attempt]);

  const retry = useCallback(() => setAttempt((n) => n + 1), []);

  // An answer for another company is never shown for this one (HK92): until this company's answer, it is loading.
  const current: Load = load.companyId === companyId ? load : { state: 'loading', companyId };
  if (current.state === 'hidden') return null;

  return (
    <section className="key-figures" aria-labelledby={headingId}>
      <h2 id={headingId} className="key-figures-title">
        {t('home.figures.title')}
      </h2>
      {current.state === 'loading' && (
        <p className="muted" role="status" aria-busy="true">
          {t('home.figures.loading')}
        </p>
      )}
      {current.state === 'failed' && (
        <div className="notice notice-danger" role="alert">
          <p>{t('home.figures.failed')}</p>
          <button type="button" className="button" onClick={retry}>
            {t('app.retry')}
          </button>
        </div>
      )}
      {current.state === 'loaded' && <Cards figures={current.figures} />}
    </section>
  );
}

function Cards({ figures }: { figures: KeyFigures }) {
  const { currency } = figures;
  return (
    <div className="key-figures-cards">
      {figures.cash && <MoneyCard cash={figures.cash} currency={currency} />}
      {figures.receivables && <OpenItemsCard title="home.figures.receivables" items={figures.receivables} currency={currency} />}
      {figures.payables && <OpenItemsCard title="home.figures.payables" items={figures.payables} currency={currency} />}
      {figures.balanceSheet && <BalanceSheetCard sheet={figures.balanceSheet} />}
      {figures.profitAndLoss && <ProfitCard profit={figures.profitAndLoss} />}
      {figures.vat && <VatCard vat={figures.vat} currency={currency} />}
      <WorkCard work={figures.work} />
    </div>
  );
}

/** A link of a key figure: in-app addresses through the router, the queue below as a plain anchor. */
function FigureLink({ link, children }: { link: KeyFigureLink; children: ReactNode }) {
  const href = keyFigureHref(link);
  return href.startsWith('#') ? <a href={href}>{children}</a> : <Link to={href}>{children}</Link>;
}

/** A card: an article named by its heading, which is the card's link when it has one. */
function Card({ title, link, children }: { title: string; link?: KeyFigureLink; children: ReactNode }) {
  const id = useId();
  return (
    <article className="key-figure-card" aria-labelledby={id}>
      <h3 id={id} className="key-figure-card-title">
        {link ? <FigureLink link={link}>{title}</FigureLink> : title}
      </h3>
      {children}
    </article>
  );
}

function useAmount(): (value: string) => string {
  const { locale } = useI18n();
  return useCallback((value: string) => formatAmount(value, locale, 2), [locale]);
}

const isZero = (value: string) => (isCanonicalDecimal(value) ? compareDecimals(value, '0') === 0 : /^-?0+(\.0+)?$/.test(value));

function MoneyCard({ cash, currency }: { cash: CashFigures; currency: string }) {
  const { t } = useI18n();
  const amount = useAmount();
  const uncleared = Number(cash.unclearedEntries);
  const empty = cash.bankAccounts.length === 0 && cash.accounts.length === 0;
  return (
    <Card title={t('home.figures.money')} link={cash.link}>
      <p className="key-figure-big numeric">{`${amount(cash.total)} ${currency}`}</p>
      {uncleared > 0 && (
        <p className="key-figure-line">{uncleared === 1 ? t('home.figures.money.unclearedOne') : t('home.figures.money.uncleared', { count: cash.unclearedEntries })}</p>
      )}
      {empty ? (
        <p className="key-figure-line muted">{t('home.figures.money.none')}</p>
      ) : (
        <ul className="key-figure-list">
          {cash.bankAccounts.map((b) => {
            const statement = b.statementBalance === null ? null : `${amount(b.statementBalance)}${b.currency === currency ? '' : ` ${b.currency}`}`;
            return (
              <li key={`bank:${b.code}`}>
                <span className="key-figure-list-row">
                  <FigureLink link={b.link}>{b.code}</FigureLink>
                  <span className="numeric">{amount(b.balance)}</span>
                </span>
                {statement !== null && (
                  <span className="key-figure-note muted">
                    {b.difference === null
                      ? t('home.figures.money.statement', { amount: statement })
                      : t('home.figures.money.statementDifference', { amount: statement, difference: amount(b.difference) })}
                  </span>
                )}
              </li>
            );
          })}
          {cash.accounts.map((a) => (
            <li key={`account:${a.account}`}>
              <span className="key-figure-list-row">
                <FigureLink link={a.link}>{`${a.account} ${a.name}`}</FigureLink>
                <span className="numeric">{amount(a.balance)}</span>
              </span>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

function OpenItemsCard({ title, items, currency }: { title: 'home.figures.receivables' | 'home.figures.payables'; items: OpenItemFigures; currency: string }) {
  const { t } = useI18n();
  const amount = useAmount();
  const overdueCount = Number(items.overdueCount);
  const dueSoonCount = Number(items.dueSoonCount);
  const nothing = isZero(items.open) && isZero(items.overdue) && overdueCount === 0 && dueSoonCount === 0;
  const overdue =
    overdueCount === 0 || items.oldestOverdueDays === null
      ? t('home.figures.items.overdue', { amount: amount(items.overdue) })
      : t(overdueCount === 1 ? 'home.figures.items.overdueOne' : 'home.figures.items.overdueMany', {
          amount: amount(items.overdue),
          count: items.overdueCount,
          days: items.oldestOverdueDays,
        });
  return (
    <Card title={t(title)} link={items.link}>
      <p className="key-figure-big numeric">{`${amount(items.open)} ${currency}`}</p>
      {nothing ? (
        <p className="key-figure-line muted">{t('home.figures.items.none')}</p>
      ) : (
        <>
          {(!isZero(items.overdue) || overdueCount > 0) && <p className="key-figure-line">{overdue}</p>}
          {(!isZero(items.dueSoon) || dueSoonCount > 0) && <p className="key-figure-line">{t('home.figures.items.dueSoon', { amount: amount(items.dueSoon) })}</p>}
        </>
      )}
      {!isZero(items.difference) && (
        <p className="key-figure-line key-figure-attention" role="status">
          {t('home.figures.items.difference', { amount: amount(items.difference) })}
        </p>
      )}
    </Card>
  );
}

function BalanceSheetCard({ sheet }: { sheet: BalanceSheetFigures }) {
  const { t } = useI18n();
  const amount = useAmount();
  // The unclosed result belongs to equity (open question 7): the one sum the panel makes, exactly.
  const equity = isCanonicalDecimal(sheet.equity) && isCanonicalDecimal(sheet.result) ? addDecimals(sheet.equity, sheet.result) : sheet.equity;
  return (
    <Card title={t('home.figures.balanceSheet')} link={sheet.link}>
      <dl className="key-figure-pairs">
        <div>
          <dt>{t('home.figures.assets')}</dt>
          <dd className="numeric">{amount(sheet.assets)}</dd>
        </div>
        <div>
          <dt>{t('home.figures.liabilities')}</dt>
          <dd className="numeric">{amount(sheet.liabilities)}</dd>
        </div>
        <div>
          <dt>{t('home.figures.equity')}</dt>
          <dd className="numeric">{amount(equity)}</dd>
        </div>
      </dl>
      <p className="key-figure-note muted">{t('home.figures.equity.result', { amount: amount(sheet.result) })}</p>
    </Card>
  );
}

function Period({ label, period, lastYear }: { label: string; period: PeriodFigures; lastYear: PeriodFigures | null }) {
  const { t } = useI18n();
  const amount = useAmount();
  return (
    <li>
      <span className="key-figure-list-row">
        <FigureLink link={period.link}>{label}</FigureLink>
        <span className="numeric key-figure-medium">{amount(period.profit)}</span>
      </span>
      <span className="key-figure-note muted">{t('home.figures.profit.split', { revenue: amount(period.revenue), expenses: amount(period.expenses) })}</span>
      {lastYear && <span className="key-figure-note muted">{t('home.figures.profit.lastYear', { amount: amount(lastYear.profit) })}</span>}
    </li>
  );
}

function ProfitCard({ profit }: { profit: ProfitAndLossFigures }) {
  const { t } = useI18n();
  return (
    <Card title={t('home.figures.profit')}>
      <ul className="key-figure-list">
        <Period label={t('home.figures.profit.month')} period={profit.month} lastYear={profit.monthLastYear} />
        {profit.yearToDate && <Period label={t('home.figures.profit.yearToDate')} period={profit.yearToDate} lastYear={profit.yearToDateLastYear} />}
      </ul>
    </Card>
  );
}

function VatCard({ vat, currency }: { vat: VatFigures; currency: string }) {
  const { t, locale } = useI18n();
  const amount = useAmount();
  const reclaim = vat.payable.startsWith('-');
  const magnitude = reclaim ? vat.payable.slice(1) : vat.payable;
  return (
    <Card title={t('home.figures.vat')} link={vat.link}>
      <p className="key-figure-line muted">
        {vat.returnCode} <span className="nowrap">{formatDate(vat.periodStart, locale)}</span> – <span className="nowrap">{formatDate(vat.periodEnd, locale)}</span>
      </p>
      <p className="key-figure-big numeric">{`${amount(magnitude)} ${currency}`}</p>
      <p className="key-figure-line">{t(reclaim ? 'home.figures.vat.toReclaim' : 'home.figures.vat.toPay')}</p>
      {vat.dueDate && <p className="key-figure-line">{t('home.figures.vat.due', { date: formatDate(vat.dueDate, locale) })}</p>}
      {vat.overdue && (
        <p className="key-figure-line key-figure-attention" role="status">
          {t('home.figures.vat.overdue')}
        </p>
      )}
    </Card>
  );
}

function WorkCard({ work }: { work: WorkFigure[] }) {
  const { t, locale } = useI18n();
  const waiting = work.filter((w) => Number(w.count) > 0);
  return (
    <Card title={t('home.figures.work')}>
      {waiting.length === 0 ? (
        <p className="key-figure-line muted">{t('home.figures.work.none')}</p>
      ) : (
        <ul className="key-figure-list">
          {waiting.map((w) => (
            <li key={w.code}>
              <FigureLink link={w.link}>
                <span className="key-figure-list-row">
                  <span>{w.labels[locale] ?? w.labels.en ?? w.code}</span> <span className="numeric">{w.more ? '100+' : w.count}</span>
                </span>
              </FigureLink>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
