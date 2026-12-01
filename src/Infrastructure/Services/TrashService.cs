using Application.Interfaces.Services;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

public class TrashService(ApplicationDbContext context) : ITrashService
{
	public async Task<PurgeTrashResult> PurgeAllDeletedAsync(CancellationToken cancellationToken)
	{
		await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);

		await Infrastructure.Utilities.NormalizationWriteGuard.AcquireWriteGateAsync(context, cancellationToken);
		// History protects the entire aggregate, including previously trashed siblings.
		Guid[] retainedReceiptIds = await context.ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(item => context.Classifications.Any(assignment => assignment.ReceiptItemId == item.Id))
			.Select(item => item.ReceiptId).Distinct().ToArrayAsync(cancellationToken);
		// Preserve both ends of duplicate annotations to avoid cascade-erasing retained records.
		while (true)
		{
			var pairs = await context.AcceptedDuplicatePairs.IgnoreQueryFilters()
				.Where(pair => retainedReceiptIds.Contains(pair.ReceiptIdA) || retainedReceiptIds.Contains(pair.ReceiptIdB))
				.Select(pair => new { pair.ReceiptIdA, pair.ReceiptIdB }).ToListAsync(cancellationToken);
			Guid[] expanded = retainedReceiptIds.Concat(pairs.SelectMany(pair => new[] { pair.ReceiptIdA, pair.ReceiptIdB })).Distinct().ToArray();
			if (expanded.Length == retainedReceiptIds.Length) { break; }
			retainedReceiptIds = expanded;
		}
		int retainedReceipts = await context.Receipts.IgnoreQueryFilters()
			.CountAsync(row => row.DeletedAt != null && retainedReceiptIds.Contains(row.Id), cancellationToken);
		int retainedItems = await context.ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes()
			.CountAsync(row => row.DeletedAt != null && retainedReceiptIds.Contains(row.ReceiptId), cancellationToken);
		IQueryable<Guid> retainedTransactions = context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(row => retainedReceiptIds.Contains(row.ReceiptId)).Select(row => row.Id);

		int retainedRecords = retainedReceipts + retainedItems
			+ await context.Adjustments.IgnoreQueryFilters().CountAsync(row => row.DeletedAt != null && retainedReceiptIds.Contains(row.ReceiptId), cancellationToken)
			+ await context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes().CountAsync(row => row.DeletedAt != null && retainedReceiptIds.Contains(row.ReceiptId), cancellationToken)
			+ await context.YnabSyncRecords.IgnoreQueryFilters().CountAsync(row => row.DeletedAt != null && retainedTransactions.Contains(row.LocalTransactionId), cancellationToken)
			+ await context.AcceptedDuplicatePairs.IgnoreQueryFilters().CountAsync(row => row.DeletedAt != null && (retainedReceiptIds.Contains(row.ReceiptIdA) || retainedReceiptIds.Contains(row.ReceiptIdB)), cancellationToken);

		// Delete in FK dependency order (children first)
		// Sync records go with their transaction, so which transactions are trashed is decided from
		// rows read under their locks (taken before any sync record, the order a transaction restore
		// uses). Locked: every trashed transaction outside a retained receipt, and every live one
		// owning a soft-deleted sync record. A restore that waits for one of these locks finds the
		// transaction purged; one that commits first leaves it live and keeps its sync records.
		// Without this, a restore committing between the two deletes below brought a transaction
		// back with its sync records gone, so a YNAB push would treat it as never pushed.
		List<Guid> candidateTransactionIds = await context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(t => !retainedReceiptIds.Contains(t.ReceiptId)
				&& (t.DeletedAt != null
					|| context.YnabSyncRecords.IgnoreQueryFilters().Any(s => s.LocalTransactionId == t.Id && s.DeletedAt != null)))
			.Select(t => t.Id).ToListAsync(cancellationToken);
		await Infrastructure.Utilities.RowLock.ForUpdateAsync<Infrastructure.Entities.Core.TransactionEntity>(context, candidateTransactionIds, cancellationToken);
		var lockedTransactions = await context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes().AsNoTracking()
			.Where(t => candidateTransactionIds.Contains(t.Id))
			.Select(t => new { t.Id, Trashed = t.DeletedAt != null }).ToListAsync(cancellationToken);
		List<Guid> trashedTransactionIds = [.. lockedTransactions.Where(t => t.Trashed).Select(t => t.Id)];
		List<Guid> liveTransactionIds = [.. lockedTransactions.Where(t => !t.Trashed).Select(t => t.Id)];

		// Every sync record of a purged transaction, active ones included: the YnabSyncRecords ->
		// Transactions FK is ClientCascade (DB-level NO ACTION), so one left behind would block the
		// Transactions delete below and break Empty Trash for every item (RECEIPTS-755). Of a live
		// transaction, only the soft-deleted ones. A transaction trashed after the candidates were
		// read is not locked, so its sync records stay with it for a later restore or Empty Trash.
		await context.YnabSyncRecords
			.IgnoreQueryFilters()
			.Where(s => trashedTransactionIds.Contains(s.LocalTransactionId)
				|| (s.DeletedAt != null && liveTransactionIds.Contains(s.LocalTransactionId)))
			.ExecuteDeleteAsync(cancellationToken);

		// Un-accepted duplicate pairs (RECEIPTS-834). These are soft-deleted so the un-accept shows up
		// in the audit log, but they are pure annotations — nothing surfaces them in the recycle bin,
		// so without this step the tombstones would accumulate forever. Purged before Receipts because
		// the pair rows are FK children of Receipts.
		await context.AcceptedDuplicatePairs
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.ReceiptIdA) && !retainedReceiptIds.Contains(e.ReceiptIdB))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Adjustments
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.ReceiptId))
			.ExecuteDeleteAsync(cancellationToken);

		await context.ReceiptItems
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.ReceiptId))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Transactions
			.IgnoreQueryFilters()
			.Where(e => trashedTransactionIds.Contains(e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Receipts
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		await context.ItemTemplates
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null)
			.ExecuteDeleteAsync(cancellationToken);

		// Envelopes and occasions are only soft-deleted while unreferenced; the reference guards keep
		// the Restrict FKs from failing the whole purge should a reference appear after deletion.
		await context.Envelopes
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null
				&& !context.ReceiptItems.IgnoreQueryFilters().Any(item => item.EnvelopeId == e.Id)
				&& !context.Receipts.IgnoreQueryFilters().Any(receipt => receipt.PaidFromEnvelopeId == e.Id)
				&& !context.ItemTypeEnvelopeDefaults.Any(row => row.EnvelopeId == e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Occasions
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null
				&& !context.ReceiptItems.IgnoreQueryFilters().Any(item => item.OccasionId == e.Id)
				&& !context.Receipts.IgnoreQueryFilters().Any(receipt => receipt.OccasionId == e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		// Purge never deletes a live row. Restore refuses a subcategory whose category is
		// trashed, but a live subcategory can still sit under a trashed parent (one restored
		// before that guard). The Subcategory → Category FK is OnDelete(Cascade), so purging
		// such a category would destroy it; it stays in the trash instead, where restoring it
		// makes the pair whole again.
		//
		// Lock the trashed categories before touching any subcategory, through the shared helper
		// every category-tree write uses, so Empty Trash takes the same parent-then-child order as a
		// restore or delete: one that arrives mid-purge waits instead of deadlocking. Which ones are
		// still trashed is decided from the rows read under the lock: a category restored while this
		// waited for it is live again and must not be purged.
		List<Guid> candidateCategoryIds = await context.Categories.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null).Select(e => e.Id).ToListAsync(cancellationToken);
		Dictionary<Guid, Infrastructure.Entities.Core.CategoryEntity> lockedCategories =
			await Infrastructure.Utilities.CategoryLock.ForUpdateAsync(context, candidateCategoryIds, cancellationToken);
		List<Guid> trashedCategoryIds = [.. lockedCategories.Values.Where(e => e.DeletedAt != null).Select(e => e.Id)];
		int retainedCategories = await context.Categories.IgnoreQueryFilters()
			.CountAsync(e => trashedCategoryIds.Contains(e.Id)
				&& context.Subcategories.IgnoreQueryFilters().Any(s => s.CategoryId == e.Id && s.DeletedAt == null), cancellationToken);

		// Only subcategories whose category is live, or is one locked above as trashed. A category
		// trashed by a delete that committed after the candidates were read is not locked and not
		// purged, so its cascade-trashed subcategories stay with it for the next Empty Trash.
		await context.Subcategories
			.IgnoreQueryFilters()
			.Where(s => s.DeletedAt != null
				&& (trashedCategoryIds.Contains(s.CategoryId)
					|| !context.Categories.IgnoreQueryFilters().Any(c => c.Id == s.CategoryId && c.DeletedAt != null)))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Categories
			.IgnoreQueryFilters()
			.Where(e => trashedCategoryIds.Contains(e.Id)
				&& !context.Subcategories.IgnoreQueryFilters().Any(s => s.CategoryId == e.Id && s.DeletedAt == null))
			.ExecuteDeleteAsync(cancellationToken);

		await transaction.CommitAsync(cancellationToken);
		List<string> reasons = [];
		if (retainedRecords > 0 || retainedCategories == 0)
		{
			reasons.Add("Receipts with classification history and their linked records stay in trash to preserve history. They can still be restored.");
		}
		if (retainedCategories > 0)
		{
			reasons.Add("Categories that still have active subcategories stay in trash so those subcategories are kept. Restore the category to keep both.");
		}
		return new(retainedReceipts, retainedItems, string.Join(" ", reasons), retainedRecords + retainedCategories);
	}
}
