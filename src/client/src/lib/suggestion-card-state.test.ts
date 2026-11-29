import type { SuggestionDecision } from "@/hooks/useCategoryAssistance";
import {
  canRefresh,
  canStartDecision,
  decisionInputsLocked,
  initialSuggestionCardState,
  retryableDecision,
  retryableReview,
  suggestionCardReducer,
  type SuggestionCardAction,
  type SuggestionCardState,
} from "./suggestion-card-state";

const accept: SuggestionDecision = {
  kind: "accept",
  body: {
    operationId: "op-accept",
    expectedTaxonomyRevision: "rev",
    itemIds: ["item-a"],
    categoryId: "cat",
  },
};
const dismiss: SuggestionDecision = {
  kind: "dismiss",
  body: { operationId: "op-dismiss" },
};
const reviewRequest = {
  operationId: "op-review",
  expectedRevision: "pref-rev",
  state: "later" as const,
  excludedItemIds: [],
};

function run(...actions: SuggestionCardAction[]): SuggestionCardState {
  return actions.reduce(suggestionCardReducer, {
    ...initialSuggestionCardState,
    selected: ["item-a"],
  });
}

describe("decision flow", () => {
  it("records an applied accept and stops further decisions", () => {
    const state = run(
      { type: "decisionStarted", request: accept },
      {
        type: "decisionSucceeded",
        kind: "accept",
        categoryId: "cat",
        affectedItemCount: 1,
      },
    );
    expect(state.decision).toEqual({
      phase: "applied",
      categoryId: "cat",
      notice: { kind: "success", text: "1 item(s) classified." },
    });
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it("records a dismissal with a success notice and stops further decisions", () => {
    const state = run(
      { type: "decisionStarted", request: dismiss },
      { type: "decisionSucceeded", kind: "dismiss", affectedItemCount: 0 },
    );
    expect(state.decision).toEqual({
      phase: "dismissed",
      notice: { kind: "success", text: "Suggestion dismissed." },
    });
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it("ignores a second decision while one is submitting", () => {
    const state = run(
      { type: "decisionStarted", request: accept },
      { type: "decisionStarted", request: dismiss },
    );
    expect(state.decision).toEqual({ phase: "submitting", request: accept });
  });

  it("keeps an unconfirmed accept retryable and refuses a dismissal in its place", () => {
    const failed = run(
      { type: "decisionStarted", request: accept },
      { type: "decisionFailed", conflict: false, text: "Temporary failure" },
    );
    expect(retryableDecision(failed)).toBe(accept);
    expect(failed.decision).toMatchObject({
      phase: "unconfirmed",
      notice: { kind: "error", text: "Temporary failure" },
    });
    expect(canStartDecision(failed, "dismiss")).toBe(false);
    expect(
      suggestionCardReducer(failed, {
        type: "decisionStarted",
        request: dismiss,
      }),
    ).toBe(failed);
    expect(canStartDecision(failed, "accept")).toBe(true);
  });

  it("marks a conflict stale and drops the request", () => {
    const state = run(
      { type: "decisionStarted", request: accept },
      { type: "decisionFailed", conflict: true, text: "Changed" },
    );
    expect(state.decision).toEqual({
      phase: "stale",
      notice: { kind: "error", text: "Changed" },
    });
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it("locks the selection and category while a decision is pending", () => {
    const state = run(
      { type: "decisionStarted", request: accept },
      { type: "selectionChanged", selected: [] },
      { type: "choiceChanged", choice: undefined },
    );
    expect(decisionInputsLocked(state)).toBe(true);
    expect(state.selected).toEqual(["item-a"]);
  });
});

describe("review flow", () => {
  it("keeps an uncertain save retryable with the same operation only", () => {
    const failed = run(
      { type: "reviewStarted", request: reviewRequest },
      { type: "reviewFailed", conflict: false, text: "Temporary failure" },
    );
    expect(retryableReview(failed)).toBe(reviewRequest);
    expect(
      suggestionCardReducer(failed, {
        type: "reviewStarted",
        request: { ...reviewRequest, operationId: "other" },
      }),
    ).toBe(failed);
    expect(
      suggestionCardReducer(failed, {
        type: "reviewStarted",
        request: reviewRequest,
      }).review,
    ).toEqual({ phase: "saving", request: reviewRequest });
  });

  it("clears both selections after a save", () => {
    const state = run(
      { type: "excludedSelectionChanged", excludedSelected: ["item-x"] },
      { type: "reviewStarted", request: reviewRequest },
      { type: "reviewSucceeded" },
    );
    expect(state.selected).toEqual([]);
    expect(state.excludedSelected).toEqual([]);
    expect(state.review).toEqual({
      phase: "idle",
      notice: { kind: "success", text: "Review preference saved." },
    });
  });

  it("does not clear a selection a pending decision was built from", () => {
    const state = run(
      { type: "decisionStarted", request: accept },
      { type: "reviewStarted", request: reviewRequest },
      { type: "reviewSucceeded" },
    );
    expect(state.selected).toEqual(["item-a"]);
  });
});

describe("refresh flow", () => {
  it("cannot start while a decision is submitting", () => {
    const deciding = run({ type: "decisionStarted", request: accept });
    expect(canRefresh(deciding)).toBe(false);
    expect(suggestionCardReducer(deciding, { type: "refreshStarted" })).toBe(
      deciding,
    );
  });

  it("cannot start while a review preference is saving", () => {
    const saving = run({ type: "reviewStarted", request: reviewRequest });
    expect(canRefresh(saving)).toBe(false);
  });

  it("blocks decisions and review saves while it runs", () => {
    const refreshing = run({ type: "refreshStarted" });
    expect(canStartDecision(refreshing, "accept")).toBe(false);
    expect(canStartDecision(refreshing, "dismiss")).toBe(false);
    expect(
      suggestionCardReducer(refreshing, {
        type: "decisionStarted",
        request: dismiss,
      }),
    ).toBe(refreshing);
    expect(
      suggestionCardReducer(refreshing, {
        type: "reviewStarted",
        request: reviewRequest,
      }),
    ).toBe(refreshing);
  });

  it("resets stale and unconfirmed flows after re-reading the server", () => {
    const state = run(
      { type: "decisionStarted", request: accept },
      { type: "decisionFailed", conflict: false, text: "Unknown" },
      { type: "reviewStarted", request: reviewRequest },
      { type: "reviewFailed", conflict: true, text: "Changed" },
      { type: "refreshStarted" },
      { type: "refreshSucceeded" },
    );
    expect(state).toEqual(initialSuggestionCardState);
  });

  it("keeps an applied decision across a refresh", () => {
    const state = run(
      { type: "decisionStarted", request: accept },
      {
        type: "decisionSucceeded",
        kind: "accept",
        categoryId: "cat",
        affectedItemCount: 1,
      },
      { type: "refreshStarted" },
      { type: "refreshSucceeded" },
    );
    expect(state.decision.phase).toBe("applied");
  });

  it("keeps a dismissal across a refresh", () => {
    const state = run(
      { type: "decisionStarted", request: dismiss },
      { type: "decisionSucceeded", kind: "dismiss", affectedItemCount: 0 },
      { type: "refreshStarted" },
      { type: "refreshSucceeded" },
    );
    expect(state.decision.phase).toBe("dismissed");
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it.each([
    [
      "a decision",
      { type: "decisionStarted", request: dismiss } as SuggestionCardAction,
    ],
    [
      "a review save",
      {
        type: "reviewStarted",
        request: reviewRequest,
      } as SuggestionCardAction,
    ],
  ])("clears an old refresh error when %s starts", (_label, start) => {
    const failed = run(
      { type: "refreshStarted" },
      { type: "refreshFailed", text: "Offline" },
    );
    expect(failed.refresh).toEqual({
      phase: "idle",
      notice: { kind: "error", text: "Offline" },
    });
    expect(suggestionCardReducer(failed, start).refresh).toEqual({
      phase: "idle",
    });
  });

  it("keeps the card's state and reports an error when it fails", () => {
    const stale = run(
      { type: "decisionStarted", request: accept },
      { type: "decisionFailed", conflict: true, text: "Changed" },
    );
    const state = [
      { type: "refreshStarted" } as const,
      { type: "refreshFailed", text: "Offline" } as const,
    ].reduce(suggestionCardReducer, stale);
    expect(state.decision).toBe(stale.decision);
    expect(state.refresh).toEqual({
      phase: "idle",
      notice: { kind: "error", text: "Offline" },
    });
    expect(canRefresh(state)).toBe(true);
  });

  it("ignores a late completion when no refresh is running", () => {
    expect(run({ type: "refreshSucceeded" })).toEqual(run());
  });
});
