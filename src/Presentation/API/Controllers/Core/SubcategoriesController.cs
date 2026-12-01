using API.Generated.Dtos;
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
using Asp.Versioning;
using Domain.Core;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace API.Controllers.Core;

[ApiVersion("1.0")]
[ApiController]
[Route("api/subcategories")]
[Authorize]
public class SubcategoriesController(IMediator mediator, SubcategoryMapper mapper, ILogger<SubcategoriesController> logger, IEntityChangeNotifier notifier) : ControllerBase
{
	public const string RouteGetById = "{id}";
	public const string RouteGetAll = "";
	public const string RouteCreate = "";
	public const string RouteCreateBatch = "batch";
	public const string RouteUpdate = "{id}";
	public const string RouteUpdateBatch = "batch";
	public const string RouteDelete = "{id}";
	public const string RouteGetDeleted = "deleted";
	public const string RouteRestore = "{id}/restore";

	[HttpGet(RouteGetById)]
	[EndpointSummary("Get a subcategory by ID")]
	[EndpointDescription("Returns a single subcategory matching the provided GUID.")]
	public async Task<Results<Ok<SubcategoryResponse>, NotFound>> GetSubcategoryById([FromRoute] Guid id, CancellationToken cancellationToken = default)
	{
		GetSubcategoryByIdQuery query = new(id);
		Subcategory? result = await mediator.Send(query, cancellationToken);

		if (result == null)
		{
			logger.LogWarning("Subcategory {Id} not found", id);
			return TypedResults.NotFound();
		}

		SubcategoryResponse model = mapper.ToResponse(result);
		return TypedResults.Ok(model);
	}

	[HttpGet(RouteGetAll)]
	[EndpointSummary("Get all subcategories")]
	public async Task<Results<Ok<SubcategoryListResponse>, BadRequestProblem>> GetAllSubcategories([FromQuery] Guid? categoryId = null, [FromQuery] bool? isActive = null, [FromQuery] string? q = null, [FromQuery] int offset = 0, [FromQuery] int limit = 50, [FromQuery] string? sortBy = null, [FromQuery] string? sortDirection = null, CancellationToken cancellationToken = default)
	{
		if (PageRequest.Validate(offset, limit, sortBy, sortDirection, SortableColumns.Subcategory) is { } problem)
		{
			return problem;
		}

		SortParams sort = new(sortBy, sortDirection);

		if (categoryId.HasValue)
		{
			GetSubcategoriesByCategoryIdQuery byCategoryQuery = new(categoryId.Value, offset, limit, sort, isActive, q);
			PagedResult<Subcategory> byCategoryResult = await mediator.Send(byCategoryQuery, cancellationToken);

			return TypedResults.Ok(new SubcategoryListResponse
			{
				Data = [.. byCategoryResult.Data.Select(mapper.ToResponse)],
				Total = byCategoryResult.Total,
				Offset = byCategoryResult.Offset,
				Limit = byCategoryResult.Limit,
			});
		}

		GetAllSubcategoriesQuery query = new(offset, limit, sort, isActive, q);
		PagedResult<Subcategory> result = await mediator.Send(query, cancellationToken);

		return TypedResults.Ok(new SubcategoryListResponse
		{
			Data = [.. result.Data.Select(mapper.ToResponse)],
			Total = result.Total,
			Offset = result.Offset,
			Limit = result.Limit,
		});
	}

	[HttpGet(RouteGetDeleted)]
	[EndpointSummary("Get all soft-deleted subcategories")]
	[EndpointDescription("Returns all subcategories that have been soft-deleted.")]
	public async Task<Results<Ok<SubcategoryListResponse>, BadRequestProblem>> GetDeletedSubcategories([FromQuery] int offset = 0, [FromQuery] int limit = 50, [FromQuery] string? sortBy = null, [FromQuery] string? sortDirection = null, CancellationToken cancellationToken = default)
	{
		if (PageRequest.Validate(offset, limit, sortBy, sortDirection, SortableColumns.Subcategory) is { } problem)
		{
			return problem;
		}

		SortParams sort = new(sortBy, sortDirection);
		GetDeletedSubcategoriesQuery query = new(offset, limit, sort);
		PagedResult<Subcategory> result = await mediator.Send(query, cancellationToken);

		return TypedResults.Ok(new SubcategoryListResponse
		{
			Data = [.. result.Data.Select(mapper.ToResponse)],
			Total = result.Total,
			Offset = result.Offset,
			Limit = result.Limit,
		});
	}

	[HttpPost(RouteCreate)]
	[EndpointSummary("Create a single subcategory")]
	[EndpointDescription("Creates a subcategory. Returns 400 when its category does not exist, and 409 Conflict while its category is in the trash (restore the category first).")]
	public async Task<Results<Ok<SubcategoryResponse>, BadRequestProblem, ConflictProblem>> CreateSubcategory([FromBody] CreateSubcategoryRequest model, CancellationToken cancellationToken = default)
	{
		CreateSubcategoryCommand command = new([mapper.ToDomain(model)]);
		List<Subcategory> subcategories;
		try
		{
			subcategories = await mediator.Send(command, cancellationToken);
		}
		catch (ParentCategoryUnavailableException ex) when (ex.Status == StatusCodes.Status409Conflict)
		{
			return ApiProblem.Conflict(ex);
		}
		catch (ParentCategoryUnavailableException ex)
		{
			return ApiProblem.BadRequest(ex);
		}
		await notifier.NotifyCreated(CommittedEntityType.Subcategory, subcategories[0].Id);
		return TypedResults.Ok(mapper.ToResponse(subcategories[0]));
	}

	[HttpPost(RouteCreateBatch)]
	[EndpointSummary("Create subcategories in batch")]
	[EndpointDescription("Creates subcategories in one transaction. Returns 400 when any category does not exist, and 409 Conflict while any category is in the trash; nothing is created then.")]
	public async Task<Results<Ok<List<SubcategoryResponse>>, BadRequestProblem, ConflictProblem>> CreateSubcategories([FromBody] List<CreateSubcategoryRequest> models, CancellationToken cancellationToken = default)
	{
		CreateSubcategoryCommand command = new([.. models.Select(mapper.ToDomain)]);
		List<Subcategory> subcategories;
		try
		{
			subcategories = await mediator.Send(command, cancellationToken);
		}
		catch (ParentCategoryUnavailableException ex) when (ex.Status == StatusCodes.Status409Conflict)
		{
			return ApiProblem.Conflict(ex);
		}
		catch (ParentCategoryUnavailableException ex)
		{
			return ApiProblem.BadRequest(ex);
		}
		await notifier.NotifyBulkChanged(CommittedEntityType.Subcategory, CommittedChangeType.Created, subcategories.Select(s => s.Id));
		return TypedResults.Ok(subcategories.Select(mapper.ToResponse).ToList());
	}

	[HttpPut(RouteUpdate)]
	[EndpointSummary("Update a single subcategory")]
	[EndpointDescription("Updates a subcategory. Moving it to a category that does not exist returns 400; moving it to a category in the trash returns 409 Conflict.")]
	public async Task<Results<NoContent, NotFound, BadRequestProblem, ConflictProblem>> UpdateSubcategory([FromRoute] Guid id, [FromBody] UpdateSubcategoryRequest model, CancellationToken cancellationToken = default)
	{
		// Route id is authoritative; ignore any mismatched body id (RECEIPTS-793).
		model.Id = id;
		UpdateSubcategoryCommand command = new([mapper.ToDomain(model)]);
		bool result;
		try
		{
			result = await mediator.Send(command, cancellationToken);
		}
		catch (ParentCategoryUnavailableException ex) when (ex.Status == StatusCodes.Status409Conflict)
		{
			return ApiProblem.Conflict(ex);
		}
		catch (ParentCategoryUnavailableException ex)
		{
			return ApiProblem.BadRequest(ex);
		}

		if (!result)
		{
			logger.LogWarning("Subcategory {Id} not found for update", id);
			return TypedResults.NotFound();
		}

		await notifier.NotifyUpdated(CommittedEntityType.Subcategory, id);
		return TypedResults.NoContent();
	}

	[HttpPut(RouteUpdateBatch)]
	[EndpointSummary("Update subcategories in batch")]
	[EndpointDescription("Updates subcategories in one transaction. Moving any to a category that does not exist returns 400; moving any to a category in the trash returns 409 Conflict; nothing is updated then.")]
	public async Task<Results<NoContent, NotFound, BadRequestProblem, ConflictProblem>> UpdateSubcategories([FromBody] List<UpdateSubcategoryRequest> models, CancellationToken cancellationToken = default)
	{
		UpdateSubcategoryCommand command = new([.. models.Select(mapper.ToDomain)]);
		bool result;
		try
		{
			result = await mediator.Send(command, cancellationToken);
		}
		catch (ParentCategoryUnavailableException ex) when (ex.Status == StatusCodes.Status409Conflict)
		{
			return ApiProblem.Conflict(ex);
		}
		catch (ParentCategoryUnavailableException ex)
		{
			return ApiProblem.BadRequest(ex);
		}

		if (!result)
		{
			logger.LogWarning("Subcategories batch update failed — not found");
			return TypedResults.NotFound();
		}

		await notifier.NotifyBulkChanged(CommittedEntityType.Subcategory, CommittedChangeType.Updated, models.Select(m => m.Id));
		return TypedResults.NoContent();
	}

	[HttpDelete(RouteDelete)]
	[EndpointSummary("Soft-delete a subcategory")]
	[EndpointDescription("Soft-deletes a subcategory. Returns 409 Conflict if receipt items, including trash, use its current parent category name and subcategory name. Historical labels are unchanged.")]
	public async Task<Results<NoContent, NotFound, ConflictProblem>> DeleteSubcategory([FromRoute] Guid id, CancellationToken cancellationToken = default)
	{
		Subcategory? subcategory = await mediator.Send(new GetSubcategoryByIdQuery(id), cancellationToken);
		if (subcategory == null)
		{
			logger.LogWarning("Subcategory {Id} not found for deletion", id);
			return TypedResults.NotFound();
		}

		DeleteSubcategoryCommand command = new([id]);
		try
		{
			await mediator.Send(command, cancellationToken);
		}
		catch (ResourceInUseException ex)
		{
			// The count and the sample of affected receipts ride as ProblemDetails extensions,
			// which serialise at the top level of the body, where the client reads them.
			logger.LogWarning("Subcategory {Id} cannot be deleted — {Detail}", id, ex.Message);
			return ApiProblem.Conflict(ex);
		}

		await notifier.NotifyDeleted(CommittedEntityType.Subcategory, id);
		return TypedResults.NoContent();
	}

	[HttpPost(RouteRestore)]
	[EndpointSummary("Restore a soft-deleted subcategory")]
	[EndpointDescription("Restores a previously soft-deleted subcategory by clearing its DeletedAt timestamp. Returns 409 Conflict while its parent category is in the trash (restore the category first), or when an active subcategory in the same category already has its name.")]
	public async Task<Results<NoContent, NotFound, ConflictProblem>> RestoreSubcategory([FromRoute] Guid id, CancellationToken cancellationToken = default)
	{
		RestoreSubcategoryCommand command = new(id);
		bool result;
		try
		{
			result = await mediator.Send(command, cancellationToken);
		}
		catch (RestoreBlockedException ex)
		{
			// The parent's id rides as a ProblemDetails extension so a client can offer to restore it.
			logger.LogWarning("Subcategory {Id} cannot be restored — {Detail}", id, ex.Message);
			return ApiProblem.Conflict(ex);
		}

		if (!result)
		{
			logger.LogWarning("Subcategory {Id} not found or not deleted for restore", id);
			return TypedResults.NotFound();
		}

		await notifier.NotifyUpdated(CommittedEntityType.Subcategory, id);
		return TypedResults.NoContent();
	}
}
