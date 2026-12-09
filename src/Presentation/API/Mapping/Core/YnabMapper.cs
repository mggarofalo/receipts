using API.Generated.Dtos;
using Application.Commands.Ynab.PushTransactions;
using Application.Models;
using Application.Models.Ynab;
using Common;
using Riok.Mapperly.Abstractions;
using AppYnabMemoSyncOutcome = Application.Models.Ynab.YnabMemoSyncOutcome;
using AppYnabPushReview = Application.Models.Ynab.YnabPushReview;
using AppYnabPushReviewResult = Application.Models.Ynab.YnabPushReviewResult;
using AppYnabTransactionCandidate = Application.Models.Ynab.YnabTransactionCandidate;
using DtoYnabMemoSyncOutcome = API.Generated.Dtos.YnabMemoSyncOutcome;
using DtoYnabPushReview = API.Generated.Dtos.YnabPushReview;
using DtoYnabPushReviewResult = API.Generated.Dtos.YnabPushReviewResult;
using DtoYnabTransactionCandidate = API.Generated.Dtos.YnabTransactionCandidate;

namespace API.Mapping.Core;

[Mapper]
public partial class YnabMapper
{
	[MapperIgnoreTarget(nameof(YnabConnectionStatusResponse.AdditionalProperties))]
	public YnabConnectionStatusResponse ToConnectionStatusResponse(YnabConnectionStatus source)
	{
		return new YnabConnectionStatusResponse
		{
			IsConfigured = source.IsConfigured,
			IsConnected = source.IsConnected,
			LastSuccessfulSyncUtc = source.LastSuccessfulSyncUtc,
		};
	}

	[MapperIgnoreTarget(nameof(YnabBudgetSummary.AdditionalProperties))]
	public partial YnabBudgetSummary ToBudgetSummary(YnabBudget source);

	[MapperIgnoreTarget(nameof(YnabBudgetListResponse.AdditionalProperties))]
	public YnabBudgetListResponse ToBudgetListResponse(List<YnabBudget> budgets)
	{
		return new YnabBudgetListResponse
		{
			Data = budgets.Select(ToBudgetSummary).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(YnabBudgetSettingsResponse.AdditionalProperties))]
	public YnabBudgetSettingsResponse ToBudgetSettingsResponse(YnabBudgetSelection source)
	{
		return new YnabBudgetSettingsResponse
		{
			SelectedBudgetId = source.SelectedBudgetId,
		};
	}

	[MapperIgnoreTarget(nameof(YnabSyncRecordResponse.AdditionalProperties))]
	public YnabSyncRecordResponse ToSyncRecordResponse(YnabSyncRecordDto source)
	{
		return new YnabSyncRecordResponse
		{
			Id = source.Id,
			LocalTransactionId = source.LocalTransactionId,
			YnabTransactionId = source.YnabTransactionId,
			YnabBudgetId = source.YnabBudgetId,
			YnabAccountId = source.YnabAccountId,
			SyncType = Enum.Parse<YnabSyncRecordResponseSyncType>(source.SyncType.ToString()),
			SyncStatus = Enum.Parse<YnabSyncRecordResponseSyncStatus>(source.SyncStatus.ToString()),
			SyncedAtUtc = source.SyncedAtUtc,
			LastError = source.LastError,
			CreatedAt = source.CreatedAt,
			UpdatedAt = source.UpdatedAt,
		};
	}

	[MapperIgnoreTarget(nameof(YnabAccountSummary.AdditionalProperties))]
	public YnabAccountSummary ToAccountSummary(YnabAccount source)
	{
		return new YnabAccountSummary
		{
			Id = source.Id,
			Name = source.Name,
			Type = source.Type,
			OnBudget = source.OnBudget,
			Closed = source.Closed,
			Balance = source.Balance,
		};
	}

	[MapperIgnoreTarget(nameof(YnabAccountListResponse.AdditionalProperties))]
	public YnabAccountListResponse ToAccountListResponse(List<YnabAccount> accounts)
	{
		return new YnabAccountListResponse
		{
			Data = accounts.Select(ToAccountSummary).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(YnabAccountMappingResponse.AdditionalProperties))]
	public YnabAccountMappingResponse ToAccountMappingResponse(YnabAccountMappingDto source)
	{
		return new YnabAccountMappingResponse
		{
			Id = source.Id,
			ReceiptsAccountId = source.ReceiptsAccountId,
			YnabAccountId = source.YnabAccountId,
			YnabAccountName = source.YnabAccountName,
			YnabBudgetId = source.YnabBudgetId,
			CreatedAt = source.CreatedAt,
			UpdatedAt = source.UpdatedAt,
		};
	}

	[MapperIgnoreTarget(nameof(YnabAccountMappingListResponse.AdditionalProperties))]
	public YnabAccountMappingListResponse ToAccountMappingListResponse(List<YnabAccountMappingDto> mappings)
	{
		return new YnabAccountMappingListResponse
		{
			Data = mappings.Select(ToAccountMappingResponse).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(YnabCategorySummary.AdditionalProperties))]
	public YnabCategorySummary ToCategorySummary(YnabCategory source)
	{
		return new YnabCategorySummary
		{
			Id = source.Id,
			Name = source.Name,
			CategoryGroupId = source.CategoryGroupId,
			CategoryGroupName = source.CategoryGroupName,
			Hidden = source.Hidden,
		};
	}

	[MapperIgnoreTarget(nameof(YnabCategoryListResponse.AdditionalProperties))]
	public YnabCategoryListResponse ToCategoryListResponse(List<YnabCategory> categories)
	{
		return new YnabCategoryListResponse
		{
			Data = categories.Select(ToCategorySummary).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(YnabEnvelopeMappingResponse.AdditionalProperties))]
	public partial YnabEnvelopeMappingResponse ToEnvelopeMappingResponse(YnabEnvelopeMappingDto source);

	public YnabEnvelopeMappingListResponse ToEnvelopeMappingListResponse(List<YnabEnvelopeMappingDto> mappings)
	{
		return new YnabEnvelopeMappingListResponse
		{
			Data = mappings.Select(ToEnvelopeMappingResponse).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(YnabMemoSyncResultItem.AdditionalProperties))]
	public YnabMemoSyncResultItem ToMemoSyncResultItem(YnabMemoSyncResult source)
	{
		return new YnabMemoSyncResultItem
		{
			LocalTransactionId = source.LocalTransactionId,
			ReceiptId = source.ReceiptId,
			Outcome = Enum.Parse<DtoYnabMemoSyncOutcome>(source.Outcome.ToString()),
			YnabTransactionId = source.YnabTransactionId,
			Error = source.Error,
			AmbiguousCandidates = source.AmbiguousCandidates?.Select(ToTransactionCandidate).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(YnabPushReviewListResponse.AdditionalProperties))]
	public YnabPushReviewListResponse ToPushReviewListResponse(List<AppYnabPushReview> reviews)
	{
		return new YnabPushReviewListResponse
		{
			Data = reviews.Select(review => new DtoYnabPushReview
			{
				LocalTransactionId = review.LocalTransactionId,
				Date = review.Date,
				Amount = review.Amount,
				YnabAccountId = review.YnabAccountId,
				Error = review.Error,
				Candidates = review.Candidates?.Select(ToTransactionCandidate).ToList(),
			}).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(DtoYnabPushReviewResult.AdditionalProperties))]
	public DtoYnabPushReviewResult ToPushReviewResult(AppYnabPushReviewResult source)
	{
		return new DtoYnabPushReviewResult
		{
			LocalTransactionId = source.LocalTransactionId,
			Resolved = source.Resolved,
			Error = source.Error,
		};
	}

	[MapperIgnoreTarget(nameof(DtoYnabTransactionCandidate.AdditionalProperties))]
	public DtoYnabTransactionCandidate ToTransactionCandidate(AppYnabTransactionCandidate source)
	{
		return new DtoYnabTransactionCandidate
		{
			Id = source.Id,
			Date = source.Date,
			Amount = source.Amount,
			Memo = source.Memo,
			PayeeName = source.PayeeName,
			AccountId = source.AccountId,
		};
	}

	[MapperIgnoreTarget(nameof(YnabMemoSyncResponse.AdditionalProperties))]
	public YnabMemoSyncResponse ToMemoSyncResponse(List<YnabMemoSyncResult> results)
	{
		return new YnabMemoSyncResponse
		{
			Results = results.Select(ToMemoSyncResultItem).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(PushYnabTransactionsResponse.AdditionalProperties))]
	public PushYnabTransactionsResponse ToPushTransactionsResponse(PushYnabTransactionsResult source)
	{
		return new PushYnabTransactionsResponse
		{
			Success = source.Success,
			OperationStatus = Enum.Parse<YnabSyncRecordResponseSyncStatus>(
				(source.OperationStatus ?? (source.Success ? YnabSyncStatus.Synced : YnabSyncStatus.Failed)).ToString()),
			PushedTransactions = source.PushedTransactions
				.Select(ToPushedTransactionInfo)
				.ToList(),
			UnmappedCategories = source.UnmappedCategories,
			ItemsWithoutEnvelope = source.ItemsWithoutEnvelope,
			Error = source.Error,
		};
	}

	[MapperIgnoreTarget(nameof(API.Generated.Dtos.PushedTransactionInfo.AdditionalProperties))]
	public API.Generated.Dtos.PushedTransactionInfo ToPushedTransactionInfo(Application.Commands.Ynab.PushTransactions.PushedTransactionInfo source)
	{
		return new API.Generated.Dtos.PushedTransactionInfo
		{
			LocalTransactionId = source.LocalTransactionId,
			YnabTransactionId = source.YnabTransactionId,
			Milliunits = source.Milliunits,
			SubTransactionCount = source.SubTransactionCount,
		};
	}

	[MapperIgnoreTarget(nameof(StaleMappingsResponse.AdditionalProperties))]
	public StaleMappingsResponse ToStaleMappingsResponse(StaleMappingsResult source)
	{
		return new StaleMappingsResponse
		{
			StaleAccountMappingCount = source.StaleAccountMappingCount,
			StaleCategoryMappingCount = source.StaleCategoryMappingCount,
			CurrentBudgetId = source.CurrentBudgetId,
		};
	}

	[MapperIgnoreTarget(nameof(ClearStaleMappingsResponse.AdditionalProperties))]
	public ClearStaleMappingsResponse ToClearStaleMappingsResponse(ClearStaleMappingsResult source)
	{
		return new ClearStaleMappingsResponse
		{
			DeletedAccountMappings = source.DeletedAccountMappings,
			DeletedCategoryMappings = source.DeletedCategoryMappings,
		};
	}

	[MapperIgnoreTarget(nameof(ReceiptYnabSyncStatus.AdditionalProperties))]
	public ReceiptYnabSyncStatus ToReceiptSyncStatus(ReceiptYnabSyncStatusDto source)
	{
		return new ReceiptYnabSyncStatus
		{
			ReceiptId = source.ReceiptId,
			SyncStatus = Enum.Parse<ReceiptYnabSyncStatusValue>(source.SyncStatus.ToString()),
		};
	}

	[MapperIgnoreTarget(nameof(ReceiptYnabSyncStatusListResponse.AdditionalProperties))]
	public ReceiptYnabSyncStatusListResponse ToReceiptSyncStatusListResponse(List<ReceiptYnabSyncStatusDto> statuses)
	{
		return new ReceiptYnabSyncStatusListResponse
		{
			Data = statuses.Select(ToReceiptSyncStatus).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(BulkPushYnabTransactionsResponse.AdditionalProperties))]
	public BulkPushYnabTransactionsResponse ToBulkPushTransactionsResponse(BulkPushYnabTransactionsResult source)
	{
		return new BulkPushYnabTransactionsResponse
		{
			Results = source.Results.Select(r => new API.Generated.Dtos.ReceiptPushResult
			{
				ReceiptId = r.ReceiptId,
				Result = ToPushTransactionsResponse(r.Result),
			}).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(API.Generated.Dtos.SplitLine.AdditionalProperties))]
	public API.Generated.Dtos.SplitLine ToSplitLine(Application.Models.Ynab.SplitLine source)
	{
		return new API.Generated.Dtos.SplitLine
		{
			YnabCategoryId = source.YnabCategoryId,
			CategoryName = source.CategoryName,
			Milliunits = source.Milliunits,
		};
	}

	[MapperIgnoreTarget(nameof(API.Generated.Dtos.TransactionSplitComparison.AdditionalProperties))]
	public API.Generated.Dtos.TransactionSplitComparison ToTransactionSplitComparison(
		Application.Models.Ynab.TransactionSplitComparison source)
	{
		return new API.Generated.Dtos.TransactionSplitComparison
		{
			LocalTransactionId = source.LocalTransactionId,
			AccountName = source.AccountName,
			TotalMilliunits = source.TotalMilliunits,
			Expected = source.Expected.Select(ToSplitLine).ToList(),
			Actual = source.Actual?.Select(ToSplitLine).ToList(),
			ActualFetchError = source.ActualFetchError,
			Matches = source.Matches,
		};
	}

	[MapperIgnoreTarget(nameof(ReceiptYnabSplitComparisonResponse.AdditionalProperties))]
	public ReceiptYnabSplitComparisonResponse ToSplitComparisonResponse(
		Application.Models.Ynab.ReceiptYnabSplitComparisonResult source)
	{
		return new ReceiptYnabSplitComparisonResponse
		{
			CanComputeExpected = source.CanComputeExpected,
			CategoryView = source.CategoryView == "currentHierarchy"
								? ReceiptYnabSplitComparisonResponseCategoryView.CurrentHierarchy
								: ReceiptYnabSplitComparisonResponseCategoryView.AsClassified,
			CapturedCurrentRevisionId = source.CapturedCurrentRevisionId,
			ExpectedUnavailableReason = source.ExpectedUnavailableReason,
			UnmappedCategories = source.UnmappedCategories,
			ItemsWithoutEnvelope = source.ItemsWithoutEnvelope,
			TransactionComparisons = source.TransactionComparisons.Select(ToTransactionSplitComparison).ToList(),
		};
	}

	[MapperIgnoreTarget(nameof(YnabRateLimitStatusResponse.AdditionalProperties))]
	public YnabRateLimitStatusResponse ToRateLimitStatusResponse(YnabRateLimitStatus source)
	{
		return new YnabRateLimitStatusResponse
		{
			RemainingRequests = source.RemainingRequests,
			MaxRequests = source.MaxRequests,
			RequestsUsed = source.RequestsUsed,
			WindowResetAt = source.WindowResetAt,
			OldestRequestAt = source.OldestRequestAt,
		};
	}

	[MapperIgnoreTarget(nameof(YnabStatusResponse.AdditionalProperties))]
	public YnabStatusResponse ToStatusResponse(YnabStatus source)
	{
		return new YnabStatusResponse
		{
			IsConfigured = source.IsConfigured,
			LastValidatedAt = source.LastValidatedAt,
			LastPushSuccessAt = source.LastPushSuccessAt,
			LastPushFailureAt = source.LastPushFailureAt,
			PushCountLast24h = source.PushCountLast24h,
			PushCountLast7d = source.PushCountLast7d,
			PushCountLast30d = source.PushCountLast30d,
			PushSuccessLast30d = source.PushSuccessLast30d,
			PushFailureLast30d = source.PushFailureLast30d,
		};
	}

	[MapperIgnoreTarget(nameof(YnabSyncEventResponse.AdditionalProperties))]
	public YnabSyncEventResponse ToSyncEventResponse(YnabSyncEventDto source)
	{
		return new YnabSyncEventResponse
		{
			Id = source.Id,
			OccurredAt = source.OccurredAt,
			EventType = source.EventType,
			ReceiptId = source.ReceiptId,
			TransactionId = source.TransactionId,
			HttpStatus = source.HttpStatus,
			Success = source.Success,
			ErrorMessage = source.ErrorMessage,
			RequestId = source.RequestId,
		};
	}

	[MapperIgnoreTarget(nameof(YnabSyncEventListResponse.AdditionalProperties))]
	public YnabSyncEventListResponse ToSyncEventListResponse(PagedResult<YnabSyncEventDto> source)
	{
		return new YnabSyncEventListResponse
		{
			Data = source.Data.Select(ToSyncEventResponse).ToList(),
			Total = source.Total,
			Offset = source.Offset,
			Limit = source.Limit,
		};
	}
}
