using Application.Interfaces.Services;
using Application.Models.Ynab;
using Common;
using Mediator;

namespace Application.Commands.Ynab.PushReviews;

public class MarkYnabPushNotInYnabCommandHandler(
	IYnabBudgetSelectionService budgetSelectionService,
	ITransactionService transactionService,
	IYnabSyncRecordService syncRecordService,
	IYnabAccountMappingService accountMappingService,
	IYnabApiClient ynabApiClient) : IRequestHandler<MarkYnabPushNotInYnabCommand, YnabPushReviewResult>
{
	public const string MarkedNotInYnab = "Marked as not in YNAB.";
	public const string CouldNotCheck = "YNAB could not be checked for the earlier send. Try again.";

	public static string FoundInYnab(string ynabTransactionId) =>
		$"YNAB holds this payment's earlier send (transaction {ynabTransactionId}). Use It's in YNAB instead.";

	public async ValueTask<YnabPushReviewResult> Handle(MarkYnabPushNotInYnabCommand request, CancellationToken cancellationToken)
	{
		string? budgetId = await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return new(request.LocalTransactionId, false, "No YNAB budget selected.");
		}

		Domain.Core.Transaction? transaction = await transactionService.GetByIdAsync(request.LocalTransactionId, cancellationToken);
		YnabPushReviewTarget? target = transaction is null
			? null
			: await YnabPushReviewTarget.LoadAsync(transaction, budgetId, syncRecordService, accountMappingService, cancellationToken);
		if (target is null)
		{
			return new(request.LocalTransactionId, false, YnabPushReviewTarget.NothingToReview);
		}

		// The next push may rebuild the request from changed mappings and so look in another
		// account or date range. Look the earlier send up here, by its saved reference, while
		// the saved request still says where it went.
		if (target.SavedImportId is string importId)
		{
			string? found;
			try
			{
				found = await ynabApiClient.FindTransactionByImportIdAsync(
					budgetId, target.YnabAccountId, importId, target.Date.AddDays(-1), cancellationToken);
			}
			catch (Exception ex) when (ex is not Application.Exceptions.YnabAuthException && !cancellationToken.IsCancellationRequested)
			{
				return new(request.LocalTransactionId, false, CouldNotCheck);
			}

			if (found is not null)
			{
				return new(request.LocalTransactionId, false, FoundInYnab(found));
			}
		}

		// A failed record is rebuilt by the next push, which still looks the earlier send up
		// first. A record from before operation tracking cannot be retried, so it is removed
		// and the next push starts a new one.
		bool settled = target.HasSavedRequest
			? await syncRecordService.SettleUnknownPushAsync(target.Record.Id, YnabSyncStatus.Failed, null, MarkedNotInYnab, cancellationToken)
			: await syncRecordService.RemoveUnknownLegacyPushAsync(target.Record.Id, cancellationToken);
		return settled
			? new(request.LocalTransactionId, true)
			: new(request.LocalTransactionId, false, YnabPushReviewTarget.NothingToReview);
	}
}
