using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Utilities;
using Common;

namespace Application.Commands.Ynab.PushReviews;

/// <summary>
/// A payment's push record that waits for a person, with what the push sent or would send.
/// The saved request is authoritative; a record from before operation tracking has none, so
/// the payment's own amount and its current account mapping stand in.
/// </summary>
public sealed record YnabPushReviewTarget(
	YnabSyncRecordDto Record,
	DateOnly Date,
	long Amount,
	string YnabAccountId,
	string? SavedImportId)
{
	public const string NothingToReview = "This payment has no YNAB push waiting for review.";

	public bool HasSavedRequest => SavedImportId is not null;

	public static async Task<YnabPushReviewTarget?> LoadAsync(
		Domain.Core.Transaction transaction,
		string budgetId,
		IYnabSyncRecordService syncRecordService,
		IYnabAccountMappingService accountMappingService,
		CancellationToken cancellationToken)
	{
		YnabSyncRecordDto? record = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
			transaction.Id, YnabSyncType.TransactionPush, budgetId, cancellationToken);
		if (record?.SyncStatus != YnabSyncStatus.Unknown)
		{
			return null;
		}

		YnabPushOperation? operation = await syncRecordService.GetCapturedPushOperationAsync(
			transaction.Id, budgetId, cancellationToken);
		if (operation?.Request is YnabCreateTransactionRequest saved)
		{
			return new(record, saved.Date, saved.Amount, saved.AccountId, saved.ImportId);
		}

		List<YnabAccountMappingDto> mappings = await accountMappingService.GetByBudgetIdAsync(budgetId, cancellationToken);
		string accountId = record.YnabAccountId
			?? mappings.FirstOrDefault(mapping => mapping.ReceiptsAccountId == transaction.AccountId)?.YnabAccountId
			?? string.Empty;
		return new(record, transaction.Date, -YnabConvert.ToMilliunits(transaction.Amount.Amount), accountId, SavedImportId: null);
	}
}
