using Application.Commands.Ynab.MemoSync;
using Application.Interfaces.Services;
using Application.Models.Ynab;
using FluentAssertions;
using Moq;

namespace Application.Tests.Commands.Ynab;

public class SyncYnabMemosBulkCommandHandlerTests
{
	private readonly Mock<IYnabMemoSyncService> _memoSyncServiceMock = new();
	private readonly Mock<IYnabRateLimitTracker> _rateLimitTrackerMock = new();
	private readonly SyncYnabMemosBulkCommandHandler _handler;

	public SyncYnabMemosBulkCommandHandlerTests()
	{
		_handler = new SyncYnabMemosBulkCommandHandler(_memoSyncServiceMock.Object, _rateLimitTrackerMock.Object);
	}

	private void Remaining(int remaining, DateTimeOffset? resetAt = null) =>
		_rateLimitTrackerMock.Setup(r => r.GetStatus()).Returns(
			new YnabRateLimitStatus(remaining, 200, 200 - remaining, resetAt, null));

	[Fact]
	public async Task Handle_DelegatesToServiceWithTheLiveRateBudget()
	{
		// Arrange
		Remaining(20);
		List<Guid> receiptIds = [Guid.NewGuid(), Guid.NewGuid()];
		List<YnabMemoSyncResult> expected =
		[
			new(Guid.NewGuid(), receiptIds[0], YnabMemoSyncOutcome.Synced, "yt-1", null, null),
			new(Guid.NewGuid(), receiptIds[1], YnabMemoSyncOutcome.NoMatch, null, null, null),
		];
		YnabMemoBulkBudget? budget = null;
		_memoSyncServiceMock
			.Setup(s => s.SyncMemosBulkAsync(receiptIds, It.IsAny<YnabMemoBulkBudget>(), It.IsAny<CancellationToken>()))
			.Callback<List<Guid>, YnabMemoBulkBudget, CancellationToken>((_, b, _) => budget = b)
			.ReturnsAsync(expected);

		// Act
		List<YnabMemoSyncResult> result = await _handler.Handle(new SyncYnabMemosBulkCommand(receiptIds), CancellationToken.None);

		// Assert
		result.Should().BeSameAs(expected);
		_rateLimitTrackerMock.Setup(r => r.CanMakeRequests(1)).Returns(true);
		budget!.CanSpend(1).Should().BeTrue();
		budget.DeferredError().Should().StartWith("YNAB API rate limit would be exceeded. 20/200 requests remaining.");
	}

	[Fact]
	public async Task Handle_SpentBudget_StillAsksTheServiceSoSyncedReceiptsAreAnswered()
	{
		// Arrange
		DateTimeOffset resetAt = new(2026, 12, 8, 14, 30, 0, TimeSpan.Zero);
		Remaining(0, resetAt);
		List<Guid> receiptIds = [Guid.NewGuid()];
		YnabMemoBulkBudget? budget = null;
		_memoSyncServiceMock
			.Setup(s => s.SyncMemosBulkAsync(receiptIds, It.IsAny<YnabMemoBulkBudget>(), It.IsAny<CancellationToken>()))
			.Callback<List<Guid>, YnabMemoBulkBudget, CancellationToken>((_, b, _) => budget = b)
			.ReturnsAsync([]);

		// Act
		await _handler.Handle(new SyncYnabMemosBulkCommand(receiptIds), CancellationToken.None);

		// Assert
		_rateLimitTrackerMock.Setup(r => r.CanMakeRequests(1)).Returns(false);
		budget!.CanSpend(1).Should().BeFalse();
		budget.DeferredError().Should().Be("YNAB API rate limit would be exceeded. 0/200 requests remaining. Try again after 14:30:00 UTC.");
	}
}
