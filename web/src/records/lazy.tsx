import { lazy, Suspense } from 'react';
import { useI18n } from '../i18n';
import type { ExplainPanelProps, RecordViewProps } from './types';

// The record view and the explain panel load on first use, so the shell's first load stays small.

const RecordViewChunk = lazy(() => import('./RecordView').then((m) => ({ default: m.RecordView })));
const ExplainPanelChunk = lazy(() => import('./ExplainPanel').then((m) => ({ default: m.ExplainPanel })));

function Loading() {
  const { t } = useI18n();
  return <p className="muted">{t('app.loading')}</p>;
}

export function LazyRecordView(props: RecordViewProps) {
  return (
    <Suspense fallback={<Loading />}>
      <RecordViewChunk {...props} />
    </Suspense>
  );
}

/** Mounted only while open: the panel's code loads the first time an amount is explained. */
export function LazyExplainPanel(props: ExplainPanelProps) {
  if (props.target === null) return null;
  return (
    <Suspense fallback={null}>
      <ExplainPanelChunk {...props} />
    </Suspense>
  );
}
