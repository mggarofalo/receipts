import type { MergeCardsConflict } from "@/hooks/useCards";

export type TargetMode = "existing" | "new";

/**
 * An account this dialog created as the merge target and is still responsible for.
 *
 * `name` is the name it was actually created (or last renamed) with. Without it an
 * edit made after a failed merge cannot be told apart from a plain retry, and the
 * merge silently lands on an account still carrying the original name (RECEIPTS-894).
 *
 * The dialog must either merge into it or delete it. Leaving it behind leaks an
 * empty account into the user's data.
 */
export type CreatedAccount = { id: string; name: string };

/** A YNAB mapping conflict the server reported, and which mapping the user keeps. */
export type ConflictResolution = {
  conflict: MergeCardsConflict;
  winnerAccountId: string | null;
};

/**
 * Where the submit attempt stands.
 *
 * - `idle`: nothing in flight and no conflict to resolve.
 * - `preparingTarget`: "New account" mode is creating or renaming the target
 *   account and re-checking the selection against it. Nothing is merged yet.
 * - `merging`: the merge request has been sent. The target must not be deleted
 *   while it is in flight, so close cleanup waits for it to settle.
 * - `resolvingConflict`: the merge came back with a YNAB mapping conflict. The
 *   target is pinned to the account the merge was sent to, and the user has to
 *   pick a mapping before resubmitting.
 *
 * `merging` keeps the resolution it was resubmitted with, so a resubmit that fails
 * for some other reason goes back to the conflict rather than forgetting it.
 */
export type SubmitFlow =
  | { phase: "idle" }
  | { phase: "preparingTarget" }
  | { phase: "merging"; resolution: ConflictResolution | null }
  | { phase: "resolvingConflict"; resolution: ConflictResolution };

/**
 * What the merge dialog itself owns.
 *
 * Whether the dialog is open is the caller's `open` prop, and whether the preview
 * is loading or ready is TanStack Query's. Neither is copied in here. This holds
 * only what the user chose and what the submit attempt has done.
 *
 * `includedCardIds` are cards pulled in by "include the other N" that the /cards
 * page cannot supply, because they sit on a page it is not showing. The caller is
 * told about them too, but it can only reflect the ones it happens to hold, so the
 * dialog owns the set it will submit (RECEIPTS-888).
 */
export type MergeCardsDialogState = {
  targetMode: TargetMode;
  targetAccountId: string;
  newAccountName: string;
  includedCardIds: string[];
  submission: SubmitFlow;
  createdAccount: CreatedAccount | null;
};

export type MergeCardsDialogAction =
  | { type: "targetModeChanged"; mode: TargetMode }
  | { type: "targetAccountChanged"; accountId: string }
  | { type: "newAccountNameChanged"; name: string }
  | { type: "cardsIncluded"; cardIds: string[] }
  | { type: "winnerChosen"; accountId: string }
  | { type: "dialogReset" }
  | { type: "submitStarted"; createsTarget: boolean }
  | { type: "mergeDispatched" }
  | { type: "mergeConflicted"; conflict: MergeCardsConflict; targetAccountId: string }
  | { type: "mergeSucceeded" }
  | { type: "attemptEnded" }
  | { type: "accountCreated"; account: CreatedAccount }
  | { type: "accountRenamed"; name: string }
  | { type: "createdAccountReleased" };

export const initialMergeCardsDialogState: MergeCardsDialogState = {
  targetMode: "existing",
  targetAccountId: "",
  newAccountName: "",
  includedCardIds: [],
  submission: { phase: "idle" },
  createdAccount: null,
};

/**
 * The dialog back at its initial inputs, keeping what an in-progress attempt still owns.
 *
 * A reset that would change nothing returns the same state, so a closed dialog
 * re-checking itself does not re-render.
 */
function resetInputs(state: MergeCardsDialogState): MergeCardsDialogState {
  const initial = initialMergeCardsDialogState;
  const submission = resetSubmission(state.submission);
  const alreadyReset =
    state.targetMode === initial.targetMode &&
    state.targetAccountId === initial.targetAccountId &&
    state.newAccountName === initial.newAccountName &&
    state.includedCardIds.length === 0 &&
    submission === state.submission;
  if (alreadyReset) return state;
  return {
    ...initial,
    submission,
    // Releasing the account is the component's job, because it has to delete it.
    // Dropping it here would lose track of it.
    createdAccount: state.createdAccount,
  };
}

/**
 * What a reset leaves of the submit attempt.
 *
 * An attempt still in flight keeps the dialog busy until it ends, so a quick reopen
 * cannot start a second one beside it. A merge in flight forgets the conflict it was
 * resubmitted for: the caller can close the dialog mid-merge through `open`, and the
 * mapping choice belonged to the session that closed. A conflict nobody is resolving
 * any more goes back to idle.
 */
function resetSubmission(submission: SubmitFlow): SubmitFlow {
  switch (submission.phase) {
    case "idle":
    case "preparingTarget":
      return submission;
    case "merging":
      return submission.resolution ? { phase: "merging", resolution: null } : submission;
    case "resolvingConflict":
      return { phase: "idle" };
  }
}

/** A submit attempt is in flight, so another must not start. */
export function isBusy(state: MergeCardsDialogState) {
  return state.submission.phase === "preparingTarget" || state.submission.phase === "merging";
}

/** The merge request is in flight, so its target must not be deleted yet. */
export function isMerging(state: MergeCardsDialogState) {
  return state.submission.phase === "merging";
}

/** The conflict being resolved, if any — including while its resubmit is in flight. */
export function conflictResolution(state: MergeCardsDialogState): ConflictResolution | null {
  const { submission } = state;
  if (submission.phase === "resolvingConflict") return submission.resolution;
  if (submission.phase === "merging") return submission.resolution;
  return null;
}

/**
 * The target is pinned while a conflict is being resolved. The conflict was
 * reported for that target, so the chosen mapping means nothing for any other.
 */
export function isTargetLocked(state: MergeCardsDialogState) {
  return conflictResolution(state) !== null;
}

export function mergeCardsDialogReducer(
  state: MergeCardsDialogState,
  action: MergeCardsDialogAction,
): MergeCardsDialogState {
  switch (action.type) {
    case "targetModeChanged":
      return isTargetLocked(state) || state.targetMode === action.mode
        ? state
        : { ...state, targetMode: action.mode };
    case "targetAccountChanged":
      return isTargetLocked(state) ? state : { ...state, targetAccountId: action.accountId };
    case "newAccountNameChanged":
      return isTargetLocked(state) ? state : { ...state, newAccountName: action.name };
    case "cardsIncluded": {
      const includedCardIds = [...new Set([...state.includedCardIds, ...action.cardIds])];
      // Nothing new keeps the same state, so React can skip the render.
      return includedCardIds.length === state.includedCardIds.length
        ? state
        : { ...state, includedCardIds };
    }
    case "winnerChosen": {
      const { submission } = state;
      // The mapping can still be changed while a resubmit is in flight. The change
      // alters the attempt's inputs, so the component disowns that attempt's outcome.
      if (submission.phase !== "resolvingConflict" && submission.phase !== "merging") return state;
      if (!submission.resolution) return state;
      return {
        ...state,
        submission: {
          ...submission,
          resolution: { ...submission.resolution, winnerAccountId: action.accountId },
        },
      };
    }

    case "dialogReset":
      return resetInputs(state);

    case "submitStarted": {
      const { submission } = state;
      if (submission.phase === "idle") {
        return {
          ...state,
          submission: action.createsTarget
            ? { phase: "preparingTarget" }
            : { phase: "merging", resolution: null },
        };
      }
      // A conflict resubmit goes to the pinned existing target. It never creates one.
      if (submission.phase === "resolvingConflict" && !action.createsTarget) {
        return { ...state, submission: { phase: "merging", resolution: submission.resolution } };
      }
      return state;
    }
    case "mergeDispatched":
      return state.submission.phase === "preparingTarget"
        ? { ...state, submission: { phase: "merging", resolution: null } }
        : state;
    case "mergeConflicted": {
      const { submission } = state;
      if (submission.phase !== "merging") return state;
      return {
        ...state,
        // The conflict was reported against the account the merge was sent to. In
        // "New account" mode that is the one just created, so the target becomes
        // that existing account and the resubmit does not create another.
        targetMode: "existing",
        targetAccountId: action.targetAccountId,
        submission: {
          phase: "resolvingConflict",
          resolution: {
            conflict: action.conflict,
            winnerAccountId: submission.resolution?.winnerAccountId ?? null,
          },
        },
      };
    }
    case "mergeSucceeded":
      return isMerging(state) ? { ...state, submission: { phase: "idle" } } : state;
    case "attemptEnded": {
      const { submission } = state;
      if (submission.phase === "preparingTarget") {
        return { ...state, submission: { phase: "idle" } };
      }
      if (submission.phase === "merging") {
        return {
          ...state,
          submission: submission.resolution
            ? { phase: "resolvingConflict", resolution: submission.resolution }
            : { phase: "idle" },
        };
      }
      return state;
    }

    case "accountCreated":
      return { ...state, createdAccount: action.account };
    case "accountRenamed":
      return state.createdAccount
        ? { ...state, createdAccount: { ...state.createdAccount, name: action.name } }
        : state;
    case "createdAccountReleased":
      return state.createdAccount ? { ...state, createdAccount: null } : state;

    default: {
      const unknown: never = action;
      throw new Error(`Unknown merge dialog action: ${JSON.stringify(unknown)}`);
    }
  }
}
