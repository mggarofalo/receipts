import { parseProblemDetails } from "@/lib/problem-details";

/**
 * What a failed write means for the request that caused it.
 *
 * - `conflict`: the server state moved on (409). Refresh before trying again.
 * - `rejected`: the server refused this request (another 4xx). Resending the
 *   same body cannot succeed, so the draft must change first.
 * - `retryable`: the outcome is uncertain (network failure, timeout, 5xx).
 *   Resend the exact same request so its operation id stays idempotent.
 */
export type RequestFailure = "conflict" | "rejected" | "retryable";

export function classifyRequestFailure(error: unknown): RequestFailure {
  const status = parseProblemDetails(error)?.status;
  if (status === 409) return "conflict";
  if (
    typeof status === "number" &&
    status >= 400 &&
    status < 500 &&
    status !== 408
  )
    return "rejected";
  return "retryable";
}
