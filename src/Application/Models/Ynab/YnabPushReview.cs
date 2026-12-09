namespace Application.Models.Ynab;

/// <summary>A payment whose push outcome is unknown and only a person can settle.</summary>
public record YnabPushReview(
	Guid LocalTransactionId,
	DateOnly Date,
	long Amount,
	string YnabAccountId,
	string? Error,
	List<YnabTransactionCandidate>? Candidates);

public record YnabPushReviewResult(Guid LocalTransactionId, bool Resolved, string? Error = null);
