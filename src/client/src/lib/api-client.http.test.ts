// @vitest-environment node
import { createServer, type Server, type ServerResponse } from "node:http";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// Use native fetch and a real loopback server: a fetch mock that does not consume
// the Request body cannot detect a broken authenticated mutation replay.
interface ReceivedRequest {
  method: string;
  path: string;
  authorization: string | undefined;
  contentType: string | undefined;
  body: string;
}

function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

let server: Server;
let requests: ReceivedRequest[];
let refreshGate: ReturnType<typeof deferred>;
let unauthorizedGate: ReturnType<typeof deferred> | undefined;
let responseBodyGate: ReturnType<typeof deferred> | undefined;
let responseGate: ReturnType<typeof deferred> | undefined;
let refreshStatus: number;
let disconnectRefresh: boolean;
let finalStatus: number;
let finalBody: unknown;
let client: typeof import("./api-client").client;
let auth: typeof import("./auth");
let errorBus: typeof import("./server-error-bus");
let refresh: typeof import("./token-refresh");
let cleanupListeners: Array<() => void>;
// Access tokens that name a user, so another tab's rotation can be adopted.
const aliceExpired = `e30.${btoa(JSON.stringify({ sub: "alice" }))}.sig`;
const aliceRotated = `e30.${btoa(JSON.stringify({ sub: "alice", n: 2 }))}.sig`;
// A rotation a connection can use: it carries an expiry well in the future.
const aliceRotatedLive = `e30.${btoa(JSON.stringify({ sub: "alice", n: 3, exp: 4_102_444_800 }))}.sig`;
const malloryAccess = `e30.${btoa(JSON.stringify({ sub: "mallory" }))}.sig`;
const receiptId = "11111111-1111-1111-1111-111111111111";
const receipt = {
  location: 'Café "North"',
  date: "2026-01-02",
  taxAmount: 1.23,
};

function sendJson(response: ServerResponse, status: number, body: unknown) {
  response.writeHead(status, { "Content-Type": "application/json" });
  response.end(JSON.stringify(body));
}

const businessRequests = () =>
  requests.filter((r) => r.path !== "/api/auth/refresh");
const refreshRequests = () =>
  requests.filter((r) => r.path === "/api/auth/refresh");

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
  promise.then(
    () => {
      settled = true;
    },
    () => {
      settled = true;
    },
  );
  await eventually(() =>
    expect(settled, "settled before the wait timed out").toBe(true),
  );
  return promise;
}

// The refused refresh's storage listener, once its wait for a sibling tab has begun.
function storageListenerRegistration() {
  const added = vi.spyOn(window, "addEventListener");
  const storageAdds = () =>
    added.mock.calls.filter(([type]) => type === "storage");
  const registered = () =>
    eventually(() => expect(storageAdds().length).toBeGreaterThan(0));
  return { registered, storageAdds };
}

// Counts session boundaries this tab observes, including any clearTokens of its own.
function countSessionChanges() {
  const changes = vi.fn();
  cleanupListeners.push(auth.addSessionChangeListener(changes));
  return changes;
}

beforeEach(async () => {
  vi.resetModules();
  requests = [];
  cleanupListeners = [];
  refreshGate = deferred();
  unauthorizedGate = undefined;
  responseBodyGate = undefined;
  responseGate = undefined;
  refreshStatus = 200;
  disconnectRefresh = false;
  finalStatus = 200;
  finalBody = { data: [], total: 0, offset: 0, limit: 50 };
  localStorage.clear();
  vi.stubGlobal(
    "window",
    Object.assign(new EventTarget(), {
      location: { href: "/receipts" },
      sessionStorage: localStorage,
    }),
  );

  server = createServer(async (request, response) => {
    let body = "";
    for await (const chunk of request) body += chunk;
    requests.push({
      method: request.method!,
      path: request.url!,
      authorization: request.headers.authorization,
      contentType: request.headers["content-type"],
      body,
    });
    if (request.url === "/api/auth/refresh") {
      await refreshGate.promise;
      if (disconnectRefresh) {
        response.destroy();
        return;
      }
      sendJson(
        response,
        refreshStatus,
        refreshStatus === 200
          ? { accessToken: "renewed-access", refreshToken: "renewed-refresh" }
          : { status: refreshStatus, detail: "Refresh token expired" },
      );
    } else if (
      request.headers.authorization === "Bearer expired-access" ||
      request.headers.authorization === `Bearer ${aliceExpired}`
    ) {
      if (request.url === "/api/receipts") await unauthorizedGate?.promise;
      sendJson(response, 401, { status: 401 });
    } else {
      await responseGate?.promise;
      if (responseBodyGate) {
        const body = JSON.stringify(finalBody);
        response.writeHead(finalStatus, { "Content-Type": "application/json" });
        response.write(body.slice(0, 1));
        await responseBodyGate.promise;
        response.end(body.slice(1));
      } else {
        sendJson(response, finalStatus, finalBody);
      }
    }
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const address = server.address();
  if (!address || typeof address === "string")
    throw new Error("Expected TCP listener");
  vi.stubEnv("VITE_API_URL", `http://127.0.0.1:${address.port}`);
  ({ client } = await import("./api-client"));
  auth = await import("./auth");
  errorBus = await import("./server-error-bus");
  refresh = await import("./token-refresh");
  auth.setTokens("expired-access", "valid-refresh");
});

afterEach(async () => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  refreshGate.resolve();
  unauthorizedGate?.resolve();
  responseBodyGate?.resolve();
  responseGate?.resolve();
  cleanupListeners.forEach((unsubscribe) => unsubscribe());
  server.closeAllConnections();
  await new Promise<void>((resolve, reject) =>
    server.close((error) => (error ? reject(error) : resolve())),
  );
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe("authenticated replay over native HTTP", () => {
  it.each(["GET", "POST"] as const)(
    "aborts an old %s while its successful JSON body is still streaming",
    async (method) => {
      auth.setTokens("alice-access", "alice-refresh");
      responseBodyGate = deferred();
      const headersObserved = deferred();
      client.use({
        onResponse: () => {
          headersObserved.resolve();
        },
      });
      const pending = (
        method === "GET"
          ? client.GET("/api/cards")
          : client.POST("/api/receipts", { body: receipt })
      ).then(
        (result) => ({ result, error: undefined }),
        (error: unknown) => ({ result: undefined, error }),
      );
      await headersObserved.promise;
      auth.clearTokens();
      auth.setTokens("bob-access", "bob-refresh");
      responseBodyGate.resolve();

      const outcome = await pending;

      expect(outcome.error).toMatchObject({ name: "AbortError" });
      expect(outcome.result).toBeUndefined();
      expect(auth.getAccessToken()).toBe("bob-access");
    },
  );

  it.each(["login", "change-password"] as const)(
    "does not deliver an old %s completion to a replacement session",
    async (operation) => {
      auth.setTokens("alice-access", "alice-refresh");
      responseGate = deferred();
      finalBody = {
        accessToken: "obsolete-access",
        refreshToken: "obsolete-refresh",
      };
      const pending = (
        operation === "login"
          ? client.POST("/api/auth/login", {
              body: { email: "Alice", password: "password" },
            })
          : client.POST("/api/auth/change-password", {
              body: { currentPassword: "old", newPassword: "new" },
            })
      ).then(
        (result) => ({ result, error: undefined }),
        (error: unknown) => ({ result: undefined, error }),
      );
      await vi.waitFor(() => expect(requests).toHaveLength(1));
      auth.clearTokens();
      auth.setTokens("bob-access", "bob-refresh");
      responseGate.resolve();

      const outcome = await pending;

      expect(outcome.error).toMatchObject({ name: "AbortError" });
      expect(auth.getAccessToken()).toBe("bob-access");
    },
  );

  it.each([500, 503, 403])(
    "does not publish an old logout %s failure into a replacement session",
    async (status) => {
      auth.setTokens("alice-access", "alice-refresh");
      const token = auth.getAccessToken();
      auth.clearTokens();
      responseGate = deferred();
      finalStatus = status;
      finalBody = {
        status,
        detail:
          status === 403 ? "Password change required" : "Old logout failed",
      };
      const serverError = vi.fn();
      const passwordRequired = vi.fn();
      cleanupListeners.push(
        errorBus.addServerErrorListener(serverError),
        auth.addPasswordChangeRequiredListener(passwordRequired),
      );
      const pending = client
        .POST("/api/auth/logout", {
          headers: { Authorization: `Bearer ${token}` },
        })
        .catch(() => undefined);
      await vi.waitFor(() => expect(requests).toHaveLength(1));

      auth.setTokens("bob-access", "bob-refresh");
      responseGate.resolve();
      await pending;

      expect(serverError).not.toHaveBeenCalled();
      expect(passwordRequired).not.toHaveBeenCalled();
      expect(auth.getAccessToken()).toBe("bob-access");
    },
  );

  it("does not dispatch a mutation if login changes before transport starts", async () => {
    const pending = client.POST("/api/receipts", { body: receipt }).then(
      (result) => ({ result, error: undefined }),
      (error: unknown) => ({ result: undefined, error }),
    );
    auth.clearTokens();
    auth.setTokens("bob-access", "bob-refresh");
    refreshGate.resolve();

    const outcome = await pending;

    expect(outcome.error).toMatchObject({ name: "AbortError" });
    expect(requests).toHaveLength(0);
    expect(auth.getAccessToken()).toBe("bob-access");
  });

  it.each(["POST", "PUT", "DELETE"] as const)(
    "replays the exact %s JSON body once after refreshing",
    async (method) => {
      finalStatus = method === "POST" ? 200 : 204;
      finalBody = { id: receiptId, ...receipt };
      refreshGate.resolve();
      const body =
        method === "DELETE"
          ? [receiptId]
          : method === "PUT"
            ? { id: receiptId, ...receipt }
            : receipt;

      const result =
        method === "POST"
          ? await client.POST("/api/receipts", { body: receipt })
          : method === "PUT"
            ? await client.PUT("/api/receipts/{id}", {
                params: { path: { id: receiptId } },
                body: { id: receiptId, ...receipt },
              })
            : await client.DELETE("/api/receipts", { body: [receiptId] });

      expect(result.response.status).toBe(finalStatus);
      expect(businessRequests()).toHaveLength(2);
      expect(businessRequests().map((r) => r.body)).toEqual([
        JSON.stringify(body),
        JSON.stringify(body),
      ]);
      expect(businessRequests().map((r) => r.method)).toEqual([method, method]);
      expect(businessRequests()[1]).toMatchObject({
        path: businessRequests()[0].path,
        authorization: "Bearer renewed-access",
        contentType: "application/json",
      });
      expect(refreshRequests()).toHaveLength(1);
      expect(JSON.parse(refreshRequests()[0].body)).toEqual({
        refreshToken: "valid-refresh",
      });
    },
  );

  it("retains GET refresh and deduplicates concurrent requests", async () => {
    const pending = Promise.all([
      client.GET("/api/cards"),
      client.GET("/api/cards"),
      client.GET("/api/cards"),
    ]);
    await vi.waitFor(() => {
      expect(businessRequests()).toHaveLength(3);
      expect(refreshRequests()).toHaveLength(1);
    });
    refreshGate.resolve();

    const results = await pending;

    expect(results.map((r) => r.data)).toEqual([
      finalBody,
      finalBody,
      finalBody,
    ]);
    expect(refreshRequests()).toHaveLength(1);
    expect(businessRequests()).toHaveLength(6);
    expect(
      businessRequests()
        .slice(3)
        .every((r) => r.authorization === "Bearer renewed-access"),
    ).toBe(true);
  });

  it("terminates a failed refresh without replay and expires the current session", async () => {
    refreshStatus = 401;
    refreshGate.resolve();
    fakeWaitClock();
    const storage = storageListenerRegistration();

    const pending = client.GET("/api/cards");
    await storage.registered();
    await vi.advanceTimersByTimeAsync(refresh.SIBLING_ROTATION_WAIT_MS);
    const result = await pending;

    expect(result.error).toMatchObject({ status: 401 });
    expect(businessRequests()).toHaveLength(1);
    expect(refreshRequests()).toHaveLength(1);
    expect(auth.getAccessToken()).toBeNull();
    expect(auth.getRefreshToken()).toBeNull();
    expect(window.location.href).toBe("/login");
    expect(errorBus.consumeLoginFlash()).toBe(
      "Your session expired. Please sign in again.",
    );
  });

  it("terminates a disconnected refresh without replay", async () => {
    disconnectRefresh = true;
    refreshGate.resolve();

    const result = await client.GET("/api/cards");

    expect(result.error).toMatchObject({ status: 401 });
    expect(refreshRequests()).toHaveLength(1);
    expect(businessRequests()).toHaveLength(1);
    expect(auth.getAccessToken()).toBeNull();
    expect(window.location.href).toBe("/login");
  });

  it("does not refresh a rejected login", async () => {
    const result = await client.POST("/api/auth/login", {
      body: { email: "alice@example.com", password: "wrong" },
    });

    expect(result.error).toMatchObject({ status: 401 });
    expect(refreshRequests()).toHaveLength(0);
    expect(auth.getAccessToken()).toBe("expired-access");
    expect(window.location.href).toBe("/receipts");
  });

  it("shares one refresh between a proactive refresh and an unauthorized request", async () => {
    const { attemptTokenRefresh } = await import("./api-client");
    const proactive = attemptTokenRefresh();
    await vi.waitFor(() => expect(refreshRequests()).toHaveLength(1));
    const request = client.GET("/api/cards");
    await vi.waitFor(() => expect(businessRequests()).toHaveLength(1));
    refreshGate.resolve();

    expect(await proactive).toBe(true);
    expect((await request).response.status).toBe(200);
    expect(refreshRequests()).toHaveLength(1);
    expect(businessRequests()).toHaveLength(2);
  });

  it("reuses renewed credentials when an earlier request's 401 arrives after refresh", async () => {
    unauthorizedGate = deferred();
    const delayed = client.GET("/api/receipts");
    await vi.waitFor(() => expect(businessRequests()).toHaveLength(1));
    refreshGate.resolve();

    expect((await client.GET("/api/cards")).response.status).toBe(200);
    unauthorizedGate.resolve();

    expect((await delayed).response.status).toBe(200);
    expect(refreshRequests()).toHaveLength(1);
    expect(businessRequests()).toHaveLength(4);
    expect(businessRequests()[3].authorization).toBe("Bearer renewed-access");
  });

  it("does not refresh repeatedly when the replay is also unauthorized", async () => {
    finalStatus = 401;
    finalBody = { status: 401 };
    refreshGate.resolve();

    const result = await client.GET("/api/cards");

    expect(result.error).toMatchObject({ status: 401 });
    expect(businessRequests()).toHaveLength(2);
    expect(refreshRequests()).toHaveLength(1);
  });

  it("applies the password-change policy to a retried 403", async () => {
    const listener = vi.fn();
    cleanupListeners.push(auth.addPasswordChangeRequiredListener(listener));
    finalStatus = 403;
    finalBody = { status: 403, detail: "Password change required" };
    refreshGate.resolve();

    const result = await client.GET("/api/cards");

    expect(result.error).toEqual(finalBody);
    expect(listener).toHaveBeenCalledOnce();
    expect(businessRequests()).toHaveLength(2);
  });

  it("publishes a retried server failure exactly once and normalizes its body", async () => {
    const listener = vi.fn();
    cleanupListeners.push(errorBus.addServerErrorListener(listener));
    finalStatus = 503;
    finalBody = "Service temporarily unavailable";
    refreshGate.resolve();

    const result = await client.GET("/api/cards");

    expect(result.error).toEqual({ status: 503, detail: finalBody });
    expect(listener).toHaveBeenCalledExactlyOnceWith(503);
  });

  it("never submits an aborted mutation while another refresh waiter can still finish", async () => {
    const controller = new AbortController();
    const pending = client
      .POST("/api/receipts", { body: receipt, signal: controller.signal })
      .then(
        (result) => ({ result, error: undefined }),
        (error: unknown) => ({ result: undefined, error }),
      );
    await vi.waitFor(() => expect(refreshRequests()).toHaveLength(1));
    const otherRequest = client.GET("/api/cards");
    await vi.waitFor(() => expect(businessRequests()).toHaveLength(2));
    controller.abort();
    refreshGate.resolve();

    const outcome = await pending;

    expect(outcome.error).toMatchObject({ name: "AbortError" });
    expect((await otherRequest).response.status).toBe(200);
    expect(businessRequests().filter((r) => r.method === "POST")).toHaveLength(
      1,
    );
    expect(businessRequests()).toHaveLength(3);
    expect(refreshRequests()).toHaveLength(1);
  });

  it.each(["logout", "new login"] as const)(
    "does not restore tokens or replay when %s occurs during refresh",
    async (transition) => {
      const listener = vi.fn();
      cleanupListeners.push(auth.addTokenRefreshListener(listener));
      const pending = client.GET("/api/cards").then(
        (result) => ({ result, error: undefined }),
        (error: unknown) => ({ result: undefined, error }),
      );
      await vi.waitFor(() => expect(refreshRequests()).toHaveLength(1));
      auth.clearTokens();
      if (transition === "new login")
        auth.setTokens("bob-access", "bob-refresh");
      refreshGate.resolve();
      const outcome = await pending;

      expect(outcome.error).toMatchObject({ name: "AbortError" });
      expect(auth.getAccessToken()).toBe(
        transition === "new login" ? "bob-access" : null,
      );
      expect(auth.getRefreshToken()).toBe(
        transition === "new login" ? "bob-refresh" : null,
      );
      expect(businessRequests()).toHaveLength(1);
      expect(listener).not.toHaveBeenCalled();
      expect(errorBus.consumeLoginFlash()).toBeNull();
      expect(window.location.href).toBe("/receipts");
    },
  );

  it("does not expire a new login when an older session's refresh fails", async () => {
    refreshStatus = 401;
    const pending = client.GET("/api/cards").then(
      (result) => ({ result, error: undefined }),
      (error: unknown) => ({ result: undefined, error }),
    );
    await vi.waitFor(() => expect(refreshRequests()).toHaveLength(1));
    auth.clearTokens();
    auth.setTokens("bob-access", "bob-refresh");
    refreshGate.resolve();
    const outcome = await pending;

    expect(outcome.error).toMatchObject({ name: "AbortError" });
    expect(auth.getAccessToken()).toBe("bob-access");
    expect(auth.getRefreshToken()).toBe("bob-refresh");
    expect(businessRequests()).toHaveLength(1);
    expect(errorBus.consumeLoginFlash()).toBeNull();
    expect(window.location.href).toBe("/receipts");
  });

  it("does not replay or clear a session replaced by another tab during refresh", async () => {
    const pending = client.GET("/api/cards").then(
      (result) => ({ result, error: undefined }),
      (error: unknown) => ({ result: undefined, error }),
    );
    await vi.waitFor(() => expect(refreshRequests()).toHaveLength(1));
    // Another tab's sign-in writes a new session id before its tokens.
    localStorage.setItem("receipts_session_id", "bob-session");
    localStorage.setItem("receipts_access_token", "bob-access");
    localStorage.setItem("receipts_refresh_token", "bob-refresh");
    refreshGate.resolve();

    const outcome = await pending;

    expect(outcome.error).toMatchObject({ name: "AbortError" });
    expect(auth.getAccessToken()).toBe("bob-access");
    expect(auth.getRefreshToken()).toBe("bob-refresh");
    expect(businessRequests()).toHaveLength(1);
    expect(errorBus.consumeLoginFlash()).toBeNull();
    expect(window.location.href).toBe("/receipts");
  });

  it("replays with the tokens another tab of the session rotated while this refresh lost the race", async () => {
    // The other tab spent the shared refresh token first, so the server refuses ours.
    refreshStatus = 401;
    auth.setTokens(aliceExpired, "valid-refresh");
    const pending = client.GET("/api/cards");
    await vi.waitFor(() => expect(refreshRequests()).toHaveLength(1));
    localStorage.setItem("receipts_access_token", aliceRotated);
    localStorage.setItem("receipts_refresh_token", "rotated-refresh");
    refreshGate.resolve();

    const { response } = await pending;

    expect(response.status).toBe(200);
    expect(businessRequests()).toHaveLength(2);
    expect(businessRequests()[1].authorization).toBe(`Bearer ${aliceRotated}`);
    expect(auth.getRefreshToken()).toBe("rotated-refresh");
    expect(errorBus.consumeLoginFlash()).toBeNull();
    expect(window.location.href).toBe("/receipts");
  });

  it("replays with a sibling tab's rotation stored after the refusal already reached this tab", async () => {
    // The server refuses our refresh before the winning tab has written its new tokens.
    refreshStatus = 401;
    auth.setTokens(aliceExpired, "valid-refresh");
    const addListener = vi.spyOn(window, "addEventListener");
    const pending = client.GET("/api/cards");
    await vi.waitFor(() => expect(refreshRequests()).toHaveLength(1));
    refreshGate.resolve();
    await vi.waitFor(() =>
      expect(addListener.mock.calls.some(([type]) => type === "storage")).toBe(true),
    );
    expect(auth.getRefreshToken()).toBe("valid-refresh");
    localStorage.setItem("receipts_access_token", aliceRotated);
    localStorage.setItem("receipts_refresh_token", "rotated-refresh");
    window.dispatchEvent(new Event("storage"));

    const { response } = await pending;

    expect(response.status).toBe(200);
    expect(businessRequests()).toHaveLength(2);
    expect(businessRequests()[1].authorization).toBe(`Bearer ${aliceRotated}`);
    expect(auth.getAccessToken()).toBe(aliceRotated);
    expect(auth.getRefreshToken()).toBe("rotated-refresh");
    expect(errorBus.consumeLoginFlash()).toBeNull();
    expect(window.location.href).toBe("/receipts");
  });

  it("stops without clearing again or redirecting when another tab signs out during the wait", async () => {
    refreshStatus = 401;
    auth.setTokens(aliceExpired, "valid-refresh");
    const sessionChanges = countSessionChanges();
    const tokenRefreshes = vi.fn();
    cleanupListeners.push(auth.addTokenRefreshListener(tokenRefreshes));
    fakeWaitClock();
    const storage = storageListenerRegistration();
    const pending = client.GET("/api/cards").then(
      (result) => ({ result, error: undefined }),
      (error: unknown) => ({ result: undefined, error }),
    );
    refreshGate.resolve();
    await storage.registered();

    localStorage.removeItem("receipts_session_id");
    localStorage.removeItem("receipts_access_token");
    localStorage.removeItem("receipts_refresh_token");
    window.dispatchEvent(new Event("storage"));
    const outcome = await settledWithoutClock(pending);

    // The request belonged to the session that just ended, so it is cancelled.
    expect(outcome.error).toMatchObject({ name: "AbortError" });
    // One boundary: the other tab's sign-out. This tab does not clear a second time.
    expect(sessionChanges).toHaveBeenCalledOnce();
    expect(tokenRefreshes).not.toHaveBeenCalled();
    expect(auth.getAccessToken()).toBeNull();
    expect(auth.getRefreshToken()).toBeNull();
    expect(businessRequests()).toHaveLength(1);
    expect(refreshRequests()).toHaveLength(1);
    expect(errorBus.consumeLoginFlash()).toBeNull();
    expect(window.location.href).toBe("/receipts");
  });

  it("does not replay with another user's tokens stored under the same session id during the wait", async () => {
    refreshStatus = 401;
    auth.setTokens(aliceExpired, "valid-refresh");
    const sessionId = localStorage.getItem("receipts_session_id");
    const sessionChanges = countSessionChanges();
    const tokenRefreshes = vi.fn();
    cleanupListeners.push(auth.addTokenRefreshListener(tokenRefreshes));
    fakeWaitClock();
    const storage = storageListenerRegistration();
    const pending = client.GET("/api/cards").then(
      (result) => ({ result, error: undefined }),
      (error: unknown) => ({ result: undefined, error }),
    );
    refreshGate.resolve();
    await storage.registered();

    localStorage.setItem("receipts_access_token", malloryAccess);
    localStorage.setItem("receipts_refresh_token", "mallory-refresh");
    window.dispatchEvent(new Event("storage"));
    const outcome = await settledWithoutClock(pending);

    expect(localStorage.getItem("receipts_session_id")).toBe(sessionId);
    expect(outcome.error).toMatchObject({ name: "AbortError" });
    expect(businessRequests()).toHaveLength(1);
    expect(tokenRefreshes).not.toHaveBeenCalled();
    expect(sessionChanges).toHaveBeenCalledOnce();
    // Mallory's credentials are neither adopted nor cleared by this tab.
    expect(auth.getAccessToken()).toBe(malloryAccess);
    expect(auth.getRefreshToken()).toBe("mallory-refresh");
    expect(errorBus.consumeLoginFlash()).toBeNull();
    expect(window.location.href).toBe("/receipts");
  });

  it.each(["adopt", "refuse"] as const)(
    "lets two requests and a connection share one refused refresh and %s together",
    async (ending) => {
      refreshStatus = 401;
      auth.setTokens(aliceExpired, "valid-refresh");
      const sessionVersion = auth.getSessionVersion();
      const sessionChanges = countSessionChanges();
      // Note each response as the transport receives it, so the test knows when both
      // requests' 401s have reached the refresh they share.
      const nativeFetch = globalThis.fetch;
      const delivered: number[] = [];
      vi.stubGlobal("fetch", async (...args: Parameters<typeof fetch>) => {
        const response = await nativeFetch(...args);
        delivered.push(response.status);
        return response;
      });
      fakeWaitClock();
      const storage = storageListenerRegistration();

      const settle = <T,>(promise: Promise<T>) =>
        promise.then(
          (value) => ({ value, error: undefined }),
          (error: unknown) => ({ value: undefined, error }),
        );
      const first = settle(client.GET("/api/cards"));
      const second = settle(client.GET("/api/cards"));
      await eventually(() =>
        expect(delivered.filter((status) => status === 401)).toHaveLength(2),
      );
      const connection = settle(
        refresh.getConnectionAccessToken(
          sessionVersion,
          new AbortController().signal,
        ),
      );
      refreshGate.resolve();
      await storage.registered();

      if (ending === "adopt") {
        localStorage.setItem("receipts_access_token", aliceRotatedLive);
        localStorage.setItem("receipts_refresh_token", "rotated-refresh");
        window.dispatchEvent(new Event("storage"));
      } else {
        await vi.advanceTimersByTimeAsync(refresh.SIBLING_ROTATION_WAIT_MS);
      }
      const results = await settledWithoutClock(
        Promise.all([first, second, connection]),
      );

      expect(refreshRequests()).toHaveLength(1);
      expect(storage.storageAdds()).toHaveLength(1);
      if (ending === "adopt") {
        expect(results.map((r) => r.error)).toEqual([
          undefined,
          undefined,
          undefined,
        ]);
        expect(results[0].value?.response.status).toBe(200);
        expect(results[1].value?.response.status).toBe(200);
        expect(results[2].value).toBe(aliceRotatedLive);
        expect(businessRequests()).toHaveLength(4);
        expect(
          businessRequests()
            .slice(2)
            .map((r) => r.authorization),
        ).toEqual([`Bearer ${aliceRotatedLive}`, `Bearer ${aliceRotatedLive}`]);
        expect(sessionChanges).not.toHaveBeenCalled();
        expect(errorBus.consumeLoginFlash()).toBeNull();
        expect(window.location.href).toBe("/receipts");
      } else {
        // All three see the refusal. The first request to act on it expires the session
        // once; that cancels the other request, and the connection reports the refusal.
        expect(results[0].value?.response.status).toBe(401);
        expect(results[1].error).toMatchObject({ name: "AbortError" });
        expect(results[2].error).toBeInstanceOf(
          refresh.ConnectionRefreshRefusedError,
        );
        expect(businessRequests()).toHaveLength(2);
        expect(sessionChanges).toHaveBeenCalledOnce();
        expect(auth.getAccessToken()).toBeNull();
        expect(window.location.href).toBe("/login");
      }
    },
  );
});
