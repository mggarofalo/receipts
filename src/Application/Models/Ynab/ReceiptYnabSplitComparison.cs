namespace Application.Models.Ynab;

/// <summary>
/// Result of comparing the expected YNAB category split (computed locally from
/// <see cref="Application.Utilities.YnabSplitCalculator"/>) against the actual state
/// currently stored in YNAB for a receipt's pushed transactions.
/// </summary>
public record ReceiptYnabSplitComparisonResult(
	bool CanComputeExpected,
	string? ExpectedUnavailableReason,
	List<string> UnmappedCategories,
	List<TransactionSplitComparison> TransactionComparisons)
{
	public string CategoryView { get; init; } = "asClassified";
	public Guid? CapturedCurrentRevisionId { get; init; }

	/// <summary>Descriptions of items that have no envelope, so no YNAB category can be derived.</summary>
	public List<string> ItemsWithoutEnvelope { get; init; } = [];
}

public record TransactionSplitComparison(
	Guid LocalTransactionId,
	string AccountName,
	long TotalMilliunits,
	List<SplitLine> Expected,
	List<SplitLine>? Actual,
	string? ActualFetchError,
	bool? Matches);

public record SplitLine(string YnabCategoryId, string CategoryName, long Milliunits);
