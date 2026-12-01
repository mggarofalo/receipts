import {
  aiRunStateLabel,
  hasAiRunProducedSuggestions,
  isAiProposalSettled,
  isAiRunCancellable,
  isAiRunInProgress,
  isAiRunRetryable,
  type AiProposalState,
  type AiRunState,
} from "./normalization-ai-run-state";

// Expectations pin the literal lists the consumers used before the state table
// existed. Typing each table as a Record makes a new server state a compile error.
const cases = <S extends string, V>(table: Record<S, V>) =>
  Object.entries(table) as [S, V][];

describe("aiRunStateLabel", () => {
  const labels: Record<AiRunState, string> = {
    queued: "Queued",
    running: "Preparing suggestions",
    ready: "Ready",
    unknown: "Outcome uncertain",
    failed: "Failed",
    applied: "Applied",
    cancelled: "Cancelled",
    expired: "Expired",
  };

  it.each(cases(labels))("%s → %s", (state, expected) => {
    expect(aiRunStateLabel(state)).toBe(expected);
  });
});

describe("isAiRunInProgress", () => {
  const expected: Record<AiRunState, boolean> = {
    queued: true,
    running: true,
    ready: false,
    unknown: false,
    failed: false,
    cancelled: false,
    applied: false,
    expired: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(isAiRunInProgress(state)).toBe(value);
  });

  it("treats a run that has not loaded as not in progress", () => {
    expect(isAiRunInProgress(undefined)).toBe(false);
  });
});

describe("isAiRunCancellable", () => {
  const expected: Record<AiRunState, boolean> = {
    queued: true,
    running: true,
    ready: false,
    unknown: true,
    failed: true,
    cancelled: false,
    applied: false,
    expired: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(isAiRunCancellable(state)).toBe(value);
  });
});

describe("isAiRunRetryable", () => {
  const expected: Record<AiRunState, boolean> = {
    queued: false,
    running: false,
    ready: false,
    unknown: true,
    failed: true,
    cancelled: false,
    applied: false,
    expired: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(isAiRunRetryable(state)).toBe(value);
  });
});

describe("hasAiRunProducedSuggestions", () => {
  const expected: Record<AiRunState, boolean> = {
    queued: false,
    running: false,
    ready: true,
    unknown: false,
    failed: false,
    cancelled: false,
    applied: true,
    expired: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(hasAiRunProducedSuggestions(state)).toBe(value);
  });
});

describe("isAiProposalSettled", () => {
  const expected: Record<AiProposalState, boolean> = {
    pending: false,
    applied: true,
    overridden: true,
    abstained: false,
    no_change: true,
    discarded: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(isAiProposalSettled(state)).toBe(value);
  });
});
