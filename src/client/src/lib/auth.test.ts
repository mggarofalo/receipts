import { describe, it, expect, beforeEach, vi } from "vitest";
import {
  getAccessToken,
  getRefreshToken,
  getSessionVersion,
  getSessionSignal,
  addSessionChangeListener,
  synchronizeStoredSession,
  setTokens,
  setRefreshedTokens,
  clearTokens,
  parseJwtPayload,
  addTokenRefreshListener,
  notifyTokenRefresh,
  addPasswordChangeRequiredListener,
  notifyPasswordChangeRequired,
} from "./auth";

describe("token storage", () => {
  beforeEach(() => {
    localStorage.clear();
  });

  it("returns null when no access token is stored", () => {
    expect(getAccessToken()).toBeNull();
  });

  it("returns null when no refresh token is stored", () => {
    expect(getRefreshToken()).toBeNull();
  });

  it("stores and retrieves tokens", () => {
    setTokens("access-123", "refresh-456");
    expect(getAccessToken()).toBe("access-123");
    expect(getRefreshToken()).toBe("refresh-456");
  });

  it("clears both tokens", () => {
    setTokens("access-123", "refresh-456");
    clearTokens();
    expect(getAccessToken()).toBeNull();
    expect(getRefreshToken()).toBeNull();
  });

  it("rotates tokens without replacing the current session", () => {
    setTokens("access", "refresh");
    const session = getSessionVersion();

    expect(
      setRefreshedTokens(
        session,
        "refresh",
        "renewed-access",
        "renewed-refresh",
      ),
    ).toBe(true);

    expect(getAccessToken()).toBe("renewed-access");
    expect(getRefreshToken()).toBe("renewed-refresh");
    expect(getSessionVersion()).toBe(session);
  });

  it("rejects a stale refresh even if a later login receives identical credentials", () => {
    setTokens("access", "refresh");
    const oldSession = getSessionVersion();
    clearTokens();
    setTokens("access", "refresh");

    expect(
      setRefreshedTokens(
        oldSession,
        "refresh",
        "obsolete-access",
        "obsolete-refresh",
      ),
    ).toBe(false);

    expect(getAccessToken()).toBe("access");
    expect(getRefreshToken()).toBe("refresh");
  });

  it("rejects refresh completion after credentials were replaced outside this tab", () => {
    setTokens("access", "refresh");
    const session = getSessionVersion();
    localStorage.setItem("receipts_access_token", "other-access");
    localStorage.setItem("receipts_refresh_token", "other-refresh");

    expect(
      setRefreshedTokens(
        session,
        "refresh",
        "obsolete-access",
        "obsolete-refresh",
      ),
    ).toBe(false);

    expect(getAccessToken()).toBe("other-access");
    expect(getRefreshToken()).toBe("other-refresh");
  });
});

describe("credentials changed by another tab", () => {
  // Readable access tokens: the user they name is part of the session.
  const accessFor = (user: string, n = 1) =>
    `e30.${btoa(JSON.stringify({ sub: user, n }))}.sig`;

  // A fresh module instance shares localStorage but not this tab's in-memory
  // session state, as a second browser tab does.
  async function openOtherTab(): Promise<typeof import("./auth")> {
    vi.resetModules();
    return import("./auth");
  }

  function deliverStorageEvent(key: string | null) {
    synchronizeStoredSession(new StorageEvent("storage", { key }));
  }

  beforeEach(() => {
    localStorage.clear();
    setTokens(accessFor("alice"), "alice-refresh");
  });

  it("adopts another tab's refresh of the same session without starting a new one", async () => {
    const session = getSessionVersion();
    const signal = getSessionSignal();
    const sessionChanged = vi.fn();
    const refreshed = vi.fn();
    const unsubscribeSession = addSessionChangeListener(sessionChanged);
    const unsubscribeRefresh = addTokenRefreshListener(refreshed);
    const otherTab = await openOtherTab();

    expect(
      otherTab.setRefreshedTokens(
        otherTab.getSessionVersion(),
        "alice-refresh",
        accessFor("alice", 2),
        "rotated-refresh",
      ),
    ).toBe(true);
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).toBe(session);
    expect(signal.aborted).toBe(false);
    expect(sessionChanged).not.toHaveBeenCalled();
    expect(refreshed).toHaveBeenCalledOnce();
    expect(getAccessToken()).toBe(accessFor("alice", 2));
    unsubscribeSession();
    unsubscribeRefresh();
  });

  it("adopts a rotation whose access token is base64url with - and _", async () => {
    const session = getSessionVersion();
    const otherTab = await openOtherTab();
    // {"sub":"alice","n":10,"name":"Zoë ~?>"}: its encoding contains both - and _.
    const base64urlAccess =
      "e30.eyJzdWIiOiJhbGljZSIsIm4iOjEwLCJuYW1lIjoiWm_DqyB-Pz4ifQ.sig";

    otherTab.setRefreshedTokens(
      otherTab.getSessionVersion(),
      "alice-refresh",
      base64urlAccess,
      "rotated-refresh",
    );
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).toBe(session);
    expect(getAccessToken()).toBe(base64urlAccess);
  });

  it("lets this tab rotate the tokens another tab already rotated", async () => {
    const otherTab = await openOtherTab();
    otherTab.setRefreshedTokens(
      otherTab.getSessionVersion(),
      "alice-refresh",
      accessFor("alice", 2),
      "rotated-refresh",
    );
    const session = getSessionVersion();

    expect(
      setRefreshedTokens(session, "rotated-refresh", accessFor("alice", 3), "next-refresh"),
    ).toBe(true);
    expect(getSessionVersion()).toBe(session);
  });

  it("starts a new session when another tab signs in, even as the same user", async () => {
    const session = getSessionVersion();
    const signal = getSessionSignal();
    const otherTab = await openOtherTab();

    otherTab.setTokens(accessFor("alice", 2), "alice-refresh-2");
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).not.toBe(session);
    expect(signal.aborted).toBe(true);
  });

  it("starts a new session when a client without session ids signs in another user", () => {
    const session = getSessionVersion();

    // A tab still running the previous client writes tokens and leaves the id.
    localStorage.setItem("receipts_access_token", accessFor("bob"));
    deliverStorageEvent("receipts_access_token");
    localStorage.setItem("receipts_refresh_token", "bob-refresh");
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).not.toBe(session);
  });

  it("does not adopt a rotation whose access token names no user", () => {
    const session = getSessionVersion();

    localStorage.setItem("receipts_access_token", "opaque-access");
    localStorage.setItem("receipts_refresh_token", "rotated-refresh");
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).not.toBe(session);
  });

  it("gives credentials stored without an id one at their first rotation", async () => {
    localStorage.removeItem("receipts_session_id");
    const session = getSessionVersion();

    expect(
      setRefreshedTokens(session, "alice-refresh", accessFor("alice", 2), "rotated-refresh"),
    ).toBe(true);
    expect(localStorage.getItem("receipts_session_id")).not.toBeNull();
    expect(getSessionVersion()).toBe(session);

    const otherTab = await openOtherTab();
    otherTab.setRefreshedTokens(
      otherTab.getSessionVersion(),
      "rotated-refresh",
      accessFor("alice", 3),
      "rotated-again",
    );
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).toBe(session);
  });

  it("starts a new session when another tab signs out", async () => {
    const session = getSessionVersion();
    const otherTab = await openOtherTab();

    otherTab.clearTokens();
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).not.toBe(session);
  });

  it("starts a new session when another tab clears all storage", () => {
    const session = getSessionVersion();

    localStorage.clear();
    deliverStorageEvent(null);

    expect(getSessionVersion()).not.toBe(session);
  });

  it("starts a new session when tokens change but the session id is removed", () => {
    const session = getSessionVersion();

    localStorage.removeItem("receipts_session_id");
    localStorage.setItem("receipts_refresh_token", "rotated-refresh");
    deliverStorageEvent("receipts_session_id");

    expect(getSessionVersion()).not.toBe(session);
  });

  it("treats any change to credentials stored without a session id as a new session", () => {
    localStorage.removeItem("receipts_session_id");
    const session = getSessionVersion();

    localStorage.setItem("receipts_refresh_token", "rotated-refresh");
    deliverStorageEvent("receipts_refresh_token");

    expect(getSessionVersion()).not.toBe(session);
  });

  it("ignores storage events for unrelated keys", () => {
    const refreshed = vi.fn();
    const unsubscribe = addTokenRefreshListener(refreshed);

    localStorage.setItem("theme", "dark");
    deliverStorageEvent("theme");

    expect(refreshed).not.toHaveBeenCalled();
    unsubscribe();
  });
});

describe("parseJwtPayload", () => {
  function encodePayload(payload: Record<string, unknown>): string {
    const header = btoa(JSON.stringify({ alg: "HS256", typ: "JWT" }));
    const body = btoa(JSON.stringify(payload));
    return `${header}.${body}.signature`;
  }

  it("parses standard email and role claims", () => {
    const token = encodePayload({
      email: "user@example.com",
      role: ["Admin", "User"],
    });
    const result = parseJwtPayload(token);
    expect(result).toEqual({
      userId: "",
      email: "user@example.com",
      roles: ["Admin", "User"],
      mustResetPassword: false,
    });
  });

  it("parses Microsoft identity claims", () => {
    const token = encodePayload({
      "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress":
        "ms@example.com",
      "http://schemas.microsoft.com/ws/2008/06/identity/claims/role": "Admin",
    });
    const result = parseJwtPayload(token);
    expect(result).toEqual({
      userId: "",
      email: "ms@example.com",
      roles: ["Admin"],
      mustResetPassword: false,
    });
  });

  it("parses must_reset_password claim as true", () => {
    const token = encodePayload({
      email: "user@example.com",
      must_reset_password: "true",
    });
    const result = parseJwtPayload(token);
    expect(result?.mustResetPassword).toBe(true);
  });

  it("parses must_reset_password claim as false when absent", () => {
    const token = encodePayload({
      email: "user@example.com",
    });
    const result = parseJwtPayload(token);
    expect(result?.mustResetPassword).toBe(false);
  });

  it("wraps a single role string into an array", () => {
    const token = encodePayload({
      email: "user@example.com",
      role: "User",
    });
    const result = parseJwtPayload(token);
    expect(result?.roles).toEqual(["User"]);
  });

  it("returns empty roles when no role claim", () => {
    const token = encodePayload({ email: "user@example.com" });
    const result = parseJwtPayload(token);
    expect(result?.roles).toEqual([]);
  });

  it("returns empty email when no email claim", () => {
    const token = encodePayload({ role: "Admin" });
    const result = parseJwtPayload(token);
    expect(result?.email).toBe("");
  });

  it("returns null for invalid token format", () => {
    expect(parseJwtPayload("not-a-jwt")).toBeNull();
  });

  it("returns null for token with only two parts", () => {
    expect(parseJwtPayload("header.payload")).toBeNull();
  });

  it("returns null for token with invalid base64", () => {
    expect(parseJwtPayload("a.!!!invalid!!!.c")).toBeNull();
  });

  it("parses userId from NameIdentifier claim URI", () => {
    const token = encodePayload({
      "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier":
        "user-id-123",
      email: "user@example.com",
    });
    const result = parseJwtPayload(token);
    expect(result?.userId).toBe("user-id-123");
  });

  it("parses userId from sub claim", () => {
    const token = encodePayload({
      sub: "sub-user-456",
      email: "user@example.com",
    });
    const result = parseJwtPayload(token);
    expect(result?.userId).toBe("sub-user-456");
  });
});

describe("token refresh listeners", () => {
  it("calls all registered listeners on notify", () => {
    const listener1 = vi.fn();
    const listener2 = vi.fn();
    const unsub1 = addTokenRefreshListener(listener1);
    const unsub2 = addTokenRefreshListener(listener2);

    notifyTokenRefresh();

    expect(listener1).toHaveBeenCalledOnce();
    expect(listener2).toHaveBeenCalledOnce();

    unsub1();
    unsub2();
  });

  it("unsubscribe prevents future calls", () => {
    const listener = vi.fn();
    const unsub = addTokenRefreshListener(listener);

    unsub();
    notifyTokenRefresh();

    expect(listener).not.toHaveBeenCalled();
  });
});

describe("password change required listeners", () => {
  it("calls all registered listeners on notify", () => {
    const listener1 = vi.fn();
    const listener2 = vi.fn();
    const unsub1 = addPasswordChangeRequiredListener(listener1);
    const unsub2 = addPasswordChangeRequiredListener(listener2);

    notifyPasswordChangeRequired();

    expect(listener1).toHaveBeenCalledOnce();
    expect(listener2).toHaveBeenCalledOnce();

    unsub1();
    unsub2();
  });

  it("unsubscribe prevents future calls", () => {
    const listener = vi.fn();
    const unsub = addPasswordChangeRequiredListener(listener);

    unsub();
    notifyPasswordChangeRequired();

    expect(listener).not.toHaveBeenCalled();
  });
});
