import { useQuery, useQueryClient } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import { localErrorPolicy, failFastOffline } from "@/lib/request-error-policy";
import { queryKeys } from "@/lib/query-invalidation";
import { useSessionMutation } from "@/hooks/useSessionMutation";

// The Jev settings card renders its own unavailable states, so both the
// status read and the connection check use the local presentation policy.

export function useJevConnectionStatus() {
  return useQuery({
    queryKey: queryKeys.jevConnection,
    ...localErrorPolicy.query,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/jev/status", {
        signal,
        ...localErrorPolicy.request,
      });
      if (error || !data) throw new Error("Connection status unavailable");
      return data;
    },
  });
}

/** A successful check replaces the cached status with its fresher result. */
export function useCheckJevConnection() {
  const cache = useQueryClient();
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: async () => {
      const { data, error } = await client.POST(
        "/api/jev/check",
        localErrorPolicy.request,
      );
      if (error || !data) throw new Error("Connection check unavailable");
      return data;
    },
    onSuccess: (data) => {
      cache.setQueryData(queryKeys.jevConnection, data);
    },
  });
}
