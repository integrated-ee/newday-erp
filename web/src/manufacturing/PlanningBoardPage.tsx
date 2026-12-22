import { useCallback, useEffect, useId, useMemo, useRef, useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import type { TypedError } from '../contracts/types';
import { companyToday, formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { DateWidget, ErrorDisplay, Tag, WarningList } from '../widgets';
import {
  BOARD_DAYS,
  buildTimelineDays,
  formatQty,
  operationRemainingHours,
  parseOrderDetail,
  parseOrderSummary,
  parseWorkCenter,
  placeOrderOnTimeline,
  readAllPages,
  shiftIsoDate,
  type ProductionOrderDetail,
  type TimelineBar,
  type WorkCenterInfo,
} from './model';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { oneId, outcomeOf, useBoundIds } from '../views/commandIds';

type StatusFilter = 'all' | 'released' | 'draft';
type GroupMode = 'work-center' | 'order';

interface BoardLane {
  id: string;
  title: string;
  subtitle?: string;
  remainingHours: number;
  bars: TimelineBar[];
}

/**
 * `/manufacturing/planning-board`: Visual production planning board and work-center load widget
 * (spec docs/specs/shop-floor-planning-board.md, #154). Reads open production orders and work centers from the server
 * and reschedules via `production.change-order`.
 */
export function PlanningBoardPage(): React.JSX.Element {
  const { t, locale } = useI18n();
  const { client, company, permitted, commandLabel } = useSession();
  const titleId = useId();
  useDocumentTitle(t('planningBoard.title'));

  const today = companyToday(company.timeZone);
  const canChange = permitted ? permitted('production.change-order') : true;

  const [orders, setOrders] = useState<ProductionOrderDetail[] | null>(null);
  const [workCenters, setWorkCenters] = useState<WorkCenterInfo[]>([]);
  const [loadFailed, setLoadFailed] = useState(false);

  const [statusFilter, setStatusFilter] = useState<StatusFilter>('all');
  const [groupMode, setGroupMode] = useState<GroupMode>('work-center');
  const [windowStart, setWindowStart] = useState<string>(today);
  const windowInitializedRef = useRef(false);

  const [selectedNo, setSelectedNo] = useState<string | null>(null);
  const [editPostingDate, setEditPostingDate] = useState<string>(today);
  const [editStartDate, setEditStartDate] = useState<string>('');
  const [editDueDate, setEditDueDate] = useState<string>('');
  const [saving, setSaving] = useState(false);
  const [errors, setErrors] = useState<readonly TypedError[]>([]);
  const [notice, setNotice] = useState<string | null>(null);
  /**
   * The change a policy rule held for a person's approval (#812): the order and its approval id; nothing changed yet.
   * Told only while that order is selected.
   */
  const [waiting, setWaiting] = useState<{ orderNo: string; approvalId: string } | null>(null);
  // The same change sent again (held, or not answered) is the same command, with the same id (commandIds.ts).
  const changeIds = useBoundIds(oneId);

  const loadBoard = useCallback(
    async (signal?: AbortSignal) => {
      setLoadFailed(false);
      try {
        const [releasedRows, draftRows, wcRows] = await Promise.all([
          readAllPages(client, 'production.order-list', company.id, { status: 'released' }, signal),
          readAllPages(client, 'production.order-list', company.id, { status: 'draft' }, signal),
          readAllPages(client, 'work-center.list', company.id, undefined, signal).catch(() => []),
        ]);
        if (signal?.aborted) return;
        const summaries = [...releasedRows, ...draftRows].map(parseOrderSummary);
        const seen = new Set<string>();
        const unique = summaries.filter((s) => {
          if (!s.orderNo || seen.has(s.orderNo)) return false;
          seen.add(s.orderNo);
          return true;
        });
        const details = (
          await Promise.all(
            unique.map(async (s) => {
              const rec = await client.getRecord('production-order', s.orderNo, company.id);
              return rec ? parseOrderDetail(rec) : null;
            }),
          )
        ).filter((d): d is ProductionOrderDetail => d !== null);
        if (signal?.aborted) return;

        details.sort((a, b) => a.startDate.localeCompare(b.startDate) || a.no.localeCompare(b.no));
        setOrders(details);
        setWorkCenters(wcRows.map(parseWorkCenter).filter((wc) => !wc.blocked));

        if (!windowInitializedRef.current) {
          const earliest = details[0]?.startDate;
          setWindowStart(earliest ?? today);
          windowInitializedRef.current = true;
        }
      } catch (err) {
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setLoadFailed(true);
        setOrders([]);
      }
    },
    [client, company.id, today],
  );

  useEffect(() => {
    windowInitializedRef.current = false;
    setSelectedNo(null);
    setErrors([]);
    setNotice(null);
    setWaiting(null);
  }, [company.id]);

  useEffect(() => {
    const abort = new AbortController();
    void loadBoard(abort.signal);
    return () => abort.abort();
  }, [loadBoard]);

  const visibleOrders = useMemo(() => {
    if (!orders) return [];
    if (statusFilter === 'all') return orders;
    return orders.filter((o) => o.status === statusFilter);
  }, [orders, statusFilter]);

  const days = useMemo(() => buildTimelineDays(windowStart, BOARD_DAYS), [windowStart]);

  const selectedOrder = useMemo(() => (orders && selectedNo ? orders.find((o) => o.no === selectedNo) ?? null : null), [orders, selectedNo]);

  useEffect(() => {
    if (!selectedOrder) return;
    // Released orders cannot take a change posting dated before the order's start date on the server: default to max(today, startDate).
    setEditPostingDate(selectedOrder.startDate > today ? selectedOrder.startDate : today);
    setEditStartDate(selectedOrder.startDate);
    setEditDueDate(selectedOrder.dueDate ?? '');
  }, [selectedOrder, today]);

  const lanes = useMemo<BoardLane[]>(() => {
    if (groupMode === 'order') {
      return visibleOrders.map((order) => {
        const rem = order.operations.reduce((sum, op) => sum + operationRemainingHours(op), 0);
        const bar = placeOrderOnTimeline(order, windowStart, BOARD_DAYS, rem);
        return {
          id: `order:${order.no}`,
          title: order.no,
          subtitle: `${order.itemNo}${order.description ? ` · ${order.description}` : ''}`,
          remainingHours: Math.round(rem * 100) / 100,
          bars: bar ? [bar] : [],
        };
      });
    }

    const wcNames = new Map<string, string>();
    for (const wc of workCenters) wcNames.set(wc.code, wc.name);
    for (const order of visibleOrders) {
      for (const op of order.operations) {
        if (op.workCenterCode && !wcNames.has(op.workCenterCode)) {
          wcNames.set(op.workCenterCode, op.workCenterCode);
        }
      }
    }

    const codes = [...wcNames.keys()].sort((a, b) => a.localeCompare(b));
    const result: BoardLane[] = codes.map((code) => {
      const bars: TimelineBar[] = [];
      let totalRemaining = 0;
      for (const order of visibleOrders) {
        const matchingOps = order.operations.filter((op) => op.workCenterCode === code);
        if (matchingOps.length === 0) continue;
        const rem = matchingOps.reduce((sum, op) => sum + operationRemainingHours(op), 0);
        totalRemaining += rem;
        const bar = placeOrderOnTimeline(order, windowStart, BOARD_DAYS, Math.round(rem * 100) / 100);
        if (bar) bars.push(bar);
      }
      const name = wcNames.get(code) ?? code;
      const lane: BoardLane = {
        id: `wc:${code}`,
        title: code,
        remainingHours: Math.round(totalRemaining * 100) / 100,
        bars,
      };
      if (name !== code) lane.subtitle = name;
      return lane;
    });

    const unassignedBars: TimelineBar[] = [];
    for (const order of visibleOrders) {
      if (order.operations.length > 0) continue;
      const bar = placeOrderOnTimeline(order, windowStart, BOARD_DAYS, 0);
      if (bar) unassignedBars.push(bar);
    }
    if (unassignedBars.length > 0) {
      result.push({
        id: 'wc:__unassigned',
        title: t('planningBoard.unassigned'),
        remainingHours: 0,
        bars: unassignedBars,
      });
    }

    return result;
  }, [groupMode, visibleOrders, workCenters, windowStart, t]);

  const selectOrder = (order: ProductionOrderDetail) => {
    setSelectedNo(order.no);
    setEditPostingDate(order.startDate > today ? order.startDate : today);
    setEditStartDate(order.startDate);
    setEditDueDate(order.dueDate ?? '');
    setErrors([]);
    setNotice(null);
  };

  const shiftOrderDates = (delta: number) => {
    if (!editStartDate) return;
    setEditStartDate(shiftIsoDate(editStartDate, delta));
    if (editDueDate) setEditDueDate(shiftIsoDate(editDueDate, delta));
  };

  const handleReschedule = async (e: FormEvent) => {
    e.preventDefault();
    if (!selectedOrder || !editStartDate) return;
    setSaving(true);
    setErrors([]);
    setNotice(null);
    setWaiting(null);
    const body: Record<string, unknown> = {
      orderNo: selectedOrder.no,
      postingDate: editPostingDate || today,
      startDate: editStartDate,
    };
    if (editDueDate) body.dueDate = editDueDate;
    const key = JSON.stringify([company.id, body]);
    const payload = { commandId: changeIds.send(key), ...body };
    try {
      const result = await client.execute('production.change-order', payload, company.id);
      changeIds.settle(key, outcomeOf(result), result.approvalId);
      if (result.status === 'refused') {
        setErrors(result.errors);
        return;
      }
      if (result.status === 'pending-approval') {
        // Held for approval (#812): the order is not rescheduled yet.
        setWaiting({ orderNo: selectedOrder.no, approvalId: result.approvalId ?? '' });
        return;
      }
      setNotice(t('planningBoard.rescheduled', { orderNo: selectedOrder.no }));
      await loadBoard();
    } catch {
      setErrors([{ code: 'client.request-failed', message: t('shopFloor.requestFailed') }]);
    } finally {
      setSaving(false);
    }
  };

  const shortDay = (iso: string) => {
    const [, m = '', d = ''] = iso.split('-');
    return locale === 'et' ? `${d}.${m}` : `${m}-${d}`;
  };

  return (
    <div className="page planning-board-page">
      <div className="page-header">
        <h1 id={titleId} className="page-title">
          {t('planningBoard.title')}
        </h1>
      </div>

      {!canChange && <p className="notice">{t('planningBoard.readOnly')}</p>}

      <div className="planning-board-toolbar">
        <div className="field list-filter">
          <label className="field-label" htmlFor={`${titleId}-status`}>
            {t('planningBoard.statusFilter')}
          </label>
          <select {...NO_AUTOFILL}
            id={`${titleId}-status`}
            className="input"
            value={statusFilter}
            onChange={(e) => setStatusFilter(e.target.value as StatusFilter)}
          >
            <option value="all">{t('planningBoard.status.all')}</option>
            <option value="released">{t('planningBoard.status.released')}</option>
            <option value="draft">{t('planningBoard.status.draft')}</option>
          </select>
        </div>

        <div className="field list-filter">
          <label className="field-label" htmlFor={`${titleId}-group`}>
            {t('planningBoard.groupBy')}
          </label>
          <select {...NO_AUTOFILL}
            id={`${titleId}-group`}
            className="input"
            value={groupMode}
            onChange={(e) => setGroupMode(e.target.value as GroupMode)}
          >
            <option value="work-center">{t('planningBoard.group.workCenter')}</option>
            <option value="order">{t('planningBoard.group.order')}</option>
          </select>
        </div>

        <div className="planning-board-nav">
          <button type="button" className="button" onClick={() => setWindowStart((s) => shiftIsoDate(s, -7))}>
            {t('planningBoard.prevWeek')}
          </button>
          <button type="button" className="button" onClick={() => setWindowStart(today)}>
            {t('planningBoard.today')}
          </button>
          <button type="button" className="button" onClick={() => setWindowStart((s) => shiftIsoDate(s, 7))}>
            {t('planningBoard.nextWeek')}
          </button>
        </div>
      </div>

      {loadFailed && (
        <p className="notice notice-danger" role="alert">
          {t('planningBoard.loadFailed')}
        </p>
      )}

      {orders === null && !loadFailed && <p className="muted">{t('app.loading')}</p>}

      {orders !== null && !loadFailed && visibleOrders.length === 0 && <p className="empty">{t('planningBoard.noOrders')}</p>}

      {orders !== null && !loadFailed && visibleOrders.length > 0 && (
        <div className="planning-board-layout">
          <div className="planning-board-scroll">
            <div className="planning-board-grid" role="region" aria-labelledby={titleId}>
              <div className="planning-board-header-row">
                <div className="planning-board-lane-cell planning-board-lane-head">
                  {groupMode === 'work-center' ? t('planningBoard.group.workCenter') : t('planningBoard.group.order')}
                </div>
                <div className="planning-board-days">
                  {days.map((day) => (
                    <div
                      key={day}
                      className={day === today ? 'planning-board-day-head is-today' : 'planning-board-day-head'}
                      title={formatDate(day, locale)}
                    >
                      {shortDay(day)}
                    </div>
                  ))}
                </div>
              </div>

              {lanes.map((lane) => (
                <div key={lane.id} className="planning-board-row" data-lane={lane.id}>
                  <div className="planning-board-lane-cell">
                    <strong>{lane.title}</strong>
                    {lane.subtitle && <span className="muted">{lane.subtitle}</span>}
                    {lane.remainingHours > 0 && (
                      <span className="planning-board-load numeric">
                        {t('planningBoard.remainingHours', { hours: formatQty(lane.remainingHours) })}
                      </span>
                    )}
                  </div>
                  <div className="planning-board-track">
                    <div className="planning-board-day-bg" aria-hidden="true">
                      {days.map((day) => (
                        <div key={day} className={day === today ? 'planning-board-day-col is-today' : 'planning-board-day-col'} />
                      ))}
                    </div>
                    <div className="planning-board-bars">
                      {lane.bars.map((bar) => {
                        const isSelected = bar.order.no === selectedNo;
                        const hasShortage = bar.order.warnings.length > 0;
                        return (
                          <button
                            key={`${lane.id}:${bar.order.no}`}
                            type="button"
                            className={`planning-board-bar is-${bar.order.status}${isSelected ? ' is-selected' : ''}${hasShortage ? ' has-warning' : ''}`}
                            style={{ gridColumn: `${bar.startCol + 1} / span ${bar.spanCols}` }}
                            aria-pressed={isSelected}
                            onClick={() => selectOrder(bar.order)}
                          >
                            <span className="planning-board-bar-no">{bar.order.no}</span>{' '}
                            <span className="planning-board-bar-item">{bar.order.itemNo}</span>
                            {bar.remainingHours > 0 && (
                              <>
                                {' '}
                                <span className="planning-board-bar-hours numeric">{formatQty(bar.remainingHours)} h</span>
                              </>
                            )}
                            {hasShortage && (
                              <>
                                {' '}
                                <Tag tone="warning">{t('planningBoard.shortageBadge')}</Tag>
                              </>
                            )}
                          </button>
                        );
                      })}
                    </div>
                  </div>
                </div>
              ))}
            </div>
          </div>

          <aside className="planning-board-inspector" aria-label={t('planningBoard.inspectorTitle')}>
            <h2 className="planning-board-inspector-title">{t('planningBoard.inspectorTitle')}</h2>

            {!selectedOrder && <p className="muted">{t('planningBoard.selectHint')}</p>}

            {selectedOrder && (
              <>
                <div className="planning-board-inspector-head">
                  <strong>
                    {selectedOrder.no} · {selectedOrder.itemNo}
                  </strong>
                  <Tag tone={selectedOrder.status === 'released' ? 'accent' : 'neutral'}>
                    {selectedOrder.status === 'released' ? t('planningBoard.status.released') : t('planningBoard.status.draft')}
                  </Tag>
                </div>

                <dl className="planning-board-dl">
                  <div>
                    <dt>{t('planningBoard.location')}</dt>
                    <dd>{selectedOrder.locationCode}</dd>
                  </div>
                  <div>
                    <dt>{t('planningBoard.quantity')}</dt>
                    <dd className="numeric">
                      {t('shopFloor.progress', { output: formatQty(selectedOrder.outputQuantity), planned: formatQty(selectedOrder.quantity) })}
                    </dd>
                  </div>
                  <div>
                    <dt>{t('planningBoard.startDate')}</dt>
                    <dd>{formatDate(selectedOrder.startDate, locale)}</dd>
                  </div>
                  <div>
                    <dt>{t('planningBoard.dueDate')}</dt>
                    <dd>{selectedOrder.dueDate ? formatDate(selectedOrder.dueDate, locale) : '—'}</dd>
                  </div>
                </dl>

                {selectedOrder.warnings.length > 0 && <WarningList warnings={selectedOrder.warnings} commandLabel={commandLabel} />}

                {selectedOrder.operations.length > 0 && (
                  <div className="planning-board-ops">
                    <h3>{t('planningBoard.operations')}</h3>
                    <ul>
                      {selectedOrder.operations.map((op) => (
                        <li key={op.operationNo}>
                          <span>
                            {op.operationNo} · {op.workCenterCode}
                          </span>
                          <span className="numeric muted">
                            {t('shopFloor.hoursProgress', { actual: formatQty(op.actualHours), expected: formatQty(op.expectedHours) })}
                          </span>
                        </li>
                      ))}
                    </ul>
                  </div>
                )}

                {waiting !== null && waiting.orderNo === selectedOrder.no && <ApprovalNotice approvalId={waiting.approvalId || undefined} />}
                {notice && (
                  <p className="notice notice-success" role="status">
                    {notice}
                  </p>
                )}

                <ErrorDisplay errors={errors} commandLabel={commandLabel} />

                {canChange && selectedOrder.canChange && (
                  <form className="planning-board-reschedule" onSubmit={(e) => void handleReschedule(e)}>
                    <DateWidget
                      id={`${titleId}-edit-posting`}
                      label={t('shopFloor.postingDate')}
                      value={editPostingDate}
                      today={today}
                      required
                      onChange={setEditPostingDate}
                    />
                    <DateWidget
                      id={`${titleId}-edit-start`}
                      label={t('planningBoard.startDate')}
                      value={editStartDate}
                      today={today}
                      required
                      onChange={setEditStartDate}
                    />
                    <DateWidget
                      id={`${titleId}-edit-due`}
                      label={t('planningBoard.dueDate')}
                      value={editDueDate}
                      today={today}
                      onChange={setEditDueDate}
                    />
                    <div className="button-row">
                      <button type="button" className="button" onClick={() => shiftOrderDates(-1)}>
                        {t('planningBoard.shiftEarlier')}
                      </button>
                      <button type="button" className="button" onClick={() => shiftOrderDates(1)}>
                        {t('planningBoard.shiftLater')}
                      </button>
                      <button type="submit" className="button button-primary" disabled={saving || !editStartDate}>
                        {saving ? t('planningBoard.rescheduling') : t('planningBoard.reschedule')}
                      </button>
                    </div>
                  </form>
                )}

                <div className="planning-board-links">
                  <Link className="button" to={`/records/production-order/${encodeURIComponent(selectedOrder.no)}`}>
                    {t('planningBoard.openRecord')}
                  </Link>
                  {selectedOrder.status === 'released' && (
                    <Link className="button" to={`/manufacturing/shop-floor?order=${encodeURIComponent(selectedOrder.no)}`}>
                      {t('planningBoard.openShopFloor')}
                    </Link>
                  )}
                </div>
              </>
            )}
          </aside>
        </div>
      )}
    </div>
  );
}
