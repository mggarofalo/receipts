import type { QueryState } from "@tanstack/react-query";
import { classifyRequestFailure } from "@/lib/request-failure";

/** How often a progress query that has never loaded rereads after a temporary failure. */
export const FIRST_LOAD_RECOVERY_POLL_MS = 15_000;

/** Failed reads after which recovery stops and the reader's own Retry is the only way back. */
export const FIRST_LOAD_RECOVERY_ATTEMPTS = 4;

/**
 * The refetch interval for a progress query with no data yet. Under the local error policy a
 * failed first read is not retried, so without this the page waits for Retry, a focus change or a
 * reconnect. It rereads while the failure is retryable (network, timeout, 5xx), at most
 * {@link FIRST_LOAD_RECOVERY_ATTEMPTS} failures, so a permanent error settles instead of polling
 * forever. Before the first read finishes there is nothing to recover from.
 */
export function firstLoadRecoveryInterval(
  state: Pick<
    QueryState<unknown, unknown>,
    "status" | "error" | "errorUpdateCount"
  >,
): number | false {
  if (state.status !== "error") return false;
  // A conflict or a refused request (any 4xx but a timeout) will not change by waiting.
  if (classifyRequestFailure(state.error) !== "retryable") return false;
  return state.errorUpdateCount < FIRST_LOAD_RECOVERY_ATTEMPTS
    ? FIRST_LOAD_RECOVERY_POLL_MS
    : false;
}
