import { useCallback, useRef, useState } from "react";
import {
  initialSuggestionCardState,
  suggestionCardReducer,
  type SuggestionCardAction,
  type SuggestionCardState,
} from "@/lib/suggestion-card-state";

/**
 * Holds one suggestion card's state and applies actions through
 * `suggestionCardReducer`.
 *
 * `send` reports whether the reducer accepted the action (the reducer returns
 * the same object to reject one). It reduces against the latest accepted
 * state, not the last rendered one, so two events that land before a
 * re-render cannot both start the same flow. Callers start a network call only
 * when `send` returns true.
 */
export function useSuggestionCardMachine() {
  const [state, setState] = useState<SuggestionCardState>(
    initialSuggestionCardState,
  );
  const latest = useRef(state);
  const send = useCallback((action: SuggestionCardAction) => {
    const next = suggestionCardReducer(latest.current, action);
    if (next === latest.current) return false;
    latest.current = next;
    setState(next);
    return true;
  }, []);
  return [state, send] as const;
}
