import type { SuggestionDecision } from "@/hooks/useCategoryAssistance";
import type { CategoryChoice } from "@/lib/category-paths";
import {
  canDecide,
  canRefresh,
  canSaveReview,
  canStartDecision,
  decisionInputsLocked,
  decisionRequest,
  effectiveChoice,
  initialSuggestionCardState,
  MAX_EXCLUDED_ITEMS,
  MAX_SELECTED_ITEMS,
  retryableDecision,
  retryableReview,
  suggestionCardReducer,
  type AcceptContext,
  type ReviewPreferenceSnapshot,
  type SuggestionCardAction,
  type SuggestionCardState,
} from "./suggestion-card-state";

const proposedChoice: CategoryChoice = {
  categoryId: "cat",
  taxonomyRevisionId: "rev",
  path: [],
};
const context: AcceptContext = {
  taxonomyRevisionId: "rev",
  proposedChoice,
  eligibleItemIds: ["item-a", "item-b", "item-c"],
};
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
const startAccept = {
  type: "decisionStarted",
  kind: "accept",
  operationId: "op-accept",
  context,
} as const satisfies SuggestionCardAction;
const startDismiss = {
  type: "decisionStarted",
  kind: "dismiss",
  operationId: "op-dismiss",
} as const satisfies SuggestionCardAction;
const preference: ReviewPreferenceSnapshot = {
  revision: "pref-rev",
  state: "active",
  excludedItemIds: [],
};
const startReview = {
  type: "reviewStarted",
  operationId: "op-review",
  preference,
  intent: { kind: "setState", state: "later" },
} as const satisfies SuggestionCardAction;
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
    const state = run(startAccept, {
      type: "decisionSucceeded",
      kind: "accept",
      categoryId: "cat",
      affectedItemCount: 1,
    });
    expect(state.decision).toEqual({
      phase: "applied",
      categoryId: "cat",
      notice: { kind: "success", text: "1 item(s) classified." },
    });
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it("builds a dismissal from the operation alone", () => {
    expect(run(startDismiss).decision).toEqual({
      phase: "submitting",
      request: dismiss,
    });
  });

  it("records a dismissal with a success notice and stops further decisions", () => {
    const state = run(startDismiss, {
      type: "decisionSucceeded",
      kind: "dismiss",
      affectedItemCount: 0,
    });
    expect(state.decision).toEqual({
      phase: "dismissed",
      notice: { kind: "success", text: "Suggestion dismissed." },
    });
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it("ignores a second decision while one is submitting", () => {
    const state = run(startAccept, startDismiss);
    expect(state.decision).toEqual({ phase: "submitting", request: accept });
  });

  it("keeps an unconfirmed accept retryable and refuses a dismissal in its place", () => {
    const failed = run(startAccept, {
      type: "decisionFailed",
      conflict: false,
      text: "Temporary failure",
    });
    expect(retryableDecision(failed)).toEqual(accept);
    expect(failed.decision).toMatchObject({
      phase: "unconfirmed",
      notice: { kind: "error", text: "Temporary failure" },
    });
    expect(canStartDecision(failed, "dismiss")).toBe(false);
    expect(suggestionCardReducer(failed, startDismiss)).toBe(failed);
    expect(canStartDecision(failed, "accept")).toBe(true);
  });

  it("marks a conflict stale and drops the request", () => {
    const state = run(startAccept, {
      type: "decisionFailed",
      conflict: true,
      text: "Changed",
    });
    expect(state.decision).toEqual({
      phase: "stale",
      notice: { kind: "error", text: "Changed" },
    });
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it("locks the selection and category while a decision is pending", () => {
    const state = run(
      startAccept,
      { type: "itemToggled", itemId: "item-a", checked: false },
      { type: "itemToggled", itemId: "item-b", checked: true },
      { type: "selectionCleared" },
      { type: "choiceChanged", choice: undefined },
    );
    expect(decisionInputsLocked(state)).toBe(true);
    expect(state.selected).toEqual(["item-a"]);
  });
});

describe("accept request", () => {
  const otherChoice: CategoryChoice = {
    categoryId: "other-cat",
    taxonomyRevisionId: "rev",
    path: [],
  };

  it("is built from the latest selection and chosen category", () => {
    const state = run(
      { type: "itemToggled", itemId: "item-a", checked: false },
      { type: "itemToggled", itemId: "item-b", checked: true },
      { type: "itemToggled", itemId: "item-c", checked: true },
      { type: "choiceChanged", choice: otherChoice },
      startAccept,
    );
    expect(state.decision).toEqual({
      phase: "submitting",
      request: {
        kind: "accept",
        body: {
          operationId: "op-accept",
          expectedTaxonomyRevision: "rev",
          itemIds: ["item-b", "item-c"],
          categoryId: "other-cat",
        },
      },
    });
  });

  it("falls back to the proposed category when none is chosen", () => {
    const state = run();
    expect(effectiveChoice(state, proposedChoice)).toBe(proposedChoice);
    expect(decisionRequest(state, startAccept)).toEqual(accept);
  });

  it.each<
    [string, (state: SuggestionCardState) => SuggestionCardState, AcceptContext]
  >([
    ["the selection is empty", (s) => ({ ...s, selected: [] }), context],
    [
      "an item is not eligible on this page",
      (s) => ({ ...s, selected: ["item-a", "item-z"] }),
      context,
    ],
    [
      "the choice is from another taxonomy revision",
      (s) => ({ ...s, choice: { ...otherChoice, taxonomyRevisionId: "old" } }),
      context,
    ],
    [
      "no category is chosen or proposed",
      (s) => s,
      { ...context, proposedChoice: undefined },
    ],
    [
      "the choice has no category",
      (s) => ({ ...s, choice: { ...otherChoice, categoryId: null } }),
      context,
    ],
    [
      "a review save is in flight",
      (s) => suggestionCardReducer(s, startReview),
      context,
    ],
  ])("is rejected when %s", (_label, arrange, acceptContext) => {
    const state = arrange(run());
    const action: SuggestionCardAction = {
      ...startAccept,
      context: acceptContext,
    };
    expect(suggestionCardReducer(state, action)).toBe(state);
    expect(canDecide(state, "accept", acceptContext)).toBe(false);
  });

  it("resends an unconfirmed accept unchanged even after its inputs change", () => {
    const failed = run(startAccept, {
      type: "decisionFailed",
      conflict: false,
      text: "Temporary failure",
    });
    // Inputs stay locked while unconfirmed, but a retry must not rebuild the
    // request from them even if they differed.
    const altered: SuggestionCardState = {
      ...failed,
      selected: ["item-b"],
      choice: otherChoice,
    };
    const retried = suggestionCardReducer(altered, {
      ...startAccept,
      operationId: "op-new",
    });
    expect(retried.decision).toEqual({ phase: "submitting", request: accept });
  });
});

describe("selection", () => {
  it(`caps the selection at ${MAX_SELECTED_ITEMS} items`, () => {
    const full: SuggestionCardState = {
      ...initialSuggestionCardState,
      selected: Array.from({ length: MAX_SELECTED_ITEMS }, (_, i) => `i-${i}`),
    };
    expect(
      suggestionCardReducer(full, {
        type: "itemToggled",
        itemId: "one-more",
        checked: true,
      }),
    ).toBe(full);
  });

  it("ignores toggles while the decision inputs are locked", () => {
    const deciding = run(startAccept);
    expect(
      suggestionCardReducer(deciding, {
        type: "itemToggled",
        itemId: "item-b",
        checked: true,
      }),
    ).toBe(deciding);
  });
});

describe("review flow", () => {
  it("keeps an uncertain save retryable with the same operation only", () => {
    const failed = run(startReview, {
      type: "reviewFailed",
      conflict: false,
      text: "Temporary failure",
    });
    expect(retryableReview(failed)).toEqual(reviewRequest);
    expect(
      suggestionCardReducer(failed, { ...startReview, operationId: "other" }),
    ).toBe(failed);
    expect(
      suggestionCardReducer(failed, { type: "reviewRetried" }).review,
    ).toEqual({ phase: "saving", request: reviewRequest });
  });

  it("ignores a retry when nothing is unconfirmed", () => {
    const state = run();
    expect(suggestionCardReducer(state, { type: "reviewRetried" })).toBe(state);
  });

  it("rejects a state change to the current state", () => {
    const state = run();
    const action: SuggestionCardAction = {
      ...startReview,
      intent: { kind: "setState", state: "active" },
    };
    expect(suggestionCardReducer(state, action)).toBe(state);
    expect(canSaveReview(state, { preference, intent: action.intent })).toBe(
      false,
    );
  });

  it("excludes the selection on top of the existing exclusions", () => {
    const state = run({ type: "itemToggled", itemId: "item-b", checked: true });
    const next = suggestionCardReducer(state, {
      ...startReview,
      preference: { ...preference, excludedItemIds: ["item-x", "item-a"] },
      intent: { kind: "excludeSelected" },
    });
    expect(next.review).toEqual({
      phase: "saving",
      request: {
        operationId: "op-review",
        expectedRevision: "pref-rev",
        state: "active",
        excludedItemIds: ["item-x", "item-a", "item-b"],
      },
    });
  });

  it(`rejects excluding more than ${MAX_EXCLUDED_ITEMS} items`, () => {
    const state = run();
    const excludedItemIds = Array.from(
      { length: MAX_EXCLUDED_ITEMS },
      (_, i) => `x-${i}`,
    );
    expect(
      suggestionCardReducer(state, {
        ...startReview,
        preference: { ...preference, excludedItemIds },
        intent: { kind: "excludeSelected" },
      }),
    ).toBe(state);
  });

  it("includes the selected excluded items again", () => {
    const state = run(
      { type: "excludedItemToggled", itemId: "item-x", checked: true },
      { type: "excludedItemToggled", itemId: "item-z", checked: true },
    );
    const next = suggestionCardReducer(state, {
      ...startReview,
      preference: {
        ...preference,
        excludedItemIds: ["item-x", "item-y", "item-z"],
      },
      intent: { kind: "includeExcludedSelected" },
    });
    expect(next.review).toMatchObject({
      phase: "saving",
      request: { state: "active", excludedItemIds: ["item-y"] },
    });
  });

  it("clears both selections after a save", () => {
    const state = run(
      { type: "excludedItemToggled", itemId: "item-x", checked: true },
      startReview,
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
    const state = run(startAccept, startReview, { type: "reviewSucceeded" });
    expect(state.selected).toEqual(["item-a"]);
  });
});

describe("refresh flow", () => {
  it("cannot start while a decision is submitting", () => {
    const deciding = run(startAccept);
    expect(canRefresh(deciding)).toBe(false);
    expect(suggestionCardReducer(deciding, { type: "refreshStarted" })).toBe(
      deciding,
    );
  });

  it("cannot start while a review preference is saving", () => {
    const saving = run(startReview);
    expect(canRefresh(saving)).toBe(false);
  });

  it("blocks decisions and review saves while it runs", () => {
    const refreshing = run({ type: "refreshStarted" });
    expect(canStartDecision(refreshing, "accept")).toBe(false);
    expect(canStartDecision(refreshing, "dismiss")).toBe(false);
    expect(suggestionCardReducer(refreshing, startDismiss)).toBe(refreshing);
    expect(suggestionCardReducer(refreshing, startReview)).toBe(refreshing);
  });

  it("resets stale and unconfirmed flows after re-reading the server", () => {
    const state = run(
      startAccept,
      { type: "decisionFailed", conflict: false, text: "Unknown" },
      startReview,
      { type: "reviewFailed", conflict: true, text: "Changed" },
      { type: "refreshStarted" },
      { type: "refreshSucceeded" },
    );
    expect(state).toEqual(initialSuggestionCardState);
  });

  it("keeps an applied decision across a refresh", () => {
    const state = run(
      startAccept,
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
      startDismiss,
      { type: "decisionSucceeded", kind: "dismiss", affectedItemCount: 0 },
      { type: "refreshStarted" },
      { type: "refreshSucceeded" },
    );
    expect(state.decision.phase).toBe("dismissed");
    expect(canStartDecision(state, "accept")).toBe(false);
    expect(canStartDecision(state, "dismiss")).toBe(false);
  });

  it.each([
    ["a decision", startDismiss as SuggestionCardAction],
    ["a review save", startReview as SuggestionCardAction],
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
    const stale = run(startAccept, {
      type: "decisionFailed",
      conflict: true,
      text: "Changed",
    });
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
