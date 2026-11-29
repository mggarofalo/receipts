import { useEffect, useMemo, useRef, useState } from "react";
import * as signalR from "@microsoft/signalr";
import { useQueryClient } from "@tanstack/react-query";
import {
  invalidateAfterReconnect,
  invalidateAfterBackupImport,
  isDomainChange,
  repairDomainChange,
} from "@/lib/query-invalidation";
import {
  getAccessToken,
  parseJwtPayload,
  getSessionVersion,
  addSessionChangeListener,
  addTokenRefreshListener,
} from "@/lib/auth";
import { apiUrl } from "@/lib/api-config";
import {
  ConnectionRefreshRefusedError,
  getConnectionAccessToken,
  isUnauthorizedConnectionError,
} from "@/lib/token-refresh";
import {
  bufferToast,
  clearBufferedToasts,
  type ToastOrigin,
} from "@/lib/signalr-toast-buffer";
import { setConnectionId, getConnectionId } from "@/lib/signalr-connection";

export type SignalRConnectionState =
  | "connected"
  | "disconnected"
  | "reconnecting";

interface EntityChangeNotification {
  entityType: string;
  changeType: string;
  id: string | null;
  count?: number;
  userId?: string | null;
  authMethod?: string | null;
  connectionId?: string | null;
  suppressToast?: boolean;
}

const displayNameMap: Record<string, string> = {
  receipt: "receipt",
  "receipt-item": "receipt item",
  transaction: "transaction",
  adjustment: "adjustment",
  card: "card",
  account: "account",
  taxonomy: "category hierarchy",
  category: "category",
  subcategory: "subcategory",
  envelope: "envelope",
  occasion: "occasion",
  "item-type-envelope-default": "item-type envelope default",
  "item-template": "item template",
  "item-embedding": "item embedding",
  "normalized-description": "normalized description",
  "duplicate-acceptance": "duplicate acceptance",
  "ynab-budget": "YNAB budget",
  "ynab-mapping": "YNAB mapping",
  "ynab-sync-record": "YNAB sync",
  "ynab-sync-event": "YNAB sync event",
  "backup-import": "backup",
};

function classifyOrigin(
  notification: EntityChangeNotification,
  myConnectionId: string | null,
  myUserId: string | null,
): ToastOrigin | null {
  // Same session — suppress toast entirely
  if (
    notification.connectionId &&
    notification.connectionId === myConnectionId
  ) {
    return null;
  }

  if (notification.userId && notification.userId === myUserId) {
    if (notification.authMethod === "apikey") {
      return "api-key";
    }
    return "other-session";
  }

  return "other-user";
}

export function useSignalR(enabled: boolean) {
  const queryClient = useQueryClient();
  const connectionRef = useRef<signalR.HubConnection | null>(null);
  const [connectionState, setConnectionState] =
    useState<SignalRConnectionState>("disconnected");

  useEffect(() => {
    if (!enabled) {
      return;
    }

    const sessionVersion = getSessionVersion();
    const lifetime = new AbortController();
    let active = true;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let retryDelay = 1_000;
    let starting = false;
    // The server closes a hub connection whose session it revoked, and refuses the old
    // token on reconnect even before it expires. A dropped connection or a negotiate 401
    // marks the token suspect so the next attempt, including SignalR's own first automatic
    // reconnect, refreshes it instead of retrying it until it expires. Each suspect token
    // gets one refresh: a failed refresh (a disabled account, or offline) falls back to the
    // stored token, so a dead session does not POST /refresh on every retry. A refresh
    // the server refuses outright (401) parks the connection: no more attempts until the
    // credentials change (a refresh elsewhere, or a new session restarting this effect).
    let lastToken: string | null = null;
    let parked = false;
    let rejectedToken: string | null = null;
    let refreshFailedFor: string | null = null;
    const markSuspect = () => {
      rejectedToken = lastToken;
    };
    const isCurrent = () => active && getSessionVersion() === sessionVersion;
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(apiUrl("/hubs/entities"), {
        accessTokenFactory: async () => {
          if (parked) throw new ConnectionRefreshRefusedError();
          const suspect =
            rejectedToken !== null && rejectedToken !== refreshFailedFor
              ? rejectedToken
              : null;
          lastToken = null;
          let token: string;
          try {
            token = await getConnectionAccessToken(
              sessionVersion,
              lifetime.signal,
              suspect,
            );
          } catch (error: unknown) {
            if (error instanceof ConnectionRefreshRefusedError) parked = true;
            if (suspect !== null) refreshFailedFor = suspect;
            throw error;
          }
          lastToken = token;
          return token;
        },
      })
      .withAutomaticReconnect()
      .configureLogging(
        import.meta.env.DEV ? signalR.LogLevel.Debug : signalR.LogLevel.None,
      )
      .build();

    const cancelRetry = () => {
      if (retryTimer !== undefined) clearTimeout(retryTimer);
      retryTimer = undefined;
    };

    const connected = () => {
      if (
        !isCurrent() ||
        connection.state !== signalR.HubConnectionState.Connected
      )
        return;
      cancelRetry();
      retryDelay = 1_000;
      // The token just connected, so the next drop gets its one refresh again.
      rejectedToken = null;
      refreshFailedFor = null;
      setConnectionId(connection.connectionId ?? null);
      setConnectionState("connected");
      // Publish the ID before catch-up reads attach their origin headers.
      void invalidateAfterReconnect(
        queryClient,
        () =>
          isCurrent() &&
          connection.state === signalR.HubConnectionState.Connected,
      ).catch(() => {});
    };

    const scheduleRetry = () => {
      if (
        !isCurrent() ||
        parked ||
        starting ||
        retryTimer !== undefined ||
        connection.state !== signalR.HubConnectionState.Disconnected
      )
        return;
      retryTimer = setTimeout(() => {
        retryTimer = undefined;
        void start();
      }, retryDelay);
      retryDelay = Math.min(retryDelay * 2, 30_000);
    };

    const start = async () => {
      if (
        !isCurrent() ||
        starting ||
        connection.state !== signalR.HubConnectionState.Disconnected
      )
        return;
      starting = true;
      try {
        await connection.start();
        if (!isCurrent()) {
          void connection.stop().catch(() => {});
          return;
        }
        connected();
      } catch (error: unknown) {
        if (!isCurrent()) return;
        if (isUnauthorizedConnectionError(error)) markSuspect();
        if (import.meta.env.DEV)
          console.debug("[SignalR] Connection error:", error);
        if (connection.state === signalR.HubConnectionState.Disconnected) {
          setConnectionState("disconnected");
          setConnectionId(null);
        }
      } finally {
        starting = false;
        // Also covers a close delivered before the successful start continuation.
        scheduleRetry();
      }
    };

    const stop = () => {
      if (!active) return;
      active = false;
      cancelRetry();
      lifetime.abort(
        new DOMException("The connection lifetime ended", "AbortError"),
      );
      unsubscribe();
      unsubscribeRefresh();
      connection.off("EntityChanged", onEntityChanged);
      if (connectionRef.current === connection) {
        connectionRef.current = null;
        setConnectionId(null);
        clearBufferedToasts();
        setConnectionState("disconnected");
      }
      void connection.stop().catch(() => {});
    };
    const unsubscribe = addSessionChangeListener(stop);
    // Another caller refreshed the credentials: a parked connection may try again.
    const unsubscribeRefresh = addTokenRefreshListener(() => {
      if (!parked || !isCurrent()) return;
      parked = false;
      retryDelay = 1_000;
      scheduleRetry();
    });

    connection.onreconnecting(() => {
      if (!isCurrent()) return;
      markSuspect();
      cancelRetry();
      setConnectionId(null);
      setConnectionState("reconnecting");
    });
    connection.onreconnected(connected);
    connection.onclose((error) => {
      if (!isCurrent()) return;
      if (error) markSuspect();
      setConnectionState("disconnected");
      setConnectionId(null);
      scheduleRetry();
    });

    const onEntityChanged = (notification: EntityChangeNotification) => {
      if (!isCurrent()) return;
      if (import.meta.env.DEV) {
        console.debug("[SignalR] EntityChanged", notification);
      }

      if (notification.entityType === "backup-import") {
        void invalidateAfterBackupImport(queryClient, isCurrent).catch(
          () => {},
        );
      } else if (isDomainChange(notification.entityType)) {
        void repairDomainChange(
          queryClient,
          notification.entityType,
          isCurrent,
          notification.changeType === "created" ? "created" : "changed",
        ).catch(() => {});
      }

      if (notification.suppressToast) return;

      const token = getAccessToken();
      const jwt = token ? parseJwtPayload(token) : null;
      const myUserId = jwt?.userId ?? null;
      const myConnectionId = getConnectionId();

      const origin = classifyOrigin(notification, myConnectionId, myUserId);
      if (origin === null) {
        // Same session — suppress toast, query invalidation already done
        return;
      }

      const displayName =
        displayNameMap[notification.entityType] ?? notification.entityType;
      bufferToast(
        displayName,
        notification.changeType,
        notification.count ?? 1,
        origin,
      );
    };
    connection.on("EntityChanged", onEntityChanged);
    connectionRef.current = connection;
    void start();
    return stop;
  }, [enabled, queryClient]);

  return useMemo(() => ({ connectionState }), [connectionState]);
}
