using Application.Commands.NormalizedDescription.UpdateStatus;
using Application.Interfaces.Services;
using Application.Models.NormalizedDescriptions;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Moq;

namespace Application.Tests.Commands.NormalizedDescription.UpdateStatus;

public class UpdateNormalizedDescriptionStatusCommandHandlerTests
{
	[Fact]
	public async Task Handle_PassesExpectedAndRequestedStatusToService_ReturnsItsResult()
	{
		// Arrange
		Mock<INormalizedDescriptionService> mockService = new();
		Guid id = Guid.NewGuid();
		NormalizedDescriptionStatusChange change = new(NormalizedDescriptionStatusChangeOutcome.Changed, NormalizedDescriptionStatus.Active);

		mockService
			.Setup(s => s.UpdateStatusAsync(id, NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active, It.IsAny<CancellationToken>()))
			.ReturnsAsync(change);

		UpdateNormalizedDescriptionStatusCommandHandler handler = new(mockService.Object);
		UpdateNormalizedDescriptionStatusCommand command = new(id, NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active);

		// Act
		NormalizedDescriptionStatusChange result = await handler.Handle(command, CancellationToken.None);

		// Assert
		result.Should().Be(change);
		mockService.Verify(
			s => s.UpdateStatusAsync(id, NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active, It.IsAny<CancellationToken>()),
			Times.Once);
	}

	[Fact]
	public async Task Handle_ServiceReportsConflict_ForwardsOutcomeAndCurrentStatus()
	{
		// Arrange
		Mock<INormalizedDescriptionService> mockService = new();
		Guid id = Guid.NewGuid();
		NormalizedDescriptionStatusChange conflict = new(NormalizedDescriptionStatusChangeOutcome.StatusConflict, NormalizedDescriptionStatus.Rejected);

		mockService
			.Setup(s => s.UpdateStatusAsync(id, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.PendingReview, It.IsAny<CancellationToken>()))
			.ReturnsAsync(conflict);

		UpdateNormalizedDescriptionStatusCommandHandler handler = new(mockService.Object);
		UpdateNormalizedDescriptionStatusCommand command = new(id, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.PendingReview);

		// Act
		NormalizedDescriptionStatusChange result = await handler.Handle(command, CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.StatusConflict);
		result.CurrentStatus.Should().Be(NormalizedDescriptionStatus.Rejected);
	}
}
