using API.Http;
using FluentAssertions;

namespace Presentation.API.Tests.Http;

/// <summary>
/// Pins the exact 400 details the list endpoints send for bad paging and sorting input.
/// Clients render <c>detail</c>, so the wording is part of the contract.
/// </summary>
public class PageRequestTests
{
	private static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "name", "isActive" };

	[Fact]
	public void Validate_ValidInput_ReturnsNull()
	{
		// Act
		BadRequestProblem? actual = PageRequest.Validate(0, 500, "NAME", "DESC", Allowed);

		// Assert
		actual.Should().BeNull();
	}

	[Fact]
	public void Validate_NullSortParameters_ReturnsNull()
	{
		// Act
		BadRequestProblem? actual = PageRequest.Validate(10, 1, null, null, Allowed);

		// Assert
		actual.Should().BeNull();
	}

	[Theory]
	[InlineData(PageRequest.OffsetWording.AtLeastZero, "offset must be >= 0")]
	[InlineData(PageRequest.OffsetWording.NonNegative, "offset must be non-negative")]
	public void Validate_NegativeOffset_UsesTheEndpointsWording(PageRequest.OffsetWording wording, string expected)
	{
		// Act
		BadRequestProblem? actual = PageRequest.Validate(-1, 50, null, null, Allowed, offsetWording: wording);

		// Assert
		actual!.StatusCode.Should().Be(400);
		actual.Value.Detail.Should().Be(expected);
	}

	[Theory]
	[InlineData(0, 500, "limit must be between 1 and 500")]
	[InlineData(501, 500, "limit must be between 1 and 500")]
	[InlineData(-3, 500, "limit must be between 1 and 500")]
	[InlineData(201, 200, "limit must be between 1 and 200")]
	public void Validate_LimitOutOfRange_NamesTheBounds(int limit, int maxLimit, string expected)
	{
		// Act
		BadRequestProblem? actual = PageRequest.Validate(0, limit, null, null, Allowed, maxLimit);

		// Assert
		actual!.Value.Detail.Should().Be(expected);
	}

	[Fact]
	public void Validate_UnknownSortBy_ListsTheAllowlistInItsOwnOrder()
	{
		// Act
		BadRequestProblem? actual = PageRequest.Validate(0, 50, "bogus", null, Allowed);

		// Assert
		actual!.Value.Detail.Should().Be("Invalid sortBy 'bogus'. Allowed: name, isActive");
	}

	[Fact]
	public void Validate_NullAllowlist_LeavesSortByUnchecked()
	{
		// Act
		BadRequestProblem? actual = PageRequest.Validate(0, 50, "anything", "asc", allowedSortBy: null);

		// Assert
		actual.Should().BeNull();
	}

	[Fact]
	public void Validate_UnknownSortDirection_ListsAscAndDesc()
	{
		// Act
		BadRequestProblem? actual = PageRequest.Validate(0, 50, null, "sideways", Allowed);

		// Assert
		actual!.Value.Detail.Should().Be("Invalid sortDirection 'sideways'. Allowed: asc, desc");
	}

	[Fact]
	public void Validate_SeveralProblems_ReportsOffsetThenLimitThenSortByThenDirection()
	{
		// Act
		string?[] actual =
		[
			PageRequest.Validate(-1, 0, "bogus", "sideways", Allowed)?.Value.Detail,
			PageRequest.Validate(0, 0, "bogus", "sideways", Allowed)?.Value.Detail,
			PageRequest.Validate(0, 1, "bogus", "sideways", Allowed)?.Value.Detail,
		];

		// Assert
		actual.Should().Equal(
			"offset must be >= 0",
			"limit must be between 1 and 500",
			"Invalid sortBy 'bogus'. Allowed: name, isActive");
	}

	[Fact]
	public void ValidateWindow_IgnoresSorting()
	{
		// Act
		BadRequestProblem? valid = PageRequest.ValidateWindow(0, 1);
		BadRequestProblem? invalid = PageRequest.ValidateWindow(0, 0, 100);

		// Assert
		valid.Should().BeNull();
		invalid!.Value.Detail.Should().Be("limit must be between 1 and 100");
	}

	[Theory]
	[InlineData(0)]
	[InlineData(51)]
	public void ValidateLimit_OutOfRange_NamesTheBounds(int limit)
	{
		// Act
		BadRequestProblem? actual = PageRequest.ValidateLimit(limit, 50);

		// Assert
		actual!.Value.Detail.Should().Be("limit must be between 1 and 50");
	}

	[Fact]
	public void ValidateSort_ChecksOnlySorting()
	{
		// Act
		BadRequestProblem? valid = PageRequest.ValidateSort("isActive", "asc", Allowed);
		BadRequestProblem? invalid = PageRequest.ValidateSort(null, "up", Allowed);

		// Assert
		valid.Should().BeNull();
		invalid!.Value.Detail.Should().Be("Invalid sortDirection 'up'. Allowed: asc, desc");
	}
}
