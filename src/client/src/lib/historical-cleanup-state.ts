import type { components } from "@/generated/api";
import type { CategoryChoice } from "@/lib/category-paths";
import type { RequestFailure } from "@/lib/request-failure";

type S = components["schemas"];
export type Group = S["HistoricalGroupSummary"];
export type Preview = S["HistoricalPreviewBody"];
export type Disposition = S["HistoricalDispositionRequest"];
export type UndoIntent = S["HistoricalUndoBody"];
export type DispositionFilter = S["HistoricalDispositionFilter"];
export type GroupSort = "mostPurchases" | "largestAmount";
export type ItemOffset = number | string;
export type OperationStep = "apply" | "cancel" | "undo";

/** The most groups one preview may capture. */
export const MAX_SELECTED_GROUPS = 25;

/**
 * The problem `code` the server sends when an undo that has not started yet names a taxonomy
 * revision that is no longer current. Nothing was frozen, so the undo must be rebuilt.
 */
export const STALE_UNDO_TAXONOMY = "stale-undo-taxonomy";

export const groupId = (group: S["HistoricalGroupKey"]) =>
  JSON.stringify(group);

/**
 * The one request the page has in flight. Every action button is disabled while it is not idle.
 *
 * `disposition` names the group it is writing; an operation step names the operation it advances.
 */
export type CleanupRequest =
  | { kind: "idle" }
  | { kind: "disposition"; group: string }
  | { kind: "preview" }
  | { kind: OperationStep; operationId: string };

/**
 * Which purchase groups the list shows. Changing any of these starts a new page of groups, so
 * the selection — which only ever covers the visible page — is dropped with it.
 */
export interface GroupBrowse {
  query: string;
  offset: number;
  state: string;
  disposition: DispositionFilter;
  sort: GroupSort;
}

/**
 * Everything the cleanup page remembers between renders. The operation being reviewed is not
 * here: it lives in the URL (`?operation=`). State that belongs to one operation records which
 * operation it belongs to, and the selectors below ignore it for any other, so following a link,
 * Back or Forward to another operation starts it fresh without a reset step.
 */
export interface CleanupState {
  /** What the search box holds; it becomes `browse.query` when submitted. */
  searchDraft: string;
  browse: GroupBrowse;
  /** Checked groups on the visible page, keyed by `groupId`. */
  selected: Record<string, Group>;
  /** Per-group destinations; a group without one takes `bulkTarget`. */
  targets: Record<string, CategoryChoice>;
  bulkTarget?: CategoryChoice;
  reason: string;
  /**
   * A preview request that was sent but not confirmed. While it is set the choices are frozen,
   * and a retry resends it unchanged so the server can recognise the same operation ID.
   */
  pendingPreview?: Preview;
  /** Disposition writes that were sent but not confirmed, resent unchanged on retry. */
  pendingDispositions: Record<string, Disposition>;
  /**
   * The undo request sent for each operation. The server freezes the first undo's revision and
   * reason for the rest of that operation's undo, so every later chunk resends the same body.
   */
  undoIntents: Record<string, UndoIntent>;
  /** The undo reason being typed, and the operation it is for. */
  undoDraft?: { operationId: string; reason: string };
  /** The page of preview items being read, and the operation it is a page of. */
  itemPage?: { operationId: string; offset: ItemOffset };
  request: CleanupRequest;
  /**
   * The last failure and the view it was raised in: an operation ID, or `null` for the groups
   * list. It is shown only while that view is the one on screen.
   */
  error?: { view: string | null; message: string };
}

export type CleanupAction =
  | { type: "searchTyped"; text: string }
  | { type: "browseChanged"; change: Partial<GroupBrowse> }
  | { type: "groupToggled"; group: Group; visible: Group[] }
  | { type: "visiblePageToggled"; visible: Group[] }
  | { type: "targetChosen"; group: string; choice: CategoryChoice }
  | { type: "bulkTargetChosen"; choice: CategoryChoice | undefined }
  | { type: "reasonTyped"; text: string }
  | { type: "undoReasonTyped"; operationId: string; text: string }
  | { type: "itemPageChanged"; operationId: string; offset: ItemOffset }
  | { type: "dispositionSent"; group: string; intent: Disposition }
  | { type: "dispositionSaved"; group: string }
  | { type: "previewSent"; intent: Preview }
  | { type: "previewCaptured" }
  | { type: "previewDiscarded" }
  | {
      type: "stepSent";
      step: OperationStep;
      operationId: string;
      undo?: UndoIntent;
    }
  | {
      type: "requestFailed";
      view: string | null;
      message: string;
      failure: RequestFailure;
      /** The problem document's machine-readable `code` extension, when it has one. */
      code?: string;
    }
  | { type: "requestSettled" }
  | { type: "operationOpened" };

export const initialCleanupState: CleanupState = {
  searchDraft: "",
  browse: {
    query: "",
    offset: 0,
    state: "All",
    disposition: "visible",
    sort: "mostPurchases",
  },
  selected: {},
  targets: {},
  reason: "",
  pendingDispositions: {},
  undoIntents: {},
  request: { kind: "idle" },
};

function without<T>(record: Record<string, T>, key: string) {
  if (!(key in record)) return record;
  const next = { ...record };
  delete next[key];
  return next;
}

/**
 * Checks or unchecks one group. The cap counts the checked groups on the visible page — the
 * same rows the page lists, counts and previews — so a group that left the page after a refetch
 * does not hold a slot.
 */
function toggleGroup(
  state: CleanupState,
  group: Group,
  visible: Group[],
): CleanupState {
  const id = groupId(group.group);
  if (state.selected[id]) return { ...state, selected: without(state.selected, id) };
  if (selectedRows(state, visible).length >= MAX_SELECTED_GROUPS) return state;
  return { ...state, selected: { ...state.selected, [id]: group } };
}

/**
 * A definitive rejection means the server kept nothing, so resending the same body cannot
 * succeed: drop the failed request's pending intent and let the next attempt build a fresh one.
 * An uncertain outcome (timeout, network, 5xx) keeps it, so a retry stays idempotent.
 */
function releaseRejectedIntent(
  state: CleanupState,
  code: string | undefined,
): CleanupState {
  const request = state.request;
  switch (request.kind) {
    case "disposition":
      return {
        ...state,
        pendingDispositions: without(state.pendingDispositions, request.group),
      };
    case "preview":
      return { ...state, pendingPreview: undefined };
    case "undo":
      // Once the server has frozen an operation's undo it only accepts that exact body, so the
      // intent is kept — except when the server says it refused before freezing anything.
      return code === STALE_UNDO_TAXONOMY
        ? {
            ...state,
            undoIntents: without(state.undoIntents, request.operationId),
          }
        : state;
    default:
      return state;
  }
}

export function cleanupReducer(
  state: CleanupState,
  action: CleanupAction,
): CleanupState {
  switch (action.type) {
    case "searchTyped":
      return { ...state, searchDraft: action.text };
    case "browseChanged":
      // The selection a sent preview froze must stay on screen until it is confirmed or retried.
      if (state.pendingPreview) return state;
      return {
        ...state,
        browse: { ...state.browse, offset: 0, ...action.change },
        selected: {},
        targets: {},
        bulkTarget: undefined,
      };
    case "groupToggled":
      // A sent preview freezes its choices until it is confirmed or retried.
      return state.pendingPreview
        ? state
        : toggleGroup(state, action.group, action.visible);
    case "visiblePageToggled": {
      if (state.pendingPreview) return state;
      const all =
        action.visible.length > 0 &&
        action.visible.every((row) => state.selected[groupId(row.group)]);
      return action.visible
        .filter((row) => Boolean(state.selected[groupId(row.group)]) === all)
        .reduce((next, row) => toggleGroup(next, row, action.visible), state);
    }
    case "targetChosen":
      return {
        ...state,
        targets: { ...state.targets, [action.group]: action.choice },
      };
    case "bulkTargetChosen":
      return { ...state, bulkTarget: action.choice };
    case "reasonTyped":
      return { ...state, reason: action.text };
    case "undoReasonTyped":
      return {
        ...state,
        undoDraft: { operationId: action.operationId, reason: action.text },
      };
    case "itemPageChanged":
      return {
        ...state,
        itemPage: { operationId: action.operationId, offset: action.offset },
      };
    case "dispositionSent":
      return {
        ...state,
        pendingDispositions: {
          ...state.pendingDispositions,
          [action.group]: action.intent,
        },
        request: { kind: "disposition", group: action.group },
        error: undefined,
      };
    case "dispositionSaved":
      return {
        ...state,
        pendingDispositions: without(state.pendingDispositions, action.group),
        selected: without(state.selected, action.group),
      };
    case "previewSent":
      return {
        ...state,
        pendingPreview: action.intent,
        request: { kind: "preview" },
        error: undefined,
      };
    case "previewDiscarded":
      // Only between attempts: a preview in flight settles first.
      return state.pendingPreview && state.request.kind !== "preview"
        ? { ...state, pendingPreview: undefined }
        : state;
    case "previewCaptured":
      return { ...state, pendingPreview: undefined };
    case "stepSent":
      return {
        ...state,
        undoIntents: action.undo
          ? { ...state.undoIntents, [action.operationId]: action.undo }
          : state.undoIntents,
        request: { kind: action.step, operationId: action.operationId },
        error: undefined,
      };
    case "requestFailed":
      return {
        ...(action.failure === "retryable"
          ? state
          : releaseRejectedIntent(state, action.code)),
        request: { kind: "idle" },
        error: { view: action.view, message: action.message },
      };
    case "requestSettled":
      return state.request.kind === "idle"
        ? state
        : { ...state, request: { kind: "idle" } };
    case "operationOpened":
      return state.error ? { ...state, error: undefined } : state;
  }
}

export const isBusy = (state: CleanupState) => state.request.kind !== "idle";

/** The checked groups, in the order the visible page lists them. */
export const selectedRows = (state: CleanupState, visible: Group[]) =>
  visible.filter((row) => state.selected[groupId(row.group)]);

/** Each selected group with its own destination, or the bulk one. `undefined` means not chosen yet. */
export const previewChoices = (state: CleanupState, rows: Group[]) =>
  rows.map((row) => ({
    group: row.group,
    targetCategoryId: (state.targets[groupId(row.group)] ?? state.bulkTarget)
      ?.categoryId,
  }));

/**
 * Groups in the pending preview that a retry can no longer stand behind: gone from the visible
 * page, or with a disposition that changed since they were selected. A retry must resend the
 * exact body, so while any are listed it is refused and the preview can only be discarded.
 */
export const stalePreviewGroups = (state: CleanupState, visible: Group[]) => {
  if (!state.pendingPreview) return [];
  const current = new Map(visible.map((row) => [groupId(row.group), row]));
  return state.pendingPreview.groups.filter(({ group }) => {
    const id = groupId(group);
    const row = current.get(id);
    return (
      !row || row.dispositionVersion !== state.selected[id]?.dispositionVersion
    );
  });
};

export const itemOffsetFor = (state: CleanupState, operationId: string | null) =>
  operationId && state.itemPage?.operationId === operationId
    ? state.itemPage.offset
    : 0;

/** The reason the undo field shows: the frozen one once undo was sent, else what was typed for this operation. */
export const undoReasonFor = (state: CleanupState, operationId: string) =>
  state.undoIntents[operationId]?.reason ??
  (state.undoDraft?.operationId === operationId ? state.undoDraft.reason : "");

export const errorFor = (state: CleanupState, view: string | null) =>
  state.error && state.error.view === view ? state.error.message : "";
