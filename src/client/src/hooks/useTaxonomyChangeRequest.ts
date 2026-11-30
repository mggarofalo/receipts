import { useCallback, useState } from "react";
import type { components } from "@/generated/api";
import {
  useTaxonomyChange,
  type TaxonomyChangeRequest,
} from "@/hooks/useTaxonomyChange";
import { classifyRequestFailure } from "@/lib/request-failure";

type Revision = components["schemas"]["TaxonomyRevisionResponse"];

/**
 * The one request a taxonomy form has in flight or awaiting a decision.
 *
 * Only `saving` and `retryable` hold a request: an uncertain failure must be
 * resent unchanged, while a rejection or a conflict means the next attempt
 * is a new operation built from the (refreshed) draft.
 */
export type TaxonomyChangeState =
  | { kind: "editing" }
  | { kind: "saving"; request: TaxonomyChangeRequest }
  | { kind: "retryable"; request: TaxonomyChangeRequest; error: Error }
  | { kind: "rejected"; error: Error }
  | {
      kind: "conflict";
      error: Error;
      refresh: "idle" | "refreshing" | "failed";
    };

function afterFailure(
  request: TaxonomyChangeRequest,
  error: Error,
): TaxonomyChangeState {
  switch (classifyRequestFailure(error)) {
    case "conflict":
      return { kind: "conflict", error, refresh: "idle" };
    case "rejected":
      return { kind: "rejected", error };
    case "retryable":
      return { kind: "retryable", request, error };
  }
}

/**
 * Drives one taxonomy change form: build a request, resend it unchanged after
 * an uncertain failure, and refresh the tree after a conflict.
 */
export function useTaxonomyChangeRequest({
  refetch,
  onSaved,
  onRefreshed,
}: {
  /** Reads the current revision for conflict recovery. */
  refetch: () => Promise<Revision>;
  onSaved: (saved: Revision, request: TaxonomyChangeRequest) => void;
  onRefreshed: (latest: Revision) => void;
}) {
  const [state, setState] = useState<TaxonomyChangeState>({ kind: "editing" });
  const { mutate, reset } = useTaxonomyChange({
    onSuccess: (saved, request) => {
      setState({ kind: "editing" });
      onSaved(saved, request);
    },
    onError: (error) =>
      setState((current) =>
        current.kind === "saving"
          ? afterFailure(current.request, error)
          : current,
      ),
  });

  /** Sends the retained request after an uncertain failure, else `build()`. */
  const submit = useCallback(
    (build: () => TaxonomyChangeRequest) => {
      if (state.kind === "saving" || state.kind === "conflict") return;
      const request = state.kind === "retryable" ? state.request : build();
      setState({ kind: "saving", request });
      mutate(request);
    },
    [state, mutate],
  );

  const refresh = useCallback(async () => {
    if (state.kind !== "conflict" || state.refresh === "refreshing") return;
    const { error } = state;
    setState({ kind: "conflict", error, refresh: "refreshing" });
    let latest: Revision;
    try {
      latest = await refetch();
    } catch {
      setState({ kind: "conflict", error, refresh: "failed" });
      return;
    }
    reset();
    setState({ kind: "editing" });
    onRefreshed(latest);
  }, [state, refetch, reset, onRefreshed]);

  /**
   * The draft changed: a retained request or rejection no longer applies. A
   * conflict stays until a refresh succeeds, because the draft still targets
   * the stale revision, and so an in-flight refresh is never superseded.
   */
  const discard = useCallback(() => {
    if (
      state.kind === "saving" ||
      state.kind === "editing" ||
      state.kind === "conflict"
    )
      return;
    reset();
    setState({ kind: "editing" });
  }, [state.kind, reset]);

  return { state, submit, refresh, discard };
}
