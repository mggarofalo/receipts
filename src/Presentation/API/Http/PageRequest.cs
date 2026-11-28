using Application.Models;

namespace API.Http;

/// <summary>
/// The one set of checks for the <c>offset</c>, <c>limit</c>, <c>sortBy</c> and
/// <c>sortDirection</c> query parameters of the list endpoints. Each method returns the 400
/// to send, or <c>null</c> when the input is acceptable:
/// <code>if (PageRequest.Validate(offset, limit, sortBy, sortDirection, SortableColumns.Account) is { } problem) { return problem; }</code>
/// Checks run in a fixed order (offset, limit, sortBy, sortDirection) and the first failure
/// wins. The details are part of the API contract: clients render them.
/// </summary>
public static class PageRequest
{
	/// <summary>The largest page most list endpoints serve.</summary>
	public const int DefaultMaxLimit = 500;

	/// <summary>
	/// Two wordings for a negative offset are in use. The audit and YNAB endpoints say
	/// "non-negative"; the rest say "&gt;= 0". Both are published, so both are kept.
	/// </summary>
	public enum OffsetWording
	{
		/// <summary><c>offset must be &gt;= 0</c></summary>
		AtLeastZero,

		/// <summary><c>offset must be non-negative</c></summary>
		NonNegative,
	}

	/// <summary>Checks offset, limit, sortBy and sortDirection, in that order.</summary>
	/// <param name="allowedSortBy">The sortable columns. <c>null</c> leaves <paramref name="sortBy"/> unchecked.</param>
	public static BadRequestProblem? Validate(
		int offset,
		int limit,
		string? sortBy,
		string? sortDirection,
		IReadOnlySet<string>? allowedSortBy,
		int maxLimit = DefaultMaxLimit,
		OffsetWording offsetWording = OffsetWording.AtLeastZero) =>
		ValidateWindow(offset, limit, maxLimit, offsetWording) ?? ValidateSort(sortBy, sortDirection, allowedSortBy);

	/// <summary>Checks offset, then limit.</summary>
	public static BadRequestProblem? ValidateWindow(
		int offset,
		int limit,
		int maxLimit = DefaultMaxLimit,
		OffsetWording offsetWording = OffsetWording.AtLeastZero)
	{
		if (offset < 0)
		{
			return ApiProblem.BadRequest(offsetWording == OffsetWording.NonNegative
				? "offset must be non-negative"
				: "offset must be >= 0");
		}

		return ValidateLimit(limit, maxLimit);
	}

	/// <summary>Checks that 1 &lt;= <paramref name="limit"/> &lt;= <paramref name="maxLimit"/>.</summary>
	public static BadRequestProblem? ValidateLimit(int limit, int maxLimit) =>
		limit < 1 || limit > maxLimit
			? ApiProblem.BadRequest($"limit must be between 1 and {maxLimit}")
			: null;

	/// <summary>Checks sortBy against <paramref name="allowedSortBy"/>, then sortDirection.</summary>
	/// <param name="allowedSortBy">The sortable columns. <c>null</c> leaves <paramref name="sortBy"/> unchecked.</param>
	public static BadRequestProblem? ValidateSort(string? sortBy, string? sortDirection, IReadOnlySet<string>? allowedSortBy)
	{
		if (sortBy is not null && allowedSortBy is not null && !allowedSortBy.Contains(sortBy))
		{
			return ApiProblem.BadRequest($"Invalid sortBy '{sortBy}'. Allowed: {string.Join(", ", allowedSortBy)}");
		}

		if (!SortableColumns.IsValidDirection(sortDirection))
		{
			return ApiProblem.BadRequest($"Invalid sortDirection '{sortDirection}'. Allowed: asc, desc");
		}

		return null;
	}
}
