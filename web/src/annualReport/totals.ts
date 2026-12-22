import type { AnnualReportCheck, AnnualReportStatement } from '../api/annualReports';
import { addDecimals, compareDecimals, multiplyDecimals, roundDecimal } from '../format/decimal';

/*
 * The comparatives' totals while the person types (spec docs/specs/annual-report.md AR64, #89): computed in the browser
 * from the definition's own formulas (`+ - *`, `sum(A..B)`, `sum(A, B)`, parentheses), exactly, on decimal text. This is
 * a preview of what the person types; the server computes the same totals when the comparatives are saved, and the two
 * evaluators share their test cases (tests/NewDay.Modules.Reporting.Tests/AnnualReports/Golden/formula-cases.json).
 */

/** A check over the computed amounts. */
export interface CheckResult extends AnnualReportCheck {
  leftAmount: string;
  rightAmount: string;
  /** `leftAmount` − `rightAmount`. */
  difference: string;
  holds: boolean;
}

export interface ComputedTotals {
  /** Every line's amount but the headings', by code, as canonical decimal text with two decimals; a line not entered is 0.00. */
  amounts: Readonly<Record<string, string>>;
  checks: CheckResult[];
}

const ZERO = '0';

/** A value of a formula, exact decimal text. */
type Value = string;

const negate = (value: Value): Value => multiplyDecimals(value, '-1');
const add = (a: Value, b: Value): Value => addDecimals(a, b);

/** Numbers, codes, `..`, operators, parentheses and commas; null when the text has anything else. */
function tokenize(formula: string): string[] | null {
  const tokens = formula.match(/\d+(?:\.\d+)?|[A-Za-z_][A-Za-z0-9_]*|\.\.|[-+*(),]/g) ?? [];
  // What the pattern skipped may only be white space.
  return tokens.join('') === formula.replace(/\s+/g, '') ? tokens : null;
}

/** The server refuses a definition whose formula nests deeper (reporting spec R14); no formula recurses further here. */
const MAX_NESTING = 32;

/**
 * Evaluates `formula`; null when it does not parse. `order` is the statement's lines, for a range's lines; `valueOf`
 * gives a line's amount. The grammar is the server's (src/NewDay.Modules.Reporting/Formulas.cs) as far as the annual
 * report uses it: `+ -` from left to right after `*`, unary minus, parentheses and `sum`.
 */
function evaluate(formula: string, order: readonly string[], valueOf: (code: string) => Value): Value | null {
  const read = tokenize(formula);
  if (read === null) return null;
  const tokens: readonly string[] = read;
  let at = 0;
  let depth = 0;
  const take = (token: string) => (tokens[at] === token ? ((at += 1), true) : false);
  const isCode = (token: string | undefined): token is string => token !== undefined && /^[A-Za-z_]/.test(token);
  const nested = (parse: () => Value | null): Value | null => {
    depth += 1;
    const value = depth > MAX_NESTING ? null : parse();
    depth -= 1;
    return value;
  };

  function expression(): Value | null {
    let left = term();
    while (left !== null && (tokens[at] === '+' || tokens[at] === '-')) {
      const minus = tokens[at++] === '-';
      const right = term();
      left = right === null ? null : add(left, minus ? negate(right) : right);
    }
    return left;
  }

  function term(): Value | null {
    let left = unary();
    while (left !== null && take('*')) {
      const right = unary();
      left = right === null ? null : multiplyDecimals(left, right);
    }
    return left;
  }

  function unary(): Value | null {
    if (!take('-')) return primary();
    const operand = nested(unary);
    return operand === null ? null : negate(operand);
  }

  function primary(): Value | null {
    if (take('(')) {
      return nested(() => {
        const inner = expression();
        return inner !== null && take(')') ? inner : null;
      });
    }
    const token = tokens[at];
    if (token === undefined || /^[-+*(),]|^\.\./.test(token)) return null;
    at += 1;
    if (!isCode(token)) return token;
    if (!take('(')) return valueOf(token);
    return token.toLowerCase() === 'sum' ? nested(sum) : null;
  }

  function sum(): Value | null {
    const [from, dots, to] = tokens.slice(at, at + 3);
    if (dots === '..' && isCode(from) && isCode(to)) {
      at += 3;
      const a = order.indexOf(from);
      const b = order.indexOf(to);
      if (a < 0 || b < 0 || !take(')')) return null;
      return order.slice(Math.min(a, b), Math.max(a, b) + 1).map(valueOf).reduce(add, ZERO);
    }
    let total: Value = ZERO;
    do {
      const item = expression();
      if (item === null) return null;
      total = add(total, item);
    } while (take(','));
    return take(')') ? total : null;
  }

  const value = expression();
  return at === tokens.length ? value : null;
}

/** The totals and checks of `entered` (canonical decimal text by line code; a line left out is zero). */
export function computeTotals(statements: readonly AnnualReportStatement[], checks: readonly AnnualReportCheck[], entered: Readonly<Record<string, string>>): ComputedTotals {
  const amounts: Record<string, string> = {};
  for (const statement of statements) {
    const order = statement.lines.map((l) => l.code);
    const formulas = new Map(statement.lines.filter((l) => l.kind === 'total').map((l) => [l.code, l.formula]));
    const totals = new Map<string, Value>();
    const computing = new Set<string>();
    const valueOf = (code: string): Value => {
      const formula = formulas.get(code);
      if (formula === undefined) return entered[code] ?? ZERO;
      const done = totals.get(code);
      if (done !== undefined) return done;
      // As on the server: a formula that does not parse, or that names itself through other totals, counts as zero.
      if (formula === null || computing.has(code)) return ZERO;
      computing.add(code);
      const value = evaluate(formula, order, valueOf) ?? ZERO;
      computing.delete(code);
      totals.set(code, value);
      return value;
    };
    for (const line of statement.lines) {
      if (line.kind !== 'heading') amounts[line.code] = roundDecimal(valueOf(line.code), 2);
    }
  }

  return {
    amounts,
    checks: checks.map((check) => {
      const leftAmount = amounts[check.left] ?? '0.00';
      const rightAmount = amounts[check.right] ?? '0.00';
      return { ...check, leftAmount, rightAmount, difference: add(leftAmount, negate(rightAmount)), holds: compareDecimals(leftAmount, rightAmount) === 0 };
    }),
  };
}
