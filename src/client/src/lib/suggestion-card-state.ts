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

export type SuggestionCardAction =
  | { type: "selectionChanged"; selected: string[] }
  | { type: "excludedSelectionChanged"; excludedSelected: string[] }
  | { type: "choiceChanged"; choice?: CategoryChoice }
  | { type: "decisionStarted"; request: SuggestionDecision }
  | {
      type: "decisionSucceeded";
      kind: SuggestionDecision["kind"];
      categoryId?: string | null;
      affectedItemCount: number;
    }
  | { type: "decisionFailed"; conflict: boolean; text: string }
  | { type: "reviewStarted"; request: ReviewRequest }
  | { type: "reviewSucceeded" }
  | { type: "reviewFailed"; conflict: boolean; text: string }
  | { type: "refreshStarted" }
  | { type: "refreshSucceeded" }
  | { type: "refreshFailed"; text: string };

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

export function suggestionCardReducer(
  state: SuggestionCardState,
  action: SuggestionCardAction,
): SuggestionCardState {
  switch (action.type) {
    case "selectionChanged":
      return decisionInputsLocked(state)
        ? state
        : { ...state, selected: action.selected };
    case "excludedSelectionChanged":
      return canChangeReview(state)
        ? { ...state, excludedSelected: action.excludedSelected }
        : state;
    case "choiceChanged":
      return decisionInputsLocked(state)
        ? state
        : { ...state, choice: action.choice };

    case "decisionStarted":
      if (!canStartDecision(state, action.request.kind)) return state;
      return {
        ...state,
        decision: { phase: "submitting", request: action.request },
        // An older refresh error no longer describes the card.
        refresh: { phase: "idle" },
      };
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
      const retry = retryableReview(state);
      const allowed = retry
        ? canRetryReview(state) &&
          retry.operationId === action.request.operationId
        : canChangeReview(state);
      if (!allowed) return state;
      return {
        ...state,
        review: { phase: "saving", request: action.request },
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
