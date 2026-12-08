import { useCallback, useMemo } from "react";
import { AlertTriangle, Trash2 } from "lucide-react";
import { useListKeyboardNav } from "@/hooks/useListKeyboardNav";
import { ErrorState } from "@/components/ErrorState";
import { usePageTitle } from "@/hooks/usePageTitle";
import { useDeletedReceipts, useRestoreReceipt } from "@/hooks/useReceipts";
import {
  useDeletedReceiptItems,
  useRestoreReceiptItem,
} from "@/hooks/useReceiptItems";
import {
  useDeletedTransactions,
  useRestoreTransaction,
} from "@/hooks/useTransactions";
import {
  useDeletedItemTemplates,
  useRestoreItemTemplate,
} from "@/hooks/useItemTemplates";
import {
  useDeletedCategories,
  useRestoreCategory,
} from "@/hooks/useCategories";
import {
  useDeletedSubcategories,
  useRestoreSubcategory,
} from "@/hooks/useSubcategories";
import {
  useDeletedAdjustments,
  useRestoreAdjustment,
} from "@/hooks/useAdjustments";
import { usePurgeTrash } from "@/hooks/useTrash";
import { TRASH_CHANGED_MESSAGE } from "@/lib/fetch-all-trashed";
import { truncateId } from "@/lib/audit-utils";
import { formatCurrency } from "@/lib/format";
import { Button } from "@/components/ui/button";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { PageHead } from "@/components/primitives";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";

interface DeletedItem {
  entityType: string;
  entityTypeLabel: string;
  group: string;
  id: string;
  label: string;
}

interface RestoreMutation {
  mutate: (id: string) => void;
  isPending: boolean;
}

/** entityType -> resolved restore mutation, built once in RecycleBin and threaded down to rows. */
type RestoreMutationMap = Record<string, RestoreMutation>;

function RestoreButton({
  entityId,
  mutation,
}: {
  entityId: string;
  mutation?: RestoreMutation;
}) {
  if (!mutation) return null;

  return (
    <Button
      variant="outline"
      size="sm"
      disabled={mutation.isPending}
      onClick={() => mutation.mutate(entityId)}
    >
      {mutation.isPending && <Spinner size="sm" />}
      {mutation.isPending ? "Restoring..." : "Restore"}
    </Button>
  );
}

function DeletedItemsTable({
  items,
  restoreMutations,
  focusedKey,
  tableRef,
  onRowClick,
  containerProps,
  getRowProps,
}: {
  items: DeletedItem[];
  restoreMutations: RestoreMutationMap;
  focusedKey?: string | null;
  tableRef?: React.RefObject<HTMLDivElement | null>;
  onRowClick?: (index: number) => void;
  containerProps?: React.HTMLAttributes<HTMLDivElement>;
  getRowProps?: (itemId: string) => React.ComponentProps<"tr">;
}) {
  if (items.length === 0) {
    return (
      <div className="py-12 text-center text-muted-foreground">
        No deleted items found.
      </div>
    );
  }

  return (
    <div className="rounded-md border" ref={tableRef} {...containerProps}>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Entity Type</TableHead>
            <TableHead>ID</TableHead>
            <TableHead>Details</TableHead>
            <TableHead className="w-24" />
          </TableRow>
        </TableHeader>
        <TableBody>
          {items.map((item, index) => {
            const itemKey = `${item.entityType}:${item.id}`;
            return (
              <TableRow
                key={itemKey}
                {...(getRowProps ? getRowProps(itemKey) : {})}
                className={`${onRowClick ? "cursor-pointer" : ""} ${
                  focusedKey === itemKey ? "bg-accent" : ""
                }`}
                onClick={(e) => {
                  if (!onRowClick) return;
                  if (
                    (e.target as HTMLElement).closest(
                      "button, input, a, [role='button']",
                    )
                  )
                    return;
                  onRowClick(index);
                }}
              >
                <TableCell>{item.entityTypeLabel}</TableCell>
                <TableCell>
                  <Tooltip>
                    <TooltipTrigger asChild>
                      <span className="font-mono text-xs cursor-default">
                        {truncateId(item.id)}
                      </span>
                    </TooltipTrigger>
                    <TooltipContent>{item.id}</TooltipContent>
                  </Tooltip>
                </TableCell>
                <TableCell className="text-sm text-muted-foreground">
                  {item.label}
                </TableCell>
                <TableCell>
                  <RestoreButton
                    entityId={item.id}
                    mutation={restoreMutations[item.entityType]}
                  />
                </TableCell>
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
    </div>
  );
}

export function RecycleBin() {
  usePageTitle("Recycle Bin");
  const receipts = useDeletedReceipts();
  const receiptItems = useDeletedReceiptItems();
  const transactions = useDeletedTransactions();
  const adjustments = useDeletedAdjustments();
  const itemTemplates = useDeletedItemTemplates();
  const categories = useDeletedCategories();
  const subcategories = useDeletedSubcategories();
  const purgeTrash = usePurgeTrash();

  // Hoisted once here (not per row) — each of these mutation hooks registers
  // its own MutationObserver on the shared query cache, so instantiating them
  // per row (hundreds of times on the "All" tab) multiplied observer count
  // for no benefit. Resolve them into a single entityType -> mutation map and
  // pass the map down so each row only touches its one mutation.
  const restoreReceipt = useRestoreReceipt();
  const restoreReceiptItem = useRestoreReceiptItem();
  const restoreTransaction = useRestoreTransaction();
  const restoreAdjustment = useRestoreAdjustment();
  const restoreItemTemplate = useRestoreItemTemplate();
  const restoreCategory = useRestoreCategory();
  const restoreSubcategory = useRestoreSubcategory();

  const restoreMutations = useMemo<RestoreMutationMap>(
    () => ({
      Receipt: {
        mutate: restoreReceipt.mutate,
        isPending: restoreReceipt.isPending,
      },
      ReceiptItem: {
        mutate: restoreReceiptItem.mutate,
        isPending: restoreReceiptItem.isPending,
      },
      Transaction: {
        mutate: restoreTransaction.mutate,
        isPending: restoreTransaction.isPending,
      },
      Adjustment: {
        mutate: restoreAdjustment.mutate,
        isPending: restoreAdjustment.isPending,
      },
      ItemTemplate: {
        mutate: restoreItemTemplate.mutate,
        isPending: restoreItemTemplate.isPending,
      },
      Category: {
        mutate: restoreCategory.mutate,
        isPending: restoreCategory.isPending,
      },
      Subcategory: {
        mutate: restoreSubcategory.mutate,
        isPending: restoreSubcategory.isPending,
      },
    }),
    [
      restoreReceipt.mutate,
      restoreReceipt.isPending,
      restoreReceiptItem.mutate,
      restoreReceiptItem.isPending,
      restoreTransaction.mutate,
      restoreTransaction.isPending,
      restoreAdjustment.mutate,
      restoreAdjustment.isPending,
      restoreItemTemplate.mutate,
      restoreItemTemplate.isPending,
      restoreCategory.mutate,
      restoreCategory.isPending,
      restoreSubcategory.mutate,
      restoreSubcategory.isPending,
    ],
  );

  const isLoading =
    receipts.isLoading ||
    receiptItems.isLoading ||
    transactions.isLoading ||
    adjustments.isLoading ||
    itemTemplates.isLoading ||
    categories.isLoading ||
    subcategories.isLoading;

  // If a deleted-entity query failed, we only want the full-page error state
  // when there's genuinely nothing to show — otherwise a background-refetch
  // blip on one of the lists would blank a bin that still has data from
  // the others (RECEIPTS-784). The no-data gate is applied at the return.
  const isError =
    receipts.isError ||
    receiptItems.isError ||
    transactions.isError ||
    adjustments.isError ||
    itemTemplates.isError ||
    categories.isError ||
    subcategories.isError;

  // A failed list contributes no rows, so the counts would understate what
  // Empty trash purges. Name the failure and block the purge until every list
  // has loaded (RECEIPTS-1307).
  const partialLoadMessage = [
    receipts,
    receiptItems,
    transactions,
    adjustments,
    itemTemplates,
    categories,
    subcategories,
  ].some(
    (list) =>
      list.isError &&
      list.error instanceof Error &&
      list.error.message === TRASH_CHANGED_MESSAGE,
  )
    ? TRASH_CHANGED_MESSAGE
    : "Some deleted items couldn't load, so this list and its counts may be incomplete.";

  const isRefetching =
    receipts.isRefetching ||
    receiptItems.isRefetching ||
    transactions.isRefetching ||
    adjustments.isRefetching ||
    itemTemplates.isRefetching ||
    categories.isRefetching ||
    subcategories.isRefetching;

  const refetchAll = useCallback(() => {
    void receipts.refetch();
    void receiptItems.refetch();
    void transactions.refetch();
    void adjustments.refetch();
    void itemTemplates.refetch();
    void categories.refetch();
    void subcategories.refetch();
  }, [
    receipts,
    receiptItems,
    transactions,
    adjustments,
    itemTemplates,
    categories,
    subcategories,
  ]);

  const allItems = useMemo(() => {
    const items: DeletedItem[] = [];

    for (const r of receipts.data ?? []) {
      items.push({
        entityType: "Receipt",
        entityTypeLabel: "Receipt",
        group: "Receipt",
        id: r.id,
        label: `${r.location} - ${r.date}`,
      });
    }
    for (const ri of receiptItems.data ?? []) {
      items.push({
        entityType: "ReceiptItem",
        entityTypeLabel: "Receipt Item",
        group: "Receipt Item",
        id: ri.id,
        label: `${ri.description} (${ri.receiptItemCode ?? "N/A"})`,
      });
    }
    for (const t of transactions.data ?? []) {
      items.push({
        entityType: "Transaction",
        entityTypeLabel: "Transaction",
        group: "Transaction",
        id: t.id,
        label: `${formatCurrency(Number(t.amount ?? 0))} - ${t.date}`,
      });
    }
    for (const a of adjustments.data ?? []) {
      items.push({
        entityType: "Adjustment",
        entityTypeLabel: "Adjustment",
        group: "Adjustment",
        id: a.id,
        label: `${a.type} - ${formatCurrency(Number(a.amount))}`,
      });
    }
    for (const it of itemTemplates.data ?? []) {
      items.push({
        entityType: "ItemTemplate",
        entityTypeLabel: "Item Template",
        group: "Item Template",
        id: it.id,
        label: it.name,
      });
    }
    for (const c of categories.data ?? []) {
      items.push({
        entityType: "Category",
        entityTypeLabel: "Legacy category",
        group: "Legacy categories",
        id: c.id,
        label: c.name,
      });
    }
    for (const s of subcategories.data ?? []) {
      items.push({
        entityType: "Subcategory",
        entityTypeLabel: "Legacy subcategory",
        group: "Legacy categories",
        id: s.id,
        label: s.name,
      });
    }

    return items;
  }, [
    receipts.data,
    receiptItems.data,
    transactions.data,
    adjustments.data,
    itemTemplates.data,
    categories.data,
    subcategories.data,
  ]);

  const { focusedId, setFocusedIndex, tableRef, containerProps, getRowProps } =
    useListKeyboardNav({
      items: allItems,
      getId: (item) => `${item.entityType}:${item.id}`,
      listId: "recycle-bin",
      enabled: !isLoading,
    });

  const byType = useMemo(() => {
    const map: Record<string, DeletedItem[]> = {};
    for (const item of allItems) {
      (map[item.group] ??= []).push(item);
    }
    return map;
  }, [allItems]);

  if (isError && allItems.length === 0) {
    return (
      <>
        <PageHead title="Trash" sub="Couldn't load" />
        <ErrorState
          title="Couldn't load the recycle bin"
          message="Something went wrong loading deleted items. Check your connection and try again."
          onRetry={refetchAll}
          isRetrying={isRefetching}
        />
      </>
    );
  }

  if (isLoading) {
    return (
      <>
        <PageHead title="Trash" sub="Loading…" />
        <div className="space-y-2">
          {Array.from({ length: 5 }).map((_, i) => (
            <Skeleton key={i} className="h-12 w-full" />
          ))}
        </div>
      </>
    );
  }

  return (
    <>
      <PageHead
        title="Trash"
        actions={
          <AlertDialog>
            <AlertDialogTrigger asChild>
              <Button
                variant="destructive"
                size="sm"
                disabled={
                  allItems.length === 0 || isError || purgeTrash.isPending
                }
              >
                {purgeTrash.isPending ? (
                  <Spinner size="sm" />
                ) : (
                  <Trash2 className="size-4" />
                )}
                {purgeTrash.isPending ? "Emptying…" : "Empty trash"}
              </Button>
            </AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>Empty trash?</AlertDialogTitle>
                <AlertDialogDescription>
                  <strong>
                    {allItems.length} {allItems.length === 1 ? "item" : "items"}
                    {" currently listed"}
                  </strong>
                  . Empty trash permanently deletes eligible items. Some may be
                  kept to preserve classification history. Linked records not
                  shown here may also be deleted, and so are trashed envelopes
                  and occasions no longer in use. This action cannot be undone.
                </AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>Cancel</AlertDialogCancel>
                <AlertDialogAction
                  variant="destructive"
                  onClick={() => purgeTrash.mutate()}
                >
                  Empty trash
                </AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        }
      />
      <div className="space-y-4">
        {isError && (
          <Alert variant="destructive">
            <AlertTriangle className="size-4" />
            <AlertDescription className="flex flex-wrap items-center justify-between gap-2">
              <span>{partialLoadMessage}</span>
              <Button
                variant="outline"
                size="sm"
                disabled={isRefetching}
                onClick={refetchAll}
              >
                {isRefetching && <Spinner size="sm" />}
                Retry
              </Button>
            </AlertDescription>
          </Alert>
        )}
        {byType["Legacy categories"] && (
          <p className="text-sm text-muted-foreground">
            Legacy category records are shown here because Empty trash
            permanently removes them. Manage archived categories in the
            Categories tree.
          </p>
        )}

        <Tabs defaultValue="all">
          <TabsList>
            <TabsTrigger value="all">All ({allItems.length})</TabsTrigger>
            {Object.entries(byType).map(([group, items]) => (
              <TabsTrigger key={group} value={group}>
                {group} ({items.length})
              </TabsTrigger>
            ))}
          </TabsList>

          <TabsContent value="all">
            <DeletedItemsTable
              items={allItems}
              restoreMutations={restoreMutations}
              focusedKey={focusedId}
              tableRef={tableRef}
              onRowClick={setFocusedIndex}
              containerProps={containerProps}
              getRowProps={getRowProps}
            />
          </TabsContent>

          {Object.entries(byType).map(([group, items]) => (
            <TabsContent key={group} value={group}>
              <DeletedItemsTable
                items={items}
                restoreMutations={restoreMutations}
              />
            </TabsContent>
          ))}
        </Tabs>
      </div>
    </>
  );
}
