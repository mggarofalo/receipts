import { format as formatDateFns, parse, isValid } from "date-fns";

/** The Intl knobs callers may vary; locale and style stay fixed. */
export type CurrencyFormatOptions = Pick<
  Intl.NumberFormatOptions,
  "currencyDisplay" | "minimumFractionDigits" | "maximumFractionDigits"
>;

/**
 * The one money formatter: always "en-US", so every page groups and signs
 * amounts the same way regardless of the browser locale.
 */
export function formatCurrency(
  amount: number,
  currency = "USD",
  options?: CurrencyFormatOptions,
): string {
  return new Intl.NumberFormat("en-US", {
    style: "currency",
    currency,
    ...options,
  }).format(amount);
}

/** Whole-dollar USD, e.g. "$1,235", for chart axes and summaries. */
export function formatCurrencyWhole(amount: number): string {
  return formatCurrency(amount, "USD", {
    minimumFractionDigits: 0,
    maximumFractionDigits: 0,
  });
}

/** Format a unit price without hiding supported sub-cent precision. */
export function formatUnitPrice(amount: number): string {
  return formatCurrency(amount, "USD", {
    minimumFractionDigits: 2,
    maximumFractionDigits: 4,
  });
}

/**
 * Format a YNAB amount. YNAB stores signed milliunits (negative for
 * outflows), so -11000 renders as "-$11.00".
 */
export function formatMilliunits(milliunits: number, currency = "USD"): string {
  return formatCurrency(milliunits / 1000, currency);
}

const DATE_ONLY_PATTERN = /^\d{4}-\d{2}-\d{2}$/;

/**
 * Parses a date value into a Date anchored in the LOCAL timezone.
 *
 * A bare `yyyy-MM-dd` string (how the API serializes `DateOnly`) fed to
 * `new Date(...)` is parsed as UTC midnight, which formats to the *previous*
 * day in every negative-UTC-offset timezone (all of the US). Parsing it with
 * date-fns `parse(value, "yyyy-MM-dd", ...)` instead anchors it to local
 * midnight so the calendar date is preserved everywhere (RECEIPTS-788).
 *
 * Full ISO datetimes (with a time component) still go through `new Date(...)`.
 * Returns null when the value is empty or cannot be parsed.
 */
export function parseDateValue(value: string | null | undefined): Date | null {
  if (!value) return null;
  if (DATE_ONLY_PATTERN.test(value)) {
    const parsed = parse(value, "yyyy-MM-dd", new Date());
    return isValid(parsed) ? parsed : null;
  }
  const fallback = new Date(value);
  return isValid(fallback) ? fallback : null;
}

/**
 * Formats a receipt/transaction date for display, timezone-safe for the
 * date-only strings the API returns. Falls back to the raw value when the
 * input can't be parsed and to an em dash when it's empty. Use this (or
 * `formatShortDate`) for ALL receipt-date display so the list, dashboard, and
 * widgets always agree on the calendar day (RECEIPTS-788).
 */
export function formatDate(
  value: string | null | undefined,
  pattern = "MMM d, yyyy",
): string {
  if (!value) return "—";
  const parsed = parseDateValue(value);
  return parsed ? formatDateFns(parsed, pattern) : value;
}

/** Short "MMM d" variant of {@link formatDate}, e.g. "Jan 15". */
export function formatShortDate(value: string | null | undefined): string {
  return formatDate(value, "MMM d");
}

/**
 * True when `value` is a calendar date strictly after today (local time).
 *
 * Used to catch the server's "Date cannot be in the future" rejection on the
 * client so users get inline feedback before submitting (RECEIPTS-782).
 * Compares date-parts only, so "today" is never considered in the future.
 */
export function isFutureDate(value: string | null | undefined): boolean {
  const parsed = parseDateValue(value);
  if (!parsed) return false;
  const now = new Date();
  const todayStart = new Date(
    now.getFullYear(),
    now.getMonth(),
    now.getDate(),
  ).getTime();
  const valueStart = new Date(
    parsed.getFullYear(),
    parsed.getMonth(),
    parsed.getDate(),
  ).getTime();
  return valueStart > todayStart;
}

/**
 * Browser-locale date of a full timestamp (e.g. "1/15/2024"). Unlike
 * {@link formatDate}, which is for the API's date-only strings, this reads an
 * instant. Empty values render as `placeholder`.
 */
export function formatTimestampDate(
  value: string | null | undefined,
  placeholder = "—",
): string {
  return value ? new Date(value).toLocaleDateString() : placeholder;
}

/** Browser-locale date and time of a full timestamp. */
export function formatDateTime(
  value: string | null | undefined,
  placeholder = "—",
): string {
  return value ? new Date(value).toLocaleString() : placeholder;
}

/**
 * Compact age of a timestamp: "just now", "5m ago", "3h ago", "2d ago".
 * With `absoluteAfterDays`, ages of that many days or more show
 * {@link formatDateTime} instead.
 */
export function formatRelativeTime(
  value: string,
  { absoluteAfterDays }: { absoluteAfterDays?: number } = {},
): string {
  const diffMs = Date.now() - new Date(value).getTime();
  const diffMin = Math.floor(diffMs / 60000);
  if (diffMin < 1) return "just now";
  if (diffMin < 60) return `${diffMin}m ago`;
  const diffHrs = Math.floor(diffMs / 3600000);
  if (diffHrs < 24) return `${diffHrs}h ago`;
  const diffDays = Math.floor(diffMs / 86400000);
  if (absoluteAfterDays === undefined || diffDays < absoluteAfterDays) {
    return `${diffDays}d ago`;
  }
  return formatDateTime(value);
}

export function formatDecimal(value: number, decimals = 2): string {
  return value.toFixed(decimals);
}

/**
 * Parse and evaluate a simple arithmetic expression containing +, -, *, /
 * with standard operator precedence and optional parentheses.
 *
 * Uses a recursive-descent parser — no eval() or Function() for safety.
 * Returns NaN for invalid or empty expressions, and Infinity/-Infinity for
 * division by zero (callers should treat those as invalid).
 */
export function evaluateMathExpression(input: string): number {
  const expr = input.replace(/\s/g, "");
  if (expr === "") return NaN;

  let pos = 0;

  function peek(): string {
    return expr[pos] ?? "";
  }

  function consume(): string {
    return expr[pos++];
  }

  // number = ["-"] digit+ ["." digit+]
  function parseNumber(): number {
    const start = pos;
    if (peek() === "-") consume();
    if (!/[0-9.]/.test(peek())) return NaN;
    while (/[0-9]/.test(peek())) consume();
    if (peek() === ".") {
      consume();
      while (/[0-9]/.test(peek())) consume();
    }
    return parseFloat(expr.slice(start, pos));
  }

  // atom = number | "(" expression ")"
  function parseAtom(): number {
    if (peek() === "(") {
      consume(); // "("
      const val = parseExpression();
      if (peek() === ")") consume();
      else return NaN; // unmatched paren
      return val;
    }
    return parseNumber();
  }

  // unary = ["-"] atom  (handles negation before parenthesised sub-expressions)
  function parseUnary(): number {
    if (peek() === "-") {
      consume();
      return -parseAtom();
    }
    return parseAtom();
  }

  // term = unary (("*" | "/") unary)*
  function parseTerm(): number {
    let left = parseUnary();
    while (peek() === "*" || peek() === "/") {
      const op = consume();
      const right = parseUnary();
      left = op === "*" ? left * right : left / right;
    }
    return left;
  }

  // expression = term (("+" | "-") term)*
  function parseExpression(): number {
    let left = parseTerm();
    while (peek() === "+" || peek() === "-") {
      const op = consume();
      const right = parseTerm();
      left = op === "+" ? left + right : left - right;
    }
    return left;
  }

  const result = parseExpression();

  // If there are leftover characters the expression was malformed
  if (pos < expr.length) return NaN;

  return result;
}

/**
 * Convert a camelCase or PascalCase string to Title Case with spaces.
 * e.g. "loyaltyRedemption" → "Loyalty Redemption", "taxAmount" → "Tax Amount"
 */
export function camelToTitle(str: string): string {
  return str
    .replace(/([a-z])([A-Z])/g, "$1 $2")
    .replace(/^./, (c) => c.toUpperCase());
}

/**
 * Capitalize the first letter of a string.
 */
export function capitalize(str: string): string {
  return str.charAt(0).toUpperCase() + str.slice(1);
}

/**
 * A picked calendar day as a server date bound: that date at midnight, written with the
 * browser's UTC offset at the END of the day (e.g. "2026-12-05T00:00:00-05:00"). The audit
 * API ends a `dateTo` range at the next midnight in the value's own offset, so this bound
 * covers the whole local day, including one with a daylight-saving change.
 */
export function toLocalDateBound(day: Date): string {
  const nextMidnight = new Date(
    day.getFullYear(),
    day.getMonth(),
    day.getDate() + 1,
  );
  // The offset in force at the day's last instant. Reading it at the next midnight would be wrong
  // where clocks spring forward at midnight: that midnight is skipped and already has the new offset.
  const offsetMinutes = -new Date(
    nextMidnight.getTime() - 1,
  ).getTimezoneOffset();
  const sign = offsetMinutes >= 0 ? "+" : "-";
  const abs = Math.abs(offsetMinutes);
  const pad = (n: number) => String(n).padStart(2, "0");
  return (
    `${day.getFullYear()}-${pad(day.getMonth() + 1)}-${pad(day.getDate())}T00:00:00` +
    `${sign}${pad(Math.floor(abs / 60))}:${pad(abs % 60)}`
  );
}
