import type { components } from "@/generated/api";

export type CatalogOperationState =
  components["schemas"]["NormalizationCatalogOperationResponseState"];

interface CatalogOperationStateFacts {
  /** The server is applying or undoing; readers poll until it settles. */
  inProgress: boolean;
  /** Work stopped part-way and can be resumed. */
  paused: boolean;
  /** The operation can still be stopped (it has not reached a final state). */
  stoppable: boolean;
  /** Undo has started or finished; undo cannot be offered again. */
  undoStarted: boolean;
}

// `satisfies` makes this exhaustive: a new server state fails to compile here.
const operationStates = {
  preview: {
    inProgress: false,
    paused: false,
    stoppable: true,
    undoStarted: false,
  },
  applying: {
    inProgress: true,
    paused: false,
    stoppable: true,
    undoStarted: false,
  },
  paused: {
    inProgress: false,
    paused: true,
    stoppable: true,
    undoStarted: false,
  },
  undoing: {
    inProgress: true,
    paused: false,
    stoppable: true,
    undoStarted: true,
  },
  undo_paused: {
    inProgress: false,
    paused: true,
    stoppable: true,
    undoStarted: true,
  },
  completed: {
    inProgress: false,
    paused: false,
    stoppable: false,
    undoStarted: false,
  },
  cancelled: {
    inProgress: false,
    paused: false,
    stoppable: false,
    undoStarted: false,
  },
  undone: {
    inProgress: false,
    paused: false,
    stoppable: false,
    undoStarted: true,
  },
  restored: {
    inProgress: false,
    paused: false,
    stoppable: false,
    undoStarted: true,
  },
} satisfies Record<CatalogOperationState, CatalogOperationStateFacts>;

export function isCatalogOperationInProgress(
  state: CatalogOperationState | undefined,
): boolean {
  return state !== undefined && operationStates[state].inProgress;
}

export function isCatalogOperationPaused(
  state: CatalogOperationState,
): boolean {
  return operationStates[state].paused;
}

export function isCatalogOperationStoppable(
  state: CatalogOperationState,
): boolean {
  return operationStates[state].stoppable;
}

export function hasCatalogOperationUndoStarted(
  state: CatalogOperationState,
): boolean {
  return operationStates[state].undoStarted;
}
