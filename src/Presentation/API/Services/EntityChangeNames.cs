using Application.Models.CommittedChanges;

namespace API.Services;

/// <summary>
/// The wire names of entity-change notifications. Clients key their cache invalidation on
/// these strings (<c>src/client/src/lib/query-invalidation.ts</c>), so they must not change.
/// This is the only place the typed values become strings.
/// </summary>
public static class EntityChangeNames
{
	public static string Of(CommittedEntityType entityType) => entityType switch
	{
		CommittedEntityType.Receipt => "receipt",
		CommittedEntityType.ReceiptItem => "receipt-item",
		CommittedEntityType.Transaction => "transaction",
		CommittedEntityType.Adjustment => "adjustment",
		CommittedEntityType.Account => "account",
		CommittedEntityType.Card => "card",
		CommittedEntityType.Category => "category",
		CommittedEntityType.Subcategory => "subcategory",
		CommittedEntityType.ItemTemplate => "item-template",
		CommittedEntityType.ItemEmbedding => "item-embedding",
		CommittedEntityType.NormalizedDescription => "normalized-description",
		CommittedEntityType.DuplicateAcceptance => "duplicate-acceptance",
		CommittedEntityType.BackupImport => "backup-import",
		CommittedEntityType.Taxonomy => "taxonomy",
		CommittedEntityType.YnabBudget => "ynab-budget",
		CommittedEntityType.YnabMapping => "ynab-mapping",
		CommittedEntityType.YnabSyncRecord => "ynab-sync-record",
		CommittedEntityType.YnabSyncEvent => "ynab-sync-event",
		_ => throw new ArgumentOutOfRangeException(nameof(entityType), entityType, "Unknown committed entity type."),
	};

	public static string Of(CommittedChangeType changeType) => changeType switch
	{
		CommittedChangeType.Created => "created",
		CommittedChangeType.Updated => "updated",
		CommittedChangeType.Deleted => "deleted",
		_ => throw new ArgumentOutOfRangeException(nameof(changeType), changeType, "Unknown committed change type."),
	};
}
