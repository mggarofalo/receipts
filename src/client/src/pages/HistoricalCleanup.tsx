import { useReducer } from "react";
import { Link, useSearchParams } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import type { components } from "@/generated/api";
import { queryKeys } from "@/lib/query-invalidation";
import {
  extractErrorMessage,
  parseProblemDetails,
} from "@/lib/problem-details";
import { useCategoryTaxonomy } from "@/hooks/useCategoryTaxonomy";
import {
  useApplyHistoricalOperation,
  useCancelHistoricalOperation,
  useHistoricalGroups,
  useHistoricalOperation,
  useHistoricalOperationItems,
  useHistoricalOperations,
  useHistoricalOperationSummary,
  usePreviewHistoricalReclassification,
  useSetHistoricalDisposition,
  useUndoHistoricalOperation,
} from "@/hooks/useHistoricalOperations";
import { usePageTitle } from "@/hooks/usePageTitle";
import { CategoryPathPicker } from "@/components/categories/CategoryPathPicker";
import { HistoricalAssistance } from "@/components/categories/HistoricalAssistance";
import { categoryPaths } from "@/lib/category-paths";
import { classifyRequestFailure } from "@/lib/request-failure";
import { formatCurrency } from "@/lib/format";
import {
  cleanupReducer,
  errorFor,
  groupId,
  initialCleanupState,
  isBusy,
  itemOffsetFor,
  MAX_SELECTED_GROUPS,
  previewChoices,
  selectedRows as selectedRowsOf,
  STALE_UNDO_TAXONOMY,
  stalePreviewGroups,
  undoReasonFor,
  type Disposition,
  type DispositionFilter as Filter,
  type Group,
  type GroupSort,
  type OperationStep,
} from "@/lib/historical-cleanup-state";
import { historicalOperationPhase } from "@/lib/historical-operation-state";
import { PageHead } from "@/components/primitives";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

type S = components["schemas"];
type Progress = S["HistoricalProgress"];
const OPERATION_PARAM = "operation";
const message = (error: unknown) =>
  extractErrorMessage(error) ?? "Request failed. Try again.";
const failed = (view: string | null, cause: unknown, suffix = "") => ({
  type: "requestFailed" as const,
  view,
  message: `${message(cause)}${suffix}`,
  failure: classifyRequestFailure(cause),
  code: problemCode(cause),
});
function problemCode(cause: unknown) {
  const code = (parseProblemDetails(cause) as { code?: unknown } | null)?.code;
  return typeof code === "string" ? code : undefined;
}

export function HistoricalCleanup() {
  usePageTitle("Clean up history");
  const cache = useQueryClient();
  const [params, setParams] = useSearchParams();
  // The URL is the only record of which operation is open, so Back and Forward move between them.
  const operationId = params.get(OPERATION_PARAM);
  const [state, dispatch] = useReducer(cleanupReducer, initialCleanupState);
  const { browse, selected, targets, bulkTarget, reason, pendingPreview } =
    state;
  const offset = browse.offset;
  const busy = isBusy(state);
  // A sent preview freezes its page of choices until it is confirmed, rejected or discarded.
  const previewPending = !!pendingPreview;
  const error = errorFor(state, operationId);
  const itemOffset = itemOffsetFor(state, operationId);
  const undoIntent = operationId ? state.undoIntents[operationId] : undefined;
  const undoReason = operationId ? undoReasonFor(state, operationId) : "";
  const taxonomy = useCategoryTaxonomy();
  const groups = useHistoricalGroups({
    offset,
    q: browse.query,
    state: browse.state,
    disposition: browse.disposition,
    sort: browse.sort,
  });
  const operations = useHistoricalOperations();
  const operation = useHistoricalOperation(operationId);
  const summary = useHistoricalOperationSummary(operationId);
  const items = useHistoricalOperationItems(operationId, itemOffset);
  const setGroupDisposition = useSetHistoricalDisposition();
  const previewReclassification = usePreviewHistoricalReclassification();
  const applyOperation = useApplyHistoricalOperation();
  const cancelOperation = useCancelHistoricalOperation();
  const undoOperation = useUndoHistoricalOperation();
  const visible = groups.data?.items ?? [];
  const selectedRows = selectedRowsOf(state, visible);
  const allVisibleSelected =
    visible.length > 0 && selectedRows.length === visible.length;
  const revision = taxonomy.data;
  const captured = summary.data;
  const paths = revision ? categoryPaths(revision.nodes) : [];
  const choices = previewChoices(state, selectedRows);
  const stalePreview = stalePreviewGroups(state, visible);
  const canCapture =
    !!revision &&
    !!reason.trim() &&
    choices.length > 0 &&
    choices.every((choice) => choice.targetCategoryId !== undefined);

  function chooseOperation(id: string | null) {
    setParams((current) => {
      const next = new URLSearchParams(current);
      if (id) next.set(OPERATION_PARAM, id);
      else next.delete(OPERATION_PARAM);
      return next;
    });
    dispatch({ type: "operationOpened" });
  }
  function toggle(row: Group) {
    dispatch({ type: "groupToggled", group: row, visible });
  }
  async function setDisposition(row: Group, value: Disposition["disposition"]) {
    const key = groupId(row.group);
    // Preserve this exact request after a timeout; changing the action requires a fresh read.
    const intent = state.pendingDispositions[key] ?? {
      group: row.group,
      disposition: value,
      expectedVersion: row.dispositionVersion,
      operationId: crypto.randomUUID(),
    };
    dispatch({ type: "dispositionSent", group: key, intent });
    try {
      const data = await setGroupDisposition.mutateAsync(intent);
      if (!data) throw new Error("Disposition unavailable");
      dispatch({ type: "dispositionSaved", group: key });
      await groups.refetch();
      dispatch({ type: "requestSettled" });
    } catch (cause) {
      dispatch(failed(null, cause));
    }
  }
  async function preview() {
    if (pendingPreview ? stalePreview.length > 0 : !canCapture) return;
    const intent = pendingPreview ?? {
      operationId: crypto.randomUUID(),
      taxonomyRevisionId: revision!.id,
      reason: reason.trim(),
      groups: choices as S["HistoricalGroupChoiceBody"][],
    };
    dispatch({ type: "previewSent", intent });
    try {
      const data = await previewReclassification.mutateAsync(intent);
      if (!data) throw new Error("Preview unavailable");
    } catch (cause) {
      dispatch(failed(null, cause));
      return;
    }
    dispatch({ type: "previewCaptured" });
    dispatch({ type: "requestSettled" });
    chooseOperation(intent.operationId);
    void cache.invalidateQueries({ queryKey: queryKeys.historicalOperations });
  }
  async function advance(step: OperationStep) {
    if (!operationId) return;
    let undo: S["HistoricalUndoBody"] | undefined;
    if (step === "undo") {
      undo =
        undoIntent ??
        (revision && undoReason.trim()
          ? {
              taxonomyRevisionId: revision.id,
              reason: undoReason.trim(),
              limit: 100,
            }
          : undefined);
      if (!undo) return;
    }
    dispatch({ type: "stepSent", step, operationId, undo });
    try {
      let progress: Progress | undefined;
      if (step === "apply") {
        progress = await applyOperation.mutateAsync(operationId);
      } else if (step === "cancel") {
        progress = await cancelOperation.mutateAsync(operationId);
      } else {
        progress = await undoOperation.mutateAsync({
          id: operationId,
          body: undo!,
        });
      }
      if (!progress) throw new Error("Progress unavailable");
      cache.setQueryData(queryKeys.historicalOperation(operationId), progress);
      await Promise.all([
        cache.invalidateQueries({ queryKey: queryKeys.historicalOperations }),
        cache.invalidateQueries({
          queryKey: queryKeys.historicalOperationItems(operationId),
        }),
      ]);
      dispatch({ type: "requestSettled" });
    } catch (cause) {
      const failure = failed(
        operationId,
        cause,
        " Refresh progress before retrying.",
      );
      dispatch(failure);
      // The undo was refused before it froze anything; the next one needs the current revision.
      if (failure.code === STALE_UNDO_TAXONOMY) void taxonomy.refetch();
    }
  }

  return (
    <div className="mx-auto max-w-5xl space-y-6 pb-12">
      <PageHead title="Clean up history" />
      <p className="text-sm text-muted-foreground">
        Review exact purchase groups and choose where their saved assignments
        should go. Changes happen only when you apply a captured preview.
      </p>
      <Link className="text-sm text-primary underline" to="/categories">
        Back to categories
      </Link>
      {error && (
        <div
          role="alert"
          className="rounded-md border border-destructive p-3 text-sm"
        >
          {error}{" "}
          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              void groups.refetch();
              if (operationId) void operation.refetch();
            }}
          >
            Refresh
          </Button>
        </div>
      )}
      {operationId && (
        <section
          aria-label="Current operation"
          className="space-y-3 rounded-lg border p-4"
        >
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2 className="text-lg font-semibold">Captured operation</h2>
            <Button variant="outline" onClick={() => chooseOperation(null)}>
              Back to groups
            </Button>
          </div>
          <p className="break-all text-xs text-muted-foreground">
            Operation ID: {operationId}
          </p>
          {operation.isPending && <p role="status">Loading operation…</p>}
          {operation.isError && (
            <p role="alert">
              {message(operation.error)}{" "}
              <Button
                variant="outline"
                onClick={() => void operation.refetch()}
              >
                Retry
              </Button>
            </p>
          )}
          {summary.isPending && <p role="status">Loading captured choices…</p>}
          {summary.isError && (
            <p role="alert">
              {message(summary.error)}{" "}
              <Button variant="outline" onClick={() => void summary.refetch()}>
                Retry captured choices
              </Button>
            </p>
          )}
          {operation.data && (
            <>
              <p className="font-medium">{operation.data.state}</p>
              <p className="text-sm">
                {operation.data.applied} applied · {operation.data.conflicted}{" "}
                conflicted · {operation.data.skipped} skipped ·{" "}
                {operation.data.pending} pending of {operation.data.total}
              </p>
              <p className="text-sm">
                {operation.data.undone} undone · {operation.data.undoConflicted}{" "}
                undo conflicts · {operation.data.undoSkipped} undo skipped
              </p>
              {captured && (
                <div className="rounded-md border p-3">
                  <h3 className="text-sm font-medium">
                    Captured choices ({captured.groups.length} groups)
                  </h3>
                  <p className="mt-2 text-sm">Reason: {captured.reason}</p>
                  <ul className="mt-2 space-y-1 text-sm">
                    {captured.groups.map((choice) => (
                      <li key={groupId(choice.group)} className="break-words">
                        {choice.group.store} · {choice.group.rawDescription} ·{" "}
                        {choice.group.itemCode ?? "No code"} →{" "}
                        {choice.targetCategoryId === null
                          ? "Unclassified"
                          : `${choice.targetCategoryId} (captured ID; ${
                              paths.find(
                                (entry) =>
                                  entry.node.id === choice.targetCategoryId,
                              )?.label ?? "current label unavailable"
                            }${
                              paths.some(
                                (entry) =>
                                  entry.node.id === choice.targetCategoryId,
                              )
                                ? ", current label"
                                : ""
                            })`}
                      </li>
                    ))}
                  </ul>
                </div>
              )}
              {items.isPending && <p role="status">Loading preview items…</p>}
              {items.isError && (
                <p role="alert">
                  {message(items.error)}{" "}
                  <Button
                    variant="outline"
                    onClick={() => void items.refetch()}
                  >
                    Retry items
                  </Button>
                </p>
              )}
              {items.data && (
                <details open={operation.data.state === "preview"}>
                  <summary className="cursor-pointer text-sm">
                    Review item evidence ({items.data.items.length} shown on
                    this page)
                  </summary>
                  <ul className="mt-2 max-h-72 space-y-2 overflow-auto text-sm">
                    {items.data.items.map(
                      ({ item, state, reason: itemReason }) => (
                        <li
                          key={item.itemId}
                          className="rounded border p-2 break-words"
                        >
                          {item.group.store} · {item.group.rawDescription} ·{" "}
                          {item.group.itemCode ?? "No code"}
                          <br />
                          {state}
                          {itemReason ? ` · ${itemReason}` : ""}
                        </li>
                      ),
                    )}
                  </ul>
                  <div className="mt-2 flex gap-2">
                    <Button
                      variant="outline"
                      size="sm"
                      disabled={itemOffset === 0}
                      onClick={() =>
                        dispatch({
                          type: "itemPageChanged",
                          operationId,
                          offset: Math.max(0, Number(itemOffset) - 100),
                        })
                      }
                    >
                      Previous items
                    </Button>
                    <Button
                      variant="outline"
                      size="sm"
                      disabled={items.data.nextOffset === null}
                      onClick={() =>
                        dispatch({
                          type: "itemPageChanged",
                          operationId,
                          offset: items.data!.nextOffset!,
                        })
                      }
                    >
                      Next items
                    </Button>
                  </div>
                </details>
              )}
              <div className="flex flex-wrap gap-2">
                {historicalOperationPhase(operation.data.state).next ===
                  "apply" && (
                  <>
                    <Button
                      disabled={
                        busy ||
                        !captured ||
                        Number(operation.data.pending) === 0
                      }
                      onClick={() => void advance("apply")}
                    >
                      Apply next 100
                    </Button>
                    <Button
                      variant="outline"
                      disabled={busy}
                      onClick={() => void advance("cancel")}
                    >
                      Cancel remaining
                    </Button>
                  </>
                )}
                {historicalOperationPhase(operation.data.state).next ===
                  "undo" && (
                  <div className="flex flex-wrap items-end gap-2">
                    <div>
                      <Label htmlFor="undo-reason">Undo reason</Label>
                      <Input
                        id="undo-reason"
                        value={undoReason}
                        onChange={(e) =>
                          dispatch({
                            type: "undoReasonTyped",
                            operationId,
                            text: e.target.value,
                          })
                        }
                        disabled={!!undoIntent}
                      />
                    </div>
                    <Button
                      variant="outline"
                      disabled={
                        busy ||
                        (!undoIntent && (!revision || !undoReason.trim()))
                      }
                      onClick={() => void advance("undo")}
                    >
                      Undo next 100 conditionally
                    </Button>
                  </div>
                )}
                {historicalOperationPhase(operation.data.state).next ===
                  "none" && (
                  <p className="text-sm text-muted-foreground">
                    This operation is fully undone. Nothing is left to apply
                    or undo.
                  </p>
                )}
                <Button
                  variant="ghost"
                  disabled={busy}
                  onClick={() => {
                    void operation.refetch();
                    void items.refetch();
                  }}
                >
                  Refresh progress
                </Button>
              </div>
            </>
          )}
        </section>
      )}
      {!operationId && (
        <section aria-label="Purchase groups" className="space-y-4">
          <div className="flex flex-wrap items-end gap-3">
            <form
              className="flex min-w-52 flex-1 gap-2"
              onSubmit={(event) => {
                event.preventDefault();
                dispatch({
                  type: "browseChanged",
                  change: { query: state.searchDraft },
                });
              }}
            >
              <div className="flex-1">
                <Label htmlFor="group-search">Search groups</Label>
                <Input
                  id="group-search"
                  value={state.searchDraft}
                  onChange={(event) =>
                    dispatch({ type: "searchTyped", text: event.target.value })
                  }
                />
              </div>
              <Button
                type="submit"
                variant="outline"
                className="self-end"
                disabled={previewPending}
              >
                Search
              </Button>
            </form>
            <label className="text-sm">
              State
              <select
                aria-label="State"
                disabled={previewPending}
                className="block h-9 rounded-md border bg-background px-2"
                value={browse.state}
                onChange={(event) =>
                  dispatch({
                    type: "browseChanged",
                    change: { state: event.target.value },
                  })
                }
              >
                {["All", "Conflict", "Broad", "Unresolved", "Unassigned"].map(
                  (value) => (
                    <option key={value}>{value}</option>
                  ),
                )}
              </select>
            </label>
            <label className="text-sm">
              Disposition
              <select
                aria-label="Disposition"
                disabled={previewPending}
                className="block h-9 rounded-md border bg-background px-2"
                value={browse.disposition}
                onChange={(event) =>
                  dispatch({
                    type: "browseChanged",
                    change: { disposition: event.target.value as Filter },
                  })
                }
              >
                {(["visible", "all", "later", "leaveAsIs"] as Filter[]).map(
                  (value) => (
                    <option key={value} value={value}>
                      {
                        {
                          visible: "Visible",
                          all: "All",
                          later: "Later",
                          leaveAsIs: "Leave as is",
                        }[value]
                      }
                    </option>
                  ),
                )}
              </select>
            </label>
            <label className="text-sm">
              Order groups
              <select
                aria-label="Order groups"
                disabled={previewPending}
                className="block h-9 max-w-full rounded-md border bg-background px-2"
                value={browse.sort}
                onChange={(event) =>
                  dispatch({
                    type: "browseChanged",
                    change: { sort: event.target.value as GroupSort },
                  })
                }
              >
                <option value="mostPurchases">Most purchases</option>
                <option value="largestAmount">Largest amount (USD)</option>
              </select>
            </label>
          </div>
          {groups.isPending && <p role="status">Loading purchase groups…</p>}
          {groups.isError && (
            <p role="alert">
              {message(groups.error)}{" "}
              <Button variant="outline" onClick={() => void groups.refetch()}>
                Retry groups
              </Button>
            </p>
          )}
          {groups.data && (
            <>
              <div className="flex flex-wrap items-center justify-between gap-2 text-sm">
                <p>
                  {groups.data.totalGroups} groups · showing{" "}
                  {visible.length ? offset + 1 : 0}–{offset + visible.length}
                </p>
                <label className="flex items-center gap-2">
                  <input
                    type="checkbox"
                    checked={allVisibleSelected}
                    disabled={!!pendingPreview}
                    onChange={() =>
                      dispatch({ type: "visiblePageToggled", visible })
                    }
                  />{" "}
                  Select visible page
                </label>
              </div>
              {visible.length === 0 && <p>No groups match these filters.</p>}
              <ul className="space-y-3">
                {visible.map((row) => {
                  const id = groupId(row.group);
                  const pendingDisposition = state.pendingDispositions[id];
                  return (
                    <li key={id} className="rounded-lg border p-4">
                      <div className="flex items-start gap-3">
                        <input
                          type="checkbox"
                          aria-label={`Select ${row.group.rawDescription} at ${row.group.store}`}
                          checked={!!selected[id]}
                          disabled={
                            !!pendingPreview ||
                            (!selected[id] &&
                              selectedRows.length >= MAX_SELECTED_GROUPS)
                          }
                          onChange={() => toggle(row)}
                          className="mt-1"
                        />
                        <div className="min-w-0 flex-1">
                          <h3 className="font-medium break-words">
                            {row.group.rawDescription}
                          </h3>
                          <p className="text-sm text-muted-foreground break-words">
                            {row.group.store} ·{" "}
                            {row.group.itemCode ?? "No code"} ·{" "}
                            {row.purchaseCount} purchases
                          </p>
                          <p className="text-sm text-muted-foreground">
                            USD impact:{" "}
                            {formatCurrency(
                              row.impactAmount,
                              row.impactCurrency,
                            )}
                          </p>
                          <p className="mt-1 text-xs text-muted-foreground">
                            {[
                              row.conflict && "Conflict",
                              row.migratedBroad && "Broad",
                              row.unresolved && "Unresolved",
                              row.unassigned && "Unassigned",
                            ]
                              .filter(Boolean)
                              .join(" · ") || "Other"}
                          </p>
                          <p className="mt-1 text-xs">
                            Current:{" "}
                            {row.currentCategories
                              .map(
                                (category) =>
                                  `${category.path ?? "Unclassified"} (${category.purchaseCount})`,
                              )
                              .join(", ") || "Unclassified"}
                          </p>
                          <div className="mt-2 flex flex-wrap gap-2">
                            {pendingDisposition ? (
                              <Button
                                size="sm"
                                variant="outline"
                                disabled={busy || previewPending}
                                onClick={() =>
                                  void setDisposition(
                                    row,
                                    pendingDisposition.disposition,
                                  )
                                }
                              >
                                Retry{" "}
                                {pendingDisposition.disposition === "later"
                                  ? "Later"
                                  : pendingDisposition.disposition ===
                                      "leaveAsIs"
                                    ? "Leave as is"
                                    : "reopen"}
                              </Button>
                            ) : row.disposition ? (
                              <Button
                                size="sm"
                                variant="outline"
                                disabled={busy || previewPending}
                                onClick={() => void setDisposition(row, null)}
                              >
                                Reopen
                              </Button>
                            ) : (
                              <>
                                <Button
                                  size="sm"
                                  variant="outline"
                                  disabled={busy || previewPending}
                                  onClick={() =>
                                    void setDisposition(row, "later")
                                  }
                                >
                                  Later
                                </Button>
                                <Button
                                  size="sm"
                                  variant="outline"
                                  disabled={busy || previewPending}
                                  onClick={() =>
                                    void setDisposition(row, "leaveAsIs")
                                  }
                                >
                                  Leave as is
                                </Button>
                              </>
                            )}
                          </div>
                        </div>
                      </div>
                    </li>
                  );
                })}
              </ul>
              <div className="flex gap-2">
                <Button
                  variant="outline"
                  disabled={previewPending || offset === 0}
                  onClick={() =>
                    dispatch({
                      type: "browseChanged",
                      change: { offset: Math.max(0, offset - 25) },
                    })
                  }
                >
                  Previous
                </Button>
                <Button
                  variant="outline"
                  disabled={previewPending || groups.data.nextOffset === null}
                  onClick={() =>
                    dispatch({
                      type: "browseChanged",
                      change: { offset: groups.data!.nextOffset! },
                    })
                  }
                >
                  Next
                </Button>
              </div>
            </>
          )}
          {(selectedRows.length > 0 || previewPending) && (
            <div className="space-y-3 rounded-lg border p-4">
              <h2 className="font-semibold">
                Selected groups ({selectedRows.length}/{MAX_SELECTED_GROUPS})
              </h2>
              <p className="text-sm text-muted-foreground">
                Only selected groups on this page are included. A bulk category
                fills groups without an individual choice.
              </p>
              <div>
                <Label>Bulk destination</Label>
                <CategoryPathPicker
                  aria-label="Bulk destination"
                  revision={revision}
                  value={bulkTarget}
                  disabled={!!pendingPreview}
                  onValueChange={(choice) =>
                    dispatch({ type: "bulkTargetChosen", choice })
                  }
                  loading={taxonomy.isPending}
                  error={taxonomy.isError}
                />
              </div>
              <ul className="space-y-3">
                {selectedRows.map((row) => {
                  const id = groupId(row.group);
                  return (
                    <li
                      key={id}
                      className="flex flex-col gap-2 border-t pt-3 sm:flex-row sm:items-center"
                    >
                      <span className="min-w-0 flex-1 break-words text-sm">
                        {row.group.rawDescription} · {row.group.store}
                      </span>
                      <div className="min-w-48 flex-1">
                        <CategoryPathPicker
                          aria-label={`Destination for ${row.group.rawDescription}`}
                          revision={revision}
                          value={targets[id]}
                          disabled={!!pendingPreview}
                          onValueChange={(choice) =>
                            dispatch({ type: "targetChosen", group: id, choice })
                          }
                          loading={taxonomy.isPending}
                          error={taxonomy.isError}
                        />
                      </div>
                      <Button
                        size="sm"
                        variant="ghost"
                        disabled={!!pendingPreview}
                        onClick={() => toggle(row)}
                      >
                        Remove
                      </Button>
                    </li>
                  );
                })}
              </ul>
              <div>
                <Label htmlFor="cleanup-reason">
                  Reason for reclassification
                </Label>
                <Input
                  id="cleanup-reason"
                  value={reason}
                  disabled={!!pendingPreview}
                  onChange={(event) =>
                    dispatch({ type: "reasonTyped", text: event.target.value })
                  }
                />
              </div>
              <div className="flex flex-wrap gap-2">
                <Button
                  disabled={
                    busy ||
                    (pendingPreview ? stalePreview.length > 0 : !canCapture)
                  }
                  onClick={() => void preview()}
                >
                  {pendingPreview
                    ? "Retry server preview"
                    : "Capture server preview"}
                </Button>
                {pendingPreview && (
                  <Button
                    variant="outline"
                    disabled={busy}
                    onClick={() => dispatch({ type: "previewDiscarded" })}
                  >
                    Discard preview
                  </Button>
                )}
              </div>
              {pendingPreview && (
                <p className="text-xs">
                  Retry uses the same operation ID and choices:{" "}
                  {pendingPreview.operationId}. If the server did capture it,
                  it appears under Recent operations even after you discard.
                </p>
              )}
              {stalePreview.length > 0 && (
                <p role="alert" className="text-sm">
                  {stalePreview.length === 1
                    ? "1 group in this preview has"
                    : `${stalePreview.length} groups in this preview have`}{" "}
                  changed or left this page, so it cannot be retried as sent.
                  Discard it and capture a new preview.
                </p>
              )}
            </div>
          )}
        </section>
      )}
      {!operationId && (
        <HistoricalAssistance selected={selectedRows} revisionId={revision?.id} />
      )}
      <section className="space-y-2">
        <h2 className="text-lg font-semibold">Recent operations</h2>
        {operations.isPending && <p role="status">Loading operations…</p>}
        {operations.isError && (
          <p role="alert">
            {message(operations.error)}{" "}
            <Button variant="outline" onClick={() => void operations.refetch()}>
              Retry operations
            </Button>
          </p>
        )}
        {operations.data?.items.length === 0 && (
          <p className="text-sm">No operations yet.</p>
        )}
        <ul className="space-y-2">
          {operations.data?.items.map((entry) => (
            <li key={entry.operationId}>
              <button
                className="w-full rounded-md border p-3 text-left hover:bg-muted"
                onClick={() => chooseOperation(entry.operationId)}
              >
                <span className="font-medium">{entry.state}</span>
                <span className="ml-2 text-sm">
                  {entry.progress.applied}/{entry.progress.total} applied ·{" "}
                  {entry.progress.pending} pending
                </span>
                <span className="block break-all text-xs text-muted-foreground">
                  {entry.operationId}
                </span>
              </button>
            </li>
          ))}
        </ul>
      </section>
    </div>
  );
}
