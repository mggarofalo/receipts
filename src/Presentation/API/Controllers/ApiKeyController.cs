using System.Text.Json;
using API.Authentication;
using API.Generated.Dtos;
using Application.Interfaces.Services;
using Asp.Versioning;
using Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace API.Controllers;

[ApiVersion("1.0")]
[ApiController]
[Route("api/apikeys")]
[Produces("application/json")]
[Authorize]
[EnableRateLimiting("api-key")]
public class ApiKeyController(
	IApiKeyService apiKeyService,
	IAuthAuditService authAuditService,
	ILogger<ApiKeyController> logger,
	TimeProvider timeProvider) : ControllerBase
{
	[HttpGet]
	[EndpointSummary("Get all API keys for the authenticated user")]
	public async Task<Results<Ok<List<ApiKeyResponse>>, UnauthorizedHttpResult>> GetApiKeys()
	{
		string? userId = User.FindUserId();
		if (userId is null)
		{
			return TypedResults.Unauthorized();
		}

		IReadOnlyList<ApiKeyInfo> keys = await apiKeyService.GetApiKeysForUserAsync(userId);
		List<ApiKeyResponse> response = [.. keys.Select(k => new ApiKeyResponse
		{
			Id = k.Id,
			Name = k.Name,
			CreatedAt = k.CreatedAt,
			LastUsedAt = k.LastUsedAt,
			ExpiresAt = k.ExpiresAt,
			IsRevoked = k.IsRevoked,
			BypassRateLimit = k.BypassRateLimit,
		})];

		return TypedResults.Ok(response);
	}

	[HttpPost]
	[EndpointSummary("Create a new API key")]
	public async Task<Results<Ok<CreateApiKeyResponse>, UnauthorizedHttpResult, ForbidHttpResult>> CreateApiKey([FromBody] CreateApiKeyRequest request)
	{
		string? userId = User.FindUserId();
		if (userId is null)
		{
			return TypedResults.Unauthorized();
		}

		bool bypassRateLimit = request.BypassRateLimit;
		if (bypassRateLimit && !User.IsInRole(AppRoles.Admin))
		{
			return TypedResults.Forbid();
		}

		CreateApiKeyResult created = await apiKeyService.CreateApiKeyAsync(userId, request.Name, request.ExpiresAt, bypassRateLimit);

		await LogAuthEventAsync(nameof(AuthEventType.ApiKeyCreated), userId, null, true, null, created.Id,
			JsonSerializer.Serialize(new { bypassRateLimit }));

		return TypedResults.Ok(new CreateApiKeyResponse
		{
			Id = created.Id,
			Name = request.Name,
			RawKey = created.RawKey,
			CreatedAt = created.CreatedAt,
			ExpiresAt = request.ExpiresAt,
			BypassRateLimit = bypassRateLimit,
		});
	}

	[HttpDelete("{id}")]
	[EndpointSummary("Revoke an API key")]
	public async Task<Results<NoContent, UnauthorizedHttpResult>> RevokeApiKey([FromRoute] Guid id)
	{
		string? userId = User.FindUserId();
		if (userId is null)
		{
			return TypedResults.Unauthorized();
		}

		await apiKeyService.RevokeApiKeyAsync(id, userId);
		await LogAuthEventAsync(nameof(AuthEventType.ApiKeyRevoked), userId, null, true, null, id);
		return TypedResults.NoContent();
	}

	private async Task LogAuthEventAsync(string eventType, string? userId, string? username, bool success, string? failureReason = null, Guid? apiKeyId = null, string? metadataJson = null)
	{
		try
		{
			await authAuditService.LogAsync(new Application.Interfaces.Services.AuthAuditEntryDto(
				Guid.NewGuid(),
				eventType,
				userId,
				apiKeyId,
				username,
				success,
				failureReason,
				HttpContext.Connection.RemoteIpAddress?.ToString(),
				Request.Headers.UserAgent.ToString(),
				timeProvider.GetUtcNow(),
				metadataJson));
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to log auth audit event {EventType}", eventType);
		}
	}
}
