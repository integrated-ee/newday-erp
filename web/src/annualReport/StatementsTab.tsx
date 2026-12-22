import * as Dialog from '@radix-ui/react-dialog';
import { IconX } from '@tabler/icons-react';
import { useEffect, useId, useState } from 'react';
import type { AnnualReportAmount, AnnualReportLine, AnnualReportPreview, AnnualReportStatement } from '../api/annualReports';
import type { ReportCellQuery, ReportsClient } from '../api/reports';
import { addDecimals } from '../format/decimal';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { ExplainableAmount } from '../records/ExplainableAmount';
import { failureOf, useLineExplain } from '../reports/common';
import { CellExplanationView, type Explained } from '../reports/StatementReport';
import { useSession } from '../shell/session';
import { labelIn, money, periodText } from '../vatReturns/format';
import { ScrollBox } from '../widgets/ScrollBox';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { columnText, type Column } from './common';

/*
 * The statements of the annual report (spec docs/specs/annual-report.md AR60, AR61): each statement as a table, every
 * amount the server's. An amount of the books explains itself with its own queries, a total with the lines it adds up;
 * an entered amount has nothing behind it.
 */

/** An amount being explained. */
interface Cell {
  statement: AnnualReportStatement;
  line: AnnualReportLine;
  column: Column;
}

/** The queries behind an amount; a query over no account has nothing to show. */
const queriesOf = (amount: AnnualReportAmount): ReportCellQuery[] => amount.legs.filter((leg) => leg.accounts.length > 0);

export function StatementsTab({ preview }: { preview: AnnualReportPreview }) {
  const [explaining, setExplaining] = useState<Cell | null>(null);
  return (
    <>
      {preview.statements.map((statement) => (
        <StatementTable key={statement.code} preview={preview} statement={statement} onExplain={setExplaining} />
      ))}
      <ExplainDialog preview={preview} cell={explaining} onPick={setExplaining} onClose={() => setExplaining(null)} />
    </>
  );
}

/** The heading of a statement's column: the current year before the prior one. */
function useColumnText(preview: AnnualReportPreview) {
  const { locale } = useI18n();
  return (statement: AnnualReportStatement, column: Column) => {
    const year = column === 'current' ? preview.fiscalYear : preview.priorYear;
    return columnText(statement, year.start, year.end, locale);
  };
}

function StatementTable({ preview, statement, onExplain }: { preview: AnnualReportPreview; statement: AnnualReportStatement; onExplain: (cell: Cell) => void }) {
  const { t, locale } = useI18n();
  const titleId = useId();
  const headingOf = useColumnText(preview);
  const columns: Column[] = preview.priorYear.source === 'none' ? ['current'] : ['current', 'prior'];
  return (
    <section>
      <h2 id={titleId} className="section-title">
        {labelIn(statement.labels, locale, statement.code)}
      </h2>
      <ScrollBox>
        <table className="grid report-table annual-report-table" aria-labelledby={titleId}>
          <thead>
            <tr>
              <th scope="col">{t('annualReport.line')}</th>
              {columns.map((column) => (
                <th key={column} scope="col" data-align="right">
                  {headingOf(statement, column)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {statement.lines.map((line) => {
              const label = labelIn(line.labels, locale, line.code);
              if (line.kind === 'heading') {
                return (
                  <tr key={line.code} data-level="1" data-heading="true">
                    <th scope="row" colSpan={columns.length + 1}>
                      {label}
                    </th>
                  </tr>
                );
              }
              const total = line.kind === 'total';
              return (
                <tr key={line.code} data-level={total ? '1' : '2'} {...(total ? { 'data-total': 'true' } : {})}>
                  <th scope="row">{label}</th>
                  {columns.map((column) => {
                    const amount = line[column];
                    const explained = amount !== null && (total ? line.operands.length > 0 : queriesOf(amount).length > 0);
                    return (
                      <td key={column} data-align="right" className="numeric">
                        {amount === null ? null : explained ? (
                          <ExplainableAmount value={amount.value} label={`${label} · ${headingOf(statement, column)}`} scale={2} onExplain={() => onExplain({ statement, line, column })} />
                        ) : (
                          money(amount.value, locale)
                        )}
                      </td>
                    );
                  })}
                </tr>
              );
            })}
          </tbody>
        </table>
      </ScrollBox>
    </section>
  );
}

/** An amount explained as on the Reports page: the same dialog, one part per query (AR61). */
function ExplainDialog({ preview, cell, onPick, onClose }: { preview: AnnualReportPreview; cell: Cell | null; onPick: (cell: Cell) => void; onClose: () => void }) {
  const { t, locale } = useI18n();
  const headingOf = useColumnText(preview);
  const journalLine = useLineExplain();
  const returnFocus = useReturnFocus(cell !== null);
  const nameOf = (c: Cell) => `${labelIn(c.line.labels, locale, c.line.code)} · ${headingOf(c.statement, c.column)}`;
  const amount = cell ? cell.line[cell.column] : null;
  const operands: Cell[] =
    cell?.line.kind === 'total'
      ? cell.line.operands.flatMap((code) => {
          const line = cell.statement.lines.find((l) => l.code === code);
          return line ? [{ ...cell, line }] : [];
        })
      : [];
  return (
    <>
      <Dialog.Root open={cell !== null} onOpenChange={(open) => !open && onClose()}>
        <Dialog.Portal>
          <Dialog.Overlay className="overlay" />
          <Dialog.Content className="explain-panel report-explain" aria-describedby={undefined} onCloseAutoFocus={returnFocus}>
            <div className="explain-panel-header">
              <Dialog.Title className="explain-panel-title">{cell ? nameOf(cell) : ''}</Dialog.Title>
              <Dialog.Close className="button button-small button-quiet">
                <IconX size={14} stroke={1.75} aria-hidden="true" />
                {t('explain.close')}
              </Dialog.Close>
            </div>
            <div className="explain-panel-body">
              {cell?.line.kind === 'total' && amount && (
                <>
                  <p className="report-explain-amount numeric">{money(amount.value, locale)}</p>
                  <h3 className="section-title">{t('reports.computedFrom')}</h3>
                  <ul className="report-operands">
                    {operands.map((o) => {
                      const value = o.line[o.column];
                      const body = (
                        <>
                          <span>{labelIn(o.line.labels, locale, o.line.code)}</span> <span className="numeric">{value ? money(value.value, locale) : ''}</span>
                        </>
                      );
                      // An entered amount has nothing to explain.
                      const explained = value !== null && (o.line.kind === 'total' ? o.line.operands.length > 0 : queriesOf(value).length > 0);
                      return (
                        <li key={o.line.code}>
                          {explained ? (
                            <button type="button" className="button button-quiet report-operand" onClick={() => onPick(o)}>
                              {body}
                            </button>
                          ) : (
                            <span className="report-operand annual-report-operand">{body}</span>
                          )}
                        </li>
                      );
                    })}
                  </ul>
                </>
              )}
              {cell !== null && cell.line.kind !== 'total' && amount && (
                <Parts
                  key={`${cell.line.code}:${cell.column}`}
                  amount={amount}
                  onLine={(target, title) => {
                    onClose();
                    journalLine.open(target, title);
                  }}
                />
              )}
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>
      {journalLine.panel}
    </>
  );
}

/** Each query of an amount explained, and their sum: the opening balance and the year's change of a balance line. */
function Parts({ amount, onLine }: { amount: AnnualReportAmount; onLine: React.ComponentProps<typeof CellExplanationView>['onLine'] }) {
  const { t, locale } = useI18n();
  const { client, company } = useSession();
  const [queries] = useState(() => queriesOf(amount));
  const [parts, setParts] = useState<Explained[]>(() => queries.map(() => ({ status: 'loading' })));
  useEffect(() => {
    let live = true;
    const reports = client as Partial<ReportsClient>;
    const put = (i: number, part: Explained) => live && setParts((before) => before.map((p, j) => (j === i ? part : p)));
    queries.forEach((query, i) => {
      if (typeof reports.explainReportCell !== 'function') {
        put(i, { status: 'failed', failure: { kind: 'failed' } });
        return;
      }
      // The query goes back exactly as the report carried it, so it reads the books at the report's own instant.
      reports.explainReportCell(query, company.id, 200).then(
        (explanation) => put(i, { status: 'loaded', explanation }),
        (error: unknown) => put(i, { status: 'failed', failure: failureOf(error) ?? { kind: 'failed' } }),
      );
    });
    return () => {
      live = false;
    };
  }, [client, company.id, queries]);

  const loaded = parts.flatMap((p) => (p.status === 'loaded' ? [p.explanation.amount] : []));
  return (
    <>
      {queries.length > 1 && loaded.length === queries.length && (
        <p className="report-explain-amount numeric">{`${t('reports.total')} ${money(addDecimals(...loaded), locale)}`}</p>
      )}
      {queries.map((query, i) => (
        <section key={i} className="annual-report-part">
          <h3 className="section-title">{query.from === null ? `${t('reports.asOf')} ${formatDate(query.to, locale)}` : periodText(query.from, query.to, locale)}</h3>
          <CellExplanationView explained={parts[i]!} currency={company.baseCurrency ?? ''} onLine={onLine} />
        </section>
      ))}
    </>
  );
}
