using Application.Taxonomy;
using Application.Taxonomy.Restructure;
using FluentAssertions;

namespace Application.Tests.Taxonomy;

public class RestructureLeaseTests
{
	private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

	[Theory]
	[InlineData(HistoricalOperationState.Preview)]
	[InlineData(HistoricalOperationState.Applying)]
	public void AnApplyIdleForTheLimitIsAbandoned(HistoricalOperationState state)
	{
		// Act
		bool atLimit = RestructureLease.IsAbandoned(state, Now - RestructureLease.IdleLimit, Now);
		bool justUnder = RestructureLease.IsAbandoned(state, Now - RestructureLease.IdleLimit + TimeSpan.FromSeconds(1), Now);

		// Assert
		atLimit.Should().BeTrue();
		justUnder.Should().BeFalse();
	}

	[Theory]
	[InlineData(HistoricalOperationState.Undoing)]
	[InlineData(HistoricalOperationState.Completed)]
	[InlineData(HistoricalOperationState.Cancelled)]
	[InlineData(HistoricalOperationState.Undone)]
	public void OnlyAnApplyCanBeAbandoned(HistoricalOperationState state)
	{
		// Act
		bool abandoned = RestructureLease.IsAbandoned(state, Now - TimeSpan.FromDays(30), Now);

		// Assert
		abandoned.Should().BeFalse();
	}
}
