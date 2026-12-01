using Domain.NormalizedDescriptions;

namespace Application.Models.NormalizedDescriptions;

public enum NormalizedDescriptionStatusChangeOutcome
{
	/// <summary>The row moved to the requested status.</summary>
	Changed,

	/// <summary>The row already had the requested status, so nothing was written. Repeating a request is safe.</summary>
	Unchanged,

	NotFound,

	/// <summary>The row's status is not the one the caller expected; someone else changed it first.</summary>
	StatusConflict,

	/// <summary>The lifecycle does not allow a move from the row's status to the requested one.</summary>
	NotAllowed,
}

/// <param name="CurrentStatus">The row's status after the call. Null only when the row was not found.</param>
public sealed record NormalizedDescriptionStatusChange(
	NormalizedDescriptionStatusChangeOutcome Outcome,
	NormalizedDescriptionStatus? CurrentStatus);
