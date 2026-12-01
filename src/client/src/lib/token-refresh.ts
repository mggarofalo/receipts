import {
  getAccessToken, getRefreshToken, getSessionVersion, getSessionSignal,
  assertSessionCurrent, setRefreshedTokens, notifyTokenRefresh,
} from "@/lib/auth";
import { apiUrl, API_TIMEOUT_MS } from "@/lib/api-config";
import { decodeJwtPayload } from "@/lib/jwt";

/**
 * "refused": the server rejected the refresh token (401), so retrying cannot help until the
 * stored credentials change. "failed": anything else (offline, timeout, 5xx, a lost race).
 */
export type RefreshOutcome = "refreshed" | "refused" | "failed";

interface PendingRefresh {
  sessionVersion: number;
  refreshToken: string;
  promise: Promise<RefreshOutcome>;
}

let pendingRefresh: PendingRefresh | null = null;

/**
 * Another tab of this session may rotate the token while this tab's refresh is in flight.
 * The server then refuses the token this tab sent, but the session already holds new ones.
 */
function rotatedByAnotherTab(sessionVersion: number, refreshToken: string): boolean {
  const current = getRefreshToken();
  return getSessionVersion() === sessionVersion && current !== null && current !== refreshToken;
}

/**
 * How long a refused refresh waits for a sibling tab to store its rotation. The server keeps
 * one refresh token per user, so when two tabs send the same token it rotates it for one and
 * refuses the other. The refusal can reach this tab before the winner has written the new
 * tokens; ending the session then would sign out every tab of a valid session.
 */
export const SIBLING_ROTATION_WAIT_MS = 1_500;

/**
 * Resolves when another tab rotates this session's tokens, when the session changes, or when
 * the wait runs out. Rotations by other tabs arrive as storage events.
 */
function waitForSiblingRotation(sessionVersion: number, refreshToken: string): Promise<void> {
  return new Promise((resolve) => {
    const sessionSignal = getSessionSignal();
    const finish = () => {
      clearTimeout(timer);
      window.removeEventListener("storage", check);
      sessionSignal.removeEventListener("abort", finish);
      resolve();
    };
    const check = () => {
      if (getSessionVersion() !== sessionVersion || rotatedByAnotherTab(sessionVersion, refreshToken)) {
        finish();
      }
    };
    const timer = setTimeout(finish, SIBLING_ROTATION_WAIT_MS);
    window.addEventListener("storage", check);
    sessionSignal.addEventListener("abort", finish, { once: true });
    check();
  });
}

async function refreshTokens(sessionVersion: number, refreshToken: string): Promise<RefreshOutcome> {
  const outcome = await requestRefresh(sessionVersion, refreshToken);
  if (outcome === "refused") await waitForSiblingRotation(sessionVersion, refreshToken);
  if (outcome !== "refreshed" && rotatedByAnotherTab(sessionVersion, refreshToken)) {
    notifyTokenRefresh();
    return "refreshed";
  }
  return outcome;
}

async function requestRefresh(sessionVersion: number, refreshToken: string): Promise<RefreshOutcome> {
  try {
    const res = await fetch(apiUrl("/api/auth/refresh"), {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ refreshToken }),
      signal: AbortSignal.any([AbortSignal.timeout(API_TIMEOUT_MS), getSessionSignal()]),
    });
    if (res.status === 401) return "refused";
    if (!res.ok) return "failed";

    const data = await res.json();
    if (
      typeof data?.accessToken !== "string" || !data.accessToken ||
      typeof data?.refreshToken !== "string" || !data.refreshToken ||
      !setRefreshedTokens(sessionVersion, refreshToken, data.accessToken, data.refreshToken)
    ) return "failed";

    notifyTokenRefresh();
    return "refreshed";
  } catch {
    return "failed";
  }
}

function startTokenRefresh(): Promise<RefreshOutcome> {
  const sessionVersion = getSessionVersion();
  const refreshToken = getRefreshToken();
  if (!refreshToken) return Promise.resolve("refused");

  if (pendingRefresh?.sessionVersion === sessionVersion && pendingRefresh.refreshToken === refreshToken) {
    return pendingRefresh.promise;
  }

  const pending: PendingRefresh = {
    sessionVersion,
    refreshToken,
    promise: refreshTokens(sessionVersion, refreshToken).finally(() => {
      if (pendingRefresh === pending) pendingRefresh = null;
    }),
  };
  pendingRefresh = pending;
  return pending.promise;
}

export function attemptTokenRefresh(): Promise<boolean> {
  return startTokenRefresh().then((outcome) => outcome === "refreshed");
}

/**
 * The server refused the refresh token. A hub connection should stop retrying until the
 * stored credentials change; it must still not end the session from the background.
 */
export class ConnectionRefreshRefusedError extends Error {
  constructor() {
    super("The server refused the refresh token");
    this.name = "ConnectionRefreshRefusedError";
  }
}

// Cancelling one request must not cancel the shared refresh needed by others.
export function waitForRefresh<T>(promise: Promise<T>, signal: AbortSignal): Promise<T> {
  signal.throwIfAborted();
  return new Promise((resolve, reject) => {
    const onAbort = () => reject(signal.reason);
    signal.addEventListener("abort", onAbort, { once: true });
    promise.then(
      (value) => {
        signal.removeEventListener("abort", onAbort);
        resolve(value);
      },
      (error: unknown) => {
        signal.removeEventListener("abort", onAbort);
        reject(error);
      },
    );
  });
}

// Expiry is only a refresh hint. The server remains the authority for JWT validity.
function hasUsableExpiry(token: string | null): token is string {
  if (!token) return false;
  const payload = decodeJwtPayload(token);
  if (!payload || typeof payload !== "object" || !("exp" in payload)) return false;
  return typeof payload.exp === "number" && Number.isFinite(payload.exp) &&
    payload.exp > Date.now() / 1000 + 30;
}

/**
 * A connection's cancellation stops its wait, never another caller's refresh.
 * `rejectedToken` is a token the server has already refused (its security stamp was
 * rotated, for example after a role change). It is refreshed even though it has not expired.
 */
export async function getConnectionAccessToken(
  sessionVersion: number,
  signal: AbortSignal,
  rejectedToken: string | null = null,
): Promise<string> {
  signal.throwIfAborted();
  assertSessionCurrent(sessionVersion);
  let token = getAccessToken();
  if (hasUsableExpiry(token) && token !== rejectedToken) return token;

  const outcome = await waitForRefresh(startTokenRefresh(), signal);
  signal.throwIfAborted();
  assertSessionCurrent(sessionVersion);
  if (outcome === "refused") throw new ConnectionRefreshRefusedError();
  token = getAccessToken();
  if (outcome !== "refreshed" || !hasUsableExpiry(token) || token === rejectedToken) {
    // A network outage is not proof of invalid credentials. Retry the connection;
    // do not terminate this session from the background transport.
    throw new Error("Unable to obtain an unexpired connection token");
  }
  return token;
}

/**
 * True when a hub start failed because the server refused the access token. SignalR wraps a
 * negotiate 401 in a FailedToNegotiateWithServerError, which it does not export, so the status
 * survives only in the message ("... Status code '401'").
 */
export function isUnauthorizedConnectionError(error: unknown): boolean {
  if (error instanceof Error && "statusCode" in error && error.statusCode === 401) return true;
  return /Status code '401'/.test(String(error));
}
