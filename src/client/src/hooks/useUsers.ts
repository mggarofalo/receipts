import { useMemo } from "react";
import { useStableQuery } from "@/hooks/useStableQuery";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client, attemptTokenRefresh } from "@/lib/api-client";
import { toast } from "sonner";
import { queryKeys } from "@/lib/query-invalidation";

export function useUsers(
  offset = 0,
  limit = 50,
  sortBy?: string | null,
  sortDirection?: string | null,
  options: { enabled?: boolean } = {},
) {
  const { enabled = true } = options;
  const query = useQuery({
    queryKey: queryKeys.userList(offset, limit, sortBy, sortDirection),
    enabled,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/users", {
        signal,
        params: {
          query: {
            offset,
            limit,
            sortBy: sortBy ?? undefined,
            sortDirection: (sortDirection ?? undefined) as
              | "asc"
              | "desc"
              | undefined,
          },
        },
      });
      if (error) throw error;
      return data;
    },
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      data: query.data?.data,
      total: Number(query.data?.total ?? 0),
    }),
    [base, query.data],
  );
}

export function useCreateUser() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async (body: {
      email: string;
      password: string;
      role: string;
      firstName?: string | null;
      lastName?: string | null;
    }) => {
      const { data, error } = await client.POST("/api/users", { body });
      if (error) throw error;
      return data;
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: queryKeys.users });
      toast.success("User created");
    },
  });
}

export function useUpdateUser(currentUserId?: string) {
  const queryClient = useQueryClient();
  return useSessionMutation({
    // The profile save leaves roles alone. With `roles`, the user's current roles are then read
    // and each difference goes through the role routes, adds first so the user never holds no
    // role. Diffing against the server, not the dialog's snapshot, keeps a retry after a part-way
    // failure correct. A failed step leaves the earlier ones applied.
    mutationFn: async ({
      userId,
      body,
      roles,
    }: {
      userId: string;
      body: {
        email: string;
        isDisabled: boolean;
        firstName?: string | null;
        lastName?: string | null;
      };
      roles?: string[];
    }) => {
      const { error } = await client.PUT("/api/users/{userId}", {
        params: { path: { userId } },
        body,
      });
      if (error) throw error;
      if (!roles) return userId;
      const { data: held, error: readError } = await client.GET(
        "/api/users/{userId}/roles",
        { params: { path: { userId } } },
      );
      if (readError) throw readError;
      const current = held?.roles ?? [];
      const addRoles = roles.filter((role) => !current.includes(role));
      const removeRoles = current.filter((role) => !roles.includes(role));
      for (const role of addRoles) {
        const { error: addError } = await client.POST(
          "/api/users/{userId}/roles/{role}",
          { params: { path: { userId, role } } },
        );
        if (addError) throw addError;
      }
      for (const role of removeRoles) {
        const { error: removeError } = await client.DELETE(
          "/api/users/{userId}/roles/{role}",
          { params: { path: { userId, role } } },
        );
        if (removeError) throw removeError;
      }
      return userId;
    },
    onSettled: () => {
      // Also after a failure part-way, so the list shows what was applied.
      queryClient.invalidateQueries({ queryKey: queryKeys.users });
    },
    onSuccess: (_, variables) => {
      toast.success("User updated");
      if (currentUserId && variables.userId === currentUserId) {
        attemptTokenRefresh();
      }
    },
  });
}

export function useDeleteUser() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async (userId: string) => {
      const { error } = await client.DELETE("/api/users/{userId}", {
        params: { path: { userId } },
      });
      if (error) throw error;
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: queryKeys.users });
      toast.success("User deactivated");
    },
  });
}

export function useResetUserPassword() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async ({
      userId,
      newPassword,
    }: {
      userId: string;
      newPassword: string;
    }) => {
      const { error } = await client.POST(
        "/api/users/{userId}/reset-password",
        {
          params: { path: { userId } },
          body: { newPassword },
        },
      );
      if (error) throw error;
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: queryKeys.users });
      toast.success("Password reset successfully");
    },
  });
}
