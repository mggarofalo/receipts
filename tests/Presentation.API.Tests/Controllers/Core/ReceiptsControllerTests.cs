using API.Controllers.Core;
using API.Generated.Dtos;
using API.Http;
using API.Mapping.Core;
using API.Services;
using Application.Commands.Receipt.BudgetChoices;
using Application.Commands.Receipt.Create;
using Application.Commands.Receipt.CreateComplete;
using Application.Commands.Receipt.Delete;
using Application.Commands.Receipt.Restore;
using Application.Commands.Receipt.Update;
using Application.Envelopes;
using Application.Exceptions;
using Application.Models;
using Application.Models.CommittedChanges;
using Application.Queries.Core.Receipt;
using Domain.Core;
using FluentAssertions;
using Mediator;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using SampleData.Domain.Core;
using SampleData.Dtos.Core;

namespace Presentation.API.Tests.Controllers.Core;

public class ReceiptsControllerTests
{
	private readonly ReceiptMapper _mapper;
	private readonly TransactionMapper _transactionMapper;
	private readonly ReceiptItemMapper _receiptItemMapper;
	private readonly AdjustmentMapper _adjustmentMapper;
	private readonly Mock<IMediator> _mediatorMock;
	private readonly Mock<ILogger<ReceiptsController>> _loggerMock;
	private readonly Mock<IEntityChangeNotifier> _notifierMock;
	private readonly ReceiptsController _controller;

	public ReceiptsControllerTests()
	{
		_mediatorMock = new Mock<IMediator>();
		_mapper = new ReceiptMapper();
		_transactionMapper = new TransactionMapper();
		_receiptItemMapper = new ReceiptItemMapper();
		_adjustmentMapper = new AdjustmentMapper();
		_loggerMock = ControllerTestHelpers.GetLoggerMock<ReceiptsController>();
		_notifierMock = new Mock<IEntityChangeNotifier>();

		_controller = new ReceiptsController(_mediatorMock.Object, _mapper, _transactionMapper, _receiptItemMapper, _adjustmentMapper, _loggerMock.Object, _notifierMock.Object);
	}

	private static List<ReceiptListItem> CreateListItems(int count) =>
		[.. Enumerable.Range(0, count).Select(index => new ReceiptListItem(
			Guid.NewGuid(), $"Location {index}", new DateOnly(2026, 8, 30), 1m,
			2m, 3m, 6m, 6m, "balanced", 1, "Food", "Checking · Visa"))];

	[Fact]
	public async Task CreateCompleteReceipt_MapsAdjustmentsIntoCommandAndResponse()
	{
		CreateAdjustmentRequest adjustmentRequest = AdjustmentDtoGenerator.GenerateCreateRequest();
		CreateCompleteReceiptRequest request = new()
		{
			Receipt = ReceiptDtoGenerator.GenerateCreateRequest(),
			Transactions = [],
			Items = [],
			Adjustments = [adjustmentRequest],
		};
		Receipt receipt = ReceiptGenerator.Generate();
		Adjustment adjustment = new(Guid.NewGuid(), Common.AdjustmentType.Tip, new Domain.Money(5));
		CreateCompleteReceiptResult serviceResult = new(receipt, [], [], [adjustment]);
		_mediatorMock.Setup(m => m.Send(It.IsAny<CreateCompleteReceiptCommand>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(serviceResult);

		var result =
			await _controller.CreateCompleteReceipt(request);

		_mediatorMock.Verify(m => m.Send(
			It.Is<CreateCompleteReceiptCommand>(command =>
				command.Adjustments.Count == 1 && command.Adjustments[0].Amount.Amount == 5m),
			It.IsAny<CancellationToken>()), Times.Once);
		Ok<CompleteReceiptResponse> okResult = Assert.IsType<Ok<CompleteReceiptResponse>>(result.Result);
		CompleteReceiptResponse response = Assert.IsType<CompleteReceiptResponse>(okResult.Value);
		response.Adjustments.Should().ContainSingle();
		response.Adjustments.Single().Amount.Should().Be(5d);
	}

	[Fact]
	public async Task GetReceiptById_ReturnsOkResult_WithReceipt()
	{
		// Arrange
		Receipt mediatorReturn = ReceiptGenerator.Generate();
		ReceiptResponse expectedControllerReturn = _mapper.ToResponse(mediatorReturn);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetReceiptByIdQuery>(q => q.Id == mediatorReturn.Id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(mediatorReturn);

		// Act
		Results<Ok<ReceiptResponse>, NotFound> result = await _controller.GetReceiptById(mediatorReturn.Id);

		// Assert
		Ok<ReceiptResponse> okResult = Assert.IsType<Ok<ReceiptResponse>>(result.Result);
		ReceiptResponse actualControllerReturn = Assert.IsType<ReceiptResponse>(okResult.Value);
		actualControllerReturn.Should().BeEquivalentTo(expectedControllerReturn);
	}

	[Fact]
	public async Task GetReceiptById_ReturnsNotFound_WhenReceiptDoesNotExist()
	{
		// Arrange
		Guid missingReceiptId = Guid.NewGuid();

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetReceiptByIdQuery>(q => q.Id == missingReceiptId),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync((Receipt?)null);

		// Act
		Results<Ok<ReceiptResponse>, NotFound> result = await _controller.GetReceiptById(missingReceiptId);

		// Assert
		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task GetReceiptById_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		Guid id = ReceiptGenerator.Generate().Id;

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetReceiptByIdQuery>(q => q.Id == id),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.GetReceiptById(id);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task GetAllReceipts_ReturnsOkResult_WithListOfReceipts()
	{
		// Arrange
		List<ReceiptListItem> mediatorReturn = CreateListItems(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Offset == 0 && q.Limit == 50),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>(mediatorReturn, mediatorReturn.Count, 0, 50));

		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> rawResult = await _controller.GetAllReceipts(0, 50, null, null);

		// Assert
		Ok<ReceiptListResponse> result = Assert.IsType<Ok<ReceiptListResponse>>(rawResult.Result);
		ReceiptListResponse actualControllerReturn = result.Value!;

		actualControllerReturn.Data.Should().HaveCount(2);
		ReceiptListItemResponse first = actualControllerReturn.Data.First();
		first.Should().BeEquivalentTo(new
		{
			mediatorReturn[0].Id,
			mediatorReturn[0].Location,
			mediatorReturn[0].Date,
			TaxAmount = (double)mediatorReturn[0].TaxAmount,
			ItemSubtotal = (double)mediatorReturn[0].ItemSubtotal,
			AdjustmentTotal = (double)mediatorReturn[0].AdjustmentTotal,
			ExpectedTotal = (double)mediatorReturn[0].ExpectedTotal,
			TransactionTotal = (double)mediatorReturn[0].TransactionTotal,
			mediatorReturn[0].ItemCount,
			mediatorReturn[0].CategorySummary,
			mediatorReturn[0].PaymentSummary,
		});
		first.BalanceState.ToString().Should().Be("Balanced");
		actualControllerReturn.Total.Should().Be(mediatorReturn.Count);
		actualControllerReturn.Offset.Should().Be(0);
		actualControllerReturn.Limit.Should().Be(50);
	}

	[Fact]
	public async Task GetAllReceipts_AcceptsExpectedTotalSortAndForwardsItToMediator()
	{
		// Arrange
		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Sort.SortBy == "expectedTotal" && q.Sort.SortDirection == "desc"),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>([], 0, 0, 50));

		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result =
			await _controller.GetAllReceipts(0, 50, "expectedTotal", "desc");

		// Assert
		Assert.IsType<Ok<ReceiptListResponse>>(result.Result);
		_mediatorMock.VerifyAll();
	}

	[Theory]
	[InlineData(-1, 50)]
	[InlineData(-100, 50)]
	public async Task GetAllReceipts_ReturnsBadRequest_WhenOffsetIsNegative(int offset, int limit)
	{
		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result = await _controller.GetAllReceipts(offset, limit, null, null);

		// Assert
		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("offset must be >= 0");
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(0, -1)]
	[InlineData(0, 501)]
	public async Task GetAllReceipts_ReturnsBadRequest_WhenLimitIsOutOfRange(int offset, int limit)
	{
		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result = await _controller.GetAllReceipts(offset, limit, null, null);

		// Assert
		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("limit must be between 1 and 500");
	}

	[Theory]
	[InlineData(-1, 50)]
	[InlineData(-100, 50)]
	public async Task GetDeletedReceipts_ReturnsBadRequest_WhenOffsetIsNegative(int offset, int limit)
	{
		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result = await _controller.GetDeletedReceipts(offset, limit, null, null);

		// Assert
		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("offset must be >= 0");
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(0, -1)]
	[InlineData(0, 501)]
	public async Task GetDeletedReceipts_ReturnsBadRequest_WhenLimitIsOutOfRange(int offset, int limit)
	{
		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result = await _controller.GetDeletedReceipts(offset, limit, null, null);

		// Assert
		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("limit must be between 1 and 500");
	}

	[Fact]
	public async Task GetAllReceipts_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Offset == 0 && q.Limit == 50),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.GetAllReceipts(0, 50, null, null);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task GetAllReceipts_ForwardsTrimmedSearchQuery_ToMediator()
	{
		// Arrange
		List<ReceiptListItem> mediatorReturn = CreateListItems(1);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Q == "Walmart"),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>(mediatorReturn, mediatorReturn.Count, 0, 50));

		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result = await _controller.GetAllReceipts(0, 50, null, null, null, null, "  Walmart  ");

		// Assert
		Assert.IsType<Ok<ReceiptListResponse>>(result.Result);
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Q == "Walmart"),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	public async Task GetAllReceipts_NormalizesBlankSearchQuery_ToNull(string? q)
	{
		// Arrange
		_mediatorMock.Setup(m => m.Send(
			It.IsAny<GetAllReceiptsQuery>(),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>([], 0, 0, 50));

		// Act
		await _controller.GetAllReceipts(0, 50, null, null, null, null, q);

		// Assert
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetAllReceiptsQuery>(query => query.Q == null),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task GetAllReceipts_ForwardsLocation_Verbatim_NotTrimmed()
	{
		// Arrange — unlike q, location is an exact-match drill-down key that has to reproduce the
		// Spending by Location report's raw GROUP BY value byte-for-byte, so it must NOT be trimmed.
		// See ReceiptRepository.ApplyLocationFilter.
		List<ReceiptListItem> mediatorReturn = CreateListItems(1);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Location == "  Target  "),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>(mediatorReturn, mediatorReturn.Count, 0, 50));

		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result =
			await _controller.GetAllReceipts(0, 50, null, null, null, null, null, "  Target  ");

		// Assert
		Assert.IsType<Ok<ReceiptListResponse>>(result.Result);
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Location == "  Target  "),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	public async Task GetAllReceipts_NormalizesEmptyLocation_ToNull(string? location)
	{
		// Arrange
		_mediatorMock.Setup(m => m.Send(
			It.IsAny<GetAllReceiptsQuery>(),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>([], 0, 0, 50));

		// Act
		await _controller.GetAllReceipts(0, 50, null, null, null, null, null, location);

		// Assert
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetAllReceiptsQuery>(query => query.Location == null),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task GetAllReceipts_ForwardsWhitespaceOnlyLocation_AsRealFilterValue()
	{
		// Arrange — unlike q (which normalizes whitespace-only to null), a whitespace-only location
		// is a real exact-match filter value: the controller now gates the null coercion on
		// IsNullOrEmpty, not IsNullOrWhiteSpace, since a receipt whose Location the write path never
		// trimmed could legitimately be all-whitespace.
		_mediatorMock.Setup(m => m.Send(
			It.IsAny<GetAllReceiptsQuery>(),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>([], 0, 0, 50));

		// Act
		await _controller.GetAllReceipts(0, 50, null, null, null, null, null, "   ");

		// Assert
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetAllReceiptsQuery>(query => query.Location == "   "),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task GetAllReceipts_CombinesLocationAndSearchQuery_ToMediator()
	{
		// Arrange
		List<ReceiptListItem> mediatorReturn = CreateListItems(1);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Q == "Milk" && q.Location == "Target"),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<ReceiptListItem>(mediatorReturn, mediatorReturn.Count, 0, 50));

		// Act
		Results<Ok<ReceiptListResponse>, BadRequestProblem> result =
			await _controller.GetAllReceipts(0, 50, null, null, null, null, "Milk", "Target");

		// Assert
		Assert.IsType<Ok<ReceiptListResponse>>(result.Result);
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetAllReceiptsQuery>(q => q.Q == "Milk" && q.Location == "Target"),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task CreateReceipt_ReturnsOkResult_WithCreatedReceipt()
	{
		// Arrange
		Receipt receipt = ReceiptGenerator.Generate();
		ReceiptResponse expectedReturn = _mapper.ToResponse(receipt);

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateReceiptCommand>(c => c.Receipts.Count == 1),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync([receipt]);

		CreateReceiptRequest controllerInput = ReceiptDtoGenerator.GenerateCreateRequest();

		// Act
		Ok<ReceiptResponse> result = await _controller.CreateReceipt(controllerInput);

		// Assert
		ReceiptResponse actualReturn = result.Value!;

		actualReturn.Should().BeEquivalentTo(expectedReturn);
		_notifierMock.Verify(n => n.NotifyCreated(CommittedEntityType.Receipt, receipt.Id), Times.Once);
	}

	[Fact]
	public async Task CreateReceipt_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		CreateReceiptRequest controllerInput = ReceiptDtoGenerator.GenerateCreateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateReceiptCommand>(c => c.Receipts.Count == 1),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.CreateReceipt(controllerInput);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task CreateReceipts_ReturnsOkResult_WithCreatedReceipts()
	{
		// Arrange
		List<Receipt> mediatorReturn = ReceiptGenerator.GenerateList(2);
		List<ReceiptResponse> expectedControllerReturn = [.. mediatorReturn.Select(_mapper.ToResponse)];

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateReceiptCommand>(c => c.Receipts.Count == mediatorReturn.Count),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(mediatorReturn);

		List<CreateReceiptRequest> controllerInput = ReceiptDtoGenerator.GenerateCreateRequestList(2);

		// Act
		Ok<List<ReceiptResponse>> result = await _controller.CreateReceipts(controllerInput);

		// Assert
		List<ReceiptResponse> actualControllerReturn = result.Value!;

		actualControllerReturn.Should().BeEquivalentTo(expectedControllerReturn);
		_notifierMock.Verify(n => n.NotifyBulkChanged(CommittedEntityType.Receipt, CommittedChangeType.Created, It.IsAny<IEnumerable<Guid>>()), Times.Once);
	}

	[Fact]
	public async Task CreateReceipts_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		List<CreateReceiptRequest> controllerInput = ReceiptDtoGenerator.GenerateCreateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateReceiptCommand>(c => c.Receipts.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.CreateReceipts(controllerInput);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task UpdateReceipt_ReturnsNoContent_WhenUpdateSucceeds()
	{
		// Arrange
		UpdateReceiptRequest controllerInput = ReceiptDtoGenerator.GenerateUpdateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateReceiptCommand>(c => c.Receipts.Count == 1),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		var result = await _controller.UpdateReceipt(controllerInput.Id, controllerInput);

		// Assert
		Assert.IsType<NoContent>(result.Result);
		_notifierMock.Verify(n => n.NotifyUpdated(CommittedEntityType.Receipt, controllerInput.Id), Times.Once);
	}

	[Fact]
	public async Task UpdateReceipt_ReturnsNotFound_WhenUpdateFails()
	{
		// Arrange
		UpdateReceiptRequest controllerInput = ReceiptDtoGenerator.GenerateUpdateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateReceiptCommand>(c => c.Receipts.Count == 1),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		// Act
		var result = await _controller.UpdateReceipt(controllerInput.Id, controllerInput);

		// Assert
		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task UpdateReceipt_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		UpdateReceiptRequest controllerInput = ReceiptDtoGenerator.GenerateUpdateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateReceiptCommand>(c => c.Receipts.Count == 1),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.UpdateReceipt(controllerInput.Id, controllerInput);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task UpdateReceipts_ReturnsNoContent_WhenUpdateSucceeds()
	{
		// Arrange
		List<UpdateReceiptRequest> controllerInput = ReceiptDtoGenerator.GenerateUpdateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateReceiptCommand>(c => c.Receipts.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		var result = await _controller.UpdateReceipts(controllerInput);

		// Assert
		Assert.IsType<NoContent>(result.Result);
		_notifierMock.Verify(n => n.NotifyBulkChanged(CommittedEntityType.Receipt, CommittedChangeType.Updated, It.IsAny<IEnumerable<Guid>>()), Times.Once);
	}

	[Fact]
	public async Task UpdateReceipts_ReturnsNotFound_WhenUpdateFails()
	{
		// Arrange
		List<UpdateReceiptRequest> controllerInput = ReceiptDtoGenerator.GenerateUpdateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateReceiptCommand>(c => c.Receipts.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		// Act
		var result = await _controller.UpdateReceipts(controllerInput);

		// Assert
		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task UpdateReceipts_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		List<UpdateReceiptRequest> controllerInput = ReceiptDtoGenerator.GenerateUpdateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateReceiptCommand>(c => c.Receipts.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.UpdateReceipts(controllerInput);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task DeleteReceipts_ReturnsNoContent_WhenDeleteSucceeds()
	{
		// Arrange
		List<Guid> controllerInput = [.. ReceiptGenerator.GenerateList(2).Select(a => a.Id)];

		_mediatorMock.Setup(m => m.Send(
			It.Is<DeleteReceiptCommand>(c => c.Ids.SequenceEqual(controllerInput)),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.DeleteReceipts(controllerInput);

		// Assert
		Assert.IsType<NoContent>(result.Result);
		_notifierMock.Verify(n => n.NotifyBulkChanged(CommittedEntityType.Receipt, CommittedChangeType.Deleted, controllerInput), Times.Once);
	}

	[Fact]
	public async Task DeleteReceipts_ReturnsNotFound_WhenDeleteFails()
	{
		// Arrange
		List<Guid> controllerInput = [.. ReceiptGenerator.GenerateList(2).Select(a => a.Id)];

		_mediatorMock.Setup(m => m.Send(
			It.Is<DeleteReceiptCommand>(c => c.Ids.SequenceEqual(controllerInput)),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.DeleteReceipts(controllerInput);

		// Assert
		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task DeleteReceipts_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		List<Guid> controllerInput = [.. ReceiptGenerator.GenerateList(2).Select(a => a.Id)];

		_mediatorMock.Setup(m => m.Send(
			It.Is<DeleteReceiptCommand>(c => c.Ids.SequenceEqual(controllerInput)),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.DeleteReceipts(controllerInput);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task RestoreReceipt_ReturnsNoContent_WhenSuccessful()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<RestoreReceiptCommand>(c => c.Id == id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.RestoreReceipt(id);

		// Assert
		Assert.IsType<NoContent>(result.Result);
		_notifierMock.Verify(n => n.NotifyUpdated(CommittedEntityType.Receipt, id), Times.Once);
	}

	[Fact]
	public async Task RestoreReceipt_ReturnsNotFound_WhenEntityDoesNotExist()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<RestoreReceiptCommand>(c => c.Id == id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.RestoreReceipt(id);

		// Assert
		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task RestoreReceipt_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<RestoreReceiptCommand>(c => c.Id == id),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.RestoreReceipt(id);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task GetLocations_ReturnsOkResult_WithLocations()
	{
		// Arrange
		List<string> expectedLocations = ["Walmart", "Target", "Costco"];

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetDistinctLocationsQuery>(q => q.Query == "Wal" && q.Limit == 20),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(expectedLocations);

		// Act
		Results<Ok<LocationSuggestionsResponse>, BadRequestProblem> result = await _controller.GetLocations("Wal", 20);

		// Assert
		Ok<LocationSuggestionsResponse> okResult = Assert.IsType<Ok<LocationSuggestionsResponse>>(result.Result);
		LocationSuggestionsResponse response = Assert.IsType<LocationSuggestionsResponse>(okResult.Value);
		response.Locations.Should().BeEquivalentTo(expectedLocations);
	}

	[Fact]
	public async Task GetLocations_ReturnsOkResult_WithEmptyListWhenNoMatches()
	{
		// Arrange
		_mediatorMock.Setup(m => m.Send(
			It.Is<GetDistinctLocationsQuery>(q => q.Query == "xyz"),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync([]);

		// Act
		Results<Ok<LocationSuggestionsResponse>, BadRequestProblem> result = await _controller.GetLocations("xyz", 20);

		// Assert
		Ok<LocationSuggestionsResponse> okResult = Assert.IsType<Ok<LocationSuggestionsResponse>>(result.Result);
		LocationSuggestionsResponse response = Assert.IsType<LocationSuggestionsResponse>(okResult.Value);
		response.Locations.Should().BeEmpty();
	}

	[Fact]
	public async Task GetLocations_ReturnsOkResult_WithNullQuery()
	{
		// Arrange
		List<string> expectedLocations = ["Walmart", "Target"];

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetDistinctLocationsQuery>(q => q.Query == null && q.Limit == 20),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(expectedLocations);

		// Act
		Results<Ok<LocationSuggestionsResponse>, BadRequestProblem> result = await _controller.GetLocations(null, 20);

		// Assert
		Ok<LocationSuggestionsResponse> okResult = Assert.IsType<Ok<LocationSuggestionsResponse>>(result.Result);
		LocationSuggestionsResponse response = Assert.IsType<LocationSuggestionsResponse>(okResult.Value);
		response.Locations.Should().BeEquivalentTo(expectedLocations);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-1)]
	[InlineData(101)]
	public async Task GetLocations_ReturnsBadRequest_WhenLimitIsOutOfRange(int invalidLimit)
	{
		// Act
		Results<Ok<LocationSuggestionsResponse>, BadRequestProblem> result = await _controller.GetLocations(null, invalidLimit);

		// Assert
		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Contain("limit must be between 1 and 100");
	}

	[Fact]
	public async Task GetLocations_ReturnsOkResult_WithCustomLimit()
	{
		// Arrange
		List<string> expectedLocations = ["Walmart"];

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetDistinctLocationsQuery>(q => q.Limit == 5),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(expectedLocations);

		// Act
		Results<Ok<LocationSuggestionsResponse>, BadRequestProblem> result = await _controller.GetLocations(null, 5);

		// Assert
		Ok<LocationSuggestionsResponse> okResult = Assert.IsType<Ok<LocationSuggestionsResponse>>(result.Result);
		LocationSuggestionsResponse response = Assert.IsType<LocationSuggestionsResponse>(okResult.Value);
		response.Locations.Should().BeEquivalentTo(expectedLocations);
	}

	[Fact]
	public async Task DeleteReceipts_ConcurrentParentChange_Returns409WithoutNotification()
	{
		const string detail = "A payment moved to another receipt. Reload it before saving.";
		_mediatorMock.Setup(m => m.Send(It.IsAny<DeleteReceiptCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new ConcurrencyConflictException(detail));
		var result = await _controller.DeleteReceipts([Guid.NewGuid()]);
		var conflict = Assert.IsType<ConflictProblem>(result.Result);
		conflict.Value!.Status.Should().Be(409);
		conflict.Value.Detail.Should().Be(detail);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task RestoreReceipt_ConcurrentParentChange_Returns409WithoutNotification()
	{
		const string detail = "A payment moved to another receipt. Reload it before saving.";
		_mediatorMock.Setup(m => m.Send(It.IsAny<RestoreReceiptCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new ConcurrencyConflictException(detail));
		var result = await _controller.RestoreReceipt(Guid.NewGuid());
		var conflict = Assert.IsType<ConflictProblem>(result.Result);
		conflict.Value!.Status.Should().Be(409);
		conflict.Value.Detail.Should().Be(detail);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task SetReceiptBudgetChoices_ReturnsNoContentAndNotifies_WhenSuccessful()
	{
		// Arrange
		Guid id = Guid.NewGuid(), paidFrom = Guid.NewGuid(), occasion = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<SetReceiptBudgetChoicesCommand>(c => c.ReceiptId == id && c.PaidFromEnvelopeId == paidFrom && c.OccasionId == occasion),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.SetReceiptBudgetChoices(id,
			new ReceiptBudgetChoicesRequest { PaidFromEnvelopeId = paidFrom, OccasionId = occasion });

		// Assert
		Assert.IsType<NoContent>(result.Result);
		_notifierMock.Verify(n => n.NotifyUpdated(CommittedEntityType.Receipt, id), Times.Once);
	}

	[Fact]
	public async Task SetReceiptBudgetChoices_ReturnsNotFoundWithoutNotification_WhenReceiptDoesNotExist()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<SetReceiptBudgetChoicesCommand>(c => c.ReceiptId == id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		// Act
		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.SetReceiptBudgetChoices(id, new ReceiptBudgetChoicesRequest());

		// Assert
		Assert.IsType<NotFound>(result.Result);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task SetReceiptBudgetChoices_ReturnsBadRequestProblemWithoutNotification_WhenChoiceIsNotSelectable()
	{
		// Arrange
		const string detail = "Envelope must exist and be active.";
		_mediatorMock.Setup(m => m.Send(It.IsAny<SetReceiptBudgetChoicesCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new EnvelopeException(400, detail));

		// Act
		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.SetReceiptBudgetChoices(Guid.NewGuid(),
			new ReceiptBudgetChoicesRequest { PaidFromEnvelopeId = Guid.NewGuid() });

		// Assert
		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Status.Should().Be(400);
		badRequestResult.Value.Detail.Should().Be(detail);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task SetReceiptBudgetChoices_RethrowsNon400EnvelopeException()
	{
		// Arrange
		_mediatorMock.Setup(m => m.Send(It.IsAny<SetReceiptBudgetChoicesCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new EnvelopeException(409, "conflict"));

		// Act
		Func<Task> act = () => _controller.SetReceiptBudgetChoices(Guid.NewGuid(), new ReceiptBudgetChoicesRequest());

		// Assert
		await act.Should().ThrowAsync<EnvelopeException>();
		_notifierMock.VerifyNoOtherCalls();
	}
}
