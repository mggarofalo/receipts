using Application.Classification;
using Application.NormalizationAi;
using FluentAssertions;
using S = Application.Classification.CategoryAssistanceAttemptState;

namespace Application.Tests.Classification;

public class CategoryAssistanceAttemptLifecycleTests
{
	private static readonly NormalizationAiLifecycle<S> Table = CategoryAssistanceAttemptLifecycle.Table;

	// The wire names are the strings already stored in category_assistance."Attempts"."State".
	[Theory]
	[InlineData(S.Queued, "queued")]
	[InlineData(S.Dispatching, "dispatching")]
	[InlineData(S.Suggested, "suggested")]
	[InlineData(S.Abstained, "abstained")]
	[InlineData(S.Failed, "failed")]
	[InlineData(S.Stale, "stale")]
	[InlineData(S.Indeterminate, "indeterminate")]
	[InlineData(S.Applied, "applied")]
	[InlineData(S.Accepted, "accepted")]
	[InlineData(S.Dismissed, "dismissed")]
	public void State_RoundTripsThroughItsStoredWireName(S state, string wire)
	{
		state.ToWire().Should().Be(wire);
		Table.FromWire(wire).Should().Be(state);
	}

	[Fact]
	public void EveryState_HasADistinctWireName()
	{
		Table.WireNames.Should().HaveCount(Enum.GetValues<S>().Length).And.OnlyHaveUniqueItems();
	}

	[Theory]
	[InlineData("Queued")]
	[InlineData("pending")]
	[InlineData("")]
	[InlineData("stale ")]
	public void FromWire_RejectsAValueThatIsNotAWireName(string value)
	{
		Action parse = () => Table.FromWire(value);

		parse.Should().Throw<InvalidOperationException>();
	}

	public static TheoryData<S, S> LegalMoves => new()
	{
		{ S.Queued, S.Dispatching }, { S.Queued, S.Failed }, { S.Queued, S.Stale },
		{ S.Dispatching, S.Queued }, { S.Dispatching, S.Suggested }, { S.Dispatching, S.Abstained },
		{ S.Dispatching, S.Failed }, { S.Dispatching, S.Stale }, { S.Dispatching, S.Indeterminate },
		{ S.Suggested, S.Accepted }, { S.Suggested, S.Dismissed }, { S.Suggested, S.Applied }, { S.Suggested, S.Stale },
		{ S.Abstained, S.Accepted }, { S.Abstained, S.Dismissed }, { S.Abstained, S.Stale },
		{ S.Applied, S.Suggested },
	};

	[Theory]
	[MemberData(nameof(LegalMoves))]
	public void RequireMove_AllowsEveryMoveInTheTable(S from, S to)
	{
		Action move = () => Table.RequireMove(from, to);

		move.Should().NotThrow();
	}

	[Fact]
	public void TheTable_HoldsExactlyTheLegalMoves()
	{
		var expected = LegalMoves.Select(row => ((S)row[0], (S)row[1])).ToHashSet();

		var actual = Enum.GetValues<S>().SelectMany(from => Table.MovesFrom(from).Select(to => (from, to)));

		actual.Should().BeEquivalentTo(expected);
	}

	[Theory]
	[InlineData(S.Failed)]
	[InlineData(S.Stale)]
	[InlineData(S.Indeterminate)]
	[InlineData(S.Accepted)]
	[InlineData(S.Dismissed)]
	public void TerminalStates_HaveNoMoves(S state)
	{
		Table.MovesFrom(state).Should().BeEmpty();
	}

	[Fact]
	public void IndeterminateNeverMoves_SoABilledCallIsNeverResent()
	{
		Enum.GetValues<S>().Should().NotContain(to => Table.CanMove(S.Indeterminate, to));
	}

	[Fact]
	public void AppliedOnlyReturnsToReview()
	{
		Table.MovesFrom(S.Applied).Should().Equal(S.Suggested);
	}

	[Theory]
	[InlineData(S.Queued, S.Suggested)]
	[InlineData(S.Queued, S.Indeterminate)]
	[InlineData(S.Queued, S.Accepted)]
	[InlineData(S.Dispatching, S.Accepted)]
	[InlineData(S.Dispatching, S.Applied)]
	[InlineData(S.Dispatching, S.Dispatching)]
	[InlineData(S.Suggested, S.Queued)]
	[InlineData(S.Suggested, S.Indeterminate)]
	[InlineData(S.Abstained, S.Applied)]
	[InlineData(S.Applied, S.Stale)]
	[InlineData(S.Applied, S.Accepted)]
	[InlineData(S.Stale, S.Queued)]
	[InlineData(S.Failed, S.Queued)]
	[InlineData(S.Indeterminate, S.Queued)]
	[InlineData(S.Accepted, S.Dismissed)]
	[InlineData(S.Dismissed, S.Suggested)]
	public void RequireMove_RejectsAMoveMissingFromTheTable(S from, S to)
	{
		Action move = () => Table.RequireMove(from, to);

		move.Should().Throw<InvalidOperationException>().WithMessage($"*{from}*{to}*");
	}

	[Fact]
	public void HoldsPendingSlot_IsUnsentInFlightOrAwaitingReview()
	{
		CategoryAssistanceAttemptLifecycle.HoldsPendingSlot.Should()
			.BeEquivalentTo([S.Queued, S.Dispatching, S.Suggested, S.Abstained]);
	}

	[Fact]
	public void Reviewable_IsSuggestedAndAbstained()
	{
		CategoryAssistanceAttemptLifecycle.Reviewable.Should().BeEquivalentTo([S.Suggested, S.Abstained]);
	}

	[Fact]
	public void Retirable_IsUnsentOrUndecidedAndExcludesAStartedDispatch()
	{
		CategoryAssistanceAttemptLifecycle.Retirable.Should().BeEquivalentTo([S.Queued, S.Suggested, S.Abstained]);
	}

	[Fact]
	public void EveryRetirableState_CanMoveToStale()
	{
		CategoryAssistanceAttemptLifecycle.Retirable.Should().OnlyContain(state => Table.CanMove(state, S.Stale));
	}

	[Fact]
	public void EveryReviewableState_CanBeAcceptedOrDismissed()
	{
		CategoryAssistanceAttemptLifecycle.Reviewable.Should()
			.OnlyContain(state => Table.CanMove(state, S.Accepted) && Table.CanMove(state, S.Dismissed));
	}

	// Written out by name, so renaming an outcome cannot change the stored state.
	[Theory]
	[InlineData(CategoryAssistanceAttemptOutcome.Suggested, S.Suggested, "suggested")]
	[InlineData(CategoryAssistanceAttemptOutcome.Abstained, S.Abstained, "abstained")]
	[InlineData(CategoryAssistanceAttemptOutcome.Failed, S.Failed, "failed")]
	[InlineData(CategoryAssistanceAttemptOutcome.Stale, S.Stale, "stale")]
	[InlineData(CategoryAssistanceAttemptOutcome.Indeterminate, S.Indeterminate, "indeterminate")]
	public void FromOutcome_MapsEveryOutcomeToItsStoredState(CategoryAssistanceAttemptOutcome outcome, S state, string wire)
	{
		CategoryAssistanceAttemptLifecycle.FromOutcome(outcome).Should().Be(state);
		CategoryAssistanceAttemptLifecycle.FromOutcome(outcome).ToWire().Should().Be(wire);
	}

	[Fact]
	public void FromOutcome_CoversEveryOutcome()
	{
		Enum.GetValues<CategoryAssistanceAttemptOutcome>()
			.Select(CategoryAssistanceAttemptLifecycle.FromOutcome).Should().OnlyHaveUniqueItems();
	}

	[Fact]
	public void FromOutcome_RejectsAnUndefinedOutcome()
	{
		Action map = () => CategoryAssistanceAttemptLifecycle.FromOutcome((CategoryAssistanceAttemptOutcome)99);

		map.Should().Throw<ArgumentOutOfRangeException>();
	}

	[Fact]
	public void CheckSql_ListsExactlyTheStoredWireNames()
	{
		Table.CheckSql("State").Should().Be("\"State\" IN ('queued', 'dispatching', 'suggested', 'abstained', "
			+ "'failed', 'stale', 'indeterminate', 'applied', 'accepted', 'dismissed')");
	}
}
