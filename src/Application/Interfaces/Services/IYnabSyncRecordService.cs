using Application.Models.Ynab;
using Common;

namespace Application.Interfaces.Services;

public interface IYnabSyncRecordService
{
	Task<YnabSyncRecordDto> CreateAsync(Guid localTransactionId, string ynabBudgetId, YnabSyncType syncType, CancellationToken cancellationToken);
	Task<YnabSyncRecordDto?> GetByTransactionTypeAndBudgetAsync(Guid localTransactionId, YnabSyncType syncType, string ynabBudgetId, CancellationToken cancellationToken);
	Task<YnabPushOperation?> GetCapturedPushOperationAsync(Guid localTransactionId, string ynabBudgetId, CancellationToken cancellationToken);
	Task<IReadOnlyList<YnabPushOperationIdentity>> GetPushOperationIdentitiesByReceiptAsync(Guid receiptId, string ynabBudgetId, CancellationToken cancellationToken);
	Task<YnabPushOperation> PreparePushOperationAsync(Guid localTransactionId, string ynabBudgetId, YnabCreateTransactionRequest request, string sourceVersion, CancellationToken cancellationToken);
	Task<YnabPushOperationClaim?> TryClaimPushOperationAsync(Guid syncRecordId, CancellationToken cancellationToken);
	Task<bool> CompletePushOperationAsync(Guid syncRecordId, Guid claimToken, YnabSyncStatus status, string? ynabTransactionId, string? lastError, CancellationToken cancellationToken);
	Task<Guid?> TryClaimMemoUpdateAsync(Guid syncRecordId, CancellationToken cancellationToken);
	Task<bool> CompleteMemoUpdateAsync(Guid syncRecordId, Guid claimToken, YnabSyncStatus status, string? ynabTransactionId, string? lastError, CancellationToken cancellationToken);
	/// <summary>
	/// Records that the YNAB transaction a memo attempt targeted no longer exists (or is
	/// deleted). The record becomes Failed and, if it was bound to that transaction, unbound,
	/// so the payment is no longer treated as already in YNAB and a push may send it again.
	/// </summary>
	Task<bool> CompleteMemoUpdateNotFoundAsync(Guid syncRecordId, Guid claimToken, string missingYnabTransactionId, string lastError, CancellationToken cancellationToken);
	Task<bool> ReleaseMemoUpdateClaimAsync(Guid syncRecordId, Guid claimToken);
	/// <summary>The payments whose push or memo record in the budget is bound to one of these YNAB transactions.</summary>
	Task<IEnumerable<YnabTransactionBinding>> GetBindingsAsync(string ynabBudgetId, IReadOnlyCollection<string> ynabTransactionIds, CancellationToken cancellationToken);
	Task<List<ReceiptYnabSyncStatusDto>> GetSyncStatusesByReceiptIdsAndBudgetAsync(List<Guid> receiptIds, string ynabBudgetId, CancellationToken cancellationToken);
	Task<DateTimeOffset?> GetLatestSuccessfulSyncTimestampAsync(string ynabBudgetId, CancellationToken cancellationToken);
}
