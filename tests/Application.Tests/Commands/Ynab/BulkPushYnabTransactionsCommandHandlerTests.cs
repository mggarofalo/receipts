using Application.Commands.Ynab.PushTransactions;
using Application.Interfaces.Services;
using Application.Models.Ynab;
using FluentAssertions;
using Mediator;
using Moq;

namespace Application.Tests.Commands.Ynab;

public class BulkPushYnabTransactionsCommandHandlerTests
{
	private readonly Mock<IMediator> _mediatorMock = new();
	private readonly Mock<IYnabRateLimitTracker> _rateLimitTrackerMock = new();
	private readonly Mock<IYnabBudgetSelectionService> _budgetSelectionMock = new();
	private readonly BulkPushYnabTransactionsCommandHandler _handler;

	public BulkPushYnabTransactionsCommandHandlerTests()
	{
		_rateLimitTrackerMock.Setup(r => r.CanMakeRequests(It.IsAny<int>())).Returns(true);
		_budgetSelectionMock.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>()))
			.ReturnsAsync("budget-123");
		_handler = new BulkPushYnabTransactionsCommandHandler(
			_mediatorMock.Object,
			_rateLimitTrackerMock.Object,
			_budgetSelectionMock.Object);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Handle_InnerPushReturnsAfterCancellation_DoesNotContinueOrReportCompletion(bool finalReceipt)
	{
		using CancellationTokenSource cancellation = new();
		Guid first = Guid.NewGuid();
		Guid next = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == first), cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.ReturnsAsync(new PushYnabTransactionsResult(false, [], Error: "Outcome unknown"));
		List<Guid> ids = finalReceipt ? [first] : [first, next];

		Func<Task> act = async () => await _handler.Handle(new(ids), cancellation.Token);

		await act.Should().ThrowAsync<OperationCanceledException>();
		_mediatorMock.Verify(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == next), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Handle_RequestedCancellation_StopsBeforeNextReceipt()
	{
		using CancellationTokenSource cancellation = new();
		Guid first = Guid.NewGuid();
		Guid next = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == first), cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.ThrowsAsync(new OperationCanceledException(cancellation.Token));

		Func<Task> act = async () => await _handler.Handle(new([first, next]), cancellation.Token);

		await act.Should().ThrowAsync<OperationCanceledException>();
		_mediatorMock.Verify(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == next), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Handle_WithinRateLimit_ProcessesAllReceipts()
	{
		// Arrange
		Guid receiptId1 = Guid.NewGuid();
		Guid receiptId2 = Guid.NewGuid();
		List<Guid> receiptIds = [receiptId1, receiptId2];

		PushYnabTransactionsResult successResult = new(true, [new PushedTransactionInfo(Guid.NewGuid(), "yt-1", -10000, 0)]);

		_mediatorMock
			.Setup(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(successResult);

		BulkPushYnabTransactionsCommand command = new(receiptIds);

		// Act
		BulkPushYnabTransactionsResult result = await _handler.Handle(command, CancellationToken.None);

		// Assert
		result.Results.Should().HaveCount(2);
		result.Results.Should().AllSatisfy(r => r.Result.Success.Should().BeTrue());
		_mediatorMock.Verify(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
	}

	[Fact]
	public async Task Handle_RateLimitExceeded_ReturnsFailedResults()
	{
		// Arrange
		_rateLimitTrackerMock.Setup(r => r.CanMakeRequests(It.IsAny<int>())).Returns(false);
		_rateLimitTrackerMock.Setup(r => r.GetStatus()).Returns(
			new YnabRateLimitStatus(5, 200, 195, DateTimeOffset.UtcNow.AddMinutes(30), DateTimeOffset.UtcNow.AddMinutes(-30)));

		List<Guid> receiptIds = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
		BulkPushYnabTransactionsCommand command = new(receiptIds);

		// Act
		BulkPushYnabTransactionsResult result = await _handler.Handle(command, CancellationToken.None);

		// Assert
		result.Results.Should().HaveCount(3);
		result.Results.Should().AllSatisfy(r =>
		{
			r.Result.Success.Should().BeFalse();
			r.Result.Error.Should().Contain("rate limit");
		});
		_mediatorMock.Verify(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Handle_ChecksRateLimitBeforeEachReceipt()
	{
		// Arrange
		List<Guid> receiptIds = [Guid.NewGuid(), Guid.NewGuid()];
		_mediatorMock
			.Setup(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PushYnabTransactionsResult(true, []));

		// Act
		await _handler.Handle(new BulkPushYnabTransactionsCommand(receiptIds), CancellationToken.None);

		// Assert -- 2 estimated requests, checked once per receipt
		_rateLimitTrackerMock.Verify(r => r.CanMakeRequests(2), Times.Exactly(2));
	}

	[Fact]
	public async Task Handle_BudgetRunsShortMidList_PushesWhatFitsAndRefusesTheRest()
	{
		// Arrange -- budget for two receipts; the third check fails
		DateTimeOffset resetAt = new(2026, 12, 8, 14, 30, 0, TimeSpan.Zero);
		_rateLimitTrackerMock.SetupSequence(r => r.CanMakeRequests(2))
			.Returns(true).Returns(true).Returns(false).Returns(true);
		_rateLimitTrackerMock.Setup(r => r.GetStatus())
			.Returns(new YnabRateLimitStatus(1, 200, 199, resetAt, null));
		List<Guid> receiptIds = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
		_mediatorMock
			.Setup(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PushYnabTransactionsResult(true, []));

		// Act
		BulkPushYnabTransactionsResult result = await _handler.Handle(new BulkPushYnabTransactionsCommand(receiptIds), CancellationToken.None);

		// Assert -- once short, every later receipt is refused, even if budget seems to free up
		result.Results.Select(r => r.ReceiptId).Should().Equal(receiptIds);
		result.Results.Take(2).Should().AllSatisfy(r => r.Result.Success.Should().BeTrue());
		result.Results.Skip(2).Should().AllSatisfy(r => r.Result.Error.Should().Be(
			"YNAB API rate limit would be exceeded. 1/200 requests remaining. Try again after 14:30:00 UTC."));
		_mediatorMock.Verify(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
	}

	[Fact]
	public async Task Handle_AllSucceed_ReturnsAllResults()
	{
		// Arrange
		Guid receipt1 = Guid.NewGuid();
		Guid receipt2 = Guid.NewGuid();
		PushYnabTransactionsResult successResult1 = new(true, [new PushedTransactionInfo(Guid.NewGuid(), "ynab-1", -1000, 1)]);
		PushYnabTransactionsResult successResult2 = new(true, [new PushedTransactionInfo(Guid.NewGuid(), "ynab-2", -2000, 1)]);

		_mediatorMock.Setup(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == receipt1), It.IsAny<CancellationToken>()))
			.ReturnsAsync(successResult1);
		_mediatorMock.Setup(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == receipt2), It.IsAny<CancellationToken>()))
			.ReturnsAsync(successResult2);

		// Act
		BulkPushYnabTransactionsResult result = await _handler.Handle(
			new BulkPushYnabTransactionsCommand([receipt1, receipt2]), CancellationToken.None);

		// Assert
		result.Results.Should().HaveCount(2);
		result.Results[0].ReceiptId.Should().Be(receipt1);
		result.Results[0].Result.Success.Should().BeTrue();
		result.Results[1].ReceiptId.Should().Be(receipt2);
		result.Results[1].Result.Success.Should().BeTrue();
	}

	[Fact]
	public async Task Handle_ExceptionOnSecondReceipt_ContinuesAndReturnsAll()
	{
		// Bug 2: Exception on receipt N must not abort remaining receipts
		Guid receipt1 = Guid.NewGuid();
		Guid receipt2 = Guid.NewGuid();
		Guid receipt3 = Guid.NewGuid();

		PushYnabTransactionsResult successResult = new(true, [new PushedTransactionInfo(Guid.NewGuid(), "ynab-1", -1000, 1)]);

		_mediatorMock.Setup(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == receipt1), It.IsAny<CancellationToken>()))
			.ReturnsAsync(successResult);
		_mediatorMock.Setup(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == receipt2), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("DB connection lost"));
		_mediatorMock.Setup(m => m.Send(It.Is<PushYnabTransactionsCommand>(c => c.ReceiptId == receipt3), It.IsAny<CancellationToken>()))
			.ReturnsAsync(successResult);

		// Act
		BulkPushYnabTransactionsResult result = await _handler.Handle(
			new BulkPushYnabTransactionsCommand([receipt1, receipt2, receipt3]), CancellationToken.None);

		// Assert: all 3 receipts have results, receipt2 has failure
		result.Results.Should().HaveCount(3);
		result.Results[0].Result.Success.Should().BeTrue();
		result.Results[1].Result.Success.Should().BeFalse();
		result.Results[1].Result.Error.Should().Contain("DB connection lost");
		result.Results[2].Result.Success.Should().BeTrue();
	}

	[Fact]
	public async Task Handle_ExceptionResult_ContainsUnexpectedErrorPrefix()
	{
		// Arrange
		Guid receiptId = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new HttpRequestException("Network timeout"));

		// Act
		BulkPushYnabTransactionsResult result = await _handler.Handle(
			new BulkPushYnabTransactionsCommand([receiptId]), CancellationToken.None);

		// Assert
		result.Results.Should().HaveCount(1);
		result.Results[0].Result.Success.Should().BeFalse();
		result.Results[0].Result.Error.Should().StartWith("Unexpected error:");
		result.Results[0].Result.PushedTransactions.Should().BeEmpty();
	}

	[Fact]
	public async Task Handle_EmptyReceiptIds_ReturnsEmptyResults()
	{
		// Act
		BulkPushYnabTransactionsResult result = await _handler.Handle(
			new BulkPushYnabTransactionsCommand([]), CancellationToken.None);

		// Assert
		result.Results.Should().BeEmpty();
		_mediatorMock.Verify(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Handle_CapturesSelectedBudgetOnceForEveryDispatchedReceipt()
	{
		List<Guid> receiptIds = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
		_budgetSelectionMock.SetupSequence(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>()))
			.ReturnsAsync("budget-A")
			.ReturnsAsync("budget-B");
		List<PushYnabTransactionsCommand> dispatched = [];
		_mediatorMock.Setup(m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()))
			.Callback((IRequest<PushYnabTransactionsResult> command, CancellationToken _) =>
				dispatched.Add((PushYnabTransactionsCommand)command))
			.ReturnsAsync(new PushYnabTransactionsResult(true, []));

		BulkPushYnabTransactionsResult result = await _handler.Handle(
			new BulkPushYnabTransactionsCommand(receiptIds), CancellationToken.None);

		result.Results.Should().HaveCount(3);
		dispatched.Select(command => command.ReceiptId).Should().Equal(receiptIds);
		dispatched.Should().OnlyContain(command => command.CapturedYnabBudgetId == "budget-A");
		_budgetSelectionMock.Verify(
			s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task Handle_WithoutSelectedBudget_FailsEveryReceiptWithoutDispatching()
	{
		List<Guid> receiptIds = [Guid.NewGuid(), Guid.NewGuid()];
		_budgetSelectionMock.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>()))
			.ReturnsAsync((string?)null);

		BulkPushYnabTransactionsResult result = await _handler.Handle(
			new BulkPushYnabTransactionsCommand(receiptIds), CancellationToken.None);

		result.Results.Should().HaveCount(2);
		result.Results.Should().OnlyContain(item =>
			!item.Result.Success && item.Result.Error == "No YNAB budget selected.");
		_mediatorMock.Verify(
			m => m.Send(It.IsAny<PushYnabTransactionsCommand>(), It.IsAny<CancellationToken>()), Times.Never);
	}
}
