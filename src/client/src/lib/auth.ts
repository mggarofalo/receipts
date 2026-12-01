import { decodeJwtPayload } from "@/lib/jwt";

const LS_ACCESS_KEY = "receipts_access_token";
const LS_REFRESH_KEY = "receipts_refresh_token";
// Written by sign-in and password change, kept by token rotation, removed by
// sign-out. It lets another tab tell a rotation apart from a new session.
const LS_SESSION_KEY = "receipts_session_id";

// Login, logout and password changes invalidate work from the previous session.
// Rotating tokens within the same session keeps its version unchanged.
let sessionVersion = 0;
let observedSession: StoredSession | undefined;
let sessionController = new AbortController();
const sessionChangeListeners = new Set<() => void>();

/** The stored credentials that decide which session this tab belongs to. */
interface StoredSession {
  id: string | null;
  refreshToken: string | null;
  userId: string | null;
}

function readStoredSession(): StoredSession {
  return {
    id: localStorage.getItem(LS_SESSION_KEY),
    refreshToken: getRefreshToken(),
    userId: readUserId(getAccessToken()),
  };
}

// The session version is read on every request, so parse each token once.
let parsedAccessToken: { token: string | null; userId: string | null } = {
  token: null,
  userId: null,
};

function readUserId(accessToken: string | null): string | null {
  if (parsedAccessToken.token !== accessToken) {
    const userId = accessToken ? parseJwtPayload(accessToken)?.userId : null;
    parsedAccessToken = { token: accessToken, userId: userId || null };
  }
  return parsedAccessToken.userId;
}

function isSameSession(observed: StoredSession, current: StoredSession): boolean {
  // A different user is always a new session, whatever else was left in place.
  if (observed.userId !== current.userId) return false;
  if (
    observed.id === current.id &&
    observed.refreshToken === current.refreshToken
  ) {
    return true;
  }
  // Another tab's rotation replaces the tokens but keeps the session id and
  // the user. Credentials without an id or a readable user cannot show that,
  // so any change to them still starts a new session. (A client from before
  // the id existed rewrites tokens without touching it; the user check stops
  // such a sign-in from being adopted as a rotation.)
  return (
    current.id !== null &&
    observed.id === current.id &&
    current.userId !== null &&
    observed.refreshToken !== null &&
    current.refreshToken !== null
  );
}

// Identifies a session, not a user; it is no secret, so it needs no CSPRNG
// (crypto.randomUUID is also missing outside secure contexts).
function newSessionId(): string {
  return `${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}`;
}

function advanceSession(): void {
  sessionVersion += 1;
  const previousController = sessionController;
  sessionController = new AbortController();
  previousController.abort(
    new DOMException("The authenticated session changed", "AbortError"),
  );
  sessionChangeListeners.forEach((listener) => listener());
}

export function addSessionChangeListener(listener: () => void): () => void {
  sessionChangeListeners.add(listener);
  return () => sessionChangeListeners.delete(listener);
}

export function getSessionSignal(): AbortSignal {
  getSessionVersion();
  return sessionController.signal;
}

export function isAbortError(error: unknown): boolean {
  return (
    typeof error === "object" &&
    error !== null &&
    "name" in error &&
    error.name === "AbortError"
  );
}

export function assertSessionCurrent(expectedVersion: number): void {
  if (getSessionVersion() !== expectedVersion) {
    throw new DOMException("The authenticated session changed", "AbortError");
  }
}

export function synchronizeStoredSession(event: StorageEvent): void {
  if (
    event.key === null ||
    event.key === LS_ACCESS_KEY ||
    event.key === LS_REFRESH_KEY ||
    event.key === LS_SESSION_KEY
  ) {
    const before = sessionVersion;
    // A new session notifies its own listeners. Otherwise another tab rotated
    // this session's tokens: publish the claims they carry, as a local refresh does.
    if (getSessionVersion() === before) notifyTokenRefresh();
  }
}

export function getSessionVersion(): number {
  const current = readStoredSession();
  // Another tab can replace credentials without calling this module's setters.
  // Treat that as a boundary; only our own token rotation preserves the version.
  if (observedSession !== undefined && !isSameSession(observedSession, current)) {
    observedSession = current;
    advanceSession();
  }
  observedSession = current;
  return sessionVersion;
}

type TokenRefreshListener = () => void;
const tokenRefreshListeners = new Set<TokenRefreshListener>();

export function addTokenRefreshListener(cb: TokenRefreshListener): () => void {
  tokenRefreshListeners.add(cb);
  return () => tokenRefreshListeners.delete(cb);
}

export function notifyTokenRefresh(): void {
  tokenRefreshListeners.forEach((cb) => cb());
}

type PasswordChangeRequiredListener = () => void;
const passwordChangeRequiredListeners =
  new Set<PasswordChangeRequiredListener>();

export function addPasswordChangeRequiredListener(
  cb: PasswordChangeRequiredListener,
): () => void {
  passwordChangeRequiredListeners.add(cb);
  return () => passwordChangeRequiredListeners.delete(cb);
}

export function notifyPasswordChangeRequired(): void {
  passwordChangeRequiredListeners.forEach((cb) => cb());
}

export function getAccessToken(): string | null {
  return localStorage.getItem(LS_ACCESS_KEY);
}

export function getRefreshToken(): string | null {
  return localStorage.getItem(LS_REFRESH_KEY);
}

export function setTokens(accessToken: string, refreshToken: string): void {
  // The id goes first, so another tab never pairs new tokens with the old id.
  localStorage.setItem(LS_SESSION_KEY, newSessionId());
  localStorage.setItem(LS_ACCESS_KEY, accessToken);
  localStorage.setItem(LS_REFRESH_KEY, refreshToken);
  observedSession = readStoredSession();
  advanceSession();
}

export function setRefreshedTokens(
  expectedSessionVersion: number,
  expectedRefreshToken: string,
  accessToken: string,
  refreshToken: string,
): boolean {
  if (
    getSessionVersion() !== expectedSessionVersion ||
    getRefreshToken() !== expectedRefreshToken
  ) {
    return false;
  }
  // Credentials stored before the id existed get one at their first rotation,
  // so later rotations by other tabs are recognised as this session.
  if (localStorage.getItem(LS_SESSION_KEY) === null) {
    localStorage.setItem(LS_SESSION_KEY, newSessionId());
  }
  localStorage.setItem(LS_ACCESS_KEY, accessToken);
  localStorage.setItem(LS_REFRESH_KEY, refreshToken);
  observedSession = readStoredSession();
  return true;
}

export function clearTokens(): void {
  localStorage.removeItem(LS_SESSION_KEY);
  localStorage.removeItem(LS_ACCESS_KEY);
  localStorage.removeItem(LS_REFRESH_KEY);
  observedSession = readStoredSession();
  advanceSession();
}

export interface JwtPayload {
  userId: string;
  email: string;
  roles: string[];
  mustResetPassword: boolean;
}

export function parseJwtPayload(token: string): JwtPayload | null {
  try {
    const payload = decodeJwtPayload(token) as Record<string, unknown> | null;
    if (!payload || typeof payload !== "object") return null;
    const text = (value: unknown) => (typeof value === "string" ? value : "");
    const userId = text(
      payload.sub ??
        payload[
          "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier"
        ],
    );
    const email = text(
      payload.email ??
        payload[
          "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress"
        ],
    );
    const roleClaim =
      payload.role ??
      payload["http://schemas.microsoft.com/ws/2008/06/identity/claims/role"];
    const roles = Array.isArray(roleClaim)
      ? roleClaim
      : roleClaim
        ? [roleClaim]
        : [];
    const mustResetPassword =
      payload.must_reset_password === "true" ||
      payload.must_reset_password === true;
    return { userId, email, roles, mustResetPassword };
  } catch {
    return null;
  }
}
