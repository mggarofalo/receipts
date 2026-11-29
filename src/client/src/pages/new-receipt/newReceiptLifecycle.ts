import { useCallback, useRef, useState } from "react";

/**
 * The New Receipt page's submit/discard lifecycle (RECEIPTS-1166).
 *
 * - `editing`: the only phase that accepts Submit or Cancel.
 * - `confirmingDiscard`: the discard dialog is open (from Cancel or a blocked
 *   navigation).
 * - `submitting`: validation and the save request are in flight. Cancel,
 *   Discard, and a second Submit are refused; in-app navigation stays blocked.
 * - `saved` / `discarded`: terminal. The page is navigating away and the
 *   unsaved-work guard lets that navigation through.
 */
export type NewReceiptPhase =
  | "editing"
  | "confirmingDiscard"
  | "submitting"
  | "saved"
  | "discarded";

export type NewReceiptEvent =
  | "submitStarted"
  | "submitSucceeded"
  | "submitFailed"
  | "discardRequested"
  | "discardConfirmed"
  | "discardDismissed";

const transitions: Record<
  NewReceiptPhase,
  Partial<Record<NewReceiptEvent, NewReceiptPhase>>
> = {
  editing: {
    submitStarted: "submitting",
    discardRequested: "confirmingDiscard",
    // Cancel on an empty form leaves without asking.
    discardConfirmed: "discarded",
  },
  confirmingDiscard: {
    // A second blocked navigation (e.g. browser back) while the dialog is open.
    discardRequested: "confirmingDiscard",
    discardConfirmed: "discarded",
    discardDismissed: "editing",
  },
  submitting: {
    submitSucceeded: "saved",
    submitFailed: "editing",
  },
  saved: {},
  discarded: {},
};

/** The next phase, or `null` when `event` is not allowed in `phase`. */
export function nextNewReceiptPhase(
  phase: NewReceiptPhase,
  event: NewReceiptEvent,
): NewReceiptPhase | null {
  return transitions[phase][event] ?? null;
}

/** True once the page has decided to leave, so navigation must not be blocked. */
export function isLeaving(phase: NewReceiptPhase): boolean {
  return phase === "saved" || phase === "discarded";
}

/**
 * Holds the lifecycle phase. `send` applies an event synchronously and
 * reports whether it was accepted, so two clicks in one frame cannot both
 * start a submit. `getPhase` is for callbacks that run outside render (the
 * router's blocker predicate); render reads `phase`.
 */
export function useNewReceiptLifecycle() {
  const phaseRef = useRef<NewReceiptPhase>("editing");
  const [phase, setPhase] = useState<NewReceiptPhase>("editing");

  const send = useCallback((event: NewReceiptEvent): boolean => {
    const next = nextNewReceiptPhase(phaseRef.current, event);
    if (next === null) return false;
    phaseRef.current = next;
    setPhase(next);
    return true;
  }, []);

  const getPhase = useCallback(() => phaseRef.current, []);

  return { phase, getPhase, send };
}
