using API.Controllers.Core;
using API.Generated.Dtos;
using API.Http;
using API.Mapping.Core;
using API.Services;
using Application.Commands.Subcategory.Create;
using Application.Commands.Subcategory.Delete;
using Application.Commands.Subcategory.Restore;
using Application.Commands.Subcategory.Update;
using Application.Exceptions;
using Application.Interfaces.Services;
using Application.Models;
using Application.Models.CommittedChanges;
using Application.Queries.Core.Subcategory;
using Domain.Core;
using FluentAssertions;
using Mediator;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using SampleData.Domain.Core;
using SampleData.Dtos.Core;

namespace Presentation.API.Tests.Controllers.Core;

public class SubcategoriesControllerTests
{
	private readonly SubcategoryMapper _mapper;
	private readonly Mock<IMediator> _mediatorMock;
	private readonly Mock<ILogger<SubcategoriesController>> _loggerMock;
	private readonly Mock<IEntityChangeNotifier> _notifierMock;
	private readonly SubcategoriesController _controller;

	public SubcategoriesControllerTests()
	{
		_mediatorMock = new Mock<IMediator>();
		_mapper = new SubcategoryMapper();
		_loggerMock = ControllerTestHelpers.GetLoggerMock<SubcategoriesController>();
		_notifierMock = new Mock<IEntityChangeNotifier>();
		_controller = new SubcategoriesController(_mediatorMock.Object, _mapper, _loggerMock.Object, _notifierMock.Object);
		_controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
	}

	// ── GetSubcategoryById ──────────────────────────────────

	[Fact]
	public async Task GetSubcategoryById_ReturnsOkResult_WhenSubcategoryExists()
	{
		Subcategory subcategory = SubcategoryGenerator.Generate();
		SubcategoryResponse expectedReturn = _mapper.ToResponse(subcategory);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoryByIdQuery>(q => q.Id == subcategory.Id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(subcategory);

		Results<Ok<SubcategoryResponse>, NotFound> result = await _controller.GetSubcategoryById(subcategory.Id);

		Ok<SubcategoryResponse> okResult = Assert.IsType<Ok<SubcategoryResponse>>(result.Result);
		SubcategoryResponse actualReturn = Assert.IsType<SubcategoryResponse>(okResult.Value);
		actualReturn.Should().BeEquivalentTo(expectedReturn);
	}

	[Fact]
	public async Task GetSubcategoryById_ReturnsNotFound_WhenSubcategoryDoesNotExist()
	{
		Guid missingId = Guid.NewGuid();

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoryByIdQuery>(q => q.Id == missingId),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync((Subcategory?)null);

		Results<Ok<SubcategoryResponse>, NotFound> result = await _controller.GetSubcategoryById(missingId);

		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task GetSubcategoryById_ThrowsException_WhenMediatorFails()
	{
		Guid id = Guid.NewGuid();

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoryByIdQuery>(q => q.Id == id),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		Func<Task> act = () => _controller.GetSubcategoryById(id);

		await act.Should().ThrowAsync<Exception>();
	}

	// ── GetAllSubcategories ─────────────────────────────────

	[Fact]
	public async Task GetAllSubcategories_ReturnsOkResult_WithListOfSubcategories()
	{
		List<Subcategory> subcategories = SubcategoryGenerator.GenerateList(2);
		List<SubcategoryResponse> expectedReturn = [.. subcategories.Select(_mapper.ToResponse)];

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllSubcategoriesQuery>(q => q.Offset == 0 && q.Limit == 50),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<Subcategory>(subcategories, subcategories.Count, 0, 50));

		Results<Ok<SubcategoryListResponse>, BadRequestProblem> rawResult = await _controller.GetAllSubcategories(null, null, null, 0, 50, null, null);

		Ok<SubcategoryListResponse> result = Assert.IsType<Ok<SubcategoryListResponse>>(rawResult.Result);
		SubcategoryListResponse actualReturn = result.Value!;
		actualReturn.Data.Should().BeEquivalentTo(expectedReturn);
		actualReturn.Total.Should().Be(subcategories.Count);
		actualReturn.Offset.Should().Be(0);
		actualReturn.Limit.Should().Be(50);
	}

	[Fact]
	public async Task GetAllSubcategories_WithCategoryId_ReturnsFilteredSubcategories()
	{
		Guid categoryId = Guid.NewGuid();
		List<Subcategory> subcategories = SubcategoryGenerator.GenerateList(2);
		List<SubcategoryResponse> expectedReturn = [.. subcategories.Select(_mapper.ToResponse)];

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoriesByCategoryIdQuery>(q => q.CategoryId == categoryId && q.Offset == 0 && q.Limit == 50),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<Subcategory>(subcategories, subcategories.Count, 0, 50));

		Results<Ok<SubcategoryListResponse>, BadRequestProblem> rawResult = await _controller.GetAllSubcategories(categoryId, null, null, 0, 50, null, null);

		Ok<SubcategoryListResponse> result = Assert.IsType<Ok<SubcategoryListResponse>>(rawResult.Result);
		SubcategoryListResponse actualReturn = result.Value!;
		actualReturn.Data.Should().BeEquivalentTo(expectedReturn);
		actualReturn.Total.Should().Be(subcategories.Count);
	}

	[Theory]
	[InlineData(-1, 50)]
	[InlineData(-100, 50)]
	public async Task GetAllSubcategories_ReturnsBadRequest_WhenOffsetIsNegative(int offset, int limit)
	{
		Results<Ok<SubcategoryListResponse>, BadRequestProblem> result = await _controller.GetAllSubcategories(null, null, null, offset, limit, null, null);

		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("offset must be >= 0");
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(0, -1)]
	[InlineData(0, 501)]
	public async Task GetAllSubcategories_ReturnsBadRequest_WhenLimitIsOutOfRange(int offset, int limit)
	{
		Results<Ok<SubcategoryListResponse>, BadRequestProblem> result = await _controller.GetAllSubcategories(null, null, null, offset, limit, null, null);

		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("limit must be between 1 and 500");
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task GetAllSubcategories_PassesIsActiveFilter_ToQuery(bool isActive)
	{
		List<Subcategory> subcategories = SubcategoryGenerator.GenerateList(1);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllSubcategoriesQuery>(q => q.IsActive == isActive && q.Q == "dairy"),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<Subcategory>(subcategories, subcategories.Count, 0, 50));

		Results<Ok<SubcategoryListResponse>, BadRequestProblem> rawResult = await _controller.GetAllSubcategories(null, isActive, "dairy", 0, 50, null, null);

		Ok<SubcategoryListResponse> result = Assert.IsType<Ok<SubcategoryListResponse>>(rawResult.Result);
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetAllSubcategoriesQuery>(q => q.IsActive == isActive && q.Q == "dairy"),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task GetAllSubcategories_WithCategoryId_PassesIsActiveFilter()
	{
		Guid categoryId = Guid.NewGuid();
		List<Subcategory> subcategories = SubcategoryGenerator.GenerateList(1);

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoriesByCategoryIdQuery>(q => q.CategoryId == categoryId && q.IsActive == true && q.Q == "dairy"),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<Subcategory>(subcategories, subcategories.Count, 0, 50));

		Results<Ok<SubcategoryListResponse>, BadRequestProblem> rawResult = await _controller.GetAllSubcategories(categoryId, true, "dairy", 0, 50, null, null);

		Ok<SubcategoryListResponse> result = Assert.IsType<Ok<SubcategoryListResponse>>(rawResult.Result);
		_mediatorMock.Verify(m => m.Send(
			It.Is<GetSubcategoriesByCategoryIdQuery>(q => q.CategoryId == categoryId && q.IsActive == true && q.Q == "dairy"),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task GetAllSubcategories_ThrowsException_WhenMediatorFails()
	{
		_mediatorMock.Setup(m => m.Send(
			It.Is<GetAllSubcategoriesQuery>(q => q.Offset == 0 && q.Limit == 50),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		Func<Task> act = () => _controller.GetAllSubcategories(null, null, null, 0, 50, null, null);

		await act.Should().ThrowAsync<Exception>();
	}

	// ── CreateSubcategory ───────────────────────────────────

	[Fact]
	public async Task CreateSubcategory_ReturnsOkResult_WithCreatedSubcategory()
	{
		Subcategory subcategory = SubcategoryGenerator.Generate();
		SubcategoryResponse expectedReturn = _mapper.ToResponse(subcategory);

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateSubcategoryCommand>(c => c.Subcategories.Count == 1),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync([subcategory]);

		CreateSubcategoryRequest controllerInput = SubcategoryDtoGenerator.GenerateCreateRequest();

		Results<Ok<SubcategoryResponse>, BadRequestProblem, ConflictProblem> result = await _controller.CreateSubcategory(controllerInput);

		SubcategoryResponse actualReturn = Assert.IsType<Ok<SubcategoryResponse>>(result.Result).Value!;
		actualReturn.Should().BeEquivalentTo(expectedReturn);
	}

	[Fact]
	public async Task CreateSubcategory_ThrowsException_WhenMediatorFails()
	{
		CreateSubcategoryRequest controllerInput = SubcategoryDtoGenerator.GenerateCreateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateSubcategoryCommand>(c => c.Subcategories.Count == 1),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		Func<Task> act = () => _controller.CreateSubcategory(controllerInput);

		await act.Should().ThrowAsync<Exception>();
	}

	// ── CreateSubcategories (batch) ─────────────────────────

	[Fact]
	public async Task CreateSubcategories_ReturnsOkResult_WithCreatedSubcategories()
	{
		List<Subcategory> subcategories = SubcategoryGenerator.GenerateList(2);
		List<SubcategoryResponse> expectedReturn = [.. subcategories.Select(_mapper.ToResponse)];

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateSubcategoryCommand>(c => c.Subcategories.Count == subcategories.Count),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(subcategories);

		List<CreateSubcategoryRequest> controllerInput = SubcategoryDtoGenerator.GenerateCreateRequestList(2);

		Results<Ok<List<SubcategoryResponse>>, BadRequestProblem, ConflictProblem> result = await _controller.CreateSubcategories(controllerInput);

		List<SubcategoryResponse> actualReturn = Assert.IsType<Ok<List<SubcategoryResponse>>>(result.Result).Value!;
		actualReturn.Should().BeEquivalentTo(expectedReturn);
	}

	[Fact]
	public async Task CreateSubcategories_ThrowsException_WhenMediatorFails()
	{
		List<CreateSubcategoryRequest> controllerInput = SubcategoryDtoGenerator.GenerateCreateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<CreateSubcategoryCommand>(c => c.Subcategories.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		Func<Task> act = () => _controller.CreateSubcategories(controllerInput);

		await act.Should().ThrowAsync<Exception>();
	}

	// ── UpdateSubcategory ───────────────────────────────────

	[Fact]
	public async Task UpdateSubcategory_ReturnsNoContent_WhenUpdateSucceeds()
	{
		UpdateSubcategoryRequest controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateSubcategoryCommand>(c => c.Subcategories.Count == 1),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result = await _controller.UpdateSubcategory(controllerInput.Id, controllerInput);

		Assert.IsType<NoContent>(result.Result);
	}

	[Fact]
	public async Task UpdateSubcategory_ReturnsNotFound_WhenUpdateFails()
	{
		UpdateSubcategoryRequest controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateSubcategoryCommand>(c => c.Subcategories.Count == 1),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result = await _controller.UpdateSubcategory(controllerInput.Id, controllerInput);

		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task UpdateSubcategory_ThrowsException_WhenMediatorFails()
	{
		UpdateSubcategoryRequest controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequest();

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateSubcategoryCommand>(c => c.Subcategories.Count == 1),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		Func<Task> act = () => _controller.UpdateSubcategory(controllerInput.Id, controllerInput);

		await act.Should().ThrowAsync<Exception>();
	}

	// ── UpdateSubcategories (batch) ─────────────────────────

	[Fact]
	public async Task UpdateSubcategories_ReturnsNoContent_WhenUpdateSucceeds()
	{
		List<UpdateSubcategoryRequest> controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateSubcategoryCommand>(c => c.Subcategories.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result = await _controller.UpdateSubcategories(controllerInput);

		Assert.IsType<NoContent>(result.Result);
	}

	[Fact]
	public async Task UpdateSubcategories_ReturnsNotFound_WhenUpdateFails()
	{
		List<UpdateSubcategoryRequest> controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateSubcategoryCommand>(c => c.Subcategories.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result = await _controller.UpdateSubcategories(controllerInput);

		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task UpdateSubcategories_ThrowsException_WhenMediatorFails()
	{
		List<UpdateSubcategoryRequest> controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequestList(2);

		_mediatorMock.Setup(m => m.Send(
			It.Is<UpdateSubcategoryCommand>(c => c.Subcategories.Count == controllerInput.Count),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		Func<Task> act = () => _controller.UpdateSubcategories(controllerInput);

		await act.Should().ThrowAsync<Exception>();
	}

	// ── DeleteSubcategory ──────────────────────────────────

	[Fact]
	public async Task DeleteSubcategory_ReturnsNoContent_WhenDeleteSucceeds()
	{
		// Arrange
		Subcategory subcategory = SubcategoryGenerator.Generate();

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoryByIdQuery>(q => q.Id == subcategory.Id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(subcategory);

		_mediatorMock.Setup(m => m.Send(
			It.Is<DeleteSubcategoryCommand>(c => c.Ids.Contains(subcategory.Id)),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.DeleteSubcategory(subcategory.Id);

		// Assert
		Assert.IsType<NoContent>(result.Result);
	}

	[Fact]
	public async Task DeleteSubcategory_ReturnsNotFound_WhenSubcategoryDoesNotExist()
	{
		// Arrange
		Guid id = Guid.NewGuid();

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoryByIdQuery>(q => q.Id == id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync((Subcategory?)null);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.DeleteSubcategory(id);

		// Assert
		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task DeleteSubcategory_ReturnsConflict_WhenReceiptItemsExist()
	{
		// Arrange
		Subcategory subcategory = SubcategoryGenerator.Generate();

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoryByIdQuery>(q => q.Id == subcategory.Id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(subcategory);

		_mediatorMock.Setup(m => m.Send(
			It.Is<DeleteSubcategoryCommand>(c => c.Ids.Contains(subcategory.Id)),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(ResourceInUseException.SubcategoryHasReceiptItems(new SubcategoryUsage(5, [
				new(Guid.NewGuid(), new DateOnly(2026, 1, 15), "Store A", false),
				new(Guid.NewGuid(), new DateOnly(2026, 2, 20), "Store B", true),
			])));

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.DeleteSubcategory(subcategory.Id);

		// Assert
		var conflict = Assert.IsType<ConflictProblem>(result.Result);
		conflict.Value!.Detail.Should().Be("Cannot delete — 5 receipt item(s) use this subcategory");
		conflict.Value.Extensions["receiptItemCount"].Should().Be(5);
		var examples = System.Text.Json.JsonSerializer.SerializeToElement(conflict.Value.Extensions["affectedReceipts"]);
		examples.GetArrayLength().Should().Be(2);
		examples[0].GetProperty("isDeleted").GetBoolean().Should().BeFalse();
		examples[1].GetProperty("isDeleted").GetBoolean().Should().BeTrue();
		_notifierMock.Verify(instance => instance.NotifyDeleted(CommittedEntityType.Subcategory, subcategory.Id), Times.Never);
	}

	[Fact]
	public async Task DeleteSubcategory_ThrowsException_WhenMediatorFails()
	{
		// Arrange
		Subcategory subcategory = SubcategoryGenerator.Generate();

		_mediatorMock.Setup(m => m.Send(
			It.Is<GetSubcategoryByIdQuery>(q => q.Id == subcategory.Id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(subcategory);

		_mediatorMock.Setup(m => m.Send(
			It.Is<DeleteSubcategoryCommand>(c => c.Ids.Contains(subcategory.Id)),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Exception());

		// Act
		Func<Task> act = () => _controller.DeleteSubcategory(subcategory.Id);

		// Assert
		await act.Should().ThrowAsync<Exception>();
	}

	[Fact]
	public async Task RestoreSubcategory_ReturnsNoContent_WhenRestored()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<RestoreSubcategoryCommand>(c => c.Id == id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.RestoreSubcategory(id);

		// Assert
		Assert.IsType<NoContent>(result.Result);
		_notifierMock.Verify(instance => instance.NotifyUpdated(CommittedEntityType.Subcategory, id), Times.Once);
	}

	[Fact]
	public async Task RestoreSubcategory_ReturnsNotFound_WhenNotDeletedOrMissing()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<RestoreSubcategoryCommand>(c => c.Id == id),
			It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.RestoreSubcategory(id);

		// Assert
		Assert.IsType<NotFound>(result.Result);
		_notifierMock.Verify(instance => instance.NotifyUpdated(It.IsAny<CommittedEntityType>(), It.IsAny<Guid>()), Times.Never);
	}

	[Fact]
	public async Task RestoreSubcategory_ReturnsConflict_WhenParentCategoryIsDeleted()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid categoryId = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(
			It.Is<RestoreSubcategoryCommand>(c => c.Id == id),
			It.IsAny<CancellationToken>()))
			.ThrowsAsync(RestoreBlockedException.SubcategoryParentDeleted(categoryId, "Groceries"));

		// Act
		Results<NoContent, NotFound, ConflictProblem> result = await _controller.RestoreSubcategory(id);

		// Assert
		var conflict = Assert.IsType<ConflictProblem>(result.Result);
		conflict.Value!.Status.Should().Be(StatusCodes.Status409Conflict);
		conflict.Value.Detail.Should().Be("Cannot restore — its category 'Groceries' is in the trash. Restore the category first.");
		conflict.Value.Extensions["categoryId"].Should().Be(categoryId);
		_notifierMock.Verify(instance => instance.NotifyUpdated(It.IsAny<CommittedEntityType>(), It.IsAny<Guid>()), Times.Never);
	}

	// ── Parent category unavailable (RECEIPTS-1185) ─────────

	[Fact]
	public async Task CreateSubcategory_ReturnsConflict_WhenCategoryIsTrashed()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		ParentCategoryUnavailableException rejection = ParentCategoryUnavailableException.Trashed(categoryId, "Groceries");
		_mediatorMock.Setup(m => m.Send(It.IsAny<CreateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(rejection);

		// Act
		Results<Ok<SubcategoryResponse>, BadRequestProblem, ConflictProblem> result =
			await _controller.CreateSubcategory(SubcategoryDtoGenerator.GenerateCreateRequest());

		// Assert
		AssertTrashedConflict(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task CreateSubcategory_ReturnsBadRequest_WhenCategoryIsMissing()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.IsAny<CreateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ParentCategoryUnavailableException.Missing(categoryId));

		// Act
		Results<Ok<SubcategoryResponse>, BadRequestProblem, ConflictProblem> result =
			await _controller.CreateSubcategory(SubcategoryDtoGenerator.GenerateCreateRequest());

		// Assert
		AssertMissingBadRequest(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task CreateSubcategories_ReturnsConflict_WhenACategoryIsTrashed()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.IsAny<CreateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ParentCategoryUnavailableException.Trashed(categoryId, "Groceries"));

		// Act
		Results<Ok<List<SubcategoryResponse>>, BadRequestProblem, ConflictProblem> result =
			await _controller.CreateSubcategories(SubcategoryDtoGenerator.GenerateCreateRequestList(2));

		// Assert
		AssertTrashedConflict(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task CreateSubcategories_ReturnsBadRequest_WhenACategoryIsMissing()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.IsAny<CreateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ParentCategoryUnavailableException.Missing(categoryId));

		// Act
		Results<Ok<List<SubcategoryResponse>>, BadRequestProblem, ConflictProblem> result =
			await _controller.CreateSubcategories(SubcategoryDtoGenerator.GenerateCreateRequestList(2));

		// Assert
		AssertMissingBadRequest(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task UpdateSubcategory_ReturnsConflict_WhenMovedToATrashedCategory()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		UpdateSubcategoryRequest controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequest();
		_mediatorMock.Setup(m => m.Send(It.IsAny<UpdateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ParentCategoryUnavailableException.Trashed(categoryId, "Groceries"));

		// Act
		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result =
			await _controller.UpdateSubcategory(controllerInput.Id, controllerInput);

		// Assert
		AssertTrashedConflict(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task UpdateSubcategory_ReturnsBadRequest_WhenMovedToAMissingCategory()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		UpdateSubcategoryRequest controllerInput = SubcategoryDtoGenerator.GenerateUpdateRequest();
		_mediatorMock.Setup(m => m.Send(It.IsAny<UpdateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ParentCategoryUnavailableException.Missing(categoryId));

		// Act
		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result =
			await _controller.UpdateSubcategory(controllerInput.Id, controllerInput);

		// Assert
		AssertMissingBadRequest(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task UpdateSubcategories_ReturnsConflict_WhenAnyIsMovedToATrashedCategory()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.IsAny<UpdateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ParentCategoryUnavailableException.Trashed(categoryId, "Groceries"));

		// Act
		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result =
			await _controller.UpdateSubcategories(SubcategoryDtoGenerator.GenerateUpdateRequestList(2));

		// Assert
		AssertTrashedConflict(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task UpdateSubcategories_ReturnsBadRequest_WhenAnyIsMovedToAMissingCategory()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		_mediatorMock.Setup(m => m.Send(It.IsAny<UpdateSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ParentCategoryUnavailableException.Missing(categoryId));

		// Act
		Results<NoContent, NotFound, BadRequestProblem, ConflictProblem> result =
			await _controller.UpdateSubcategories(SubcategoryDtoGenerator.GenerateUpdateRequestList(2));

		// Assert
		AssertMissingBadRequest(result.Result, categoryId);
		_notifierMock.VerifyNoOtherCalls();
	}

	private static void AssertTrashedConflict(IResult result, Guid categoryId)
	{
		ConflictProblem conflict = Assert.IsType<ConflictProblem>(result);
		conflict.Value!.Status.Should().Be(StatusCodes.Status409Conflict);
		conflict.Value.Detail.Should().Be("Category 'Groceries' is in the trash. Restore it first, or choose another category.");
		conflict.Value.Extensions["categoryId"].Should().Be(categoryId);
	}

	private static void AssertMissingBadRequest(IResult result, Guid categoryId)
	{
		BadRequestProblem badRequest = Assert.IsType<BadRequestProblem>(result);
		badRequest.Value!.Status.Should().Be(StatusCodes.Status400BadRequest);
		badRequest.Value.Detail.Should().Be($"Category {categoryId} does not exist.");
	}
}
