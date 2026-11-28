import { useQuery, useQueryClient } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import type { components } from "@/generated/api";
import { queryKeys } from "@/lib/query-invalidation";
import { failFastOffline } from "@/lib/request-error-policy";
import { useSessionMutation } from "@/hooks/useSessionMutation";

type CreateApiKeyResponse = components["schemas"]["CreateApiKeyResponse"];

export interface CreateApiKeyInput {
  name: string;
  expiresAt?: string;
  bypassRateLimit: boolean;
}

/** The signed-in user's keys. Failures use the default global presentation. */
export function useApiKeys(userId: string | undefined) {
  return useQuery({
    queryKey: queryKeys.apiKeysFor(userId),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/apikeys", { signal });
      if (error) throw error;
      return data ?? [];
    },
  });
}

export function useCreateApiKey(options: {
  onSuccess: (data: CreateApiKeyResponse | undefined) => void;
  onError: () => void;
}) {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...failFastOffline,
    mutationFn: async (values: CreateApiKeyInput) => {
      const { data, error } = await client.POST("/api/apikeys", {
        body: {
          name: values.name,
          expiresAt: values.expiresAt || undefined,
          bypassRateLimit: values.bypassRateLimit,
        },
      });
      if (error) throw error;
      return data;
    },
    onSuccess: (data) => {
      queryClient.invalidateQueries({ queryKey: queryKeys.apiKeys });
      options.onSuccess(data);
    },
    onError: () => options.onError(),
  });
}

export function useRevokeApiKey(options: {
  onSuccess: () => void;
  onError: () => void;
}) {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...failFastOffline,
    mutationFn: async (id: string) => {
      const { error } = await client.DELETE("/api/apikeys/{id}", {
        params: { path: { id } },
      });
      if (error) throw error;
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: queryKeys.apiKeys });
      options.onSuccess();
    },
    onError: () => options.onError(),
  });
}
