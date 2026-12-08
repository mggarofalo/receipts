using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Interfaces.Services;
using Application.Models.CommittedChanges;
using Application.Models.Ynab;
using Application.Utilities;
using Common;
using Infrastructure.Entities.Core;
using Infrastructure.Interfaces.Repositories;

namespace Infrastructure.Services;

public class YnabSyncRecordService(
	IYnabSyncRecordRepository repository,
	ICommittedChangePublisher committedChangePublisher,
	TimeProvider timeProvider) : IYnabSyncRecordService
{
	private static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(2);
	private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

	public async Task<YnabSyncRecordDto> CreateAsync(Guid localTransactionId, string ynabBudgetId, YnabSyncType syncType, CancellationToken cancellationToken)
	{
		DateTimeOffset now = timeProvider.GetUtcNow();
		YnabSyncRecordEntity entity = new()
		{
			LocalTransactionId = localTransactionId,
			YnabBudgetId = ynabBudgetId,
			SyncType = syncType,
			SyncStatus = YnabSyncStatus.Pending,
			CreatedAt = now,
			UpdatedAt = now,
		};

		// A concurrent caller may create the same record first; return that winner
		// instead of failing on the unique (transaction, type, budget) index.
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(entity, cancellationToken);
		if (prepared.Created)
		{
			await PublishChangeAsync(prepared.Record.Id, CommittedChangeType.Created);
		}

		return ToDto(prepared.Record);
	}

	public async Task<YnabSyncRecordDto?> GetByTransactionTypeAndBudgetAsync(
		Guid localTransactionId,
		YnabSyncType syncType,
		string ynabBudgetId,
		CancellationToken cancellationToken)
	{
		YnabSyncRecordEntity? entity = await repository.GetByTransactionTypeAndBudgetAsync(
			localTransactionId,
			syncType,
			ynabBudgetId,
			cancellationToken);
		return entity is null ? null : ToDto(entity);
	}

	public async Task<YnabPushOperation?> GetCapturedPushOperationAsync(
			Guid localTransactionId, string ynabBudgetId, CancellationToken cancellationToken)
	{
		YnabSyncRecordEntity? record = await repository.GetByTransactionTypeAndBudgetAsync(
				localTransactionId, YnabSyncType.TransactionPush, ynabBudgetId, cancellationToken);
		if (record is null || record.RequestPayloadJson is null)
		{
			return null;
		}

		return ToPushOperation(record);
	}

	public async Task<IReadOnlyList<YnabPushOperationIdentity>> GetPushOperationIdentitiesByReceiptAsync(
	Guid receiptId,
	string ynabBudgetId,
	CancellationToken cancellationToken)
	{
		List<YnabSyncRecordEntity> records = await repository.GetPushOperationIdentitiesByReceiptAsync(
			receiptId, ynabBudgetId, cancellationToken);
		return records
			.Where(record => record.SyncType == YnabSyncType.TransactionPush && record.ImportId is not null)
			.Select(record => new YnabPushOperationIdentity(record.LocalTransactionId, record.ImportId!))
			.ToList();
	}

	public async Task<YnabPushOperation> PreparePushOperationAsync(
		Guid localTransactionId,
		string ynabBudgetId,
		YnabCreateTransactionRequest request,
		string sourceVersion,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(request.ImportId))
		{
			throw new ArgumentException("A transaction-push operation requires an import ID.", nameof(request));
		}

		string payloadJson = JsonSerializer.Serialize(request, PayloadJsonOptions);
		string payloadHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson)));
		DateTimeOffset now = timeProvider.GetUtcNow();
		YnabSyncRecordEntity proposed = new()
		{
			LocalTransactionId = localTransactionId,
			YnabBudgetId = ynabBudgetId,
			YnabAccountId = request.AccountId,
			ImportId = request.ImportId,
			RequestPayloadJson = payloadJson,
			PayloadHash = payloadHash,
			SourceVersion = sourceVersion,
			SyncType = YnabSyncType.TransactionPush,
			SyncStatus = YnabSyncStatus.Pending,
			CreatedAt = now,
			UpdatedAt = now,
		};

		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(proposed, cancellationToken);
		if (prepared.Created)
		{
			await PublishChangeAsync(prepared.Record.Id, CommittedChangeType.Created);
		}

		YnabSyncRecordEntity record = prepared.Record;
		if (record.SyncStatus == YnabSyncStatus.Synced && record.RequestPayloadJson is null)
		{
			// Successful legacy rows are terminal and must remain so. They are skipped by
			// the push handler and never need a reconstructed request.
			return new YnabPushOperation(record.Id, record.SyncStatus, null, string.Empty, string.Empty,
				record.AttemptCount, record.YnabTransactionId, record.LastError);
		}

		if (record.RequestPayloadJson is null || record.ImportId is null || record.PayloadHash is null || record.SourceVersion is null)
		{
			const string legacyError = "This YNAB attempt predates immutable operation tracking and cannot be retried automatically. Review the destination transaction before resolving it.";
			if (record.SyncStatus != YnabSyncStatus.Unknown || record.LastError != legacyError)
			{
				if (await repository.MarkLegacyPushOperationUnknownAsync(record.Id, legacyError, now, cancellationToken))
				{
					await PublishChangeAsync(record.Id, CommittedChangeType.Updated);
				}
			}

			return new YnabPushOperation(record.Id, YnabSyncStatus.Unknown, null, string.Empty, string.Empty,
				record.AttemptCount, record.YnabTransactionId, legacyError);
		}

		if (!prepared.Created &&
			record.SyncStatus == YnabSyncStatus.Failed &&
			record.PayloadHash != payloadHash &&
			await repository.ReplaceFailedPushRequestAsync(
				record.Id, request.ImportId, request.AccountId, payloadJson, payloadHash, sourceVersion, now, cancellationToken))
		{
			// YNAB definitely rejected the saved request, so a retry sends the current one.
			await PublishChangeAsync(record.Id, CommittedChangeType.Updated);
			record = await repository.GetByIdAsync(record.Id, cancellationToken) ?? record;
		}

		return ToPushOperation(record);
	}

	public async Task<IEnumerable<YnabTransactionBinding>> GetBindingsAsync(
		string ynabBudgetId,
		IReadOnlyCollection<string> ynabTransactionIds,
		CancellationToken cancellationToken)
	{
		List<(string YnabTransactionId, Guid LocalTransactionId)> bindings =
			await repository.GetBindingsAsync(ynabBudgetId, ynabTransactionIds, cancellationToken);
		return bindings.Select(binding => new YnabTransactionBinding(binding.YnabTransactionId, binding.LocalTransactionId)).ToList();
	}

	public async Task<IReadOnlySet<string>> GetYnabTransactionIdsBoundToOthersAsync(
		string ynabBudgetId,
		IReadOnlyCollection<string> ynabTransactionIds,
		Guid localTransactionId,
		CancellationToken cancellationToken)
	{
		List<string> bound = await repository.GetYnabTransactionIdsBoundToOthersAsync(
			ynabBudgetId, ynabTransactionIds, localTransactionId, cancellationToken);
		return bound.ToHashSet(StringComparer.Ordinal);
	}

	public async Task<bool> SettleUnknownPushAsync(
		Guid syncRecordId,
		YnabSyncStatus status,
		string? ynabTransactionId,
		string? lastError,
		CancellationToken cancellationToken)
	{
		if (status is not (YnabSyncStatus.Synced or YnabSyncStatus.Failed))
		{
			throw new ArgumentOutOfRangeException(nameof(status), status, "A person settles a push as synced or failed.");
		}

		DateTimeOffset now = timeProvider.GetUtcNow();
		bool settled = await repository.SettleUnknownPushAsync(
			syncRecordId, status, ynabTransactionId, lastError, now, now - ClaimLease, cancellationToken);
		if (settled)
		{
			await PublishChangeAsync(syncRecordId, CommittedChangeType.Updated);
		}

		return settled;
	}

	public async Task<bool> RemoveUnknownLegacyPushAsync(Guid syncRecordId, CancellationToken cancellationToken)
	{
		DateTimeOffset now = timeProvider.GetUtcNow();
		bool removed = await repository.RemoveUnknownLegacyPushAsync(syncRecordId, now, now - ClaimLease, cancellationToken);
		if (removed)
		{
			await PublishChangeAsync(syncRecordId, CommittedChangeType.Deleted);
		}

		return removed;
	}

	public async Task<YnabPushOperationClaim?> TryClaimPushOperationAsync(Guid syncRecordId, CancellationToken cancellationToken)
	{
		DateTimeOffset now = timeProvider.GetUtcNow();
		Guid claimToken = Guid.NewGuid();
		YnabSyncRecordEntity? claimed = await repository.TryClaimPushOperationAsync(
			syncRecordId,
			claimToken,
			now,
			now - ClaimLease,
			cancellationToken);
		if (claimed is null)
		{
			return null;
		}

		await PublishChangeAsync(claimed.Id, CommittedChangeType.Updated);
		return new YnabPushOperationClaim(ToPushOperation(claimed), claimToken);
	}

	public async Task<bool> CompletePushOperationAsync(
		Guid syncRecordId,
		Guid claimToken,
		YnabSyncStatus status,
		string? ynabTransactionId,
		string? lastError,
		CancellationToken cancellationToken)
	{
		if (status is not (YnabSyncStatus.Synced or YnabSyncStatus.Failed or YnabSyncStatus.Unknown))
		{
			throw new ArgumentOutOfRangeException(nameof(status), status, "A claimed push can only complete as Synced, Failed, or Unknown.");
		}

		bool completed = await repository.CompletePushOperationAsync(
			syncRecordId,
			claimToken,
			status,
			ynabTransactionId,
			lastError,
			timeProvider.GetUtcNow(),
			cancellationToken);
		if (completed)
		{
			await PublishChangeAsync(syncRecordId, CommittedChangeType.Updated);
		}

		return completed;
	}

	public async Task<Guid?> TryClaimMemoUpdateAsync(Guid syncRecordId, CancellationToken cancellationToken)
	{
		DateTimeOffset now = timeProvider.GetUtcNow();
		Guid claimToken = Guid.NewGuid();
		if (!await repository.TryClaimMemoUpdateAsync(syncRecordId, claimToken, now, now - ClaimLease, cancellationToken))
		{
			return null;
		}

		try
		{
			await PublishChangeAsync(syncRecordId, CommittedChangeType.Updated);
		}
		catch (Exception)
		{
			// The caller never receives the token, so release the claim here rather
			// than leaving it held for the lease. The publish failure is the error to report.
			await ReleaseMemoUpdateClaimIgnoringErrorsAsync(syncRecordId, claimToken);
			throw;
		}

		return claimToken;
	}

	public async Task<bool> ReleaseMemoUpdateClaimAsync(Guid syncRecordId, Guid claimToken)
	{
		bool released = await repository.ReleaseMemoUpdateClaimAsync(
			syncRecordId, claimToken, timeProvider.GetUtcNow(), CancellationToken.None);
		if (released)
		{
			await PublishChangeAsync(syncRecordId, CommittedChangeType.Updated);
		}

		return released;
	}

	private async Task ReleaseMemoUpdateClaimIgnoringErrorsAsync(Guid syncRecordId, Guid claimToken)
	{
		try
		{
			await repository.ReleaseMemoUpdateClaimAsync(
				syncRecordId, claimToken, timeProvider.GetUtcNow(), CancellationToken.None);
		}
		catch (Exception)
		{
			// The claim lapses with its lease; the caller's original error takes precedence.
		}
	}

	public async Task<bool> CompleteMemoUpdateAsync(
		Guid syncRecordId,
		Guid claimToken,
		YnabSyncStatus status,
		string? ynabTransactionId,
		string? lastError,
		CancellationToken cancellationToken)
	{
		// Unknown records a memo write YNAB may have applied: the next attempt reads YNAB
		// under its claim and settles it.
		if (status is not (YnabSyncStatus.Synced or YnabSyncStatus.Failed or YnabSyncStatus.Unknown))
		{
			throw new ArgumentOutOfRangeException(nameof(status), status, "A claimed memo update can only complete as Synced, Failed or Unknown.");
		}

		bool completed = await repository.CompleteMemoUpdateAsync(
			syncRecordId,
			claimToken,
			status,
			ynabTransactionId,
			lastError,
			timeProvider.GetUtcNow(),
			cancellationToken);
		if (completed)
		{
			await PublishChangeAsync(syncRecordId, CommittedChangeType.Updated);
		}

		return completed;
	}

	public async Task<bool> CompleteMemoUpdateNotFoundAsync(
		Guid syncRecordId,
		Guid claimToken,
		string missingYnabTransactionId,
		string lastError,
		CancellationToken cancellationToken)
	{
		bool completed = await repository.CompleteMemoUpdateNotFoundAsync(
			syncRecordId,
			claimToken,
			missingYnabTransactionId,
			lastError,
			timeProvider.GetUtcNow(),
			cancellationToken);
		if (completed)
		{
			await PublishChangeAsync(syncRecordId, CommittedChangeType.Updated);
		}

		return completed;
	}

	public async Task<List<ReceiptYnabSyncStatusDto>> GetSyncStatusesByReceiptIdsAndBudgetAsync(
		List<Guid> receiptIds,
		string ynabBudgetId,
		CancellationToken cancellationToken)
	{
		List<ReceiptTransactionSyncRecords> transactions = await repository.GetTransactionSyncRecordsByReceiptIdsAsync(
			receiptIds,
			ynabBudgetId,
			cancellationToken);
		ILookup<Guid, ReceiptTransactionSyncRecords> transactionsByReceipt = transactions.ToLookup(t => t.ReceiptId);

		return receiptIds
			.Select(receiptId => new ReceiptYnabSyncStatusDto(receiptId, AggregateStatus(transactionsByReceipt[receiptId])))
			.ToList();
	}

	// A receipt is synced only when every one of its transactions is. A transaction with
	// no record yet (for example, one a partial push never reached) keeps it from reading synced.
	private static ReceiptSyncStatusValue AggregateStatus(IEnumerable<ReceiptTransactionSyncRecords> transactions) =>
		transactions
			.Select(TransactionStatus)
			.DefaultIfEmpty(ReceiptSyncStatusValue.NotSynced)
			.MaxBy(Severity);

	private static ReceiptSyncStatusValue TransactionStatus(ReceiptTransactionSyncRecords transaction)
	{
		YnabSyncRecordEntity? push = transaction.Records.FirstOrDefault(r => r.SyncType == YnabSyncType.TransactionPush);
		YnabSyncRecordEntity? memo = transaction.Records.FirstOrDefault(r => r.SyncType == YnabSyncType.MemoUpdate);

		// For a transaction already in YNAB the push outcome is settled or moot, but a memo
		// write that is still open or has failed stays visible. A push it invites is safe:
		// the push never sends a transaction already in YNAB.
		if (YnabTransactionPresence.IsAlreadyInYnab(
			push?.SyncStatus, push?.AttemptCount ?? 0, memo?.SyncStatus, memo?.YnabTransactionId))
		{
			return memo is null ? ReceiptSyncStatusValue.Synced : ToReceiptStatus(memo.SyncStatus);
		}

		// Otherwise neither record may mask the other: the least-settled one wins.
		return new[] { push, memo }
			.OfType<YnabSyncRecordEntity>()
			.Select(record => ToReceiptStatus(record.SyncStatus))
			.DefaultIfEmpty(ReceiptSyncStatusValue.NotSynced)
			.MaxBy(Severity);
	}

	private static ReceiptSyncStatusValue ToReceiptStatus(YnabSyncStatus status) => status switch
	{
		YnabSyncStatus.Unknown => ReceiptSyncStatusValue.Unknown,
		YnabSyncStatus.Failed => ReceiptSyncStatusValue.Failed,
		YnabSyncStatus.Pending => ReceiptSyncStatusValue.Pending,
		YnabSyncStatus.Synced => ReceiptSyncStatusValue.Synced,
		_ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unrecognized YNAB sync status."),
	};

	// The receipt reads as its least-settled part: an unresolved outcome outranks a
	// failure, which outranks in-flight work, which outranks work not yet started,
	// which outranks a completed sync.
	private static int Severity(ReceiptSyncStatusValue status) => status switch
	{
		ReceiptSyncStatusValue.Unknown => 4,
		ReceiptSyncStatusValue.Failed => 3,
		ReceiptSyncStatusValue.Pending => 2,
		ReceiptSyncStatusValue.NotSynced => 1,
		ReceiptSyncStatusValue.Synced => 0,
		_ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unrecognized receipt sync status."),
	};
	public Task<DateTimeOffset?> GetLatestSuccessfulSyncTimestampAsync(string ynabBudgetId, CancellationToken cancellationToken)
		=> repository.GetLatestSuccessfulSyncTimestampAsync(ynabBudgetId, cancellationToken);

	private static YnabSyncRecordDto ToDto(YnabSyncRecordEntity entity) => new(
		entity.Id,
		entity.LocalTransactionId,
		entity.YnabTransactionId,
		entity.YnabBudgetId,
		entity.YnabAccountId,
		entity.SyncType,
		entity.SyncStatus,
		entity.SyncedAtUtc,
		entity.LastError,
		entity.CreatedAt,
		entity.UpdatedAt,
		entity.AttemptCount);

	private static YnabPushOperation ToPushOperation(YnabSyncRecordEntity entity)
	{
		if (entity.RequestPayloadJson is null || entity.PayloadHash is null || entity.SourceVersion is null)
		{
			throw new InvalidOperationException($"YNAB sync record {entity.Id} has no immutable push snapshot.");
		}

		string actualHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entity.RequestPayloadJson)));
		if (!CryptographicOperations.FixedTimeEquals(
			Encoding.ASCII.GetBytes(actualHash),
			Encoding.ASCII.GetBytes(entity.PayloadHash)))
		{
			throw new InvalidOperationException($"YNAB sync record {entity.Id} has a corrupt immutable push snapshot.");
		}

		YnabCreateTransactionRequest request = JsonSerializer.Deserialize<YnabCreateTransactionRequest>(
			entity.RequestPayloadJson,
			PayloadJsonOptions) ?? throw new InvalidOperationException($"YNAB sync record {entity.Id} has an invalid immutable push snapshot.");
		return new YnabPushOperation(
			entity.Id,
			entity.SyncStatus,
			request,
			entity.SourceVersion,
			entity.PayloadHash,
			entity.AttemptCount,
			entity.YnabTransactionId,
			entity.LastError);
	}

	private Task PublishChangeAsync(Guid id, CommittedChangeType changeType) =>
		committedChangePublisher.PublishAsync(new CommittedEntityChange(
			CommittedEntityType.YnabSyncRecord,
			changeType,
			id));
}
