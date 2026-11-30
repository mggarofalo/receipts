using Application.Taxonomy;
using Application.Taxonomy.Restructure;
using FluentAssertions;

namespace Application.Tests.Taxonomy;

public class RestructureAdmissionTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void AnUndoneRestructureNeverBlocks(bool samePlan)
	{
		// Act
		bool blocks = RestructureAdmission.Blocks(HistoricalOperationState.Undone, samePlan);

		// Assert
		blocks.Should().BeFalse();
	}

	[Theory]
	[InlineData(HistoricalOperationState.Preview)]
	[InlineData(HistoricalOperationState.Applying)]
	[InlineData(HistoricalOperationState.Completed)]
	[InlineData(HistoricalOperationState.Cancelled)]
	[InlineData(HistoricalOperationState.Undoing)]
	public void APlanAppliesAgainOnlyOnceItsPreviousApplicationIsUndone(HistoricalOperationState state)
	{
		// Act
		bool blocks = RestructureAdmission.Blocks(state, samePlan: true);

		// Assert
		blocks.Should().BeTrue();
	}

	[Theory]
	[InlineData(HistoricalOperationState.Preview)]
	[InlineData(HistoricalOperationState.Applying)]
	[InlineData(HistoricalOperationState.Undoing)]
	public void AnUnfinishedRestructureBlocksADifferentPlan(HistoricalOperationState state)
	{
		// Act
		bool blocks = RestructureAdmission.Blocks(state, samePlan: false);

		// Assert
		blocks.Should().BeTrue();
	}

	[Theory]
	[InlineData(HistoricalOperationState.Completed)]
	[InlineData(HistoricalOperationState.Cancelled)]
	public void AFinishedRestructureDoesNotBlockADifferentPlan(HistoricalOperationState state)
	{
		// Act
		bool blocks = RestructureAdmission.Blocks(state, samePlan: false);

		// Assert
		blocks.Should().BeFalse();
	}
}
