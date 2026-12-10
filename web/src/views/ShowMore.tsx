import { useI18n } from '../i18n';

/**
 * "Show more" under a list whose server said more rows follow; disabled while the next page loads. `label` names it
 * otherwise, e.g. "Search further" under a search whose scan stopped early (spec list-usability LU69).
 */
export function ShowMore({ onClick, loading, label }: { onClick: () => void; loading: boolean; label?: string }) {
  const { t } = useI18n();
  return (
    <div className="button-row list-more">
      <button type="button" className="button" onClick={onClick} disabled={loading} aria-busy={loading || undefined}>
        {label ?? t('grid.showMore')}
      </button>
    </div>
  );
}
