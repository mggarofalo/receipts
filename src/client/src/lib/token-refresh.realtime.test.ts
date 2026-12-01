// @vitest-environment node
import { createServer, type Server } from "node:http";
import { HttpError } from "@microsoft/signalr";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

function jwt(payload: object) {
  return `header.${Buffer.from(JSON.stringify(payload)).toString("base64url")}.signature`;
}
function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>((done) => { resolve = done; });
  return { promise, resolve };
}
// Polls on the event loop. vi.waitFor advances fake timers on every check, which would
// run down the sibling-rotation wait that these tests drive by hand.
async function eventually(assertion: () => void, timeoutMs = 2_000) {
  const deadline = performance.now() + timeoutMs;
  for (;;) {
    try {
      assertion();
      return;
    } catch (error) {
      if (performance.now() > deadline) throw error;
      await new Promise((resolve) => setImmediate(resolve));
    }
  }
}
// Fakes only the clock of the sibling-rotation wait, so the loopback HTTP stack keeps working.
function fakeWaitClock() {
  vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] });
}
// Settles the promise while the fake clock stands still. It fails, rather than hanging,
// if the promise needs the wait's timer to fire.
async function settledWithoutClock<T>(promise: Promise<T>): Promise<T> {
  let settled = false;
  promise.then(() => { settled = true; }, () => { settled = true; });
  await eventually(() => expect(settled, "settled before the wait timed out").toBe(true));
  return promise;
}
// The waiting tab's storage listener, once it is registered after the refusal.
function storageListenerRegistration() {
  const added = vi.spyOn(window, "addEventListener");
  const removed = vi.spyOn(window, "removeEventListener");
  const storageAdds = () => added.mock.calls.filter(([type]) => type === "storage");
  const registered = async () => {
    await eventually(() => expect(storageAdds().length).toBeGreaterThan(0));
    return storageAdds()[0][1];
  };
  return { registered, removed, storageAdds };
}
const signOutElsewhere = () => {
  localStorage.removeItem("receipts_session_id");
  localStorage.removeItem("receipts_access_token");
  localStorage.removeItem("receipts_refresh_token");
  window.dispatchEvent(new Event("storage"));
};
let server: Server;
let origin: string;
let paths: string[];
let refreshStatus: number;
let refreshedToken: string;
let responseGate: ReturnType<typeof deferred> | undefined;
let beforeRefreshResponse: (() => void) | undefined;
let auth: typeof import("./auth");
let refresh: typeof import("./token-refresh");
let api: typeof import("./api-client");

beforeEach(async () => {
  vi.resetModules();
  localStorage.clear();
  paths = [];
  responseGate = undefined;
  beforeRefreshResponse = undefined;
  refreshStatus = 200;
  refreshedToken = jwt({ exp: Math.floor(Date.now() / 1000) + 3600, userId: "alice" });
  vi.stubGlobal("window", Object.assign(new EventTarget(), { location: { href: "/receipts" }, sessionStorage: localStorage }));
  server = createServer(async (request, response) => {
    for await (const chunk of request) void chunk;
    paths.push(request.url!);
    if (request.url === "/proxy/api/auth/refresh") {
      beforeRefreshResponse?.();
      response.writeHead(refreshStatus, { "Content-Type": "application/json" });
      response.end(JSON.stringify({ accessToken: refreshedToken, refreshToken: "rotated" }));
    } else if (request.url === "/proxy/api/auth/login") {
      response.writeHead(401, { "Content-Type": "application/json" });
      response.end(JSON.stringify({ status: 401, detail: "Credentials rejected" }));
    } else if (request.url === "/proxy/api/auth/logout") {
      await responseGate?.promise;
      response.writeHead(204);
      response.end();
    } else if (request.url === "/proxy/api/accounts") {
      response.writeHead(200, { "Content-Type": "application/json" });
      response.end(JSON.stringify({ data: [], total: 0, offset: 0, limit: 50 }));
    } else {
      response.writeHead(404);
      response.end();
    }
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const address = server.address();
  if (!address || typeof address === "string") throw new Error("TCP listener required");
  origin = `http://127.0.0.1:${address.port}`;
  vi.stubEnv("VITE_API_URL", `${origin}/proxy///`);
  auth = await import("./auth");
  refresh = await import("./token-refresh");
  api = await import("./api-client");
  auth.setTokens(refreshedToken, "refresh");
});
afterEach(async () => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  responseGate?.resolve();
  auth.clearTokens();
  server.closeAllConnections();
  await new Promise<void>((resolve, reject) => server.close((error) => error ? reject(error) : resolve()));
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe("connection expiry hints over native refresh HTTP", () => {
  it.each([
    ["missing expiry", () => jwt({ userId: "alice" })],
    ["string expiry", () => jwt({ exp: String(Math.floor(Date.now() / 1000) + 3600) })],
    ["null expiry", () => jwt({ exp: null })],
    ["malformed payload", () => "header.not-json.signature"],
    ["malformed token", () => "not-a-jwt"],
    ["expired", () => jwt({ exp: Math.floor(Date.now() / 1000) - 1 })],
    ["inside clock margin", () => jwt({ exp: Math.floor(Date.now() / 1000) + 20 })],
    ["nonfinite expiry", () => `header.${Buffer.from('{"exp":1e309}').toString("base64url")}.signature`],
  ])("refreshes %s rather than treating it as indefinitely valid", async (_name, makeToken) => {
    auth.setTokens(makeToken(), "refresh");
    const result = await refresh.getConnectionAccessToken(auth.getSessionVersion(), new AbortController().signal);
    expect(result).toBe(refreshedToken);
    expect(auth.getRefreshToken()).toBe("rotated");
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
  });

  it("reuses an unexpired base64url JWT with Unicode payload without rotating", async () => {
    const access = jwt({ exp: Math.floor(Date.now() / 1000) + 3600, name: "Café 🧾" });
    auth.setTokens(access, "refresh");
    const result = await refresh.getConnectionAccessToken(auth.getSessionVersion(), new AbortController().signal);
    expect(result).toBe(access);
    expect(paths).toEqual([]);
    expect(auth.getRefreshToken()).toBe("refresh");
  });

  it("does not accept a successful refresh response whose JWT is already expired", async () => {
    refreshedToken = jwt({ exp: Math.floor(Date.now() / 1000) - 60 });
    auth.setTokens("invalid", "refresh");
    await expect(refresh.getConnectionAccessToken(auth.getSessionVersion(), new AbortController().signal)).rejects.toThrow("unexpired");
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
    expect(auth.getRefreshToken()).toBe("rotated");
  });

  it("does not issue a refresh after its local lifecycle was already cancelled", async () => {
    auth.setTokens("invalid", "refresh");
    const lifetime = new AbortController();
    lifetime.abort();
    await expect(refresh.getConnectionAccessToken(auth.getSessionVersion(), lifetime.signal)).rejects.toMatchObject({ name: "AbortError" });
    expect(paths).toEqual([]);
  });
});

describe("connection token the server already refused", () => {
  it("refreshes a rejected token even though it has not expired", async () => {
    const rejected = jwt({ exp: Math.floor(Date.now() / 1000) + 3600, userId: "alice", stamp: "old" });
    auth.setTokens(rejected, "refresh");
    const result = await refresh.getConnectionAccessToken(auth.getSessionVersion(), new AbortController().signal, rejected);
    expect(result).toBe(refreshedToken);
    expect(result).not.toBe(rejected);
    expect(auth.getAccessToken()).toBe(refreshedToken);
    expect(auth.getRefreshToken()).toBe("rotated");
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
  });

  it("reuses an unexpired token that differs from the rejected one", async () => {
    const current = jwt({ exp: Math.floor(Date.now() / 1000) + 3600, userId: "alice", stamp: "new" });
    auth.setTokens(current, "refresh");
    const result = await refresh.getConnectionAccessToken(auth.getSessionVersion(), new AbortController().signal, "an-older-refused-token");
    expect(result).toBe(current);
    expect(paths).toEqual([]);
    expect(auth.getRefreshToken()).toBe("refresh");
  });

  it("throws a refused error without clearing the session when the server refuses the refresh", async () => {
    refreshStatus = 401;
    const rejected = jwt({ exp: Math.floor(Date.now() / 1000) + 3600, userId: "alice", stamp: "old" });
    auth.setTokens(rejected, "refresh");
    const sessionVersion = auth.getSessionVersion();
    fakeWaitClock();
    const { registered } = storageListenerRegistration();
    const attempt = refresh.getConnectionAccessToken(sessionVersion, new AbortController().signal, rejected);
    attempt.catch(() => {});
    await registered();
    await vi.advanceTimersByTimeAsync(refresh.SIBLING_ROTATION_WAIT_MS);
    await expect(attempt).rejects.toBeInstanceOf(refresh.ConnectionRefreshRefusedError);
    await expect(attempt).rejects.toMatchObject({ name: "ConnectionRefreshRefusedError" });
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
    expect(auth.getSessionVersion()).toBe(sessionVersion);
    expect(auth.getAccessToken()).toBe(rejected);
    expect(auth.getRefreshToken()).toBe("refresh");
  });

  it.each([500, 503])("keeps the retryable error, not the refused one, when the refresh fails with %i", async (status) => {
    refreshStatus = status;
    const rejected = jwt({ exp: Math.floor(Date.now() / 1000) + 3600, userId: "alice", stamp: "old" });
    auth.setTokens(rejected, "refresh");
    const sessionVersion = auth.getSessionVersion();
    const attempt = refresh.getConnectionAccessToken(sessionVersion, new AbortController().signal, rejected);
    await expect(attempt).rejects.toThrow("Unable to obtain an unexpired connection token");
    await expect(attempt).rejects.not.toBeInstanceOf(refresh.ConnectionRefreshRefusedError);
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
    expect(auth.getSessionVersion()).toBe(sessionVersion);
    expect(auth.getAccessToken()).toBe(rejected);
    expect(auth.getRefreshToken()).toBe("refresh");
  });

  it("keeps the retryable error when the refresh cannot reach the server", async () => {
    const rejected = jwt({ exp: Math.floor(Date.now() / 1000) + 3600, userId: "alice", stamp: "old" });
    auth.setTokens(rejected, "refresh");
    const sessionVersion = auth.getSessionVersion();
    vi.stubGlobal("fetch", vi.fn().mockRejectedValue(new TypeError("Failed to fetch")));
    const attempt = refresh.getConnectionAccessToken(sessionVersion, new AbortController().signal, rejected);
    await expect(attempt).rejects.toThrow("Unable to obtain an unexpired connection token");
    await expect(attempt).rejects.not.toBeInstanceOf(refresh.ConnectionRefreshRefusedError);
    expect(auth.getSessionVersion()).toBe(sessionVersion);
    expect(auth.getRefreshToken()).toBe("refresh");
  });

  it("throws a refused error with no network call when there is no refresh token", async () => {
    auth.clearTokens();
    const sessionVersion = auth.getSessionVersion();
    await expect(refresh.getConnectionAccessToken(sessionVersion, new AbortController().signal))
      .rejects.toBeInstanceOf(refresh.ConnectionRefreshRefusedError);
    expect(paths).toEqual([]);
  });

  it("throws without clearing the session when the refresh returns the same rejected token", async () => {
    const rejected = refreshedToken;
    auth.setTokens(rejected, "refresh");
    const sessionVersion = auth.getSessionVersion();
    await expect(refresh.getConnectionAccessToken(sessionVersion, new AbortController().signal, rejected)).rejects.toThrow("Unable to obtain an unexpired connection token");
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
    expect(auth.getSessionVersion()).toBe(sessionVersion);
    expect(auth.getAccessToken()).toBe(rejected);
    expect(auth.getRefreshToken()).toBe("rotated");
  });
});

describe("attemptTokenRefresh outcome", () => {
  it("reports a server-refused refresh as false and keeps the session", async () => {
    refreshStatus = 401;
    auth.setTokens("stale-access", "refresh");
    const sessionVersion = auth.getSessionVersion();
    fakeWaitClock();
    const { registered } = storageListenerRegistration();
    const attempt = refresh.attemptTokenRefresh();
    await registered();
    await vi.advanceTimersByTimeAsync(refresh.SIBLING_ROTATION_WAIT_MS);
    await expect(attempt).resolves.toBe(false);
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
    expect(auth.getSessionVersion()).toBe(sessionVersion);
    expect(auth.getAccessToken()).toBe("stale-access");
    expect(auth.getRefreshToken()).toBe("refresh");
  });

  it("adopts tokens another tab of the session rotated while this refresh was refused", async () => {
    refreshStatus = 401;
    const rotatedAccess = jwt({ sub: "alice", exp: Math.floor(Date.now() / 1000) + 3600 });
    auth.setTokens(jwt({ sub: "alice" }), "refresh");
    const sessionVersion = auth.getSessionVersion();
    beforeRefreshResponse = () => {
      // Another tab's rotation: new tokens under the same session id.
      localStorage.setItem("receipts_access_token", rotatedAccess);
      localStorage.setItem("receipts_refresh_token", "rotated-elsewhere");
    };

    await expect(refresh.attemptTokenRefresh()).resolves.toBe(true);
    expect(auth.getSessionVersion()).toBe(sessionVersion);
    expect(auth.getAccessToken()).toBe(rotatedAccess);
    expect(auth.getRefreshToken()).toBe("rotated-elsewhere");
  });

  it("keeps a refusal when another tab signed in as a new session meanwhile", async () => {
    refreshStatus = 401;
    auth.setTokens("stale-access", "refresh");
    beforeRefreshResponse = () => {
      localStorage.setItem("receipts_session_id", "other-session");
      localStorage.setItem("receipts_refresh_token", "other-refresh");
    };

    await expect(refresh.attemptTokenRefresh()).resolves.toBe(false);
  });

  it("adopts tokens a sibling tab stores after this refresh was already refused", async () => {
    refreshStatus = 401;
    const rotatedAccess = jwt({ sub: "alice", exp: Math.floor(Date.now() / 1000) + 3600 });
    auth.setTokens(jwt({ sub: "alice" }), "refresh");
    const sessionVersion = auth.getSessionVersion();
    fakeWaitClock();
    const { registered } = storageListenerRegistration();

    const attempt = refresh.attemptTokenRefresh();
    await registered();
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
    // The winning tab writes its rotation only now, after our 401 arrived.
    localStorage.setItem("receipts_access_token", rotatedAccess);
    localStorage.setItem("receipts_refresh_token", "rotated-elsewhere");
    window.dispatchEvent(new Event("storage"));

    await expect(settledWithoutClock(attempt)).resolves.toBe(true);
    expect(auth.getSessionVersion()).toBe(sessionVersion);
    expect(auth.getAccessToken()).toBe(rotatedAccess);
    expect(auth.getRefreshToken()).toBe("rotated-elsewhere");
  });

  it("ends the wait promptly with a refusal when another tab signs in a new session", async () => {
    refreshStatus = 401;
    auth.setTokens("stale-access", "refresh");
    const sessionVersion = auth.getSessionVersion();
    fakeWaitClock();
    const { registered } = storageListenerRegistration();

    const attempt = refresh.attemptTokenRefresh();
    await registered();
    localStorage.setItem("receipts_session_id", "other-session");
    localStorage.setItem("receipts_access_token", "other-access");
    localStorage.setItem("receipts_refresh_token", "other-refresh");
    window.dispatchEvent(new Event("storage"));

    await expect(settledWithoutClock(attempt)).resolves.toBe(false);
    expect(auth.getSessionVersion()).not.toBe(sessionVersion);
    expect(auth.getRefreshToken()).toBe("other-refresh");
  });

  it.each([
    ["a sibling rotation", () => {
      localStorage.setItem("receipts_refresh_token", "rotated-elsewhere");
      window.dispatchEvent(new Event("storage"));
    }],
    ["a new session", () => {
      localStorage.setItem("receipts_session_id", "other-session");
      localStorage.setItem("receipts_refresh_token", "other-refresh");
      window.dispatchEvent(new Event("storage"));
    }],
    ["the wait running out", () => vi.advanceTimersByTimeAsync(refresh.SIBLING_ROTATION_WAIT_MS)],
  ])("removes its storage listener once %s ends the wait", async (_name, end) => {
    refreshStatus = 401;
    auth.setTokens("stale-access", "refresh");
    fakeWaitClock();
    const { registered, removed } = storageListenerRegistration();

    const attempt = refresh.attemptTokenRefresh();
    const listener = await registered();
    await end();
    await settledWithoutClock(attempt);

    expect(removed).toHaveBeenCalledWith("storage", listener);
  });

  it("reports a successful refresh as true", async () => {
    auth.setTokens("stale-access", "refresh");
    await expect(refresh.attemptTokenRefresh()).resolves.toBe(true);
    expect(auth.getAccessToken()).toBe(refreshedToken);
    expect(auth.getRefreshToken()).toBe("rotated");
  });
});

describe("waiting for a sibling rotation after a refusal", () => {
  const future = () => Math.floor(Date.now() / 1000) + 3600;

  // A refusal with one HTTP-style caller and one connection caller waiting on it.
  async function refusedCallers() {
    refreshStatus = 401;
    auth.setTokens(jwt({ sub: "alice" }), "refresh");
    const sessionVersion = auth.getSessionVersion();
    const tokenRefreshes = vi.fn();
    const unsubscribe = auth.addTokenRefreshListener(tokenRefreshes);
    fakeWaitClock();
    const { registered } = storageListenerRegistration();
    const attempt = refresh.attemptTokenRefresh();
    const connection = refresh.getConnectionAccessToken(sessionVersion, new AbortController().signal);
    connection.catch(() => {});
    await registered();
    const settled = async () => {
      const [attempted, connected] = await settledWithoutClock(Promise.allSettled([attempt, connection]));
      unsubscribe();
      return { attempted, connected };
    };
    return { sessionVersion, tokenRefreshes, settled };
  }

  it("ends the wait at once and adopts nothing when another tab signs out", async () => {
    const { sessionVersion, tokenRefreshes, settled } = await refusedCallers();

    signOutElsewhere();
    const { attempted, connected } = await settled();

    expect(attempted).toEqual({ status: "fulfilled", value: false });
    // The connection's session is gone, so it stops as cancelled work, not as a refusal.
    expect(connected).toMatchObject({ status: "rejected", reason: { name: "AbortError" } });
    expect(tokenRefreshes).not.toHaveBeenCalled();
    expect(auth.getSessionVersion()).not.toBe(sessionVersion);
    expect(auth.getAccessToken()).toBeNull();
    expect(auth.getRefreshToken()).toBeNull();
    expect(paths).toEqual(["/proxy/api/auth/refresh"]);
  });

  it.each([
    ["in one write", () => {
      localStorage.setItem("receipts_access_token", jwt({ sub: "mallory", exp: future() }));
      localStorage.setItem("receipts_refresh_token", "mallory-refresh");
      window.dispatchEvent(new Event("storage"));
    }],
    ["access token first, as a rotation writes", () => {
      localStorage.setItem("receipts_access_token", jwt({ sub: "mallory", exp: future() }));
      window.dispatchEvent(new Event("storage"));
      localStorage.setItem("receipts_refresh_token", "mallory-refresh");
      window.dispatchEvent(new Event("storage"));
    }],
  ])("does not adopt another user's tokens stored under the same session id (%s)", async (_name, write) => {
    const { sessionVersion, tokenRefreshes, settled } = await refusedCallers();
    const sessionId = localStorage.getItem("receipts_session_id");

    write();
    const { attempted, connected } = await settled();

    expect(localStorage.getItem("receipts_session_id")).toBe(sessionId);
    expect(attempted).toEqual({ status: "fulfilled", value: false });
    expect(connected).toMatchObject({ status: "rejected", reason: { name: "AbortError" } });
    expect(tokenRefreshes).not.toHaveBeenCalled();
    expect(auth.getSessionVersion()).not.toBe(sessionVersion);
    // The other user's credentials are left alone; this tab neither adopts nor clears them.
    expect(auth.getRefreshToken()).toBe("mallory-refresh");
  });

  it.each(["adopt", "refuse"] as const)(
    "lets callers that join during the wait share one refresh and %s together",
    async (ending) => {
      refreshStatus = 401;
      auth.setTokens(jwt({ sub: "alice" }), "refresh");
      const sessionVersion = auth.getSessionVersion();
      const rotatedAccess = jwt({ sub: "alice", exp: future() });
      fakeWaitClock();
      const { registered, storageAdds } = storageListenerRegistration();

      const first = refresh.attemptTokenRefresh();
      await registered();
      // These start after the 401 arrived, while the first caller is still waiting.
      const second = refresh.attemptTokenRefresh();
      const connection = refresh.getConnectionAccessToken(sessionVersion, new AbortController().signal);
      connection.catch(() => {});

      if (ending === "adopt") {
        localStorage.setItem("receipts_access_token", rotatedAccess);
        localStorage.setItem("receipts_refresh_token", "rotated-elsewhere");
        window.dispatchEvent(new Event("storage"));
      } else {
        await vi.advanceTimersByTimeAsync(refresh.SIBLING_ROTATION_WAIT_MS);
      }
      const results = await settledWithoutClock(Promise.allSettled([first, second, connection]));

      expect(paths).toEqual(["/proxy/api/auth/refresh"]);
      expect(storageAdds()).toHaveLength(1);
      expect(auth.getSessionVersion()).toBe(sessionVersion);
      if (ending === "adopt") {
        expect(results).toEqual([
          { status: "fulfilled", value: true },
          { status: "fulfilled", value: true },
          { status: "fulfilled", value: rotatedAccess },
        ]);
      } else {
        expect(results.slice(0, 2)).toEqual([
          { status: "fulfilled", value: false },
          { status: "fulfilled", value: false },
        ]);
        expect(results[2]).toMatchObject({ status: "rejected" });
        expect((results[2] as PromiseRejectedResult).reason).toBeInstanceOf(refresh.ConnectionRefreshRefusedError);
        expect(auth.getRefreshToken()).toBe("refresh");
      }
    },
  );
});

describe("isUnauthorizedConnectionError", () => {
  // Mirrors HttpConnection._getNegotiationResponse, which wraps the HttpError in a
  // FailedToNegotiateWithServerError (not exported) whose message embeds the status.
  function negotiateFailure(inner: unknown) {
    const error = new Error("Failed to complete negotiation with the server: " + inner);
    error.name = "FailedToNegotiateWithServerError";
    return error;
  }

  it.each([
    ["a negotiate 401", negotiateFailure(new HttpError("Unauthorized", 401))],
    ["an HttpError with statusCode 401", new HttpError("Unauthorized", 401)],
    ["an Error carrying statusCode 401", Object.assign(new Error("Refused"), { statusCode: 401 })],
  ])("is true for %s", (_name, error) => {
    expect(refresh.isUnauthorizedConnectionError(error)).toBe(true);
  });

  it.each([
    ["a negotiate 500", negotiateFailure(new HttpError("Internal Server Error", 500))],
    ["a negotiate 403", negotiateFailure(new HttpError("Forbidden", 403))],
    ["an HttpError with statusCode 500", new HttpError("Internal Server Error", 500)],
    ["a network failure", negotiateFailure(new TypeError("Failed to fetch"))],
    ["a plain error", new Error("offline")],
    ["a non-Error value", { statusCode: 401 }],
    ["undefined", undefined],
  ])("is false for %s", (_name, error) => {
    expect(refresh.isUnauthorizedConnectionError(error)).toBe(false);
  });
});

describe("API base path and authentication endpoint ownership", () => {
  it("uses the normalized prefix for actual HTTP reads and rejects login without attempting refresh", async () => {
    const accounts = await api.client.GET("/api/accounts");
    const login = await api.client.POST("/api/auth/login", { body: { email: "alice@example.test", password: "incorrect" } });
    expect(accounts.response.status).toBe(200);
    expect(login.response.status).toBe(401);
    expect(paths).toEqual(["/proxy/api/accounts", "/proxy/api/auth/login"]);
    expect(auth.getRefreshToken()).toBe("refresh");
  });

  it("lets captured prefixed logout finish after immediate local clearing without replay or replacement-token mutation", async () => {
    responseGate = deferred();
    const request = api.client.POST("/api/auth/logout");
    await vi.waitFor(() => expect(paths).toEqual(["/proxy/api/auth/logout"]));
    auth.clearTokens();
    auth.setTokens("bob-access", "bob-refresh");
    responseGate.resolve();
    expect((await request).response.status).toBe(204);
    expect(auth.getRefreshToken()).toBe("bob-refresh");
    expect(paths).toEqual(["/proxy/api/auth/logout"]);
  });

  it.each([
    ["", "/hubs/entities"],
    ["/gateway///", "/gateway/hubs/entities"],
    ["https://other-api.example.test/", "https://other-api.example.test/hubs/entities"],
    ["https://other-api.example.test/gateway///", "https://other-api.example.test/gateway/hubs/entities"],
  ])("preserves endpoint joining for configured base %s", async (base, expected) => {
    vi.resetModules();
    vi.stubEnv("VITE_API_URL", base);
    const { apiUrl } = await import("./api-config");
    expect(apiUrl("/hubs/entities")).toBe(expected);
  });
});
