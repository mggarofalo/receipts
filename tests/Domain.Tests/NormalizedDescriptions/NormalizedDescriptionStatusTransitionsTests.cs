using Domain.NormalizedDescriptions;
using FluentAssertions;

namespace Domain.Tests.NormalizedDescriptions;

public sealed class NormalizedDescriptionStatusTransitionsTests
{
	[Theory]
	[InlineData(NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active)]
	[InlineData(NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Rejected)]
	[InlineData(NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.PendingReview)]
	[InlineData(NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected)]
	[InlineData(NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active)]
	public void IsAllowed_LifecycleMove_IsAllowed(NormalizedDescriptionStatus from, NormalizedDescriptionStatus to)
		=> NormalizedDescriptionStatusTransitions.IsAllowed(from, to).Should().BeTrue();

	[Theory]
	[InlineData(NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.PendingReview)]
	[InlineData(NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Active)]
	[InlineData(NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Rejected)]
	// Rejection removed every link, so a rejected row has nothing for review to judge.
	[InlineData(NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.PendingReview)]
	public void IsAllowed_SelfMoveOrReturnToReviewFromRejected_IsNotAllowed(NormalizedDescriptionStatus from, NormalizedDescriptionStatus to)
		=> NormalizedDescriptionStatusTransitions.IsAllowed(from, to).Should().BeFalse();

	[Fact]
	public void From_EveryStatus_NeverIncludesItself()
	{
		foreach (NormalizedDescriptionStatus status in Enum.GetValues<NormalizedDescriptionStatus>())
		{
			NormalizedDescriptionStatusTransitions.From(status).Should().NotContain(status);
		}
	}

	[Theory]
	[InlineData(NormalizedDescriptionStatus.PendingReview, true)]
	[InlineData(NormalizedDescriptionStatus.Rejected, true)]
	[InlineData(NormalizedDescriptionStatus.Active, false)]
	public void RevokesSourceMappings_EveryTargetButActive(NormalizedDescriptionStatus to, bool expected)
		=> NormalizedDescriptionStatusTransitions.RevokesSourceMappings(to).Should().Be(expected);

	[Theory]
	[InlineData(NormalizedDescriptionStatus.Rejected, true)]
	[InlineData(NormalizedDescriptionStatus.PendingReview, false)]
	[InlineData(NormalizedDescriptionStatus.Active, false)]
	public void DetachesLinks_OnlyRejection(NormalizedDescriptionStatus to, bool expected)
		=> NormalizedDescriptionStatusTransitions.DetachesLinks(to).Should().Be(expected);

	[Theory]
	[InlineData(NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, true)]
	[InlineData(NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active, false)]
	[InlineData(NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Rejected, false)]
	[InlineData(NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.PendingReview, false)]
	[InlineData(NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, false)]
	[InlineData(NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.PendingReview, false)]
	public void RestoresLinks_OnlyReinstatement(NormalizedDescriptionStatus from, NormalizedDescriptionStatus to, bool expected)
		=> NormalizedDescriptionStatusTransitions.RestoresLinks(from, to).Should().Be(expected);
}
