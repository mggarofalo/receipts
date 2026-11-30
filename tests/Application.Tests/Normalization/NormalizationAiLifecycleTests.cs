using Application.NormalizationAi;
using FluentAssertions;

namespace Application.Tests.Normalization;

public class NormalizationAiLifecycleTests
{
	// The wire names are the strings already stored in the database and published to the client.
	[Theory]
	[InlineData(NormalizationAiRunState.Queued, "queued")]
	[InlineData(NormalizationAiRunState.Running, "running")]
	[InlineData(NormalizationAiRunState.Ready, "ready")]
	[InlineData(NormalizationAiRunState.Unknown, "unknown")]
	[InlineData(NormalizationAiRunState.Failed, "failed")]
	[InlineData(NormalizationAiRunState.Cancelled, "cancelled")]
	[InlineData(NormalizationAiRunState.Applied, "applied")]
	[InlineData(NormalizationAiRunState.Expired, "expired")]
	public void RunState_RoundTripsThroughItsLegacyWireName(NormalizationAiRunState state, string wire)
	{
		state.ToWire().Should().Be(wire);
		NormalizationAiLifecycles.Run.FromWire(wire).Should().Be(state);
	}

	[Theory]
	[InlineData(NormalizationAiProposalState.Pending, "pending")]
	[InlineData(NormalizationAiProposalState.Applied, "applied")]
	[InlineData(NormalizationAiProposalState.Overridden, "overridden")]
	[InlineData(NormalizationAiProposalState.Abstained, "abstained")]
	[InlineData(NormalizationAiProposalState.NoChange, "no_change")]
	[InlineData(NormalizationAiProposalState.Discarded, "discarded")]
	public void ProposalState_RoundTripsThroughItsLegacyWireName(NormalizationAiProposalState state, string wire)
	{
		state.ToWire().Should().Be(wire);
		NormalizationAiLifecycles.Proposal.FromWire(wire).Should().Be(state);
	}

	[Theory]
	[InlineData(NormalizationAssistanceAttemptState.Pending, "pending")]
	[InlineData(NormalizationAssistanceAttemptState.Admitting, "admitting")]
	[InlineData(NormalizationAssistanceAttemptState.Admitted, "admitted")]
	[InlineData(NormalizationAssistanceAttemptState.Paused, "paused")]
	[InlineData(NormalizationAssistanceAttemptState.AuthRequired, "auth_required")]
	public void AttemptState_RoundTripsThroughItsLegacyWireName(NormalizationAssistanceAttemptState state, string wire)
	{
		state.ToWire().Should().Be(wire);
		NormalizationAiLifecycles.Attempt.FromWire(wire).Should().Be(state);
	}

	[Fact]
	public void EveryEnumValue_HasADistinctWireName()
	{
		NormalizationAiLifecycles.Run.WireNames.Should().HaveCount(Enum.GetValues<NormalizationAiRunState>().Length).And.OnlyHaveUniqueItems();
		NormalizationAiLifecycles.Proposal.WireNames.Should().HaveCount(Enum.GetValues<NormalizationAiProposalState>().Length).And.OnlyHaveUniqueItems();
		NormalizationAiLifecycles.Attempt.WireNames.Should().HaveCount(Enum.GetValues<NormalizationAssistanceAttemptState>().Length).And.OnlyHaveUniqueItems();
	}

	[Theory]
	[InlineData("Queued")]
	[InlineData("no-change")]
	[InlineData("")]
	[InlineData("discarded ")]
	public void FromWire_RejectsAValueThatIsNotAWireName(string value)
	{
		Action run = () => NormalizationAiLifecycles.Run.FromWire(value);
		Action proposal = () => NormalizationAiLifecycles.Proposal.FromWire(value);
		Action attempt = () => NormalizationAiLifecycles.Attempt.FromWire(value);

		run.Should().Throw<InvalidOperationException>();
		proposal.Should().Throw<InvalidOperationException>();
		attempt.Should().Throw<InvalidOperationException>();
	}

	[Theory]
	[InlineData(NormalizationAiRunState.Applied)]
	[InlineData(NormalizationAiRunState.Expired)]
	public void FinalRunStates_HaveNoMoves(NormalizationAiRunState state)
	{
		NormalizationAiLifecycles.Run.MovesFrom(state).Should().BeEmpty();
	}

	[Theory]
	[InlineData(NormalizationAiProposalState.Applied)]
	[InlineData(NormalizationAiProposalState.Overridden)]
	[InlineData(NormalizationAiProposalState.Abstained)]
	[InlineData(NormalizationAiProposalState.NoChange)]
	[InlineData(NormalizationAiProposalState.Discarded)]
	public void DecidedProposals_HaveNoMoves(NormalizationAiProposalState state)
	{
		NormalizationAiLifecycles.Proposal.MovesFrom(state).Should().BeEmpty();
	}

	[Fact]
	public void AdmittedAttempt_HasNoMoves()
	{
		NormalizationAiLifecycles.Attempt.MovesFrom(NormalizationAssistanceAttemptState.Admitted).Should().BeEmpty();
	}

	[Fact]
	public void NoStateMovesIntoDiscarded()
	{
		Enum.GetValues<NormalizationAiProposalState>()
			.Should().NotContain(state => NormalizationAiLifecycles.Proposal.CanMove(state, NormalizationAiProposalState.Discarded));
	}

	[Theory]
	[InlineData(NormalizationAiRunState.Queued, NormalizationAiRunState.Applied)]
	[InlineData(NormalizationAiRunState.Queued, NormalizationAiRunState.Ready)]
	[InlineData(NormalizationAiRunState.Running, NormalizationAiRunState.Expired)]
	[InlineData(NormalizationAiRunState.Running, NormalizationAiRunState.Applied)]
	[InlineData(NormalizationAiRunState.Expired, NormalizationAiRunState.Cancelled)]
	[InlineData(NormalizationAiRunState.Applied, NormalizationAiRunState.Cancelled)]
	[InlineData(NormalizationAiRunState.Cancelled, NormalizationAiRunState.Cancelled)]
	public void RunRequireMove_RejectsAMoveMissingFromTheTable(NormalizationAiRunState from, NormalizationAiRunState to)
	{
		Action move = () => NormalizationAiLifecycles.Run.RequireMove(from, to);

		move.Should().Throw<InvalidOperationException>().WithMessage($"*{from}*{to}*");
	}

	[Theory]
	[InlineData(NormalizationAiRunState.Queued, NormalizationAiRunState.Running)]
	[InlineData(NormalizationAiRunState.Running, NormalizationAiRunState.Queued)]
	[InlineData(NormalizationAiRunState.Ready, NormalizationAiRunState.Applied)]
	[InlineData(NormalizationAiRunState.Cancelled, NormalizationAiRunState.Applied)]
	public void RunRequireMove_AllowsAWhitelistedMove(NormalizationAiRunState from, NormalizationAiRunState to)
	{
		Action move = () => NormalizationAiLifecycles.Run.RequireMove(from, to);

		move.Should().NotThrow();
	}

	[Theory]
	[InlineData(NormalizationAiProposalState.Applied, NormalizationAiProposalState.Overridden)]
	[InlineData(NormalizationAiProposalState.Pending, NormalizationAiProposalState.Discarded)]
	[InlineData(NormalizationAiProposalState.NoChange, NormalizationAiProposalState.Pending)]
	public void ProposalRequireMove_RejectsAMoveMissingFromTheTable(NormalizationAiProposalState from, NormalizationAiProposalState to)
	{
		Action move = () => NormalizationAiLifecycles.Proposal.RequireMove(from, to);

		move.Should().Throw<InvalidOperationException>();
	}

	[Theory]
	[InlineData(NormalizationAssistanceAttemptState.Pending, NormalizationAssistanceAttemptState.Admitted)]
	[InlineData(NormalizationAssistanceAttemptState.Pending, NormalizationAssistanceAttemptState.AuthRequired)]
	[InlineData(NormalizationAssistanceAttemptState.Admitted, NormalizationAssistanceAttemptState.Pending)]
	[InlineData(NormalizationAssistanceAttemptState.Paused, NormalizationAssistanceAttemptState.Admitting)]
	public void AttemptRequireMove_RejectsAMoveMissingFromTheTable(NormalizationAssistanceAttemptState from, NormalizationAssistanceAttemptState to)
	{
		Action move = () => NormalizationAiLifecycles.Attempt.RequireMove(from, to);

		move.Should().Throw<InvalidOperationException>();
	}

	[Fact]
	public void AdmittingAttempt_MayBeAdmittedAgainAfterItsLeaseLapses()
	{
		NormalizationAiLifecycles.Attempt.CanMove(NormalizationAssistanceAttemptState.Admitting, NormalizationAssistanceAttemptState.Admitting)
			.Should().BeTrue();
	}

	[Fact]
	public void CheckSql_ListsExactlyTheRunWireNames()
	{
		NormalizationAiLifecycles.Run.CheckSql("State").Should()
			.Be("\"State\" IN ('queued', 'running', 'ready', 'unknown', 'failed', 'cancelled', 'applied', 'expired')");
	}

	[Fact]
	public void CheckSql_ListsExactlyTheProposalWireNames()
	{
		NormalizationAiLifecycles.Proposal.CheckSql("State").Should()
			.Be("\"State\" IN ('pending', 'applied', 'overridden', 'abstained', 'no_change', 'discarded')");
	}

	[Fact]
	public void CheckSql_ListsExactlyTheAttemptWireNamesAndQuotesTheColumn()
	{
		NormalizationAiLifecycles.Attempt.CheckSql("Status").Should()
			.Be("\"Status\" IN ('pending', 'admitting', 'admitted', 'paused', 'auth_required')");
	}
}
