using Common;
using Infrastructure.Entities.Core;
using Infrastructure.Interfaces.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories;

public class YnabSyncRecordRepository(IDbContextFactory<ApplicationDbContext> contextFactory) : IYnabSyncRecordRepository
{
	public async Task<YnabSyncRecordEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords.FindAsync([id], cancellationToken);
	}

	public async Task<YnabSyncRecordEntity?> GetByTransactionTypeAndBudgetAsync(
		Guid localTransactionId,
		YnabSyncType syncType,
		string ynabBudgetId,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.FirstOrDefaultAsync(
				e => e.LocalTransactionId == localTransactionId &&
					e.SyncType == syncType &&
					e.YnabBudgetId == ynabBudgetId,
				cancellationToken);
	}

	public async Task<PreparedYnabPushOperation> GetOrCreateAsync(
		YnabSyncRecordEntity proposed,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		YnabSyncRecordEntity? existing = await context.YnabSyncRecords
			.AsNoTracking()
			.FirstOrDefaultAsync(
				e => e.LocalTransactionId == proposed.LocalTransactionId &&
					e.SyncType == proposed.SyncType &&
					e.YnabBudgetId == proposed.YnabBudgetId,
				cancellationToken);
		if (existing is not null)
		{
			return new PreparedYnabPushOperation(existing, Created: false);
		}

		context.YnabSyncRecords.Add(proposed);
		try
		{
			await context.SaveChangesAsync(cancellationToken);
			return new PreparedYnabPushOperation(proposed, Created: true);
		}
		catch (DbUpdateException)
		{
			// A concurrent request may have inserted the unique operation first. Resolve
			// that race by returning the winner; preserve unrelated persistence failures.
			context.ChangeTracker.Clear();
			existing = await context.YnabSyncRecords
				.AsNoTracking()
				.FirstOrDefaultAsync(
					e => e.LocalTransactionId == proposed.LocalTransactionId &&
						e.SyncType == proposed.SyncType &&
						e.YnabBudgetId == proposed.YnabBudgetId,
					cancellationToken);
			if (existing is null)
			{
				throw;
			}

			return new PreparedYnabPushOperation(existing, Created: false);
		}
	}

	public async Task<YnabSyncRecordEntity?> TryClaimPushOperationAsync(
		Guid id,
		Guid claimToken,
		DateTimeOffset now,
		DateTimeOffset staleBefore,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		int claimed = await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.TransactionPush &&
				e.RequestPayloadJson != null &&
				e.ImportId != null &&
				e.PayloadHash != null &&
				e.SourceVersion != null &&
				e.SyncStatus != YnabSyncStatus.Synced &&
				(e.ClaimToken == null || e.ClaimedAtUtc < staleBefore))
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.ClaimToken, claimToken)
				.SetProperty(e => e.ClaimedAtUtc, now)
				.SetProperty(e => e.LastAttemptAtUtc, now)
				.SetProperty(e => e.AttemptCount, e => e.AttemptCount + 1)
				// An Unknown predecessor stays Unknown, with its evidence, until the new
				// claim holder resolves it. Resetting it to Pending would erase why the
				// destination must be reconciled before any further create.
				.SetProperty(e => e.SyncStatus, e => e.SyncStatus == YnabSyncStatus.Unknown ? YnabSyncStatus.Unknown : YnabSyncStatus.Pending)
				.SetProperty(e => e.LastError, e => e.SyncStatus == YnabSyncStatus.Unknown ? e.LastError : null)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken);
		if (claimed == 0)
		{
			return null;
		}

		return await context.YnabSyncRecords
			.AsNoTracking()
			.SingleAsync(e => e.Id == id, cancellationToken);
	}

	public async Task<bool> CompletePushOperationAsync(
		Guid id,
		Guid claimToken,
		YnabSyncStatus status,
		string? ynabTransactionId,
		string? lastError,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.Id == id && e.ClaimToken == claimToken)
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.SyncStatus, status)
				.SetProperty(e => e.YnabTransactionId, e => ynabTransactionId ?? e.YnabTransactionId)
				.SetProperty(e => e.LastError, lastError)
				.SetProperty(e => e.SyncedAtUtc, e => status == YnabSyncStatus.Synced ? now : e.SyncedAtUtc)
				.SetProperty(e => e.ClaimToken, (Guid?)null)
				.SetProperty(e => e.ClaimedAtUtc, (DateTimeOffset?)null)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<bool> ReplaceFailedPushRequestAsync(
		Guid id,
		string importId,
		string ynabAccountId,
		string requestPayloadJson,
		string payloadHash,
		string sourceVersion,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		// Only a definitely rejected, unclaimed operation may take a new request: nothing
		// of it reached YNAB. The import ID is part of the guard so the memo reference and
		// duplicate lookup stay the same across the rebuild.
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.TransactionPush &&
				e.SyncStatus == YnabSyncStatus.Failed &&
				e.ClaimToken == null &&
				e.RequestPayloadJson != null &&
				e.ImportId == importId)
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.YnabAccountId, ynabAccountId)
				.SetProperty(e => e.RequestPayloadJson, requestPayloadJson)
				.SetProperty(e => e.PayloadHash, payloadHash)
				.SetProperty(e => e.SourceVersion, sourceVersion)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<List<(string YnabTransactionId, Guid LocalTransactionId)>> GetBindingsAsync(
		string ynabBudgetId,
		IReadOnlyCollection<string> ynabTransactionIds,
		CancellationToken cancellationToken)
	{
		if (ynabTransactionIds.Count == 0)
		{
			return [];
		}

		using ApplicationDbContext context = contextFactory.CreateDbContext();
		var bindings = await context.YnabSyncRecords
			.Where(e => e.YnabBudgetId == ynabBudgetId &&
				e.YnabTransactionId != null &&
				ynabTransactionIds.Contains(e.YnabTransactionId))
			.Select(e => new { e.YnabTransactionId, e.LocalTransactionId })
			.Distinct()
			.ToListAsync(cancellationToken);
		return bindings.Select(binding => (binding.YnabTransactionId!, binding.LocalTransactionId)).ToList();
	}

	public async Task<List<string>> GetYnabTransactionIdsBoundToOthersAsync(
		string ynabBudgetId,
		IReadOnlyCollection<string> ynabTransactionIds,
		Guid localTransactionId,
		CancellationToken cancellationToken)
	{
		if (ynabTransactionIds.Count == 0)
		{
			return [];
		}

		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.YnabBudgetId == ynabBudgetId &&
				e.LocalTransactionId != localTransactionId &&
				e.YnabTransactionId != null &&
				ynabTransactionIds.Contains(e.YnabTransactionId))
			.Select(e => e.YnabTransactionId!)
			.Distinct()
			.ToListAsync(cancellationToken);
	}

	public async Task<bool> SettleUnknownPushAsync(
		Guid id,
		YnabSyncStatus status,
		string? ynabTransactionId,
		string? lastError,
		DateTimeOffset now,
		DateTimeOffset staleBefore,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.TransactionPush &&
				e.SyncStatus == YnabSyncStatus.Unknown &&
				(e.ClaimToken == null || e.ClaimedAtUtc < staleBefore))
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.SyncStatus, status)
				.SetProperty(e => e.YnabTransactionId, e => ynabTransactionId ?? e.YnabTransactionId)
				.SetProperty(e => e.LastError, lastError)
				.SetProperty(e => e.SyncedAtUtc, e => status == YnabSyncStatus.Synced ? now : e.SyncedAtUtc)
				.SetProperty(e => e.ClaimToken, (Guid?)null)
				.SetProperty(e => e.ClaimedAtUtc, (DateTimeOffset?)null)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<bool> RemoveUnknownLegacyPushAsync(
		Guid id,
		DateTimeOffset now,
		DateTimeOffset staleBefore,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.TransactionPush &&
				e.SyncStatus == YnabSyncStatus.Unknown &&
				e.RequestPayloadJson == null &&
				(e.ClaimToken == null || e.ClaimedAtUtc < staleBefore))
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.DeletedAt, now)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<bool> MarkLegacyPushOperationUnknownAsync(
		Guid id,
		string lastError,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.TransactionPush &&
				e.RequestPayloadJson == null &&
				e.ClaimToken == null &&
				e.SyncStatus != YnabSyncStatus.Synced &&
				(e.SyncStatus != YnabSyncStatus.Unknown || e.LastError != lastError))
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.SyncStatus, YnabSyncStatus.Unknown)
				.SetProperty(e => e.LastError, lastError)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<bool> TryClaimMemoUpdateAsync(
		Guid id,
		Guid claimToken,
		DateTimeOffset now,
		DateTimeOffset staleBefore,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.MemoUpdate &&
				(e.ClaimToken == null || e.ClaimedAtUtc < staleBefore))
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.ClaimToken, claimToken)
				.SetProperty(e => e.ClaimedAtUtc, now)
				.SetProperty(e => e.LastAttemptAtUtc, now)
				.SetProperty(e => e.AttemptCount, e => e.AttemptCount + 1)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<bool> CompleteMemoUpdateAsync(
		Guid id,
		Guid claimToken,
		YnabSyncStatus status,
		string? ynabTransactionId,
		string? lastError,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		// The claim holder read YNAB while holding the claim, so its outcome is what YNAB
		// holds now and replaces any earlier one, a Synced one included. A holder whose
		// claim was taken over no longer matches the token and writes nothing.
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.MemoUpdate &&
				e.ClaimToken == claimToken)
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.SyncStatus, status)
				.SetProperty(e => e.YnabTransactionId, e => ynabTransactionId ?? e.YnabTransactionId)
				.SetProperty(e => e.LastError, lastError)
				.SetProperty(e => e.SyncedAtUtc, e => status == YnabSyncStatus.Synced ? now : e.SyncedAtUtc)
				.SetProperty(e => e.ClaimToken, (Guid?)null)
				.SetProperty(e => e.ClaimedAtUtc, (DateTimeOffset?)null)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<bool> CompleteMemoUpdateNotFoundAsync(
		Guid id,
		Guid claimToken,
		string missingYnabTransactionId,
		string lastError,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		// Only a binding to the missing transaction is cleared. A record bound to another
		// YNAB transaction keeps that binding: its absence was never observed.
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.MemoUpdate &&
				e.ClaimToken == claimToken)
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.SyncStatus, YnabSyncStatus.Failed)
				.SetProperty(e => e.YnabTransactionId, e => e.YnabTransactionId == missingYnabTransactionId ? null : e.YnabTransactionId)
				.SetProperty(e => e.LastError, lastError)
				.SetProperty(e => e.ClaimToken, (Guid?)null)
				.SetProperty(e => e.ClaimedAtUtc, (DateTimeOffset?)null)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task<bool> ReleaseMemoUpdateClaimAsync(Guid id, Guid claimToken, DateTimeOffset now, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		// Releasing leaves the outcome untouched: an attempt that ends without a
		// recordable result only gives up its claim.
		return await context.YnabSyncRecords
			.Where(e => e.Id == id &&
				e.SyncType == YnabSyncType.MemoUpdate &&
				e.ClaimToken == claimToken)
			.ExecuteUpdateAsync(setters => setters
				.SetProperty(e => e.ClaimToken, (Guid?)null)
				.SetProperty(e => e.ClaimedAtUtc, (DateTimeOffset?)null)
				.SetProperty(e => e.UpdatedAt, now),
				cancellationToken) == 1;
	}

	public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		YnabSyncRecordEntity? entity = await context.YnabSyncRecords.FindAsync([id], cancellationToken);
		if (entity is not null)
		{
			context.YnabSyncRecords.Remove(entity);
			await context.SaveChangesAsync(cancellationToken);
		}
	}

	public async Task<List<ReceiptTransactionSyncRecords>> GetTransactionSyncRecordsByReceiptIdsAsync(
		List<Guid> receiptIds,
		string ynabBudgetId,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		List<TransactionEntity> transactions = await context.Set<TransactionEntity>()
			.Where(t => receiptIds.Contains(t.ReceiptId))
			.AsNoTracking()
			.ToListAsync(cancellationToken);
		List<Guid> transactionIds = transactions.Select(t => t.Id).ToList();
		ILookup<Guid, YnabSyncRecordEntity> recordsByTransaction = (await context.YnabSyncRecords
			.Where(sr => sr.YnabBudgetId == ynabBudgetId && transactionIds.Contains(sr.LocalTransactionId))
			.AsNoTracking()
			.ToListAsync(cancellationToken))
			.ToLookup(sr => sr.LocalTransactionId);

		return transactions
			.Select(t => new ReceiptTransactionSyncRecords(t.ReceiptId, t.Id, recordsByTransaction[t.Id].ToList()))
			.ToList();
	}

	public async Task<List<YnabSyncRecordEntity>> GetPushOperationIdentitiesByReceiptAsync(
		Guid receiptId,
		string ynabBudgetId,
		CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.IgnoreQueryFilters()
			.Where(record => record.YnabBudgetId == ynabBudgetId &&
				record.SyncType == YnabSyncType.TransactionPush &&
				record.ImportId != null &&
				context.Set<TransactionEntity>()
					.IgnoreQueryFilters()
					.Any(transaction => transaction.Id == record.LocalTransactionId && transaction.ReceiptId == receiptId))
			.AsNoTracking()
			.ToListAsync(cancellationToken);
	}

	public async Task<DateTimeOffset?> GetLatestSuccessfulSyncTimestampAsync(string ynabBudgetId, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.YnabSyncRecords
			.Where(e => e.YnabBudgetId == ynabBudgetId && e.SyncStatus == YnabSyncStatus.Synced && e.SyncedAtUtc != null)
			.OrderByDescending(e => e.SyncedAtUtc)
			.Select(e => e.SyncedAtUtc)
			.FirstOrDefaultAsync(cancellationToken);
	}
}
