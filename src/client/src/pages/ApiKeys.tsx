import { RequestFailure } from "@/components/RequestFailure";
import { useState, useCallback, useRef } from "react";
import {
  useApiKeys,
  useCreateApiKey,
  useRevokeApiKey,
} from "@/hooks/useApiKeys";
import { usePageTitle } from "@/hooks/usePageTitle";
import { usePermission } from "@/hooks/usePermission";
import { useAuth } from "@/hooks/useAuth";
import { useOpenNewItem } from "@/hooks/useOpenNewItem";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { showSuccess, showError } from "@/lib/toast";
import { capitalize, formatTimestampDate } from "@/lib/format";
import { Button } from "@/components/ui/button";
import { Icon, PageHead } from "@/components/primitives";
import { Checkbox } from "@/components/ui/checkbox";
import { Card, CardContent } from "@/components/ui/card";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui/form";
import { Input } from "@/components/ui/input";
import { DateInput } from "@/components/ui/date-input";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { useListKeyboardNav } from "@/hooks/useListKeyboardNav";
import { useLocalTable } from "@/hooks/useLocalTable";
import { useDialogState } from "@/hooks/useDialogState";
import { Pagination } from "@/components/Pagination";
import { SortableTableHead } from "@/components/SortableTableHead";
import { Combobox } from "@/components/ui/combobox";
import type { components } from "@/generated/api";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { TableSkeleton } from "@/components/ui/table-skeleton";
import { Spinner } from "@/components/ui/spinner";

const createKeySchema = z.object({
  name: z.string().min(1, "Name is required"),
  expiresAt: z.string().optional(),
  bypassRateLimit: z.boolean(),
});

type CreateKeyFormValues = z.infer<typeof createKeySchema>;
type ApiKey = components["schemas"]["ApiKeyResponse"];

const EMPTY_API_KEYS: ApiKey[] = [];
const STATUS_OPTIONS = [
  { value: "all", label: "All statuses" },
  { value: "active", label: "Active" },
  { value: "expired", label: "Expired" },
  { value: "revoked", label: "Revoked" },
];
const SORT_COLUMNS = [
  { column: "name", label: "Name" },
  { column: "createdAt", label: "Created" },
  { column: "lastUsedAt", label: "Last Used" },
  { column: "expiresAt", label: "Expires" },
  { column: "status", label: "Status" },
];

function getKeyStatus(key: {
  isRevoked?: boolean;
  expiresAt?: string | null;
}): "active" | "expired" | "revoked" {
  if (key.isRevoked) return "revoked";
  if (key.expiresAt && new Date(key.expiresAt) < new Date()) return "expired";
  return "active";
}

function statusBadgeVariant(
  status: "active" | "expired" | "revoked",
): "default" | "secondary" | "destructive" | "outline" {
  switch (status) {
    case "active":
      return "default";
    case "expired":
      return "secondary";
    case "revoked":
      return "destructive";
  }
}

type ApiKeysDialog =
  | { kind: "create" }
  | { kind: "createdKey"; rawKey: string }
  | { kind: "revoke"; keyId: string };

export function ApiKeys() {
  usePageTitle("API Keys");
  const { isAdmin } = usePermission();
  const { user } = useAuth();
  const {
    dialog,
    open: openDialog,
    replace: replaceDialog,
    close: closeDialog,
  } = useDialogState<ApiKeysDialog>();
  const createButtonRef = useRef<HTMLButtonElement>(null);
  const createdKey = dialog?.kind === "createdKey" ? dialog.rawKey : null;
  const revokeId = dialog?.kind === "revoke" ? dialog.keyId : null;
  const [nameFilter, setNameFilter] = useState("");
  const [statusFilter, setStatusFilter] = useState("all");
  const [sort, setSort] = useState<{
    column: string;
    direction: "asc" | "desc";
  }>({
    column: "name",
    direction: "asc",
  });

  const anyDialogOpen = dialog !== null;

  const {
    data: apiKeys = EMPTY_API_KEYS,
    isLoading,
    isError,
    isSuccess,
    isFetching,
    refetch,
  } = useApiKeys(user?.userId);

  const filterKey = useCallback(
    (key: ApiKey) =>
      key.name
        .toLocaleLowerCase()
        .includes(nameFilter.trim().toLocaleLowerCase()) &&
      (statusFilter === "all" || getKeyStatus(key) === statusFilter),
    [nameFilter, statusFilter],
  );
  const compareKeys = useCallback(
    (left: ApiKey, right: ApiKey) => {
      const direction = sort.direction === "asc" ? 1 : -1;
      if (sort.column === "status") {
        return (
          direction * getKeyStatus(left).localeCompare(getKeyStatus(right))
        );
      }
      if (
        sort.column === "createdAt" ||
        sort.column === "lastUsedAt" ||
        sort.column === "expiresAt"
      ) {
        const leftDate = left[sort.column]
          ? Date.parse(left[sort.column]!)
          : NaN;
        const rightDate = right[sort.column]
          ? Date.parse(right[sort.column]!)
          : NaN;
        // Missing dates remain last in either direction (never used / no expiry).
        if (!Number.isFinite(leftDate))
          return Number.isFinite(rightDate) ? 1 : 0;
        if (!Number.isFinite(rightDate)) return -1;
        return direction * (leftDate - rightDate);
      }
      return direction * left.name.localeCompare(right.name);
    },
    [sort.column, sort.direction],
  );
  const table = useLocalTable({
    tableId: "api-keys",
    rows: apiKeys,
    filter: filterKey,
    compare: compareKeys,
    resetKey: JSON.stringify([
      nameFilter,
      statusFilter,
      sort.column,
      sort.direction,
    ]),
  });
  const toggleSort = useCallback((column: string) => {
    setSort((previous) => ({
      column,
      direction:
        previous.column === column && previous.direction === "asc"
          ? "desc"
          : "asc",
    }));
  }, []);
  const isEmpty = isSuccess && !isLoading && !isError && apiKeys.length === 0;
  const hasFilters = nameFilter !== "" || statusFilter !== "all";

  const createForm = useForm<CreateKeyFormValues>({
    resolver: zodResolver(createKeySchema),
    defaultValues: { name: "", expiresAt: "", bypassRateLimit: false },
  });

  const createMutation = useCreateApiKey({
    onSuccess: (data) => {
      // The raw key is shown exactly once, so it takes over whatever dialog
      // is open rather than waiting behind it.
      createForm.reset();
      if (data) {
        replaceDialog({ kind: "createdKey", rawKey: data.rawKey });
      } else {
        closeDialog("create");
      }
    },
    onError: () => {
      showError("Failed to create API key.");
    },
  });

  const revokeMutation = useRevokeApiKey({
    onSuccess: () => {
      showSuccess("API key revoked.");
      closeDialog("revoke");
    },
    onError: () => {
      showError("Failed to revoke API key.");
    },
  });

  // The create form is reset whenever its dialog closes, so opening needs no
  // reset — and a shortcut ignored over an open dialog cannot wipe the form.
  const handleCreateOpen = useCallback(
    () => openDialog({ kind: "create" }),
    [openDialog],
  );

  useOpenNewItem(handleCreateOpen);

  function handleCreateSubmit(values: CreateKeyFormValues) {
    createMutation.mutate(values);
  }

  async function handleCopyKey() {
    if (!createdKey) return;
    try {
      await navigator.clipboard.writeText(createdKey);
      showSuccess("API key copied to clipboard.");
    } catch {
      showError("Failed to copy to clipboard.");
    }
  }

  const { focusedId, setFocusedIndex, tableRef, containerProps, getRowProps } =
    useListKeyboardNav({
      items: table.items,
      getId: (k) => k.id,
      listId: "api-keys",
      enabled: !anyDialogOpen && table.items.length > 0,
    });

  return (
    <>
      <PageHead
        title="API keys"
        actions={
          <button
            ref={createButtonRef}
            type="button"
            className="btn primary"
            onClick={handleCreateOpen}
          >
            <Icon.Plus /> New API key
          </button>
        }
      />
      <div className="space-y-6">
        <Card>
          <CardContent className="pt-6">
            {!isEmpty && (
              <div className="mb-4 flex flex-wrap items-center gap-3">
                <Input
                  aria-label="Search API keys"
                  placeholder="Search..."
                  value={nameFilter}
                  onChange={(event) => setNameFilter(event.target.value)}
                  className="w-full sm:w-64"
                />
                <Combobox
                  aria-label="Filter API keys by status"
                  options={STATUS_OPTIONS}
                  value={statusFilter}
                  onValueChange={setStatusFilter}
                  className="w-full sm:w-44"
                />
                {hasFilters && (
                  <Button
                    variant="outline"
                    onClick={() => {
                      setNameFilter("");
                      setStatusFilter("all");
                    }}
                  >
                    Clear filters
                  </Button>
                )}
              </div>
            )}
            {isError && (
              <RequestFailure
                message="Couldn't load API keys."
                retry={() => {
                  void refetch();
                }}
                isRetrying={isFetching}
              />
            )}
            {isLoading ? (
              <TableSkeleton columns={5} rows={3} showToolbar={false} />
            ) : isEmpty ? (
              <p role="status" className="text-muted-foreground">
                No API keys yet.
              </p>
            ) : table.total === 0 ? (
              isError ? null : (
                <p role="status" className="text-muted-foreground">
                  No matching keys.
                </p>
              )
            ) : (
              <div ref={tableRef} {...containerProps}>
                <Table>
                  <TableHeader>
                    <TableRow>
                      {SORT_COLUMNS.map(({ column, label }) => (
                        <SortableTableHead
                          key={column}
                          column={column}
                          label={label}
                          currentSortBy={sort.column}
                          currentSortDirection={sort.direction}
                          onToggleSort={toggleSort}
                        />
                      ))}
                      <TableHead className="text-right">Actions</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {table.items.map((key, index) => {
                      const status = getKeyStatus(key);
                      return (
                        <TableRow
                          key={key.id}
                          {...getRowProps(key.id)}
                          className={`cursor-pointer ${focusedId === key.id ? "bg-accent" : ""}`}
                          onClick={(e) => {
                            if (
                              (e.target as HTMLElement).closest(
                                "button, input, a, [role='button']",
                              )
                            )
                              return;
                            setFocusedIndex(index);
                          }}
                        >
                          <TableCell className="font-medium">
                            {key.name}
                          </TableCell>
                          <TableCell>
                            {formatTimestampDate(key.createdAt, "-")}
                          </TableCell>
                          <TableCell>
                            {formatTimestampDate(key.lastUsedAt, "-")}
                          </TableCell>
                          <TableCell>
                            {formatTimestampDate(key.expiresAt, "-")}
                          </TableCell>
                          <TableCell>
                            <Badge variant={statusBadgeVariant(status)}>
                              {capitalize(status)}
                            </Badge>
                          </TableCell>
                          <TableCell className="text-right">
                            {status === "active" && (
                              <Button
                                variant="destructive"
                                size="sm"
                                onClick={() => openDialog({ kind: "revoke", keyId: key.id })}
                              >
                                Revoke
                              </Button>
                            )}
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>
              </div>
            )}
            {!isLoading && table.total > 0 && (
              <div className="mt-4">
                <Pagination
                  currentPage={table.currentPage}
                  totalItems={table.total}
                  pageSize={table.pageSize}
                  totalPages={table.totalPages}
                  onPageChange={table.setPage}
                  onPageSizeChange={table.setPageSize}
                />
              </div>
            )}
          </CardContent>
        </Card>

        {/* Create API Key Dialog */}
        <Dialog
          open={dialog?.kind === "create"}
          onOpenChange={(open) => {
            if (!open) {
              closeDialog("create");
              createForm.reset();
            }
          }}
        >
          <DialogContent
            onCloseAutoFocus={(event) => {
              event.preventDefault();
              if (createdKey === null) createButtonRef.current?.focus();
            }}
          >
            <DialogHeader>
              <DialogTitle>Create API Key</DialogTitle>
              <DialogDescription>
                Generate a new API key for programmatic access.
              </DialogDescription>
            </DialogHeader>
            <Form {...createForm}>
              <form
                onSubmit={createForm.handleSubmit(handleCreateSubmit)}
                className="space-y-4"
              >
                <FormField
                  control={createForm.control}
                  name="name"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel required>Name</FormLabel>
                      <FormControl>
                        <Input
                          placeholder="e.g. Paperless Integration"
                          {...field}
                        />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                <FormField
                  control={createForm.control}
                  name="expiresAt"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel>Expiration Date (optional)</FormLabel>
                      <FormControl>
                        <DateInput {...field} />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                {isAdmin() && (
                  <FormField
                    control={createForm.control}
                    name="bypassRateLimit"
                    render={({ field }) => (
                      <FormItem className="flex items-center gap-2">
                        <FormControl>
                          <Checkbox
                            checked={field.value}
                            onCheckedChange={field.onChange}
                          />
                        </FormControl>
                        <FormLabel className="!mt-0">
                          Bypass rate limiting
                        </FormLabel>
                      </FormItem>
                    )}
                  />
                )}
                <Button
                  type="submit"
                  className="w-full"
                  disabled={createMutation.isPending}
                >
                  {createMutation.isPending && <Spinner size="sm" />}
                  {createMutation.isPending ? "Creating..." : "Create Key"}
                </Button>
              </form>
            </Form>
          </DialogContent>
        </Dialog>

        {/* Created Key Display Dialog */}
        <Dialog
          open={createdKey !== null}
          onOpenChange={(open) => {
            if (!open) closeDialog("createdKey");
          }}
        >
          <DialogContent
            onCloseAutoFocus={(event) => {
              event.preventDefault();
              createButtonRef.current?.focus();
            }}
          >
            <DialogHeader>
              <DialogTitle>API Key Created</DialogTitle>
            </DialogHeader>
            <Alert>
              <AlertDescription>
                Save this key now. You won&apos;t be able to see it again.
              </AlertDescription>
            </Alert>
            <Input
              readOnly
              value={createdKey ?? ""}
              onClick={(e) => (e.target as HTMLInputElement).select()}
              className="font-mono text-sm"
            />
            <Button onClick={handleCopyKey} className="w-full">
              Copy to Clipboard
            </Button>
          </DialogContent>
        </Dialog>

        {/* Revoke Confirmation Dialog */}
        <AlertDialog
          open={revokeId !== null}
          onOpenChange={(open) => {
            if (!open) closeDialog("revoke");
          }}
        >
          <AlertDialogContent>
            <AlertDialogHeader>
              <AlertDialogTitle>Revoke API Key</AlertDialogTitle>
              <AlertDialogDescription>
                This action cannot be undone. The API key will be immediately
                invalidated.
              </AlertDialogDescription>
            </AlertDialogHeader>
            <AlertDialogFooter>
              <AlertDialogCancel onClick={() => closeDialog("revoke")}>
                Cancel
              </AlertDialogCancel>
              <Button
                variant="destructive"
                disabled={revokeMutation.isPending}
                onClick={() => {
                  if (revokeId) revokeMutation.mutate(revokeId);
                }}
              >
                {revokeMutation.isPending && <Spinner size="sm" />}
                {revokeMutation.isPending ? "Revoking..." : "Revoke"}
              </Button>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog>
      </div>
    </>
  );
}
