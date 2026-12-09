using Common;
using Infrastructure.Entities.Core;

namespace Infrastructure.Interfaces.Repositories;

public interface IYnabSyncRecordRepository
{
	Task<YnabSyncRecordEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
	Task<YnabSyncRecordEntity?> GetByTransactionTypeAndBudgetAsync(Guid localTransactionId, YnabSyncType syncType, string ynabBudgetId, CancellationToken cancellationToken);
	Task<PreparedYnabPushOperation> GetOrCreateAsync(YnabSyncRecordEntity proposed, CancellationToken cancellationToken);
	Task<YnabSyncRecordEntity?> TryClaimPushOperationAsync(Guid id, Guid claimToken, DateTimeOffset now, DateTimeOffset staleBefore, CancellationToken cancellationToken);
	Task<bool> CompletePushOperationAsync(Guid id, Guid claimToken, YnabSyncStatus status, string? ynabTransactionId, string? lastError, DateTimeOffset now, CancellationToken cancellationToken);
	Task<bool> ReplaceFailedPushRequestAsync(Guid id, string importId, string ynabAccountId, string requestPayloadJson, string payloadHash, string sourceVersion, DateTimeOffset now, CancellationToken cancellationToken);
	Task<List<(string YnabTransactionId, Guid LocalTransactionId)>> GetBindingsAsync(string ynabBudgetId, IReadOnlyCollection<string> ynabTransactionIds, CancellationToken cancellationToken);
	Task<List<string>> GetYnabTransactionIdsBoundToOthersAsync(string ynabBudgetId, IReadOnlyCollection<string> ynabTransactionIds, Guid localTransactionId, CancellationToken cancellationToken);
	Task<bool> SettleUnknownPushAsync(Guid id, YnabSyncStatus status, string? ynabTransactionId, string? lastError, DateTimeOffset now, DateTimeOffset staleBefore, CancellationToken cancellationToken);
	Task<bool> RemoveUnknownLegacyPushAsync(Guid id, DateTimeOffset now, DateTimeOffset staleBefore, CancellationToken cancellationToken);
	Task<bool> MarkLegacyPushOperationUnknownAsync(Guid id, string lastError, DateTimeOffset now, CancellationToken cancellationToken);
	Task<bool> TryClaimMemoUpdateAsync(Guid id, Guid claimToken, DateTimeOffset now, DateTimeOffset staleBefore, CancellationToken cancellationToken);
	Task<bool> CompleteMemoUpdateAsync(Guid id, Guid claimToken, YnabSyncStatus status, string? ynabTransactionId, string? lastError, DateTimeOffset now, CancellationToken cancellationToken);
	Task<bool> CompleteMemoUpdateNotFoundAsync(Guid id, Guid claimToken, string missingYnabTransactionId, string lastError, DateTimeOffset now, CancellationToken cancellationToken);
	Task<bool> ReleaseMemoUpdateClaimAsync(Guid id, Guid claimToken, DateTimeOffset now, CancellationToken cancellationToken);
	Task DeleteAsync(Guid id, CancellationToken cancellationToken);
	Task<List<ReceiptTransactionSyncRecords>> GetTransactionSyncRecordsByReceiptIdsAsync(List<Guid> receiptIds, string ynabBudgetId, CancellationToken cancellationToken);
	Task<List<YnabSyncRecordEntity>> GetPushOperationIdentitiesByReceiptAsync(Guid receiptId, string ynabBudgetId, CancellationToken cancellationToken);
	Task<DateTimeOffset?> GetLatestSuccessfulSyncTimestampAsync(string ynabBudgetId, CancellationToken cancellationToken);
}
