import { useCallback, useState } from "react";
import {
  useCategoryMapping,
  type MappingChange,
  type MappingSource,
} from "@/hooks/useCategoryMapping";
import {
  classifyRequestFailure,
  type RequestFailure,
} from "@/lib/request-failure";

/**
 * The one mapping change a form has in flight or awaiting a decision. A
 * failed request stays locked: an uncertain failure is resent unchanged, and a
 * rejection or conflict needs a refresh before a new change is built.
 */
export type MappingRequestState =
  | { kind: "idle" }
  | { kind: "saving"; request: MappingChange }
  | { kind: "saved" }
  | {
      kind: "failed";
      request: MappingChange;
      failure: RequestFailure;
      error: Error;
    };

/**
 * Drives one remembered-category form's mapping request. The transitions out
 * of `saving` hang off the mutation's own options, so they still happen when
 * the mutation observer is reset or replaced while the request is in flight.
 */
export function useCategoryMappingRequest(
  source: MappingSource,
  { onSaved }: { onSaved: () => void },
) {
  const [state, setState] = useState<MappingRequestState>({ kind: "idle" });
  const { inspection, approvedTaxonomy, change } = useCategoryMapping(source, {
    onSuccess: () => {
      setState({ kind: "saved" });
      onSaved();
    },
    onError: (error) =>
      setState((current) =>
        current.kind === "saving"
          ? {
              kind: "failed",
              request: current.request,
              failure: classifyRequestFailure(error),
              error,
            }
          : current,
      ),
  });
  const { mutate, reset } = change;

  /** Sends a new change, or resends a failed one unchanged. */
  const send = useCallback(
    (request: MappingChange) => {
      setState({ kind: "saving", request });
      mutate(request);
    },
    [mutate],
  );

  /** A new choice supersedes the saved confirmation. */
  const acknowledgeSaved = useCallback(
    () =>
      setState((current) =>
        current.kind === "saved" ? { kind: "idle" } : current,
      ),
    [],
  );

  /**
   * The values on screen were reloaded, so a settled request no longer
   * applies. A request in flight is never abandoned.
   */
  const clear = useCallback(() => {
    if (state.kind === "saving") return;
    reset();
    setState({ kind: "idle" });
  }, [state.kind, reset]);

  return { inspection, approvedTaxonomy, state, send, acknowledgeSaved, clear };
}
