import type { TagProps } from './types';

/** A small, quiet label. Colour only when it carries meaning. */
export function Tag({ tone = 'neutral', children }: TagProps) {
  return (
    <span className={`tag tag-${tone}`} data-tone={tone}>
      {children}
    </span>
  );
}
