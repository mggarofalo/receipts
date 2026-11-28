import { useCallback, useMemo, useState } from "react";

function readChoice<T extends string>(
  key: string,
  allowed: readonly T[],
  defaultValue: T,
): T {
  try {
    const saved = localStorage.getItem(key);
    return allowed.find((choice) => choice === saved) ?? defaultValue;
  } catch {
    // Storage disabled (privacy mode, blocked site data) — use the default.
    return defaultValue;
  }
}

/**
 * `useState` for one of a fixed set of string choices, remembered in
 * localStorage under `key`. A missing, unreadable or unrecognised stored value
 * falls back to `defaultValue`; a failed write keeps the choice for this visit.
 */
export function usePersistedChoice<T extends string>(
  key: string,
  allowed: readonly T[],
  defaultValue: T,
): readonly [T, (next: T) => void] {
  const [choice, setChoiceState] = useState<T>(() =>
    readChoice(key, allowed, defaultValue),
  );

  const setChoice = useCallback(
    (next: T) => {
      setChoiceState(next);
      try {
        localStorage.setItem(key, next);
      } catch {
        // Storage full or disabled — the choice still applies until reload.
      }
    },
    [key],
  );

  return useMemo(() => [choice, setChoice] as const, [choice, setChoice]);
}
