using API.Authentication;
using Application.Interfaces.Services;
using Application.Models;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using GeneratedDtos = API.Generated.Dtos;

namespace API.Controllers;

[ApiVersion("1.0")]
[ApiController]
[Route("api/auth/audit")]
[Authorize]
public class AuthAuditController(IAuthAuditService authAuditService) : ControllerBase
{
	[HttpGet("me")]
	public async Task<Results<Ok<GeneratedDtos.AuthAuditListResponse>, BadRequestProblem, UnauthorizedHttpResult>> GetMyAuditLog(
		[FromQuery] int offset = 0,
		[FromQuery] int limit = 50,
		[FromQuery] string? sortBy = null,
		[FromQuery] string? sortDirection = null,
		CancellationToken cancellationToken = default)
	{
		if (PageRequest.ValidateWindow(offset, limit, offsetWording: PageRequest.OffsetWording.NonNegative) is { } windowProblem)
		{
			return windowProblem;
		}

		string? userId = User.FindUserId();
		if (userId is null)
		{
			return TypedResults.Unauthorized();
		}

		if (PageRequest.ValidateSort(sortBy, sortDirection, SortableColumns.AuthAudit) is { } sortProblem)
		{
			return sortProblem;
		}

		SortParams sort = new(sortBy, sortDirection);
		PagedResult<AuthAuditEntryDto> result = await authAuditService.GetMyAuditLogAsync(userId, offset, limit, sort, cancellationToken);
		return TypedResults.Ok(ToListResponse(result));
	}

	[HttpGet("recent")]
	[Authorize(Policy = AuthPolicies.RequireAdmin)]
	public async Task<Results<Ok<GeneratedDtos.AuthAuditListResponse>, BadRequestProblem>> GetRecent(
		[FromQuery] int offset = 0,
		[FromQuery] int limit = 50,
		[FromQuery] string? sortBy = null,
		[FromQuery] string? sortDirection = null,
		CancellationToken cancellationToken = default)
	{
		if (PageRequest.Validate(offset, limit, sortBy, sortDirection, SortableColumns.AuthAudit, offsetWording: PageRequest.OffsetWording.NonNegative) is { } problem)
		{
			return problem;
		}

		SortParams sort = new(sortBy, sortDirection);
		PagedResult<AuthAuditEntryDto> result = await authAuditService.GetRecentAsync(offset, limit, sort, cancellationToken);
		return TypedResults.Ok(ToListResponse(result));
	}

	[HttpGet("failed")]
	[Authorize(Policy = AuthPolicies.RequireAdmin)]
	public async Task<Results<Ok<GeneratedDtos.AuthAuditListResponse>, BadRequestProblem>> GetFailed(
		[FromQuery] int offset = 0,
		[FromQuery] int limit = 50,
		[FromQuery] string? sortBy = null,
		[FromQuery] string? sortDirection = null,
		CancellationToken cancellationToken = default)
	{
		if (PageRequest.Validate(offset, limit, sortBy, sortDirection, SortableColumns.AuthAudit, offsetWording: PageRequest.OffsetWording.NonNegative) is { } problem)
		{
			return problem;
		}

		SortParams sort = new(sortBy, sortDirection);
		PagedResult<AuthAuditEntryDto> result = await authAuditService.GetFailedAttemptsAsync(offset, limit, sort, cancellationToken);
		return TypedResults.Ok(ToListResponse(result));
	}

	private static GeneratedDtos.AuthAuditListResponse ToListResponse(PagedResult<AuthAuditEntryDto> result) => new()
	{
		Data = [.. result.Data.Select(d => new GeneratedDtos.AuthAuditEntryDto
		{
			Id = d.Id,
			EventType = d.EventType,
			UserId = d.UserId,
			ApiKeyId = d.ApiKeyId,
			Username = d.Username,
			Success = d.Success,
			FailureReason = d.FailureReason,
			IpAddress = d.IpAddress,
			UserAgent = d.UserAgent,
			Timestamp = d.Timestamp,
			MetadataJson = d.MetadataJson,
		})],
		Total = result.Total,
		Offset = result.Offset,
		Limit = result.Limit,
	};
}
