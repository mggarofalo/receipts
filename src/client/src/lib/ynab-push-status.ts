import type { components } from "@/generated/api";

type ReceiptYnabSyncStatusValue =
  components["schemas"]["ReceiptYnabSyncStatusValue"];

/** A push response stamped with the client time at which it arrived. */
export interface YnabPushAttempt {
  operationStatus: ReceiptYnabSyncStatusValue;
  receivedAt: number;
}

/** The persisted sync status, stamped with the client time its read landed. */
export interface PersistedYnabSyncStatus {
  status?: ReceiptYnabSyncStatusValue;
  updatedAt?: number;
}

/** Statuses the server is still settling; a reader should keep asking. */
export function isUnsettledYnabSyncStatus(
  status: ReceiptYnabSyncStatusValue | undefined,
): boolean {
  return status === "pending" || status === "unknown";
}

/**
 * The push response only bridges the gap until the persisted status is re-read.
 * Once a persisted read lands after the response, the server's record is current:
 * later transitions (pending → synced via polling or SignalR) must not be masked.
 */
export function isPushAttemptCurrent(
  attempt: YnabPushAttempt | undefined,
  persisted: PersistedYnabSyncStatus,
): attempt is YnabPushAttempt {
  if (!attempt) return false;
  return !(
    persisted.status !== undefined &&
    persisted.updatedAt !== undefined &&
    persisted.updatedAt > attempt.receivedAt
  );
}

export function resolveYnabPushStatus(
  attempt: YnabPushAttempt | undefined,
  persisted: PersistedYnabSyncStatus,
): ReceiptYnabSyncStatusValue | undefined {
  return isPushAttemptCurrent(attempt, persisted)
    ? attempt.operationStatus
    : persisted.status;
}
