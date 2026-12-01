import type { components } from "@/generated/api";
import type { SuggestionDecision } from "@/hooks/useCategoryAssistance";
import type { CategoryChoice } from "@/lib/category-paths";

type ReviewRequest =
  components["schemas"]["CategoryAssistanceReviewPreferenceRequest"];

/** A message for the user, tagged so the view can pick its live-region role. */
export type Notice = { kind: "success" | "error"; text: string };

/**
 * The accept/dismiss decision on one suggestion.
 *
 * `unconfirmed` means the server's answer is unknown, so the only safe next
 * step is to resend the same request (same operation ID), or to refresh and
 * re-read the server's state. `stale` means the server refused the decision
 * with a conflict, so the card must be refreshed before deciding again.
 * `applied` and `dismissed` are terminal: the server refuses a second
 * decision on the same suggestion.
 */
export type DecisionFlow =
  | { phase: "idle"; notice?: Notice }
  | { phase: "submitting"; request: SuggestionDecision }
  | { phase: "unconfirmed"; request: SuggestionDecision; notice: Notice }
  | { phase: "stale"; notice: Notice }
  | { phase: "applied"; categoryId: string; notice: Notice }
  | { phase: "dismissed"; notice: Notice };

/** Saving the actor's review preference (later / left as is / exclusions). */
export type ReviewFlow =
  | { phase: "idle"; notice?: Notice }
  | { phase: "saving"; request: ReviewRequest }
  | { phase: "unconfirmed"; request: ReviewRequest; notice: Notice }
  | { phase: "stale"; notice: Notice };

/** Re-reading the suggestion, its items, the preference and the taxonomy. */
export type RefreshFlow =
  | { phase: "idle"; notice?: Notice }
  | { phase: "refreshing" };

export type SuggestionCardState = {
  decision: DecisionFlow;
  review: ReviewFlow;
  refresh: RefreshFlow;
  selected: string[];
  excludedSelected: string[];
  choice?: CategoryChoice;
};

/** What the server holds for the actor's review preference right now. */
export type ReviewPreferenceSnapshot = {
  revision: ReviewRequest["expectedRevision"];
  state: ReviewRequest["state"];
  excludedItemIds: string[];
};

/** The review change the actor asked for; the reducer fills in the items. */
export type ReviewIntent =
  | { kind: "setState"; state: ReviewRequest["state"] }
  | { kind: "excludeSelected" }
  | { kind: "includeExcludedSelected" };

/**
 * Facts from outside the card that an accept needs: the loaded taxonomy
 * revision, the proposed category in it, and the items the current page
 * offers. The selection and the chosen category come from the card's state.
 */
export type AcceptContext = {
  taxonomyRevisionId?: string;
  proposedChoice?: CategoryChoice;
  eligibleItemIds: readonly string[];
};

/** Asks to start a decision; the reducer builds the request from its state. */
export type DecisionStart =
  | { kind: "accept"; operationId: string; context: AcceptContext }
  | { kind: "dismiss"; operationId: string };

/** Asks to save a new review preference built from the card's state. */
export type ReviewStart = {
  operationId: string;
  preference: ReviewPreferenceSnapshot;
  intent: ReviewIntent;
};

export type SuggestionCardAction =
  | { type: "itemToggled"; itemId: string; checked: boolean }
  | { type: "selectionCleared" }
  | { type: "excludedItemToggled"; itemId: string; checked: boolean }
  | { type: "choiceChanged"; choice?: CategoryChoice }
  | ({ type: "decisionStarted" } & DecisionStart)
  | {
      type: "decisionSucceeded";
      kind: SuggestionDecision["kind"];
      categoryId?: string | null;
      affectedItemCount: number;
    }
  | { type: "decisionFailed"; conflict: boolean; text: string }
  | ({ type: "reviewStarted" } & ReviewStart)
  | { type: "reviewRetried" }
  | { type: "reviewSucceeded" }
  | { type: "reviewFailed"; conflict: boolean; text: string }
  | { type: "refreshStarted" }
  | { type: "refreshSucceeded" }
  | { type: "refreshFailed"; text: string };

/** One accept carries at most this many items. */
export const MAX_SELECTED_ITEMS = 100;
/** The server keeps at most this many exclusions per preference. */
export const MAX_EXCLUDED_ITEMS = 1000;

export const initialSuggestionCardState: SuggestionCardState = {
  decision: { phase: "idle" },
  review: { phase: "idle" },
  refresh: { phase: "idle" },
  selected: [],
  excludedSelected: [],
};

/** The suggestion has a durable decision; no further decision is possible. */
export function isDecided(state: SuggestionCardState) {
  return (
    state.decision.phase === "applied" || state.decision.phase === "dismissed"
  );
}

export function isRefreshing(state: SuggestionCardState) {
  return state.refresh.phase === "refreshing";
}

/**
 * A decision is in flight or awaiting a retry of the same operation, so the
 * inputs it was built from (selection, category, item page) must not change.
 */
export function decisionInputsLocked(state: SuggestionCardState) {
  return (
    isRefreshing(state) ||
    state.decision.phase === "submitting" ||
    state.decision.phase === "unconfirmed"
  );
}

/**
 * A new decision may start only from `idle`. From `unconfirmed`, only the same
 * kind may be sent again (it reuses the operation); sending the other kind
 * would orphan the unconfirmed operation.
 */
export function canStartDecision(
  state: SuggestionCardState,
  kind: SuggestionDecision["kind"],
) {
  if (isRefreshing(state)) return false;
  const { decision } = state;
  return (
    decision.phase === "idle" ||
    (decision.phase === "unconfirmed" && decision.request.kind === kind)
  );
}

/** The unconfirmed request a retry must resend, if any. */
export function retryableDecision(state: SuggestionCardState) {
  return state.decision.phase === "unconfirmed"
    ? state.decision.request
    : undefined;
}

export function canChangeReview(state: SuggestionCardState) {
  return !isRefreshing(state) && state.review.phase === "idle";
}

export function canRetryReview(state: SuggestionCardState) {
  return !isRefreshing(state) && state.review.phase === "unconfirmed";
}

export function retryableReview(state: SuggestionCardState) {
  return state.review.phase === "unconfirmed"
    ? state.review.request
    : undefined;
}

/** A refresh resets the card, so it must not run under a pending write. */
export function canRefresh(state: SuggestionCardState) {
  return (
    !isRefreshing(state) &&
    state.decision.phase !== "submitting" &&
    state.review.phase !== "saving"
  );
}

/** The category an accept would apply: the actor's choice, else the proposal. */
export function effectiveChoice(
  state: SuggestionCardState,
  proposedChoice?: CategoryChoice,
) {
  return state.choice ?? proposedChoice;
}

/**
 * The decision request `start` would send from `state`, or undefined when the
 * card cannot start it. An unconfirmed decision is resent unchanged; anything
 * else is built from the state's selection and category, so the request always
 * matches the state that accepted it.
 */
export function decisionRequest(
  state: SuggestionCardState,
  start: DecisionStart,
): SuggestionDecision | undefined {
  if (!canStartDecision(state, start.kind)) return undefined;
  if (start.kind === "dismiss") {
    return (
      retryableDecision(state) ?? {
        kind: "dismiss",
        body: { operationId: start.operationId },
      }
    );
  }
  // A review save in flight may clear the selection the accept is built from.
  if (state.review.phase !== "idle") return undefined;
  const retry = retryableDecision(state);
  if (retry) return retry;
  const { context } = start;
  const choice = effectiveChoice(state, context.proposedChoice);
  const { selected } = state;
  if (
    selected.length === 0 ||
    selected.length > MAX_SELECTED_ITEMS ||
    !selected.every((id) => context.eligibleItemIds.includes(id)) ||
    !choice?.categoryId ||
    !context.taxonomyRevisionId ||
    choice.taxonomyRevisionId !== context.taxonomyRevisionId
  ) {
    return undefined;
  }
  return {
    kind: "accept",
    body: {
      operationId: start.operationId,
      expectedTaxonomyRevision: context.taxonomyRevisionId,
      itemIds: selected,
      categoryId: choice.categoryId,
    },
  };
}

/** Whether the card could start this decision now (for enabling its button). */
export function canDecide(
  state: SuggestionCardState,
  kind: SuggestionDecision["kind"],
  context: AcceptContext,
) {
  const start: DecisionStart =
    kind === "accept"
      ? { kind, operationId: "", context }
      : { kind, operationId: "" };
  return decisionRequest(state, start) !== undefined;
}

/**
 * The new review preference request `start` would save from `state`, or
 * undefined when it cannot. Exclusion changes read the card's selections.
 */
export function reviewRequest(
  state: SuggestionCardState,
  start: ReviewStart,
): ReviewRequest | undefined {
  if (!canChangeReview(state)) return undefined;
  const { preference, intent } = start;
  let reviewState = preference.state;
  let excludedItemIds = preference.excludedItemIds;
  switch (intent.kind) {
    case "setState":
      if (intent.state === preference.state) return undefined;
      reviewState = intent.state;
      break;
    case "excludeSelected":
      if (state.selected.length === 0) return undefined;
      excludedItemIds = [...new Set([...excludedItemIds, ...state.selected])];
      if (excludedItemIds.length > MAX_EXCLUDED_ITEMS) return undefined;
      break;
    case "includeExcludedSelected":
      if (state.excludedSelected.length === 0) return undefined;
      excludedItemIds = excludedItemIds.filter(
        (id) => !state.excludedSelected.includes(id),
      );
      break;
  }
  return {
    operationId: start.operationId,
    expectedRevision: preference.revision,
    state: reviewState,
    excludedItemIds,
  };
}

/** Whether the card could save this review change now. */
export function canSaveReview(
  state: SuggestionCardState,
  start: Omit<ReviewStart, "operationId">,
) {
  return reviewRequest(state, { ...start, operationId: "" }) !== undefined;
}

function toggled(values: string[], id: string, checked: boolean) {
  if (checked) return values.includes(id) ? values : [...values, id];
  return values.includes(id) ? values.filter((value) => value !== id) : values;
}

export function suggestionCardReducer(
  state: SuggestionCardState,
  action: SuggestionCardAction,
): SuggestionCardState {
  switch (action.type) {
    case "itemToggled": {
      if (decisionInputsLocked(state)) return state;
      const selected = toggled(state.selected, action.itemId, action.checked);
      return selected === state.selected || selected.length > MAX_SELECTED_ITEMS
        ? state
        : { ...state, selected };
    }
    case "selectionCleared":
      return decisionInputsLocked(state) || state.selected.length === 0
        ? state
        : { ...state, selected: [] };
    case "excludedItemToggled": {
      if (!canChangeReview(state)) return state;
      const excludedSelected = toggled(
        state.excludedSelected,
        action.itemId,
        action.checked,
      );
      return excludedSelected === state.excludedSelected
        ? state
        : { ...state, excludedSelected };
    }
    case "choiceChanged":
      return decisionInputsLocked(state)
        ? state
        : { ...state, choice: action.choice };

    case "decisionStarted": {
      const request = decisionRequest(state, action);
      if (!request) return state;
      return {
        ...state,
        decision: { phase: "submitting", request },
        // An older refresh error no longer describes the card.
        refresh: { phase: "idle" },
      };
    }
    case "decisionSucceeded": {
      if (state.decision.phase !== "submitting") return state;
      const notice: Notice = {
        kind: "success",
        text:
          action.kind === "accept"
            ? `${action.affectedItemCount} item(s) classified.`
            : "Suggestion dismissed.",
      };
      return {
        ...state,
        decision:
          action.kind === "dismiss"
            ? { phase: "dismissed", notice }
            : action.categoryId
              ? { phase: "applied", categoryId: action.categoryId, notice }
              : { phase: "idle", notice },
      };
    }
    case "decisionFailed": {
      if (state.decision.phase !== "submitting") return state;
      const notice: Notice = { kind: "error", text: action.text };
      return {
        ...state,
        decision: action.conflict
          ? { phase: "stale", notice }
          : {
              phase: "unconfirmed",
              request: state.decision.request,
              notice,
            },
      };
    }

    case "reviewStarted": {
      const request = reviewRequest(state, action);
      if (!request) return state;
      return {
        ...state,
        review: { phase: "saving", request },
        refresh: { phase: "idle" },
      };
    }
    case "reviewRetried": {
      const request = retryableReview(state);
      if (!request || !canRetryReview(state)) return state;
      return {
        ...state,
        review: { phase: "saving", request },
        refresh: { phase: "idle" },
      };
    }
    case "reviewSucceeded":
      if (state.review.phase !== "saving") return state;
      return {
        ...state,
        selected: decisionInputsLocked(state) ? state.selected : [],
        excludedSelected: [],
        review: {
          phase: "idle",
          notice: { kind: "success", text: "Review preference saved." },
        },
      };
    case "reviewFailed": {
      if (state.review.phase !== "saving") return state;
      const notice: Notice = { kind: "error", text: action.text };
      return {
        ...state,
        review: action.conflict
          ? { phase: "stale", notice }
          : { phase: "unconfirmed", request: state.review.request, notice },
      };
    }

    case "refreshStarted":
      return canRefresh(state)
        ? { ...state, refresh: { phase: "refreshing" } }
        : state;
    case "refreshSucceeded":
      if (!isRefreshing(state)) return state;
      return {
        ...initialSuggestionCardState,
        // A refresh re-reads the server; it does not undo a durable decision.
        decision: isDecided(state) ? state.decision : { phase: "idle" },
      };
    case "refreshFailed":
      if (!isRefreshing(state)) return state;
      return {
        ...state,
        refresh: {
          phase: "idle",
          notice: { kind: "error", text: action.text },
        },
      };
  }
}
