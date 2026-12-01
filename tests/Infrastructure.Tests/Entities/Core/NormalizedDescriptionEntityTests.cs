using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Core;

namespace Infrastructure.Tests.Entities.Core;

public class NormalizedDescriptionEntityTests
{
	[Fact]
	public void ChangeStatus_AllowedMove_SetsStatus()
	{
		NormalizedDescriptionEntity entity = new() { Id = Guid.NewGuid(), Status = NormalizedDescriptionStatus.PendingReview };

		entity.ChangeStatus(NormalizedDescriptionStatus.Active);

		entity.Status.Should().Be(NormalizedDescriptionStatus.Active);
	}

	[Theory]
	[InlineData(NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.PendingReview)]
	[InlineData(NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Active)]
	public void ChangeStatus_DisallowedMove_ThrowsAndKeepsStatus(NormalizedDescriptionStatus from, NormalizedDescriptionStatus to)
	{
		NormalizedDescriptionEntity entity = new() { Id = Guid.NewGuid(), Status = from };

		Action act = () => entity.ChangeStatus(to);

		act.Should().Throw<InvalidOperationException>().WithMessage($"*cannot move from {from} to {to}*");
		entity.Status.Should().Be(from);
	}

	[Fact]
	public void RestoreStatus_WritesASnapshotStatusWithoutCheckingTheLifecycle()
	{
		NormalizedDescriptionEntity entity = new() { Id = Guid.NewGuid(), Status = NormalizedDescriptionStatus.Rejected };

		entity.RestoreStatus(NormalizedDescriptionStatus.PendingReview);

		entity.Status.Should().Be(NormalizedDescriptionStatus.PendingReview);
	}
}
