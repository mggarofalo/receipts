namespace Application.Models.CommittedChanges;

/// <summary>
/// Every kind of entity whose committed changes are broadcast to clients. The API maps each
/// value to its wire name in exactly one place (<c>API.Services.EntityChangeNames</c>).
/// </summary>
public enum CommittedEntityType
{
	ReceiptItem,
	ItemEmbedding,
	NormalizedDescription,
	YnabBudget,
	YnabMapping,
	YnabSyncRecord,
	YnabSyncEvent,
	Taxonomy,
	Receipt,
	Transaction,
	Adjustment,
	Account,
	Card,
	Category,
	Subcategory,
	ItemTemplate,
	DuplicateAcceptance,
	BackupImport,
}

public enum CommittedChangeType
{
	Created,
	Updated,
	Deleted,
}

public sealed record CommittedEntityChange(
	CommittedEntityType EntityType,
	CommittedChangeType ChangeType,
	Guid? EntityId = null,
	bool SuppressToast = false);
