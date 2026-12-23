import { useRef, useState } from 'react';
import { ambiguousDecimal, formatDecimal, parseDecimalInput, trimDecimal } from '../format/decimal';
import { useI18n, type MessageKey } from '../i18n';
import { FieldShell } from './FieldShell';
import { NO_AUTOFILL } from './noAutofill';
import type { MoneyWidgetProps, NumberWidgetProps } from './types';

/** Strips a zero fraction ("5.00" → "5"); null when the fraction is not zero. */
function asInteger(value: string): string | null {
  const [whole = '', fraction] = value.split('.');
  if (fraction === undefined) return value;
  if (!/^0+$/.test(fraction)) return null;
  return whole === '-0' ? '0' : whole;
}

interface NumberInputProps extends NumberWidgetProps {
  currency?: string;
  defaultScale?: number;
}

function NumberInput({
  id,
  label,
  value,
  onChange,
  required,
  readOnly,
  errors,
  onSuggestion,
  commandLabel,
  onCommit,
  onInputValidity,
  help,
  labelHidden,
  scale,
  integer,
  currency,
  defaultScale,
}: NumberInputProps) {
  const { locale, t } = useI18n();
  const effectiveScale = scale ?? defaultScale;
  // Raw text while the person edits, or after input that did not parse; null shows the formatted value.
  const [editing, setEditing] = useState<string | null>(null);
  const [problem, setProblem] = useState<{ key: MessageKey; vars?: Record<string, string> } | null>(null);
  const dirty = useRef(false);

  const decimals = value.includes('.') ? value.length - value.indexOf('.') - 1 : 0;
  // Pad to the scale but never round: the screen shows exactly the value that will be sent.
  // Without a scale the value shows its own decimals without trailing zeros (a quantity of 3, not 3.000).
  const formatted = value === '' ? '' : effectiveScale === undefined ? formatDecimal(trimDecimal(value), locale) : formatDecimal(value, locale, Math.max(effectiveScale, decimals));
  const currencyId = `${id}-currency`;
  const unit = currency && (
    <span id={currencyId} className="input-suffix">
      {currency}
    </span>
  );
  // On the card of a line (#950) two amounts share a row, so the currency goes to the label, and the amount is not cut.
  const onCard = typeof labelHidden === 'string';

  const finish = (text: string) => {
    // Text equal to what the field displays is the value it holds (H7): "1,500" for 1500 in English is
    // never refused or re-read, even when typed again by hand (review minor 6).
    if (value !== '' && text.trim() === formatted) {
      setProblem(null);
      onInputValidity?.(true);
      setEditing(null);
      onCommit?.();
      return;
    }
    // "1,500" in English (or "1.500" in Estonian) could be 1.5 or 1500: ask, never guess (slice-1-hardening H4).
    const ambiguous = ambiguousDecimal(text, locale);
    if (ambiguous) {
      setProblem({ key: 'widget.ambiguousNumber', vars: { small: formatDecimal(ambiguous.small, locale), large: ambiguous.large } });
      onInputValidity?.(false);
      return;
    }
    const parsed = parseDecimalInput(text, locale);
    if (parsed === null) {
      setProblem({ key: 'widget.enterNumber' });
      onInputValidity?.(false);
      return;
    }
    let canonical = parsed;
    if (integer && parsed !== '') {
      const whole = asInteger(parsed);
      if (whole === null) {
        setProblem({ key: 'widget.enterWholeNumber' });
        onInputValidity?.(false);
        return;
      }
      canonical = whole;
    }
    setProblem(null);
    onInputValidity?.(true);
    setEditing(null);
    if (canonical !== value) onChange(canonical);
    onCommit?.();
  };

  return (
    <FieldShell
      id={id}
      label={label}
      labelHidden={labelHidden}
      unit={onCard && unit}
      required={required}
      help={help}
      errors={errors}
      localError={problem ? t(problem.key, problem.vars) : undefined}
      onSuggestion={onSuggestion}
      commandLabel={commandLabel}
    >
      {(aria) => (
        <div className="input-group">
          <input
            {...aria}
            aria-describedby={[aria['aria-describedby'], currency ? currencyId : null].filter(Boolean).join(' ') || undefined}
            className="input input-number"
            type="text"
            inputMode={integer ? 'numeric' : 'decimal'}
            {...NO_AUTOFILL}
            readOnly={readOnly}
            value={editing ?? formatted}
            onFocus={() => {
              if (editing === null) setEditing(formatted);
            }}
            onChange={(e) => {
              dirty.current = true;
              setEditing(e.target.value);
            }}
            onBlur={(e) => {
              if (dirty.current) {
                dirty.current = false;
                finish(e.target.value);
              } else if (problem === null) {
                setEditing(null);
              }
            }}
          />
          {!onCard && unit}
        </div>
      )}
    </FieldShell>
  );
}

/** A number field: exact decimals, formatted for the locale when not focused. */
export function NumberWidget(props: NumberWidgetProps) {
  return <NumberInput {...props} />;
}

/** A money field: like NumberWidget with two decimals by default and the currency shown once. */
export function MoneyWidget({ currency, ...props }: MoneyWidgetProps) {
  return <NumberInput {...props} currency={currency} defaultScale={2} />;
}
