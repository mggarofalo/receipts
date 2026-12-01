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

// `satisfies` makes this exhaustive: a new server status fails to compile here.
const unsettledStatuses = {
  notSynced: false,
  pending: true,
  synced: false,
  failed: false,
  unknown: true,
} satisfies Record<ReceiptYnabSyncStatusValue, boolean>;

/**
 * Statuses the server is still settling; a reader should keep asking, and a push
 * that ended here needs review before it is retried.
 */
export function isUnsettledYnabSyncStatus(
  status: ReceiptYnabSyncStatusValue | undefined,
): boolean {
  return status !== undefined && unsettledStatuses[status];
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

export interface YnabPushView {
  /** The status to show: the push response until a newer persisted read lands. */
  status: ReceiptYnabSyncStatusValue | undefined;
  /** This session's push synced, and nothing newer contradicts it. */
  attemptSucceeded: boolean;
  /**
   * A newer persisted read reports synced although this push did not; the push's
   * own warnings and errors no longer describe the receipt.
   */
  attemptSuperseded: boolean;
}

export function describeYnabPush(
  attempt: YnabPushAttempt | undefined,
  persisted: PersistedYnabSyncStatus,
): YnabPushView {
  const status = resolveYnabPushStatus(attempt, persisted);
  return {
    status,
    attemptSucceeded:
      attempt?.operationStatus === "synced" && status === "synced",
    attemptSuperseded:
      attempt !== undefined &&
      attempt.operationStatus !== "synced" &&
      status === "synced",
  };
}
