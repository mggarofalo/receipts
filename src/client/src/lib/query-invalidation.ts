import {
  matchQuery,
  type Query,
  type QueryClient,
  type QueryKey,
} from "@tanstack/react-query";

// Preserve cache identities while sharing their prefixes between reads and writes.
export const queryKeys = {
  taxonomyCurrent: ["taxonomy", "current"],
  // Recorded revisions are immutable, so no domain change invalidates them.
  // The id is undefined only while a dependent read is still disabled.
  taxonomyRevision: (id: string | undefined) =>
    ["taxonomy", "revision", id] as const,
  categoryAssistanceStatus: ["category-assistance", "status"],
  categoryTrendsCurrentHierarchy: [
    "reports",
    "category-trends",
    { categoryView: "currentHierarchy" },
  ],
  categoryCurrentHierarchy: [
    "dashboard",
    "spending-by-category",
    "currentHierarchy",
  ],
  receipts: ["receipts"],
  receiptItems: ["receipt-items"],
  transactions: ["transactions"],
  adjustments: ["adjustments"],
  receiptsWithItems: ["receipts-with-items"],
  trips: ["trips"],
  transactionAccounts: ["transaction-accounts"],
  reports: ["reports"],
  dashboard: ["dashboard"],
  accounts: ["accounts"],
  cards: ["cards"],
  categories: ["categories"],
  subcategories: ["subcategories"],
  itemTemplates: ["itemTemplates"],
  templateHistoryCandidates: ["itemTemplates", "historyCandidates"],
  receiptItemSuggestions: ["receiptItemSuggestions"],
  similarItems: ["similarItems"],
  normalizedDescriptions: ["normalized-descriptions"],
  normalizationCatalog: ["normalization-catalog"],
  normalizationAi: ["normalization-ai"],
  reportDuplicates: ["reports", "duplicates"],
  acceptedDuplicates: ["reports", "accepted-duplicates"],
  reportsHealthSummary: ["reports", "health-summary"],
  ynab: ["ynab"],
  ynabConnectionStatus: ["ynab", "connection-status"],
  ynabSplitComparison: ["ynab", "split-comparison"],
  ynabReceiptSyncStatuses: ["ynab", "receipt-sync-statuses"],
  ynabSyncStatus: ["ynab", "sync-status"],
  ynabEnvelopeMappings: ["ynab", "envelope-mappings"],
  envelopes: ["envelopes"],
  occasions: ["occasions"],
  itemTypeEnvelopeDefaults: ["item-type-envelope-defaults"],
  ynabStaleMappings: ["ynab", "stale-mappings"],
  ynabAccountMappings: ["ynab", "account-mappings"],
  ynabEvents: ["ynab", "events"],
  ynabStatus: ["ynab", "status"],

  // Every read's full key. Arguments keep their position and arity, because
  // the array itself is the cache identity.
  receiptLists: ["receipts", "list"],
  receiptList: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
    accountId: unknown,
    cardId: unknown,
    q: unknown,
    exactLocation: unknown,
  ) =>
    [
      "receipts",
      "list",
      offset,
      limit,
      sortBy,
      sortDirection,
      accountId,
      cardId,
      q,
      exactLocation,
    ] as const,
  receipt: (id: unknown) => ["receipts", id] as const,
  deletedReceipts: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) => ["receipts", "deleted", offset, limit, sortBy, sortDirection] as const,
  receiptLocations: (query: unknown) =>
    ["receipts", "locations", query] as const,
  receiptPicker: (kind: unknown, search: unknown) =>
    ["receipts", "picker", kind, search] as const,
  receiptIds: ["receipts", "all-ids"],
  receiptItemLists: ["receipt-items", "list"],
  receiptItemList: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
    q: unknown,
  ) =>
    ["receipt-items", "list", offset, limit, sortBy, sortDirection, q] as const,
  receiptItemsByNormalizedDescription: (
    normalizedDescriptionId: unknown,
    offset: unknown,
    limit: unknown,
  ) =>
    [
      "receipt-items",
      "by-normalized-description",
      normalizedDescriptionId,
      offset,
      limit,
    ] as const,
  deletedReceiptItems: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) =>
    ["receipt-items", "deleted", offset, limit, sortBy, sortDirection] as const,
  transactionLists: ["transactions", "list"],
  deletedTransactions: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) =>
    ["transactions", "deleted", offset, limit, sortBy, sortDirection] as const,
  adjustmentLists: ["adjustments", "list"],
  tripsForReceipt: (receiptId: unknown) => ["trips", receiptId] as const,
  accountList: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
    isActive: unknown,
    search: unknown,
  ) =>
    [
      "accounts",
      "list",
      offset,
      limit,
      sortBy,
      sortDirection,
      isActive,
      search,
    ] as const,
  allAccounts: (isActive: boolean | null | undefined) =>
    ["accounts", "all", isActive ?? undefined] as const,
  cardList: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
    isActive: unknown,
    search: unknown,
  ) =>
    [
      "cards",
      "list",
      offset,
      limit,
      sortBy,
      sortDirection,
      isActive,
      search,
    ] as const,
  allCards: (isActive: boolean | null | undefined) =>
    ["cards", "all", isActive ?? undefined] as const,
  accountCards: (accountId: unknown) =>
    ["cards", "byAccount", accountId] as const,
  cardMergePreview: (
    targetAccountId: unknown,
    sourceCardIds: unknown,
    ynabMappingWinnerAccountId: unknown,
  ) =>
    [
      "cards",
      "mergePreview",
      targetAccountId,
      sourceCardIds,
      ynabMappingWinnerAccountId,
    ] as const,
  deletedCategories: ["categories", "deleted", "all"],
  deletedSubcategories: ["subcategories", "deleted", "all"],
  allEnvelopes: ["envelopes", "all"],
  allOccasions: ["occasions", "all"],
  itemTemplateList: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
    search: unknown,
  ) =>
    [
      "itemTemplates",
      "list",
      offset,
      limit,
      sortBy,
      sortDirection,
      search,
    ] as const,
  deletedItemTemplates: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) =>
    ["itemTemplates", "deleted", offset, limit, sortBy, sortDirection] as const,
  receiptItemSuggestionsFor: (
    itemCode: unknown,
    location: unknown,
    limit: unknown,
  ) => ["receiptItemSuggestions", itemCode, location, limit] as const,
  similarItemsFor: (query: unknown, limit: unknown, threshold: unknown) =>
    ["similarItems", query, limit, threshold] as const,
  normalizedDescriptionList: (
    status: unknown,
    q: unknown,
    offset: unknown,
    limit: unknown,
  ) => ["normalized-descriptions", "list", status, q, offset, limit] as const,
  normalizedDescription: (id: unknown) =>
    ["normalized-descriptions", "detail", id] as const,
  promotionPreview: ["normalized-descriptions", "promotions", "preview"],
  promotionHistory: ["normalized-descriptions", "promotions", "history"],
  requeuePreview: ["normalized-descriptions", "requeue-pending", "preview"],
  normalizationCatalogCoverage: ["normalization-catalog", "coverage"],
  normalizationCatalogSources: (
    q: unknown,
    disposition: unknown,
    offset: unknown,
    limit: unknown,
  ) =>
    [
      "normalization-catalog",
      "sources",
      q,
      disposition,
      offset,
      limit,
    ] as const,
  normalizationCatalogCandidates: (source: unknown) =>
    ["normalization-catalog", "candidates", source] as const,
  normalizationCatalogMappings: (source: unknown) =>
    ["normalization-catalog", "mappings", source] as const,
  normalizationCatalogOperations: ["normalization-catalog", "operations"],
  normalizationCatalogOperation: (id: unknown) =>
    ["normalization-catalog", "operation", id] as const,
  normalizationEntryPreview: (key: unknown, query: unknown, offset: unknown) =>
    ["normalization-catalog", "entry-preview", key, query, offset] as const,
  normalizationEntryCandidates: (sourceKey: unknown) =>
    ["normalization-catalog", "entry-candidates", sourceKey] as const,
  // Receipt and catalog committed-change invalidation already owns this root.
  normalizationInbox: ["normalization-catalog", "inbox"],
  normalizationInboxSources: (q: unknown, offset: unknown, limit: unknown) =>
    ["normalization-catalog", "inbox", "sources", q, offset, limit] as const,
  normalizationInboxPreferences: [
    "normalization-catalog",
    "inbox",
    "preferences",
  ],
  normalizationAiConnection: ["normalization-ai", "connection"],
  normalizationAiRuns: ["normalization-ai", "runs"],
  normalizationAiRun: (id: unknown) => ["normalization-ai", "run", id] as const,
  categoryMapping: (source: unknown) => ["category-mapping", source] as const,
  restructureApplications: ["restructure-applications"],
  dashboardSummary: (categoryView: unknown, start: unknown, end: unknown) =>
    ["dashboard", "summary", categoryView, start, end] as const,
  dashboardSpendingOverTime: (
    start: unknown,
    end: unknown,
    granularity: unknown,
  ) => ["dashboard", "spending-over-time", start, end, granularity] as const,
  dashboardEarliestReceiptYear: ["dashboard", "earliest-receipt-year"],
  dashboardSpendingByCategory: (
    categoryView: unknown,
    start: unknown,
    end: unknown,
    limit: unknown,
    selection: unknown,
  ) =>
    [
      "dashboard",
      "spending-by-category",
      categoryView,
      start,
      end,
      limit,
      selection,
    ] as const,
  dashboardSpendingByStore: (start: unknown, end: unknown) =>
    ["dashboard", "spending-by-store", start, end] as const,
  dashboardSpendingByAccount: (start: unknown, end: unknown) =>
    ["dashboard", "spending-by-account", start, end] as const,
  budgetTrendsReport: (params: unknown) =>
    ["reports", "budget-trends", params] as const,
  categoryTrendsReport: (params: unknown) =>
    ["reports", "category-trends", params] as const,
  itemDescriptionsReport: (search: unknown, limit: unknown) =>
    ["reports", "item-descriptions", search, limit] as const,
  itemCostOverTimeReport: (p: {
    description?: unknown;
    categoryId?: unknown;
    categoryView?: unknown;
    knowledgeCutoff?: unknown;
    capturedCurrentRevisionId?: unknown;
    normalizedDescription?: unknown;
    startDate?: unknown;
    endDate?: unknown;
    granularity?: unknown;
  }) =>
    [
      "reports",
      "item-cost-over-time",
      p.description,
      p.categoryId,
      p.categoryView,
      p.knowledgeCutoff,
      p.capturedCurrentRevisionId,
      p.normalizedDescription,
      p.startDate,
      p.endDate,
      p.granularity,
    ] as const,
  duplicatesReport: (p: {
    matchOn?: unknown;
    locationTolerance?: unknown;
    totalTolerance?: unknown;
    includeAccepted?: unknown;
  }) =>
    [
      "reports",
      "duplicates",
      p.matchOn,
      p.locationTolerance,
      p.totalTolerance,
      p.includeAccepted,
    ] as const,
  outOfBalanceReport: (p: {
    sortBy?: unknown;
    sortDirection?: unknown;
    page?: unknown;
    pageSize?: unknown;
  }) =>
    [
      "reports",
      "out-of-balance",
      p.sortBy,
      p.sortDirection,
      p.page,
      p.pageSize,
    ] as const,
  spendingByLocationReport: (p: {
    startDate?: unknown;
    endDate?: unknown;
    sortBy?: unknown;
    sortDirection?: unknown;
    page?: unknown;
    pageSize?: unknown;
  }) =>
    [
      "reports",
      "spending-by-location",
      p.startDate,
      p.endDate,
      p.sortBy,
      p.sortDirection,
      p.page,
      p.pageSize,
    ] as const,
  spendingByNormalizedDescriptionReport: (p: {
    from?: unknown;
    to?: unknown;
    sortBy?: unknown;
    sortDirection?: unknown;
    page?: unknown;
    pageSize?: unknown;
  }) =>
    [
      "reports",
      "spending-by-normalized-description",
      p.from,
      p.to,
      p.sortBy,
      p.sortDirection,
      p.page,
      p.pageSize,
    ] as const,
  uncategorizedItemsReport: (p: {
    sortBy?: unknown;
    sortDirection?: unknown;
    page?: unknown;
    pageSize?: unknown;
    suggestion?: unknown;
  }) =>
    [
      "reports",
      "uncategorized-items",
      p.sortBy,
      p.sortDirection,
      p.page,
      p.pageSize,
      p.suggestion,
    ] as const,
  purchaseSearch: (
    search: unknown,
    offset: unknown,
    limit: unknown,
    options: unknown,
  ) => ["reports", "purchase-search", search, offset, limit, options] as const,
  ynabBudgets: ["ynab", "budgets"],
  ynabSelectedBudget: ["ynab", "settings", "budget"],
  ynabAccounts: ["ynab", "accounts"],
  ynabCategories: ["ynab", "categories"],
  ynabRateLimitStatus: ["ynab", "rate-limit-status"],
  // Budget-scoped YNAB reads keep their unscoped key until a budget is known.
  ynabAccountsFor: (budgetId?: string | null) =>
    budgetId
      ? (["ynab", "accounts", budgetId] as const)
      : (["ynab", "accounts"] as const),
  ynabAccountMappingsFor: (budgetId?: string | null) =>
    budgetId
      ? (["ynab", "account-mappings", budgetId] as const)
      : (["ynab", "account-mappings"] as const),
  ynabCategoriesFor: (budgetId?: string | null) =>
    budgetId
      ? (["ynab", "categories", budgetId] as const)
      : (["ynab", "categories"] as const),
  ynabEnvelopeMappingsFor: (budgetId?: string | null) =>
    budgetId
      ? (["ynab", "envelope-mappings", budgetId] as const)
      : (["ynab", "envelope-mappings"] as const),
  ynabStaleMappingsFor: (budgetId?: string | null) =>
    budgetId
      ? (["ynab", "stale-mappings", budgetId] as const)
      : (["ynab", "stale-mappings"] as const),
  // The default category view keeps the original three-element identity.
  ynabSplitComparisonFor: (receiptId: unknown, categoryView: unknown) =>
    [
      "ynab",
      "split-comparison",
      receiptId,
      ...(categoryView === "currentHierarchy" ? [categoryView] : []),
    ] as const,
  ynabReceiptSyncStatusesFor: (receiptIds: unknown) =>
    ["ynab", "receipt-sync-statuses", receiptIds] as const,
  ynabEventPage: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
    outcome: unknown,
    dateFrom: unknown,
    dateTo: unknown,
  ) =>
    [
      "ynab",
      "events",
      offset,
      limit,
      sortBy,
      sortDirection,
      outcome,
      dateFrom,
      dateTo,
    ] as const,
  enumMetadata: ["metadata", "enums"],
  users: ["users"],
  userList: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) => ["users", "list", offset, limit, sortBy, sortDirection] as const,
  myAuthAudit: (
    userId: unknown,
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) =>
    ["auth-audit", "me", userId, offset, limit, sortBy, sortDirection] as const,
  recentAuthAudit: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) => ["auth-audit", "recent", offset, limit, sortBy, sortDirection] as const,
  failedAuthAttempts: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) => ["auth-audit", "failed", offset, limit, sortBy, sortDirection] as const,
  entityAudit: (
    entityType: unknown,
    entityId: unknown,
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
  ) =>
    [
      "audit",
      "entity",
      entityType,
      entityId,
      offset,
      limit,
      sortBy,
      sortDirection,
    ] as const,
  recentAudit: (
    offset: unknown,
    limit: unknown,
    sortBy: unknown,
    sortDirection: unknown,
    entityType: unknown,
    action: unknown,
    search: unknown,
    dateFrom: unknown,
    dateTo: unknown,
  ) =>
    [
      "audit",
      "recent",
      offset,
      limit,
      sortBy,
      sortDirection,
      entityType,
      action,
      search,
      dateFrom,
      dateTo,
    ] as const,
  apiKeys: ["apiKeys"],
  apiKeysFor: (userId: unknown) => ["apiKeys", userId] as const,
  jevConnection: ["jev", "connection"],
  categoryAssistanceSettings: ["category-assistance", "settings"],
  categoryAssistanceActivity: ["category-assistance", "activity"],
  categoryAssistanceSuggestionLists: ["category-assistance", "suggestions"],
  categoryAssistanceSuggestionList: (
    userId: unknown,
    review: unknown,
    offset: unknown,
  ) => ["category-assistance", "suggestions", userId, review, offset] as const,
  categoryAssistanceSuggestionDetails: ["category-assistance", "suggestion"],
  categoryAssistanceSuggestion: (attemptId: unknown) =>
    ["category-assistance", "suggestion", attemptId] as const,
  categoryAssistanceSuggestionFor: (attemptId: unknown, userId: unknown) =>
    ["category-assistance", "suggestion", attemptId, userId] as const,
  categoryAssistanceReviewPreference: (attemptId: unknown, userId: unknown) =>
    ["category-assistance", "review-preference", attemptId, userId] as const,
  categoryAssistanceItems: (attemptId: unknown) =>
    ["category-assistance", "items", attemptId] as const,
  categoryAssistanceItemsPage: (
    attemptId: unknown,
    userId: unknown,
    offset: unknown,
  ) => ["category-assistance", "items", attemptId, userId, offset] as const,
  historicalAssistanceRequests: (actor: unknown) =>
    ["category-assistance", "historical-requests", actor] as const,
  historicalAssistanceRecovery: (actor: unknown, operationId: unknown) =>
    ["category-assistance", "historical-recovery", actor, operationId] as const,
  historicalAssistanceRequestPrefix: [
    "category-assistance",
    "historical-request",
  ] as const,
  historicalAssistanceRequest: (actor: unknown, operationId: unknown) =>
    ["category-assistance", "historical-request", actor, operationId] as const,
  historicalGroups: ["historical-groups"],
  historicalGroupPage: (
    offset: unknown,
    q: unknown,
    state: unknown,
    disposition: unknown,
    sort: unknown,
  ) => ["historical-groups", offset, q, state, disposition, sort] as const,
  historicalOperations: ["historical-operations"],
  historicalOperation: (id: unknown) => ["historical-operation", id] as const,
  historicalOperationSummary: (id: unknown) =>
    ["historical-operation-summary", id] as const,
  historicalOperationItems: (id: unknown) =>
    ["historical-operation-items", id] as const,
  historicalOperationItemsPage: (id: unknown, offset: unknown) =>
    ["historical-operation-items", id, offset] as const,
  historicalAutomaticActivity: ["historical-automatic-activity"],
  historicalAutomaticActivityPage: (userId: unknown, offset: unknown) =>
    ["historical-automatic-activity", userId, offset] as const,
} as const;

// Refresh receipt-derived projections without invalidating unrelated YNAB query
// roots. Split comparison itself may consult YNAB to refresh its derived result.
const LEDGER_CHANGE_QUERY_KEYS = [
  queryKeys.receipts,
  queryKeys.receiptItems,
  queryKeys.transactions,
  queryKeys.adjustments,
  queryKeys.receiptsWithItems,
  queryKeys.trips,
  queryKeys.transactionAccounts,
  queryKeys.reports,
  queryKeys.dashboard,
  queryKeys.receiptItemSuggestions,
  queryKeys.templateHistoryCandidates,
  queryKeys.similarItems,
  queryKeys.normalizedDescriptions,
  queryKeys.normalizationCatalog,
  queryKeys.normalizationAi,
  queryKeys.ynabSplitComparison,
  queryKeys.ynabReceiptSyncStatuses,
  queryKeys.ynabSyncStatus,
  queryKeys.ynabStaleMappings,
] as const;

// Card merges can remove source accounts and change YNAB account mappings.
// Retain the complete RECEIPTS-852 dependency set for ordinary card edits too.
export const CARD_CHANGE_QUERY_KEYS = [
  queryKeys.cards,
  queryKeys.accounts,
  queryKeys.transactions,
  queryKeys.transactionAccounts,
  queryKeys.trips,
  queryKeys.dashboard,
  queryKeys.ynabSplitComparison,
  queryKeys.ynabAccountMappings,
  queryKeys.ynabStaleMappings,
  queryKeys.receipts,
] as const;

const TEMPLATE_CHANGE_QUERY_KEYS = [
  queryKeys.itemTemplates,
  queryKeys.normalizedDescriptions,
  queryKeys.normalizationCatalog,
  queryKeys.normalizationAi,
  queryKeys.similarItems,
] as const;

// Curation changes are visible anywhere a canonical label or link is projected.
// Keep this separate from the monetary ledger union: renaming or reviewing a
// description does not change receipt totals or dashboard ranges.
const NORMALIZED_DESCRIPTION_CHANGE_QUERY_KEYS = [
  queryKeys.receipts,
  queryKeys.normalizedDescriptions,
  queryKeys.normalizationCatalog,
  queryKeys.normalizationAi,
  queryKeys.receiptItems,
  queryKeys.receiptsWithItems,
  queryKeys.trips,
  queryKeys.reports,
  // Link/reject/merge operations can also repoint the server-side template
  // association. The current template wire shape omits that field, but retaining
  // this existing repair keeps dependent template evidence ready for contract growth.
  queryKeys.itemTemplates,
] as const;

const DUPLICATE_ACCEPTANCE_CHANGE_QUERY_KEYS = [
  queryKeys.reportDuplicates,
  queryKeys.acceptedDuplicates,
  queryKeys.reportsHealthSummary,
] as const;

const YNAB_MAPPING_CHANGE_QUERY_KEYS = [
  queryKeys.ynabAccountMappings,
  queryKeys.ynabEnvelopeMappings,
  queryKeys.ynabStaleMappings,
  queryKeys.ynabSplitComparison,
] as const;

const YNAB_SYNC_RECORD_CHANGE_QUERY_KEYS = [
  queryKeys.ynabSyncStatus,
  queryKeys.ynabReceiptSyncStatuses,
  queryKeys.ynabSplitComparison,
  queryKeys.ynabConnectionStatus,
] as const;

const YNAB_SYNC_EVENT_CHANGE_QUERY_KEYS = [
  queryKeys.ynabEvents,
  queryKeys.ynabStatus,
] as const;

const ITEM_EMBEDDING_CHANGE_QUERY_KEYS = [queryKeys.similarItems] as const;

// Portable restore can change destination settings as well as ledger rows.
const BACKUP_IMPORT_QUERY_KEYS = [
  ...LEDGER_CHANGE_QUERY_KEYS,
  ...CARD_CHANGE_QUERY_KEYS,
  queryKeys.taxonomyCurrent,
  queryKeys.categories,
  queryKeys.subcategories,
  ...TEMPLATE_CHANGE_QUERY_KEYS,
  queryKeys.ynab,
  queryKeys.envelopes,
  queryKeys.occasions,
  queryKeys.itemTypeEnvelopeDefaults,
] as const;

// Envelope names and archive state appear in YNAB links and defaults.
const ENVELOPE_CHANGE_QUERY_KEYS = [
  queryKeys.envelopes,
  queryKeys.itemTypeEnvelopeDefaults,
  queryKeys.ynabEnvelopeMappings,
] as const;

const DOMAIN_CHANGE_QUERY_KEYS = {
  taxonomy: [
    queryKeys.taxonomyCurrent,
    queryKeys.categoryCurrentHierarchy,
    queryKeys.categoryTrendsCurrentHierarchy,
  ],
  receipt: LEDGER_CHANGE_QUERY_KEYS,
  "receipt-item": LEDGER_CHANGE_QUERY_KEYS,
  transaction: LEDGER_CHANGE_QUERY_KEYS,
  adjustment: LEDGER_CHANGE_QUERY_KEYS,
  account: CARD_CHANGE_QUERY_KEYS,
  card: CARD_CHANGE_QUERY_KEYS,
  category: [queryKeys.categories, queryKeys.subcategories],
  subcategory: [queryKeys.subcategories],
  envelope: ENVELOPE_CHANGE_QUERY_KEYS,
  occasion: [queryKeys.occasions],
  "item-type-envelope-default": [queryKeys.itemTypeEnvelopeDefaults],
  "item-template": TEMPLATE_CHANGE_QUERY_KEYS,
  "item-embedding": ITEM_EMBEDDING_CHANGE_QUERY_KEYS,
  "normalized-description": NORMALIZED_DESCRIPTION_CHANGE_QUERY_KEYS,
  "duplicate-acceptance": DUPLICATE_ACCEPTANCE_CHANGE_QUERY_KEYS,
  "ynab-budget": [queryKeys.ynab],
  "ynab-mapping": YNAB_MAPPING_CHANGE_QUERY_KEYS,
  "ynab-sync-record": YNAB_SYNC_RECORD_CHANGE_QUERY_KEYS,
  "ynab-sync-event": YNAB_SYNC_EVENT_CHANGE_QUERY_KEYS,
  "backup-import": BACKUP_IMPORT_QUERY_KEYS,
  "trash-purge": [
    ...LEDGER_CHANGE_QUERY_KEYS,
    ...CARD_CHANGE_QUERY_KEYS,
    queryKeys.categories,
    queryKeys.subcategories,
    ...TEMPLATE_CHANGE_QUERY_KEYS,
  ],
} as const;

export type DomainChange = keyof typeof DOMAIN_CHANGE_QUERY_KEYS;

export function isDomainChange(value: string): value is DomainChange {
  return Object.hasOwn(DOMAIN_CHANGE_QUERY_KEYS, value);
}

function projectionKeysForChange(
  change: DomainChange,
  operation: "created" | "changed",
): readonly QueryKey[] {
  if (change !== "item-template" || operation !== "created") {
    return DOMAIN_CHANGE_QUERY_KEYS[change];
  }

  // A new template may not have its embedding yet (RECEIPTS-866). Keep mounted
  // similarity results until the embedding-completion producer repairs them.
  return DOMAIN_CHANGE_QUERY_KEYS[change].filter(
    (queryKey) => queryKey !== queryKeys.similarItems,
  );
}

/** Refresh mounted projections and mark inactive entries stale in this session. */
export function invalidateDomainChange(
  queryClient: QueryClient,
  change: DomainChange,
  operation: "created" | "changed" = "changed",
): Promise<void> {
  const seen = new Set<string>();
  const refetches: Promise<void>[] = [];
  for (const queryKey of projectionKeysForChange(change, operation)) {
    const identity = JSON.stringify(queryKey);
    if (seen.has(identity)) continue;
    seen.add(identity);
    refetches.push(
      queryClient.invalidateQueries({ queryKey, refetchType: "active" }),
    );
  }
  // Callers that must not act on stale projections can await the refetch.
  return Promise.all(refetches).then(() => undefined);
}

/** Cancel stale reads before repairing a known domain projection family. */
export function repairDomainChange(
  queryClient: QueryClient,
  change: DomainChange,
  isCurrent: () => boolean,
  operation: "created" | "changed" = "changed",
) {
  return repairDomainChanges(queryClient, [change], isCurrent, operation);
}

/** Repair the union for one committed operation without duplicate refetches. */
export function repairDomainChanges(
  queryClient: QueryClient,
  changes: readonly DomainChange[],
  isCurrent: () => boolean,
  operation: "created" | "changed" = "changed",
) {
  return repairDomainQueries(
    queryClient,
    changes.flatMap((change) => projectionKeysForChange(change, operation)),
    isCurrent,
  );
}

// Reconnection repairs unknown missed changes, independent of individual event
// exceptions (such as a known template creation retaining similarity results).
const RECONNECT_QUERY_KEYS = Array.from(
  new Map(
    Object.values(DOMAIN_CHANGE_QUERY_KEYS)
      .flat()
      .map((queryKey) => [JSON.stringify(queryKey), queryKey]),
  ).values(),
);

/** Cancel potentially stale reads, then repair this domain union once. */
async function repairDomainQueries(
  queryClient: QueryClient,
  prefixes: readonly QueryKey[],
  isCurrent: () => boolean,
) {
  const matches = (query: Query) =>
    prefixes.some((queryKey) => matchQuery({ queryKey }, query));
  // First reads can be reused by invalidation, and inactive reads can continue
  // after navigation. Either old result would clear staleness (including Infinity
  // freshness). Cancel all matching in-flight reads before asking for current data.
  if (!isCurrent()) return;
  await queryClient.cancelQueries({
    predicate: (query) => matches(query) && query.state.fetchStatus !== "idle",
  });
  if (!isCurrent()) return;
  // A union predicate prevents ancestor/child prefixes (especially YNAB) from
  // repeatedly cancelling and restarting the same active refetch.
  await queryClient.invalidateQueries({
    predicate: matches,
    refetchType: "active",
  });
}

export function invalidateAfterReconnect(
  queryClient: QueryClient,
  isCurrentConnection: () => boolean,
) {
  return repairDomainQueries(
    queryClient,
    RECONNECT_QUERY_KEYS,
    isCurrentConnection,
  );
}

export function invalidateAfterBackupImport(
  queryClient: QueryClient,
  isCurrentSession: () => boolean,
) {
  return repairDomainQueries(
    queryClient,
    BACKUP_IMPORT_QUERY_KEYS,
    isCurrentSession,
  );
}
