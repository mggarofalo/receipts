import type { components } from "@/generated/api";

export type AiRunState =
  components["schemas"]["NormalizationAiRunResponseState"];
export type AiProposalState =
  components["schemas"]["NormalizationAiProposalResponseState"];

interface AiRunStateFacts {
  label: string;
  /** The server is still working; readers poll until it settles. */
  inProgress: boolean;
  /** The request can be cancelled (it has not produced reviewable suggestions). */
  cancellable: boolean;
  /** The request ended without a validated result and may be retried. */
  retryable: boolean;
  /** Suggestions were produced and are reviewable or already applied. */
  produced: boolean;
}

// `satisfies` makes this exhaustive: a new server state fails to compile here.
const runStates = {
  queued: {
    label: "Queued",
    inProgress: true,
    cancellable: true,
    retryable: false,
    produced: false,
  },
  running: {
    label: "Preparing suggestions",
    inProgress: true,
    cancellable: true,
    retryable: false,
    produced: false,
  },
  ready: {
    label: "Ready",
    inProgress: false,
    cancellable: false,
    retryable: false,
    produced: true,
  },
  unknown: {
    label: "Outcome uncertain",
    inProgress: false,
    cancellable: true,
    retryable: true,
    produced: false,
  },
  failed: {
    label: "Failed",
    inProgress: false,
    cancellable: true,
    retryable: true,
    produced: false,
  },
  cancelled: {
    label: "Cancelled",
    inProgress: false,
    cancellable: false,
    retryable: false,
    produced: false,
  },
  applied: {
    label: "Applied",
    inProgress: false,
    cancellable: false,
    retryable: false,
    produced: true,
  },
  expired: {
    label: "Expired",
    inProgress: false,
    cancellable: false,
    retryable: false,
    produced: false,
  },
} satisfies Record<AiRunState, AiRunStateFacts>;

export function aiRunStateLabel(state: AiRunState): string {
  return runStates[state].label;
}

export function isAiRunInProgress(state: AiRunState | undefined): boolean {
  return state !== undefined && runStates[state].inProgress;
}

export function isAiRunCancellable(state: AiRunState): boolean {
  return runStates[state].cancellable;
}

export function isAiRunRetryable(state: AiRunState): boolean {
  return runStates[state].retryable;
}

export function hasAiRunProducedSuggestions(state: AiRunState): boolean {
  return runStates[state].produced;
}

const settledProposalStates = {
  pending: false,
  applied: true,
  overridden: true,
  abstained: false,
  no_change: true,
  discarded: false,
} satisfies Record<AiProposalState, boolean>;

/** The proposal reached an outcome on the catalog (applied, overridden or no change). */
export function isAiProposalSettled(state: AiProposalState): boolean {
  return settledProposalStates[state];
}
