import {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  type FormEvent,
} from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useTaxonomyChangeRequest } from "@/hooks/useTaxonomyChangeRequest";
import { queryKeys } from "@/lib/query-invalidation";
import { fetchCurrentTaxonomy } from "@/hooks/useCategoryTaxonomy";
import { extractErrorMessage } from "@/lib/problem-details";
import {
  categoryPaths,
  type CategoryChoice,
  type CategoryRevision,
} from "@/lib/category-paths";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

/** Kept inside the picker so the receipt form and its unsaved values stay mounted. */
export function CategoryCreation({
  revision,
  suggestedParentId,
  initialName = "",
  onCreated,
  onCancel,
}: {
  revision: CategoryRevision;
  suggestedParentId: string | null;
  /** What the person was searching for when nothing matched. */
  initialName?: string;
  onCreated: (choice: CategoryChoice) => void;
  onCancel: () => void;
}) {
  const cache = useQueryClient();
  const nameRef = useRef<HTMLInputElement>(null);
  useEffect(() => {
    nameRef.current?.focus();
  }, []);
  const [latest, setLatest] = useState(revision);
  const [parentId, setParentId] = useState(suggestedParentId ?? "");
  const [name, setName] = useState(initialName);
  const [review, setReview] = useState(false);
  const rows = useMemo(() => categoryPaths(latest.nodes), [latest.nodes]);
  const parentAvailable =
    !parentId || rows.some((row) => row.node.id === parentId);
  // Publish the refreshed revision to the shared cache, cancelling any older
  // read that could land after it.
  const refetch = useCallback(async () => {
    const data = await fetchCurrentTaxonomy();
    await cache.cancelQueries({
      queryKey: queryKeys.taxonomyCurrent,
      exact: true,
    });
    cache.setQueryData(queryKeys.taxonomyCurrent, data);
    return data;
  }, [cache]);
  const { state, submit, refresh, discard } = useTaxonomyChangeRequest({
    refetch,
    onSaved: (saved, body) => {
      const row = categoryPaths(saved.nodes).find(
        (entry) => entry.node.id === body.changes[0].categoryId,
      );
      if (row)
        onCreated({
          categoryId: row.node.id,
          taxonomyRevisionId: saved.id,
          path: row.path,
        });
    },
    onRefreshed: (data) => {
      setLatest(data);
      setReview(true);
    },
  });
  const saving = state.kind === "saving";
  const conflict = state.kind === "conflict";

  function updateDraft(update: () => void) {
    update();
    setReview(false);
    discard();
  }

  function save(event: FormEvent) {
    event.preventDefault();
    event.stopPropagation();
    if (conflict || !parentAvailable || !name.trim() || name !== name.trim())
      return;
    submit(() => ({
      expectedRevisionId: latest.id,
      operationId: crypto.randomUUID(),
      reason: "Created during receipt item entry",
      changes: [
        {
          kind: "create",
          categoryId: crypto.randomUUID(),
          parentId: parentId || null,
          name,
        },
      ],
    }));
  }

  return (
    <form
      onSubmit={save}
      className="space-y-3 border-t p-3"
      aria-label="Create category"
    >
      <fieldset disabled={saving} className="space-y-3">
        <div className="space-y-1">
          <Label htmlFor="receipt-category-name">New category</Label>
          <Input
            id="receipt-category-name"
            ref={nameRef}
            required
            maxLength={200}
            value={name}
            onChange={(event) => updateDraft(() => setName(event.target.value))}
          />
        </div>
        <div className="space-y-1">
          <Label htmlFor="receipt-category-parent">Parent</Label>
          <select
            id="receipt-category-parent"
            className="h-9 w-full rounded-md border bg-background px-2 text-sm"
            value={parentId}
            onChange={(event) =>
              updateDraft(() => setParentId(event.target.value))
            }
          >
            <option value="">Root</option>
            {parentId && !parentAvailable && (
              <option value={parentId}>Previous parent unavailable</option>
            )}
            {rows.map((row) => (
              <option key={row.node.id} value={row.node.id}>
                {row.label}
              </option>
            ))}
          </select>
        </div>
      </fieldset>
      {review && (
        <p role="status" className="text-sm">
          Tree refreshed. Review the parent, then save.
        </p>
      )}
      {!parentAvailable && (
        <p role="alert" className="text-sm">
          Choose an active parent.
        </p>
      )}
      {"error" in state && (
        <div role="alert" className="space-y-2 text-sm">
          <p>
            {extractErrorMessage(state.error) ??
              "Category could not be created. Try again."}
          </p>
          {conflict && (
            <Button
              type="button"
              variant="outline"
              disabled={state.refresh === "refreshing"}
              onClick={() => void refresh()}
            >
              {state.refresh === "refreshing" ? "Refreshing…" : "Refresh tree"}
            </Button>
          )}
        </div>
      )}
      {conflict && state.refresh === "failed" && (
        <p role="alert" className="text-sm">
          Refresh failed. Try again.
        </p>
      )}
      <div className="flex justify-end gap-2">
        <Button
          type="button"
          variant="ghost"
          disabled={saving}
          onClick={onCancel}
        >
          Cancel
        </Button>
        <Button
          type="submit"
          disabled={
            saving ||
            conflict ||
            !parentAvailable ||
            !name.trim() ||
            name !== name.trim()
          }
        >
          {saving
            ? "Creating…"
            : state.kind === "retryable" || conflict
              ? "Retry creation"
              : "Create and select"}
        </Button>
      </div>
    </form>
  );
}
