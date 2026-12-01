import { useMemo, useState } from "react";
import { Link, useSearchParams } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import type { components } from "@/generated/api";
import { useCategoryTaxonomy } from "@/hooks/useCategoryTaxonomy";
import {
  useCategoryAssistanceStatus,
  useCategoryAssistanceSuggestion,
  useCategoryAssistanceSuggestions,
  useDecideSuggestion,
  useSaveSuggestionReviewPreference,
  useSuggestionEligibleItems,
  useSuggestionReviewPreference,
  type SuggestionDecision,
} from "@/hooks/useCategoryAssistance";
import { usePageTitle } from "@/hooks/usePageTitle";
import { usePermission } from "@/hooks/usePermission";
import { useAuth } from "@/hooks/useAuth";
import { queryKeys } from "@/lib/query-invalidation";
import { extractErrorMessage } from "@/lib/problem-details";
import { suggestionsAvailable } from "@/lib/category-assistance-status";
import { categoryPaths } from "@/lib/category-paths";
import { CategoryPathPicker } from "@/components/categories/CategoryPathPicker";
import { assistanceSuggestions } from "@/lib/assistance-candidates";
import {
  canChangeReview,
  canRefresh,
  canRetryReview,
  canStartDecision,
  decisionInputsLocked,
  isDecided,
  retryableDecision,
  retryableReview,
  type Notice,
} from "@/lib/suggestion-card-state";
import { useSuggestionCardMachine } from "@/hooks/useSuggestionCardMachine";
import { formatCurrency, formatDateTime } from "@/lib/format";
import { RememberCategoryControl } from "@/components/categories/RememberCategory";
import { AutomaticClassificationActivity } from "@/components/categories/AutomaticClassificationActivity";
import { PageHead } from "@/components/primitives";
import { Button } from "@/components/ui/button";

type Suggestion = components["schemas"]["CategoryAssistanceSuggestionRead"];
type ReviewPreference =
  components["schemas"]["CategoryAssistanceReviewPreference"];
type ReviewState = ReviewPreference["state"];
type ReviewFilter = ReviewState | "all";
type PendingRemember = {
  attemptId: string;
  source: Suggestion["source"];
  categoryId: string;
  affectedItemCount: number;
  savedAt: string;
};

function storageKey(userId: string) {
  return `receipts:classification:pending-remember:${userId}`;
}

function readPending(userId?: string): PendingRemember[] {
  if (!userId) return [];
  try {
    const parsed: unknown = JSON.parse(
      window.sessionStorage.getItem(storageKey(userId)) ?? "[]",
    );
    if (!Array.isArray(parsed)) return [];
    return parsed.filter(
      (entry): entry is PendingRemember =>
        !!entry &&
        typeof entry === "object" &&
        typeof entry.attemptId === "string" &&
        typeof entry.categoryId === "string" &&
        typeof entry.affectedItemCount === "number" &&
        typeof entry.savedAt === "string" &&
        !!entry.source &&
        typeof entry.source.location === "string" &&
        typeof entry.source.description === "string",
    );
  } catch {
    return [];
  }
}

export function ClassificationWorkspace() {
  usePageTitle("Classification");
  const { isAdmin } = usePermission();
  const { user } = useAuth();
  const userId = user?.userId;
  const [pendingRemember, setPendingRemember] = useState<{
    userId?: string;
    entries: PendingRemember[];
  }>(() => ({ userId, entries: readPending(userId) }));
  const visiblePending = userId
    ? pendingRemember.userId === userId
      ? pendingRemember.entries
      : readPending(userId)
    : [];
  // A provider can be unavailable while a saved classification still needs a
  // separate, manual mapping decision.
  function addPending(entry: PendingRemember) {
    if (!userId) return;
    const next = [
      ...readPending(userId).filter((row) => row.attemptId !== entry.attemptId),
      entry,
    ];
    try {
      window.sessionStorage.setItem(storageKey(userId), JSON.stringify(next));
    } catch {
      /* Keep the current tab's completion reachable. */
    }
    setPendingRemember({ userId, entries: next });
  }
  function removePending(attempt: string) {
    if (!userId) return;
    const next = readPending(userId).filter((row) => row.attemptId !== attempt);
    try {
      window.sessionStorage.setItem(storageKey(userId), JSON.stringify(next));
    } catch {
      /* Keep UI usable when storage is unavailable. */
    }
    setPendingRemember({ userId, entries: next });
  }
  const [params, setParams] = useSearchParams();
  const offset = Math.max(0, Number(params.get("offset")) || 0);
  const attemptId = params.get("attempt");
  const reviewParam = params.get("review");
  const review: ReviewFilter =
    reviewParam === "later" ||
    reviewParam === "left_as_is" ||
    reviewParam === "all"
      ? reviewParam
      : "active";
  function navigateReview(next: ReviewFilter, nextOffset = 0) {
    setParams(
      next === "active"
        ? { offset: String(nextOffset) }
        : { review: next, offset: String(nextOffset) },
    );
  }
  const status = useCategoryAssistanceStatus();
  // A failed background refetch keeps cached-ready cards mounted, so an
  // unconfirmed decision keeps its operation for retry.
  const available = suggestionsAvailable(status.data);
  const suggestions = useCategoryAssistanceSuggestions({
    userId,
    review,
    offset,
    enabled: available && !attemptId,
  });
  const directSuggestion = useCategoryAssistanceSuggestion(
    attemptId,
    userId,
    available && !!attemptId,
  );
  const taxonomy = useCategoryTaxonomy(available);

  return (
    <div className="space-y-6">
      <PageHead title="Classification" />
      <p>
        {available
          ? "Review suggestions or browse categories."
          : "Browse categories and classify receipts."}
      </p>
      <nav
        aria-label="Classification workspace"
        className="flex flex-wrap items-center gap-3 text-sm"
      >
        {available && (
          <span aria-current="page" className="font-semibold">
            Suggestions
          </span>
        )}
        <Link className="underline" to="/categories">
          Browse categories
        </Link>
        {isAdmin() && (
          <>
            <Link className="underline" to="/categories/cleanup">
              Clean up history
            </Link>
            <Link className="underline" to="/admin/category-assistance">
              Assistance settings
            </Link>
          </>
        )}
      </nav>
      <AutomaticClassificationActivity />
      {visiblePending.length > 0 && (
        <section
          aria-label="Completed classifications awaiting future mapping"
          className="space-y-3"
        >
          <h2 className="font-semibold">Completed classifications</h2>
          {visiblePending.map((entry) => (
            <article
              key={entry.attemptId}
              className="rounded-lg border p-4 space-y-2"
            >
              <p>
                {entry.affectedItemCount} item(s) classified on{" "}
                {formatDateTime(entry.savedAt)}.
              </p>
              <p>
                Saved category: {entry.categoryId}. This records the completed
                decision; receipt categories may have changed since then.
              </p>
              <p>
                Exact source: {entry.source.description} at{" "}
                {entry.source.location}
                {entry.source.itemCode ? ` · ${entry.source.itemCode}` : ""}.
              </p>
              <p>
                Optionally remember this category for future exact matches. This
                is a separate manual mapping action.
              </p>
              <RememberCategoryControl
                source={entry.source}
                preferredCategoryId={entry.categoryId}
                confirmDifferentMapping
                onSaved={() => removePending(entry.attemptId)}
              />
              <Button
                variant="outline"
                onClick={() => removePending(entry.attemptId)}
              >
                Skip remembering
              </Button>
            </article>
          ))}
        </section>
      )}
      {status.isPending && <p role="status">Checking category assistance…</p>}
      {status.isError && (
        <div role="alert" className="space-y-2">
          <p>
            Category assistance status could not be loaded. Manual categories
            remain available.
          </p>
          <Button variant="outline" onClick={() => void status.refetch()}>
            Retry
          </Button>
        </div>
      )}
      {status.data &&
        status.data.capability !== "unavailable" &&
        !available && (
          <p role="status">
            Category suggestions are unavailable. You can still browse
            categories and classify receipts manually.
          </p>
        )}
      {available && (
        <>
          {!attemptId && (
            <nav aria-label="Review state" className="flex flex-wrap gap-2">
              {(
                [
                  ["active", "Active"],
                  ["later", "Later"],
                  ["left_as_is", "Left as is"],
                  ["all", "All"],
                ] as const
              ).map(([value, label]) => (
                <Button
                  key={value}
                  variant={review === value ? "default" : "outline"}
                  aria-current={review === value ? "page" : undefined}
                  onClick={() => navigateReview(value)}
                >
                  {label}
                </Button>
              ))}
            </nav>
          )}
          {attemptId && (
            <Link className="underline" to="/classification">
              All suggestions
            </Link>
          )}
          {(attemptId ? directSuggestion : suggestions).isPending && (
            <p role="status">Loading suggestions…</p>
          )}
          {(attemptId ? directSuggestion : suggestions).isError && (
            <div role="alert" className="space-y-2">
              <p>
                {extractErrorMessage(
                  attemptId ? directSuggestion.error : suggestions.error,
                ) ?? "Could not load suggestions."}
              </p>
              <Button
                variant="outline"
                onClick={() =>
                  void (attemptId ? directSuggestion : suggestions).refetch()
                }
              >
                Retry
              </Button>
            </div>
          )}
          {!attemptId && suggestions.data?.items.length === 0 && (
            <p>
              No suggestions in{" "}
              {review === "left_as_is" ? "Left as is" : review}.
            </p>
          )}
          <div className="space-y-3">
            {(attemptId
              ? directSuggestion.data
                ? [directSuggestion.data]
                : []
              : (suggestions.data?.items ?? [])
            ).map((item) => (
              <SuggestionCard
                key={`${userId}:${item.attemptId}`}
                item={item}
                userId={userId}
                taxonomy={taxonomy}
                initiallyOpen={!!attemptId}
                direct={!!attemptId}
                onAccepted={addPending}
              />
            ))}
          </div>
          {!attemptId && suggestions.data && suggestions.data.total > 25 && (
            <div className="flex gap-2">
              <Button
                variant="outline"
                disabled={offset === 0}
                onClick={() => navigateReview(review, Math.max(0, offset - 25))}
              >
                Previous
              </Button>
              <Button
                variant="outline"
                disabled={offset + 25 >= suggestions.data.total}
                onClick={() => navigateReview(review, offset + 25)}
              >
                Next
              </Button>
            </div>
          )}
        </>
      )}
    </div>
  );
}

function SuggestionCard({
  item,
  userId,
  taxonomy,
  initiallyOpen,
  direct,
  onAccepted,
}: {
  item: Suggestion;
  userId?: string;
  taxonomy: ReturnType<typeof useCategoryTaxonomy>;
  initiallyOpen: boolean;
  direct: boolean;
  onAccepted: (entry: PendingRemember) => void;
}) {
  const cache = useQueryClient();
  const [open, setOpen] = useState(initiallyOpen);
  const [offset, setOffset] = useState(0);
  const [state, send] = useSuggestionCardMachine();
  const { selected, excludedSelected, choice, decision, review } = state;
  const inputsLocked = decisionInputsLocked(state);
  const reviewLocked = !canChangeReview(state);
  const preference = useSuggestionReviewPreference(
    item.attemptId,
    userId,
    open,
  );
  const eligible = useSuggestionEligibleItems(
    item.attemptId,
    userId,
    offset,
    open && item.isCurrent,
  );
  const saveReviewPreference = useSaveSuggestionReviewPreference(
    item.attemptId,
  );
  const decideSuggestion = useDecideSuggestion(item.attemptId);
  const proposed =
    taxonomy.data && item.proposedPath.length > 0
      ? categoryPaths(taxonomy.data.nodes).find(
          (row) =>
            row.node.id === item.proposedPath.at(-1) &&
            row.path.map((node) => node.id).join("/") ===
              item.proposedPath.join("/"),
        )
      : undefined;
  const suggestions = useMemo(() => assistanceSuggestions(item), [item]);
  const selectedChoice =
    choice ??
    (proposed && taxonomy.data
      ? {
          categoryId: proposed.node.id,
          taxonomyRevisionId: taxonomy.data.id,
          path: proposed.path,
        }
      : undefined);
  const retryDecision = retryableDecision(state);
  const canAccept =
    item.isCurrent &&
    canStartDecision(state, "accept") &&
    review.phase === "idle" &&
    preference.isSuccess &&
    (retryDecision?.kind === "accept" ||
      (selected.length > 0 &&
        selected.length <= 100 &&
        selected.every((id) =>
          eligible.data?.items.some((receiptItem) => receiptItem.id === id),
        ) &&
        !!selectedChoice?.categoryId &&
        selectedChoice.taxonomyRevisionId === taxonomy.data?.id));
  const canDismiss = canStartDecision(state, "dismiss");

  async function refreshReview() {
    // The reducer, not the rendered state, decides: two clicks can land
    // before a re-render, and only the accepted one may touch the network.
    if (!send({ type: "refreshStarted" })) return;
    try {
      await cache.refetchQueries(
        {
          queryKey: direct
            ? queryKeys.categoryAssistanceSuggestionDetails
            : queryKeys.categoryAssistanceSuggestionLists,
        },
        { throwOnError: true },
      );
      await eligible.refetch({ throwOnError: true });
      await preference.refetch({ throwOnError: true });
      await taxonomy.refetch({ throwOnError: true });
      send({ type: "refreshSucceeded" });
    } catch (error) {
      send({
        type: "refreshFailed",
        text: extractErrorMessage(error) ?? "Could not refresh. Try again.",
      });
    }
  }

  async function saveReview(next?: {
    state: ReviewState;
    excludedItemIds: string[];
  }) {
    const retry = retryableReview(state);
    if (!preference.data) return;
    // A new choice starts a new operation; no choice means resend the
    // unconfirmed one unchanged.
    const request = next
      ? canChangeReview(state)
        ? {
            operationId: crypto.randomUUID(),
            expectedRevision: preference.data.revision,
            state: next.state,
            excludedItemIds: next.excludedItemIds,
          }
        : undefined
      : canRetryReview(state)
        ? retry
        : undefined;
    if (!request) return;
    if (!send({ type: "reviewStarted", request })) return;
    try {
      const result = await saveReviewPreference.mutateAsync(request);
      if (result.error || !result.data) {
        send({
          type: "reviewFailed",
          conflict: result.response.status === 409,
          text:
            extractErrorMessage(result.error) ??
            "Could not confirm review preference. Retry uses the same operation.",
        });
        return;
      }
      // A replay may return an older response. Read the actual current state.
      await preference.refetch({ throwOnError: true });
      await cache.invalidateQueries({
        queryKey: queryKeys.categoryAssistanceSuggestionLists,
      });
      await cache.invalidateQueries({
        queryKey: queryKeys.categoryAssistanceSuggestion(item.attemptId),
      });
      await cache.invalidateQueries({
        queryKey: queryKeys.categoryAssistanceItems(item.attemptId),
      });
      send({ type: "reviewSucceeded" });
    } catch (error) {
      send({
        type: "reviewFailed",
        conflict: false,
        text:
          extractErrorMessage(error) ??
          "Could not confirm review preference. Retry uses the same operation.",
      });
    }
  }

  async function decide(kind: SuggestionDecision["kind"]) {
    if (kind === "accept" ? !canAccept : !canDismiss) return;
    const request: SuggestionDecision =
      retryDecision ??
      (kind === "dismiss"
        ? { kind, body: { operationId: crypto.randomUUID() } }
        : {
            kind,
            body: {
              operationId: crypto.randomUUID(),
              expectedTaxonomyRevision: taxonomy.data!.id,
              itemIds: selected,
              categoryId: selectedChoice!.categoryId,
            },
          });
    if (!send({ type: "decisionStarted", request })) return;
    let saved: { affectedItemIds: string[]; categoryId?: string | null };
    try {
      const result = await decideSuggestion.mutateAsync(request);
      if (result.error || !result.data) {
        send({
          type: "decisionFailed",
          conflict: result.response.status === 409,
          text:
            extractErrorMessage(result.error) ??
            "Decision could not be saved. Retry uses the same operation.",
        });
        return;
      }
      saved = result.data;
    } catch (error) {
      send({
        type: "decisionFailed",
        conflict: false,
        text:
          extractErrorMessage(error) ??
          "Decision could not be saved. Retry uses the same operation.",
      });
      return;
    }
    // The decision is durable from here; cache refreshes cannot undo it.
    send({
      type: "decisionSucceeded",
      kind: request.kind,
      categoryId: saved.categoryId,
      affectedItemCount: saved.affectedItemIds.length,
    });
    if (request.kind === "accept" && saved.categoryId) {
      onAccepted({
        attemptId: item.attemptId,
        source: item.source,
        categoryId: saved.categoryId,
        affectedItemCount: saved.affectedItemIds.length,
        savedAt: new Date().toISOString(),
      });
    }
    await cache.invalidateQueries({
      queryKey: queryKeys.categoryAssistanceSuggestionLists,
    });
    if (request.kind === "accept") {
      await cache.invalidateQueries({
        queryKey: queryKeys.categoryAssistanceSuggestion(item.attemptId),
      });
    }
    await cache.invalidateQueries({
      queryKey: queryKeys.categoryAssistanceItems(item.attemptId),
    });
  }

  return (
    <article className="rounded-lg border p-4 space-y-3 break-words">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="font-semibold">
            {item.originalDescription ?? item.source.description}
          </h2>
          <p className="text-sm text-muted-foreground">
            {item.source.location}
            {item.source.itemCode ? ` · ${item.source.itemCode}` : ""} ·{" "}
            {item.affectedCount} affected
          </p>
          <Link
            className="text-sm underline"
            to={`/classification?attempt=${encodeURIComponent(item.attemptId)}`}
          >
            Link to this suggestion
          </Link>
        </div>
        <span className="text-sm">{item.isCurrent ? item.state : "Stale"}</span>
      </div>
      <p className="text-sm">
        Review:{" "}
        {item.reviewState === "left_as_is"
          ? "Left as is"
          : (item.reviewState ?? "Active")}
        {item.excludedItemCount ? ` · ${item.excludedItemCount} excluded` : ""}
      </p>
      <p>
        {proposed?.label ??
          (item.abstentionReason
            ? `No proposed category: ${item.abstentionReason}`
            : "Proposed category unavailable in current tree")}
      </p>
      <Button
        variant="outline"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
      >
        {open ? "Hide details" : "Review details"}
      </Button>
      {open && (
        <div className="space-y-3 border-t pt-3">
          <section aria-label="Review preference" className="space-y-2">
            <h3 className="font-medium">Review preference</h3>
            {preference.isPending && (
              <p role="status">Loading review preference…</p>
            )}
            {preference.isError && (
              <p role="alert">
                {extractErrorMessage(preference.error) ??
                  "Could not load review preference."}{" "}
                <Button
                  variant="outline"
                  onClick={() => void preference.refetch()}
                >
                  Retry preference
                </Button>
              </p>
            )}
            {preference.data && (
              <>
                <p>
                  Current choice:{" "}
                  {preference.data.state === "left_as_is"
                    ? "Left as is"
                    : preference.data.state}
                  . {preference.data.excludedItemIds.length} excluded item(s).
                </p>
                {review.phase === "stale" && (
                  <p>
                    Review preference changed. Refresh before saving again.{" "}
                    <Button
                      variant="outline"
                      disabled={!canRefresh(state)}
                      onClick={() => void refreshReview()}
                    >
                      Refresh suggestions
                    </Button>
                  </p>
                )}
                {review.phase === "unconfirmed" && (
                  <Button
                    variant="outline"
                    disabled={!canRetryReview(state)}
                    onClick={() => void saveReview()}
                  >
                    Retry preference save
                  </Button>
                )}
                <div className="flex flex-wrap gap-2">
                  <Button
                    variant="outline"
                    disabled={reviewLocked || preference.data.state === "later"}
                    onClick={() =>
                      void saveReview({
                        state: "later",
                        excludedItemIds: preference.data.excludedItemIds,
                      })
                    }
                  >
                    Later
                  </Button>
                  <Button
                    variant="outline"
                    disabled={
                      reviewLocked || preference.data.state === "left_as_is"
                    }
                    onClick={() =>
                      void saveReview({
                        state: "left_as_is",
                        excludedItemIds: preference.data.excludedItemIds,
                      })
                    }
                  >
                    Leave as is
                  </Button>
                  <Button
                    variant="outline"
                    disabled={
                      reviewLocked || preference.data.state === "active"
                    }
                    onClick={() =>
                      void saveReview({
                        state: "active",
                        excludedItemIds: preference.data.excludedItemIds,
                      })
                    }
                  >
                    Reopen
                  </Button>
                </div>
                {selected.length > 0 && (
                  <Button
                    variant="outline"
                    disabled={
                      reviewLocked ||
                      preference.data.excludedItemIds.length +
                        selected.filter(
                          (id) => !preference.data.excludedItemIds.includes(id),
                        ).length >
                        1000
                    }
                    onClick={() =>
                      void saveReview({
                        state: preference.data.state,
                        excludedItemIds: [
                          ...new Set([
                            ...preference.data.excludedItemIds,
                            ...selected,
                          ]),
                        ],
                      })
                    }
                  >
                    Exclude selected from assistance
                  </Button>
                )}
                {preference.data.excludedItemIds.length > 0 && (
                  <Button
                    variant="outline"
                    disabled={reviewLocked || excludedSelected.length === 0}
                    onClick={() =>
                      void saveReview({
                        state: preference.data.state,
                        excludedItemIds: preference.data.excludedItemIds.filter(
                          (id) => !excludedSelected.includes(id),
                        ),
                      })
                    }
                  >
                    Include selected excluded items
                  </Button>
                )}
                {preference.data.excludedItemIds.length > 0 && (
                  <ul className="text-sm">
                    {preference.data.excludedItemIds.map((id) => (
                      <li key={id}>
                        <label>
                          <input
                            type="checkbox"
                            checked={excludedSelected.includes(id)}
                            disabled={reviewLocked}
                            onChange={(event) =>
                              send({
                                type: "excludedSelectionChanged",
                                excludedSelected: event.target.checked
                                  ? [...excludedSelected, id]
                                  : excludedSelected.filter(
                                      (value) => value !== id,
                                    ),
                              })
                            }
                          />{" "}
                          Excluded item {id}
                        </label>
                      </li>
                    ))}
                  </ul>
                )}
                {preference.data.excludedItemIds.length >= 1000 && (
                  <p role="status">
                    The 1000 item exclusion limit has been reached.
                  </p>
                )}
              </>
            )}
            <NoticeLine
              notice={review.phase === "saving" ? undefined : review.notice}
            />
          </section>
          <p className="text-sm">
            Source: {item.source.description} at {item.source.location}.{" "}
            {item.probabilityScope === "local_choice"
              ? "Final choice confidence"
              : "Confidence"}
            :{" "}
            {item.confidence == null
              ? "not provided"
              : `${Math.round(item.confidence * 100)}%`}
            . Suggested {formatDateTime(item.createdAt)}.
          </p>
          {!item.isCurrent && (
            <p role="alert">
              This suggestion is stale. Refresh the list for current
              suggestions.
            </p>
          )}
          {decision.phase === "stale" && (
            <p>
              The suggestion or selected items changed. Refresh before reviewing
              again.{" "}
              <Button
                variant="outline"
                disabled={!canRefresh(state)}
                onClick={() => void refreshReview()}
              >
                Refresh suggestions
              </Button>
            </p>
          )}
          {item.isCurrent && (
            <>
              <div>
                <p className="text-sm font-medium">Eligible receipt items</p>
                {eligible.isPending && (
                  <p role="status">Loading eligible items…</p>
                )}
                {eligible.isError && (
                  <div role="alert">
                    Could not load eligible items.{" "}
                    <Button
                      variant="outline"
                      onClick={() => void eligible.refetch()}
                    >
                      Retry
                    </Button>
                  </div>
                )}
                {eligible.data?.items.map((receiptItem) => (
                  <div
                    key={receiptItem.id}
                    className="flex items-start gap-2 py-2 text-sm border-b"
                  >
                    <input
                      type="checkbox"
                      id={`classification-item-${receiptItem.id}`}
                      aria-label={`Select ${receiptItem.description}`}
                      checked={selected.includes(receiptItem.id)}
                      disabled={
                        inputsLocked ||
                        isDecided(state) ||
                        (!selected.includes(receiptItem.id) &&
                          selected.length >= 100)
                      }
                      onChange={(event) =>
                        send({
                          type: "selectionChanged",
                          selected: event.target.checked
                            ? [...selected, receiptItem.id]
                            : selected.filter(
                                (value) => value !== receiptItem.id,
                              ),
                        })
                      }
                    />
                    <span>
                      <span className="font-medium">
                        {receiptItem.description}
                      </span>
                      <span className="block text-muted-foreground">
                        {receiptItem.date} · {receiptItem.store} ·{" "}
                        {formatCurrency(
                          receiptItem.totalAmount,
                          receiptItem.currency,
                        )}
                      </span>
                      <Link
                        className="underline"
                        to={`/receipts/${receiptItem.receiptId}`}
                      >
                        View receipt
                      </Link>
                    </span>
                  </div>
                ))}
                {eligible.data && (
                  <p className="text-xs text-muted-foreground">
                    {selected.length} selected on this page. Changing pages
                    clears the selection.
                  </p>
                )}
                {eligible.data?.total === 0 && <p>No eligible items remain.</p>}
                {eligible.data && eligible.data.total > 100 && (
                  <div className="flex gap-2">
                    <Button
                      variant="outline"
                      disabled={offset === 0 || inputsLocked}
                      onClick={() => {
                        send({ type: "selectionChanged", selected: [] });
                        setOffset(Math.max(0, offset - 100));
                      }}
                    >
                      Previous items
                    </Button>
                    <Button
                      variant="outline"
                      disabled={
                        offset + 100 >= eligible.data.total || inputsLocked
                      }
                      onClick={() => {
                        send({ type: "selectionChanged", selected: [] });
                        setOffset(offset + 100);
                      }}
                    >
                      Next items
                    </Button>
                  </div>
                )}
              </div>
              <div className="max-w-md space-y-1">
                <p className="text-sm font-medium">
                  Apply category (choose a different path if needed)
                </p>
                <CategoryPathPicker
                  revision={taxonomy.data}
                  suggestions={suggestions}
                  value={selectedChoice}
                  onValueChange={(next) =>
                    send({ type: "choiceChanged", choice: next })
                  }
                  loading={taxonomy.isPending}
                  error={taxonomy.isError}
                  disabled={inputsLocked}
                />
              </div>
              {taxonomy.isError && (
                <p role="alert">
                  Categories unavailable.{" "}
                  <Button
                    variant="outline"
                    onClick={() => void taxonomy.refetch()}
                  >
                    Retry
                  </Button>
                </p>
              )}
              <p className="text-xs text-muted-foreground">
                Only checked eligible items change. This does not verify product
                identity.
              </p>
              <div className="flex flex-wrap gap-2">
                <Button
                  disabled={!canAccept}
                  onClick={() => void decide("accept")}
                >
                  Apply to selected
                </Button>
                <Button
                  variant="outline"
                  disabled={!canDismiss}
                  onClick={() => void decide("dismiss")}
                >
                  Dismiss suggestion
                </Button>
                <Button variant="ghost" onClick={() => setOpen(false)}>
                  Close
                </Button>
              </div>
            </>
          )}
          <NoticeLine
            notice={
              decision.phase === "submitting" ? undefined : decision.notice
            }
          />
          {decision.phase === "unconfirmed" && (
            <p className="text-sm">
              Retrying sends the same{" "}
              {decision.request.kind === "accept"
                ? "classification"
                : "dismissal"}{" "}
              again. To start over instead, refresh first.{" "}
              <Button
                variant="outline"
                disabled={!canRefresh(state)}
                onClick={() => void refreshReview()}
              >
                Refresh suggestions
              </Button>
            </p>
          )}
          <NoticeLine
            notice={
              state.refresh.phase === "idle" ? state.refresh.notice : undefined
            }
          />
        </div>
      )}
    </article>
  );
}

function NoticeLine({ notice }: { notice?: Notice }) {
  if (!notice) return null;
  return (
    <p role={notice.kind === "error" ? "alert" : "status"}>{notice.text}</p>
  );
}
