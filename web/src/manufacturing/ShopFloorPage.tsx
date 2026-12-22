import { useCallback, useEffect, useId, useMemo, useRef, useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router';
import type { TypedError } from '../contracts/types';
import { companyToday } from '../format/date';
import { parseDecimalInput } from '../format/decimal';
import { useI18n } from '../i18n';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { DateWidget, ErrorDisplay, Tag, WarningList } from '../widgets';
import {
  formatQty,
  operationRemainingHours,
  parseOrderDetail,
  parseOrderSummary,
  parseSerials,
  postedDocumentNo,
  readAllPages,
  type ProductionOrderDetail,
  type ProductionOrderSummary,
} from './model';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { oneId, outcomeOf, useBoundIds } from '../views/commandIds';

type CaptureTab = 'time' | 'consumption' | 'output';

const QUICK_HOURS = [0.5, 1, 2] as const;

const POST_TIME = 'production.post-time';
const POST_CONSUMPTION = 'production.post-consumption';
const POST_OUTPUT = 'production.post-output';
/** The bookings the capture posts, one per tab. */
const BOOKINGS = [POST_TIME, POST_CONSUMPTION, POST_OUTPUT] as const;
type Booking = (typeof BOOKINGS)[number];

/**
 * `/manufacturing/shop-floor`: Shop floor operator capture terminal (spec docs/specs/shop-floor-planning-board.md, #154).
 * Lists released production orders and submits `production.post-time`, `production.post-consumption`, and
 * `production.post-output` directly against the server contracts.
 */
export function ShopFloorPage(): React.JSX.Element {
  const { t, locale } = useI18n();
  const { client, company, permitted, commandLabel } = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const titleId = useId();
  useDocumentTitle(t('shopFloor.title'));

  const today = companyToday(company.timeZone);
  const canPostTime = permitted ? permitted('production.post-time') : true;
  const canPostConsumption = permitted ? permitted('production.post-consumption') : true;
  const canPostOutput = permitted ? permitted('production.post-output') : true;
  const canPostAnything = canPostTime || canPostConsumption || canPostOutput;

  const [orders, setOrders] = useState<ProductionOrderSummary[] | null>(null);
  const [listFailed, setListFailed] = useState(false);
  const [search, setSearch] = useState('');
  const requestedOrderRef = useRef<string | null>(searchParams.get('order'));
  const [selectedNo, setSelectedNo] = useState<string>(() => searchParams.get('order') ?? '');
  const [detail, setDetail] = useState<ProductionOrderDetail | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailFailed, setDetailFailed] = useState(false);
  const detailSeq = useRef(0);
  const activeContextRef = useRef({ companyId: company.id, selectedNo });
  activeContextRef.current = { companyId: company.id, selectedNo };

  const [tab, setTab] = useState<CaptureTab>('time');
  const [postingDate, setPostingDate] = useState(today);
  const [submitting, setSubmitting] = useState(false);
  const [errors, setErrors] = useState<readonly TypedError[]>([]);
  /** What the last booking's answer says; a hold answered after another order was picked names its order (`orderNo`). */
  const [notice, setNotice] = useState<
    { documentNo: string; warnings: readonly TypedError[]; duplicate: boolean } | { approvalId: string; orderNo?: string } | null
  >(null);
  /**
   * A refusal of a booking, or no answer to it, that came after another order was picked (review 4 of #871): told all the
   * same, on the order now shown and naming the order it was for, until another order is picked or a booking is sent.
   */
  const [elsewhere, setElsewhere] = useState<{ orderNo: string; errors: readonly TypedError[] } | null>(null);
  const bookingIds = useBoundIds(oneId);
  /**
   * The bookings held for approval (command -> its key, commandIds.ts) whose button stays off, with a hint why, until an
   * input of its tab is touched (reviews 2 and 3 of #871): pressing it again would only ask about the same approval, and
   * work booked anew is a new booking, with a new id, also when it is the same as before.
   */
  const [held, setHeld] = useState<ReadonlyMap<Booking, string>>(() => new Map());
  /**
   * How often each booking's inputs were touched: a booking held for approval after its inputs were touched on its way is
   * not held back, as what the screen shows is the next booking (review 3 of #871).
   */
  const touches = useRef(new Map<Booking, number>());
  /**
   * An input of a booking was touched (review 3 of #871): of `booking`'s tab, or one every booking shares (the posting
   * date, the order) when none is named. Typing the same value again counts too (each form's `onInput`). What waits for
   * approval stays waiting, and that booking's next one is a new one; the other tabs' holds stay.
   */
  const touch = (booking?: Booking) => {
    const touched = booking ? [booking] : BOOKINGS;
    for (const b of touched) touches.current.set(b, (touches.current.get(b) ?? 0) + 1);
    const released = [...held].filter(([b]) => touched.includes(b));
    if (released.length === 0) return;
    for (const [, key] of released) bookingIds.release(key);
    setHeld((before) => new Map([...before].filter(([b]) => !touched.includes(b))));
  };
  /** A capture input's setter that touches `booking`'s inputs (all, without one) first. */
  const touching =
    <A,>(set: (value: A) => void, booking?: Booking) =>
    (value: A) => {
      touch(booking);
      set(value);
    };
  /** The hint by a booking's button that a hold keeps off, and the attributes that point the button at it. */
  const heldHint = (booking: Booking) =>
    held.has(booking) ? (
      <p id={`${titleId}-held-${booking}`} className="muted shop-floor-held-hint">
        {t('shopFloor.heldHint')}
      </p>
    ) : null;
  const describedByHint = (booking: Booking) => (held.has(booking) ? { 'aria-describedby': `${titleId}-held-${booking}` } : {});

  // Time tab state
  const [operationNo, setOperationNo] = useState<string>('');
  const [hours, setHours] = useState<string>('1');

  // Consumption tab state
  const [componentLineNo, setComponentLineNo] = useState<string>('');
  const [consumptionQty, setConsumptionQty] = useState<string>('');
  const [consumptionLot, setConsumptionLot] = useState<string>('');
  const [consumptionSerials, setConsumptionSerials] = useState<string>('');

  // Output tab state
  const [outputLineNo, setOutputLineNo] = useState<string>('');
  const [outputQty, setOutputQty] = useState<string>('');
  const [outputLot, setOutputLot] = useState<string>('');
  const [outputSerials, setOutputSerials] = useState<string>('');

  // Reset company-scoped state when switching company.
  useEffect(() => {
    setPostingDate(companyToday(company.timeZone));
    setDetail(null);
    setDetailFailed(false);
    setErrors([]);
    setNotice(null);
    setElsewhere(null);
    detailSeq.current++;
  }, [company.id, company.timeZone]);

  const loadOrders = useCallback(
    async (signal?: AbortSignal) => {
      setListFailed(false);
      try {
        const rows = await readAllPages(client, 'production.order-list', company.id, { status: 'released' }, signal);
        if (signal?.aborted) return;
        const list = rows.map(parseOrderSummary);
        setOrders(list);
        setSelectedNo((prev) => {
          const requested = requestedOrderRef.current;
          requestedOrderRef.current = null;
          if (requested && list.some((o) => o.orderNo === requested)) return requested;
          if (prev && list.some((o) => o.orderNo === prev)) return prev;
          return list[0]?.orderNo ?? '';
        });
      } catch (err) {
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setListFailed(true);
        setOrders([]);
      }
    },
    [client, company.id],
  );

  useEffect(() => {
    const abort = new AbortController();
    void loadOrders(abort.signal);
    return () => abort.abort();
  }, [loadOrders]);

  const loadOrderDetail = useCallback(
    async (no: string) => {
      const seq = ++detailSeq.current;
      if (!no) {
        setDetail(null);
        setDetailLoading(false);
        setDetailFailed(false);
        return;
      }
      setDetail(null);
      setDetailLoading(true);
      setDetailFailed(false);
      try {
        const rec = await client.getRecord('production-order', no, company.id);
        if (seq !== detailSeq.current) return;
        if (!rec) {
          setDetail(null);
          setDetailFailed(true);
          return;
        }
        const parsed = parseOrderDetail(rec);
        setDetail(parsed);

        const internalOps = parsed.operations.filter((op) => op.subcontractPrice === null);
        const firstOp = internalOps.find((op) => operationRemainingHours(op) > 0) ?? internalOps[0];
        setOperationNo(firstOp ? String(firstOp.operationNo) : '');

        const firstComp = parsed.components.find((c) => c.openQuantity > 0) ?? parsed.components[0];
        setComponentLineNo(firstComp ? String(firstComp.lineNo) : '');
        setConsumptionQty(firstComp && firstComp.openQuantity > 0 ? formatQty(firstComp.openQuantity) : '1');
        setConsumptionLot('');
        setConsumptionSerials('');

        const firstOut = parsed.outputs.find((o) => o.plannedQuantity > o.outputQuantity) ?? parsed.outputs[0];
        setOutputLineNo(firstOut ? String(firstOut.lineNo) : '');
        const remainingOut = firstOut ? Math.max(0, firstOut.plannedQuantity - firstOut.outputQuantity) : 0;
        setOutputQty(remainingOut > 0 ? formatQty(remainingOut) : '1');
        setOutputLot('');
        setOutputSerials('');
      } catch {
        if (seq !== detailSeq.current) return;
        setDetail(null);
        setDetailFailed(true);
      } finally {
        if (seq === detailSeq.current) setDetailLoading(false);
      }
    },
    [client, company.id],
  );

  useEffect(() => {
    void loadOrderDetail(selectedNo);
  }, [selectedNo, loadOrderDetail]);

  const selectOrder = (no: string) => {
    touch();
    setSelectedNo(no);
    setErrors([]);
    setNotice(null);
    setElsewhere(null);
    if (no) setSearchParams({ order: no }, { replace: true });
    else setSearchParams({}, { replace: true });
  };

  const filteredOrders = useMemo(() => {
    if (!orders) return [];
    const q = search.trim().toLowerCase();
    if (!q) return orders;
    return orders.filter(
      (o) => o.orderNo.toLowerCase().includes(q) || o.itemNo.toLowerCase().includes(q) || (o.description ?? '').toLowerCase().includes(q),
    );
  }, [orders, search]);

  const internalOperations = useMemo(() => (detail ? detail.operations.filter((op) => op.subcontractPrice === null) : []), [detail]);

  const handleSearchKeyDown = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (e.key !== 'Enter') return;
    const q = search.trim().toLowerCase();
    if (!q || !orders) return;
    const exact = orders.find((o) => o.orderNo.toLowerCase() === q) ?? (filteredOrders.length === 1 ? filteredOrders[0] : undefined);
    if (exact) {
      e.preventDefault();
      selectOrder(exact.orderNo);
    }
  };

  /**
   * Posts a booking (`body`: the payload without its id). The same booking sent again after no answer is the same command,
   * so it gets the same id (#812, commandIds.ts), and the server answers it once: a duplicate says that nothing new was
   * booked. After a commit, or after a hold once an input is touched, the next identical booking is a new one, with a
   * new id (review 2 of #871). An answer that comes after another order of the company was picked is a hold, a refusal or
   * no answer told on the order now shown, naming the order it was for (review 4 of #871); a commit is not told there.
   */
  const submitCommand = async (command: Booking, orderNo: string, body: Record<string, unknown>) => {
    const submittedCompanyId = company.id;
    const key = JSON.stringify([submittedCompanyId, command, body]);
    const payload = { commandId: bookingIds.send(key), ...body };
    const touchedBefore = touches.current.get(command) ?? 0;
    setSubmitting(true);
    setErrors([]);
    setNotice(null);
    setElsewhere(null);
    try {
      const result = await client.execute(command, payload, submittedCompanyId);
      bookingIds.settle(key, outcomeOf(result), result.approvalId);
      if (activeContextRef.current.companyId !== submittedCompanyId) return;
      if (activeContextRef.current.selectedNo !== orderNo) {
        // The person went on to another order meanwhile (reviews 3 and 4 of #871): a hold or a refusal is told all the same,
        // naming the order it was for. A held booking stays waiting, and that order's next booking is a new one.
        if (result.status === 'pending-approval') {
          bookingIds.release(key);
          setNotice({ approvalId: result.approvalId ?? '', orderNo });
        } else if (result.status === 'refused') setElsewhere({ orderNo, errors: result.errors });
        return;
      }
      if (result.status === 'refused') {
        setErrors(result.errors);
        return;
      }
      if (result.status === 'pending-approval') {
        // Held for approval (#812): nothing is posted yet, so there is no document and nothing to reload. Its button stays
        // off until an input of its tab is touched; touched on its way already, the screen shows the next booking.
        setNotice({ approvalId: result.approvalId ?? '' });
        if ((touches.current.get(command) ?? 0) !== touchedBefore) bookingIds.release(key);
        else setHeld((before) => new Map(before).set(command, key));
        return;
      }
      const docNo = postedDocumentNo(result.numbers);
      setNotice({ documentNo: docNo || commandLabel(command), warnings: result.warnings ?? [], duplicate: result.duplicate === true });
      await Promise.all([loadOrders(), loadOrderDetail(orderNo)]);
    } catch {
      if (activeContextRef.current.companyId !== submittedCompanyId) return;
      // No answer: what became of the booking is unknown. The same booking sent again is answered once (its id is the
      // same); a changed one is another booking (review 3 of #871). Another order picked meanwhile, it names its order.
      const unknown = [{ code: 'client.request-failed', message: t('shopFloor.noAnswer') }];
      if (activeContextRef.current.selectedNo !== orderNo) setElsewhere({ orderNo, errors: unknown });
      else setErrors(unknown);
    } finally {
      if (activeContextRef.current.companyId === submittedCompanyId) setSubmitting(false);
    }
  };

  const parsePositiveDecimal = (raw: string, field: string): string | null => {
    const parsed = parseDecimalInput(raw, locale);
    if (parsed === null || parsed === '') {
      setErrors([{ code: 'client.invalid-number', field, message: t('widget.enterNumber') }]);
      return null;
    }
    return parsed;
  };

  const submitTime = async (e: FormEvent) => {
    e.preventDefault();
    if (!detail || !operationNo) return;
    const parsedHours = parsePositiveDecimal(hours, 'hours');
    if (parsedHours === null) return;
    await submitCommand(POST_TIME, detail.no, {
      orderNo: detail.no,
      postingDate,
      lines: [{ operationNo: Number(operationNo), hours: parsedHours }],
    });
  };

  const submitConsumption = async (e: FormEvent) => {
    e.preventDefault();
    if (!detail || !componentLineNo) return;
    const parsedQty = parsePositiveDecimal(consumptionQty, 'quantity');
    if (parsedQty === null) return;
    const line: Record<string, unknown> = {
      componentLineNo: Number(componentLineNo),
      quantity: parsedQty,
    };
    const lot = consumptionLot.trim();
    if (lot) line.lot = lot;
    const serials = parseSerials(consumptionSerials);
    if (serials.length > 0) line.serials = serials;
    await submitCommand(POST_CONSUMPTION, detail.no, {
      orderNo: detail.no,
      postingDate,
      lines: [line],
    });
  };

  const submitOutput = async (e: FormEvent) => {
    e.preventDefault();
    if (!detail || !outputLineNo) return;
    const parsedQty = parsePositiveDecimal(outputQty, 'quantity');
    if (parsedQty === null) return;
    const line: Record<string, unknown> = {
      outputLineNo: Number(outputLineNo),
      quantity: parsedQty,
    };
    const lot = outputLot.trim();
    if (lot) line.lot = lot;
    const serials = parseSerials(outputSerials);
    if (serials.length > 0) line.serials = serials;
    await submitCommand(POST_OUTPUT, detail.no, {
      orderNo: detail.no,
      postingDate,
      lines: [line],
    });
  };

  const onComponentChange = (nextLineNo: string) => {
    touch(POST_CONSUMPTION);
    setComponentLineNo(nextLineNo);
    const comp = detail?.components.find((c) => String(c.lineNo) === nextLineNo);
    if (comp) {
      setConsumptionQty(comp.openQuantity > 0 ? formatQty(comp.openQuantity) : '1');
    }
  };

  const onOutputChange = (nextLineNo: string) => {
    touch(POST_OUTPUT);
    setOutputLineNo(nextLineNo);
    const out = detail?.outputs.find((o) => String(o.lineNo) === nextLineNo);
    if (out) {
      const rem = Math.max(0, out.plannedQuantity - out.outputQuantity);
      setOutputQty(rem > 0 ? formatQty(rem) : '1');
    }
  };

  return (
    <div className="page shop-floor-page">
      <div className="page-header">
        <h1 id={titleId} className="page-title">
          {t('shopFloor.title')}
        </h1>
      </div>

      {!canPostAnything && <p className="notice">{t('shopFloor.readOnly')}</p>}

      <div className="shop-floor-layout">
        <aside className="shop-floor-rail" aria-label={t('shopFloor.orders')}>
          <div className="field">
            <label className="field-label" htmlFor={`${titleId}-search`}>
              {t('shopFloor.search')}
            </label>
            <input {...NO_AUTOFILL}
              id={`${titleId}-search`}
              className="input"
              type="search"
              placeholder={t('shopFloor.searchPlaceholder')}
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              onKeyDown={handleSearchKeyDown}
            />
          </div>

          {listFailed && (
            <p className="notice notice-danger" role="alert">
              {t('shopFloor.loadFailed')}
            </p>
          )}

          {orders === null && !listFailed && <p className="muted">{t('app.loading')}</p>}

          {orders !== null && orders.length === 0 && !listFailed && <p className="muted">{t('shopFloor.noOrders')}</p>}

          {orders !== null && orders.length > 0 && filteredOrders.length === 0 && <p className="muted">{t('shopFloor.noMatchingOrders')}</p>}

          {filteredOrders.length > 0 && (
            <ul className="shop-floor-order-list">
              {filteredOrders.map((order) => {
                const active = order.orderNo === selectedNo;
                return (
                  <li key={order.orderNo}>
                    <button
                      type="button"
                      className={active ? 'shop-floor-order-card is-active' : 'shop-floor-order-card'}
                      aria-pressed={active}
                      onClick={() => selectOrder(order.orderNo)}
                    >
                      <span className="shop-floor-order-top">
                        <strong>{order.orderNo}</strong>
                        <span className="numeric">{t('shopFloor.progress', { output: formatQty(order.outputQuantity), planned: formatQty(order.quantity) })}</span>
                      </span>
                      <span className="shop-floor-order-meta">
                        {order.itemNo}
                        {order.description ? ` · ${order.description}` : ''} · {order.locationCode}
                      </span>
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
        </aside>

        <section className="shop-floor-workspace">
          {!selectedNo && <p className="muted">{t('shopFloor.selectOrder')}</p>}

          {selectedNo && detailLoading && !detail && <p className="muted">{t('app.loading')}</p>}

          {selectedNo && detailFailed && (
            <p className="notice notice-danger" role="alert">
              {t('shopFloor.orderLoadFailed')}
            </p>
          )}

          {detail && (
            <>
              <div className="shop-floor-header">
                <div>
                  <h2 className="shop-floor-order-heading">
                    {detail.no} — {detail.itemNo}
                    {detail.description ? ` (${detail.description})` : ''}
                  </h2>
                  <p className="muted">
                    {detail.locationCode} · {t('shopFloor.progress', { output: formatQty(detail.outputQuantity), planned: formatQty(detail.quantity) })}
                  </p>
                </div>
                <div className="shop-floor-header-actions">
                  <Link className="button" to={`/records/production-order/${encodeURIComponent(detail.no)}`}>
                    {t('shopFloor.openRecord')}
                  </Link>
                </div>
              </div>

              {detail.warnings.length > 0 && <WarningList warnings={detail.warnings} commandLabel={commandLabel} />}

              {notice && 'approvalId' in notice && (
                <ApprovalNotice
                  approvalId={notice.approvalId || undefined}
                  {...(notice.orderNo ? { message: t('shopFloor.waitingFor', { orderNo: notice.orderNo }) } : {})}
                />
              )}
              {notice && 'documentNo' in notice && (
                <div className="notice notice-success" role="status">
                  <p>{t(notice.duplicate ? 'shopFloor.duplicate' : 'shopFloor.posted', { documentNo: notice.documentNo })}</p>
                  {notice.warnings.length > 0 && <WarningList warnings={notice.warnings} commandLabel={commandLabel} />}
                </div>
              )}

              {elsewhere && (
                <ErrorDisplay errors={elsewhere.errors} commandLabel={commandLabel} title={t('shopFloor.answerFor', { orderNo: elsewhere.orderNo })} />
              )}
              <ErrorDisplay errors={errors} commandLabel={commandLabel} />

              <div className="shop-floor-date-row" onInput={() => touch()}>
                <DateWidget
                  id={`${titleId}-posting-date`}
                  label={t('shopFloor.postingDate')}
                  value={postingDate}
                  today={today}
                  onChange={touching(setPostingDate)}
                />
              </div>

              <div className="shop-floor-tabs" role="tablist" aria-label={t('shopFloor.title')}>
                {(['time', 'consumption', 'output'] as const).map((key) => (
                  <button
                    key={key}
                    type="button"
                    role="tab"
                    id={`${titleId}-tab-${key}`}
                    aria-selected={tab === key}
                    aria-controls={`${titleId}-panel-${key}`}
                    className={tab === key ? 'shop-floor-tab is-active' : 'shop-floor-tab'}
                    onClick={() => {
                      setTab(key);
                      setErrors([]);
                    }}
                  >
                    {t(`shopFloor.tab.${key}`)}
                  </button>
                ))}
              </div>

              {tab === 'time' && (
                <div role="tabpanel" id={`${titleId}-panel-time`} aria-labelledby={`${titleId}-tab-time`} className="shop-floor-panel">
                  {internalOperations.length === 0 ? (
                    <p className="muted">{t('shopFloor.noOperations')}</p>
                  ) : (
                    <form onSubmit={(e) => void submitTime(e)} onInput={() => touch(POST_TIME)} className="shop-floor-form">
                      <div className="shop-floor-pick-grid">
                        {internalOperations.map((op) => {
                          const selected = String(op.operationNo) === operationNo;
                          return (
                            <button
                              key={op.operationNo}
                              type="button"
                              className={selected ? 'shop-floor-pick-card is-active' : 'shop-floor-pick-card'}
                              aria-pressed={selected}
                              onClick={() => touching(setOperationNo, POST_TIME)(String(op.operationNo))}
                            >
                              <strong>
                                {op.operationNo} · {op.workCenterCode}
                              </strong>
                              <span className="muted numeric">
                                {t('shopFloor.hoursProgress', { actual: formatQty(op.actualHours), expected: formatQty(op.expectedHours) })}
                              </span>
                            </button>
                          );
                        })}
                      </div>

                      <div className="shop-floor-input-row">
                        <div className="field">
                          <label className="field-label" htmlFor={`${titleId}-hours`}>
                            {t('shopFloor.hours')}
                          </label>
                          <input {...NO_AUTOFILL}
                            id={`${titleId}-hours`}
                            className="input numeric"
                            type="text"
                            inputMode="decimal"
                            value={hours}
                            onChange={(e) => touching(setHours, POST_TIME)(e.target.value)}
                          />
                        </div>
                        <div className="shop-floor-quick-buttons">
                          {QUICK_HOURS.map((step) => (
                            <button
                              key={step}
                              type="button"
                              className="button shop-floor-quick-btn"
                              onClick={() => touching(setHours, POST_TIME)(String(step))}
                            >
                              +{step} h
                            </button>
                          ))}
                        </div>
                      </div>

                      {canPostTime && (
                        <div className="shop-floor-actions">
                          <button type="submit" className="button button-primary shop-floor-submit" disabled={submitting || !operationNo || held.has(POST_TIME)} {...describedByHint(POST_TIME)}>
                            {submitting ? t('shopFloor.posting') : t('shopFloor.postTime')}
                          </button>
                          {heldHint(POST_TIME)}
                        </div>
                      )}
                    </form>
                  )}
                </div>
              )}

              {tab === 'consumption' && (
                <div role="tabpanel" id={`${titleId}-panel-consumption`} aria-labelledby={`${titleId}-tab-consumption`} className="shop-floor-panel">
                  {detail.components.length === 0 ? (
                    <p className="muted">{t('shopFloor.noComponents')}</p>
                  ) : (
                    <form onSubmit={(e) => void submitConsumption(e)} onInput={() => touch(POST_CONSUMPTION)} className="shop-floor-form">
                      <div className="shop-floor-pick-grid">
                        {detail.components.map((c) => {
                          const selected = String(c.lineNo) === componentLineNo;
                          return (
                            <button
                              key={c.lineNo}
                              type="button"
                              className={selected ? 'shop-floor-pick-card is-active' : 'shop-floor-pick-card'}
                              aria-pressed={selected}
                              onClick={() => onComponentChange(String(c.lineNo))}
                            >
                              <strong>
                                {c.lineNo} · {c.itemNo}
                              </strong>
                              <span className="muted numeric">
                                {t('shopFloor.openQty', { open: formatQty(c.openQuantity) })} · {c.locationCode}
                              </span>
                              {c.shortage > 0 && <Tag tone="warning">{t('planningBoard.shortageBadge')}</Tag>}
                            </button>
                          );
                        })}
                      </div>

                      <div className="shop-floor-input-row">
                        <div className="field">
                          <label className="field-label" htmlFor={`${titleId}-cons-qty`}>
                            {t('shopFloor.quantity')}
                          </label>
                          <input {...NO_AUTOFILL}
                            id={`${titleId}-cons-qty`}
                            className="input numeric"
                            type="text"
                            inputMode="decimal"
                            value={consumptionQty}
                            onChange={(e) => touching(setConsumptionQty, POST_CONSUMPTION)(e.target.value)}
                          />
                        </div>
                        <div className="field">
                          <label className="field-label" htmlFor={`${titleId}-cons-lot`}>
                            {t('shopFloor.lot')}
                          </label>
                          <input {...NO_AUTOFILL}
                            id={`${titleId}-cons-lot`}
                            className="input"
                            type="text"
                            value={consumptionLot}
                            onChange={(e) => touching(setConsumptionLot, POST_CONSUMPTION)(e.target.value)}
                          />
                        </div>
                        <div className="field">
                          <label className="field-label" htmlFor={`${titleId}-cons-serials`}>
                            {t('shopFloor.serials')}
                          </label>
                          <input {...NO_AUTOFILL}
                            id={`${titleId}-cons-serials`}
                            className="input"
                            type="text"
                            placeholder={t('shopFloor.serialsHint')}
                            value={consumptionSerials}
                            onChange={(e) => touching(setConsumptionSerials, POST_CONSUMPTION)(e.target.value)}
                          />
                        </div>
                      </div>

                      {canPostConsumption && (
                        <div className="shop-floor-actions">
                          <button type="submit" className="button button-primary shop-floor-submit" disabled={submitting || !componentLineNo || held.has(POST_CONSUMPTION)} {...describedByHint(POST_CONSUMPTION)}>
                            {submitting ? t('shopFloor.posting') : t('shopFloor.postConsumption')}
                          </button>
                          {heldHint(POST_CONSUMPTION)}
                        </div>
                      )}
                    </form>
                  )}
                </div>
              )}

              {tab === 'output' && (
                <div role="tabpanel" id={`${titleId}-panel-output`} aria-labelledby={`${titleId}-tab-output`} className="shop-floor-panel">
                  {detail.outputs.length === 0 ? (
                    <p className="muted">{t('shopFloor.noOutputs')}</p>
                  ) : (
                    <form onSubmit={(e) => void submitOutput(e)} onInput={() => touch(POST_OUTPUT)} className="shop-floor-form">
                      <div className="shop-floor-pick-grid">
                        {detail.outputs.map((out) => {
                          const selected = String(out.lineNo) === outputLineNo;
                          return (
                            <button
                              key={out.lineNo}
                              type="button"
                              className={selected ? 'shop-floor-pick-card is-active' : 'shop-floor-pick-card'}
                              aria-pressed={selected}
                              onClick={() => onOutputChange(String(out.lineNo))}
                            >
                              <strong>
                                {out.lineNo} · {out.itemNo}
                              </strong>
                              <span className="muted numeric">
                                {t('shopFloor.progress', { output: formatQty(out.outputQuantity), planned: formatQty(out.plannedQuantity) })}
                              </span>
                            </button>
                          );
                        })}
                      </div>

                      <div className="shop-floor-input-row">
                        <div className="field">
                          <label className="field-label" htmlFor={`${titleId}-out-qty`}>
                            {t('shopFloor.quantity')}
                          </label>
                          <input {...NO_AUTOFILL}
                            id={`${titleId}-out-qty`}
                            className="input numeric"
                            type="text"
                            inputMode="decimal"
                            value={outputQty}
                            onChange={(e) => touching(setOutputQty, POST_OUTPUT)(e.target.value)}
                          />
                        </div>
                        <div className="field">
                          <label className="field-label" htmlFor={`${titleId}-out-lot`}>
                            {t('shopFloor.lot')}
                          </label>
                          <input {...NO_AUTOFILL}
                            id={`${titleId}-out-lot`}
                            className="input"
                            type="text"
                            value={outputLot}
                            onChange={(e) => touching(setOutputLot, POST_OUTPUT)(e.target.value)}
                          />
                        </div>
                        <div className="field">
                          <label className="field-label" htmlFor={`${titleId}-out-serials`}>
                            {t('shopFloor.serials')}
                          </label>
                          <input {...NO_AUTOFILL}
                            id={`${titleId}-out-serials`}
                            className="input"
                            type="text"
                            placeholder={t('shopFloor.serialsHint')}
                            value={outputSerials}
                            onChange={(e) => touching(setOutputSerials, POST_OUTPUT)(e.target.value)}
                          />
                        </div>
                      </div>

                      {canPostOutput && (
                        <div className="shop-floor-actions">
                          <button type="submit" className="button button-primary shop-floor-submit" disabled={submitting || !outputLineNo || held.has(POST_OUTPUT)} {...describedByHint(POST_OUTPUT)}>
                            {submitting ? t('shopFloor.posting') : t('shopFloor.postOutput')}
                          </button>
                          {heldHint(POST_OUTPUT)}
                        </div>
                      )}
                    </form>
                  )}
                </div>
              )}
            </>
          )}
        </section>
      </div>
    </div>
  );
}
