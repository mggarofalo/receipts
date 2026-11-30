import type { components } from "@/generated/api";

export type HistoricalOperationState =
  components["schemas"]["HistoricalOperationState"];

/**
 * What a historical operation (a cleanup or a restructure) allows from each state.
 *
 * - `next`: the one step a person can take from here. `"none"` means the operation is finished.
 * - `active`: the server may still change it without a new decision here, so its progress is worth polling.
 *
 * The server's transitions are preview → applying | cancelled, applying → completed | cancelled,
 * completed | cancelled → undoing, undoing → undone. A `Record` over the union makes a new state a
 * compile error here rather than a branch some consumer forgets.
 */
const phases: Record<
  HistoricalOperationState,
  { next: "apply" | "undo" | "none"; active: boolean }
> = {
  preview: { next: "apply", active: true },
  applying: { next: "apply", active: true },
  completed: { next: "undo", active: false },
  cancelled: { next: "undo", active: false },
  undoing: { next: "undo", active: true },
  undone: { next: "none", active: false },
};

export function historicalOperationPhase(state: HistoricalOperationState) {
  return phases[state];
}

/** How often an active operation's progress is reread while someone is looking at it. */
export const ACTIVE_OPERATION_POLL_MS = 5_000;
