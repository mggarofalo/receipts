using System.Text.Json;
using API.Authentication;
using API.Generated.Dtos;
using Application.Interfaces.Services;
using Application.Models;
using Asp.Versioning;
using Common;
using Infrastructure.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace API.Controllers;

[ApiVersion("1.0")]
[ApiController]
[Route("api/users")]
[Authorize(Policy = AuthPolicies.RequireAdmin)]
public class UsersController(
	IUserService userService,
	UserManager<ApplicationUser> userManager,
	IAuthAuditService authAuditService,
	IApiKeyService apiKeyService,
	ILogger<UsersController> logger,
	IRoleManagementService roleManagementService,
	ILiveConnectionRevoker liveConnections,
	TimeProvider timeProvider) : ControllerBase
{
	[HttpGet]
	[EndpointSummary("List all users with their roles")]
	public async Task<Results<Ok<UserListResponse>, BadRequestProblem>> ListUsers(
		[FromQuery] int offset = 0,
		[FromQuery] int limit = 50,
		[FromQuery] string? sortBy = null,
		[FromQuery] string? sortDirection = null)
	{
		if (PageRequest.Validate(offset, limit, sortBy, sortDirection, SortableColumns.User) is { } problem)
		{
			return problem;
		}

		SortParams sort = new(sortBy, sortDirection);
		PagedResult<UserSummary> result = await userService.ListUsersAsync(offset, limit, sort);

		List<UserSummaryResponse> items = result.Data.Select(MapToResponse).ToList();

		return TypedResults.Ok(new UserListResponse
		{
			Data = items,
			Total = result.Total,
			Offset = result.Offset,
			Limit = result.Limit,
		});
	}

	[HttpGet("{userId}")]
	[EndpointSummary("Get a user by ID")]
	public async Task<Results<Ok<UserSummaryResponse>, NotFound>> GetUser(string userId)
	{
		ApplicationUser? user = await userManager.FindByIdAsync(userId);
		if (user is null)
		{
			return TypedResults.NotFound();
		}

		IList<string> roles = await userManager.GetRolesAsync(user);

		return TypedResults.Ok(new UserSummaryResponse
		{
			Id = user.Id,
			Email = user.Email ?? "",
			FirstName = user.FirstName,
			LastName = user.LastName,
			Roles = [.. roles],
			IsDisabled = user.IsDisabled,
			CreatedAt = user.CreatedAt,
			LastLoginAt = user.LastLoginAt,
		});
	}

	[HttpPost]
	[EndpointSummary("Create a new user (admin only)")]
	public async Task<Results<Ok<UserSummaryResponse>, BadRequestProblem>> CreateUser([FromBody] CreateUserRequest request)
	{
		ApplicationUser user = new()
		{
			UserName = request.Email,
			Email = request.Email,
			FirstName = request.FirstName,
			LastName = request.LastName,
			MustResetPassword = true,
			CreatedAt = timeProvider.GetUtcNow(),
		};

		IdentityResult result = await userManager.CreateAsync(user, request.Password);
		if (!result.Succeeded)
		{
			return ApiProblem.BadRequest(result.Errors.Select(e => e.Description));
		}

		IdentityResult roleResult = await userManager.AddToRoleAsync(user, request.Role);
		if (!roleResult.Succeeded)
		{
			return ApiProblem.BadRequest(roleResult.Errors.Select(e => e.Description));
		}

		await LogAuthEventAsync(nameof(AuthEventType.UserRegistered), user.Id, user.Email);

		return TypedResults.Ok(new UserSummaryResponse
		{
			Id = user.Id,
			Email = user.Email!,
			FirstName = user.FirstName,
			LastName = user.LastName,
			Roles = [request.Role],
			IsDisabled = false,
			CreatedAt = user.CreatedAt,
			LastLoginAt = null,
		});
	}

	[HttpPut("{userId}")]
	[EndpointSummary("Update a user (admin only)")]
	public async Task<Results<NoContent, NotFound, BadRequestProblem, ConflictProblem>> UpdateUser(string userId, [FromBody] UpdateUserRequest request)
	{
		string? actorId = RoleChangeActor.GetSubject(User);
		if (actorId is null)
		{
			return ApiProblem.BadRequest(RoleChangeActor.InvalidCredentials);
		}

		UserProfileUpdate profile = new(request.Email, request.FirstName, request.LastName, request.IsDisabled);
		// Without a role, the edit leaves the user's roles alone; the role routes change them one at a time.
		RoleChangeResult result = request.Role is null
			? await roleManagementService.UpdateProfileAsync(userId, actorId, profile, HttpContext.RequestAborted)
			: await roleManagementService.ChangeAsync(
				userId, actorId,
				RoleChangeMode.Replace, [request.Role],
				profile,
				HttpContext.RequestAborted);
		if (result.DisabledAccount)
		{
			await LogAuthEventAsync(nameof(AuthEventType.AccountDisabled), userId, request.Email);
		}
		else if (result.EnabledAccount)
		{
			await LogAuthEventAsync(nameof(AuthEventType.AccountEnabled), userId, request.Email);
		}
		return RoleChangeResponse.From(result);
	}

	[HttpDelete("{userId}")]
	[EndpointSummary("Deactivate a user (admin only)")]
	public async Task<Results<NoContent, NotFound, BadRequestProblem, ConflictProblem>> DeactivateUser(string userId)
	{
		string? actorId = RoleChangeActor.GetSubject(User);
		if (actorId is null)
		{
			return ApiProblem.BadRequest(RoleChangeActor.InvalidCredentials);
		}

		// Same transition, and so the same side effects, as disabling through UpdateUser.
		RoleChangeResult result = await roleManagementService.DeactivateAsync(userId, actorId, HttpContext.RequestAborted);
		if (result.DisabledAccount)
		{
			ApplicationUser? user = await userManager.FindByIdAsync(userId);
			await LogAuthEventAsync(nameof(AuthEventType.AccountDisabled), userId, user?.Email);
		}
		return RoleChangeResponse.From(result);
	}

	[HttpPost("{userId}/reset-password")]
	[EndpointSummary("Reset a user's password (admin only)")]
	public async Task<Results<NoContent, NotFound, BadRequestProblem>> AdminResetPassword(string userId, [FromBody] AdminResetPasswordRequest request)
	{
		ApplicationUser? user = await userManager.FindByIdAsync(userId);
		if (user is null)
		{
			return TypedResults.NotFound();
		}

		// Check the password before touching the account, so a rejected one leaves the old password working.
		List<IdentityError> rejections = [];
		foreach (IPasswordValidator<ApplicationUser> validator in userManager.PasswordValidators)
		{
			IdentityResult check = await validator.ValidateAsync(userManager, user, request.NewPassword);
			rejections.AddRange(check.Errors);
		}
		if (rejections.Count > 0)
		{
			return ApiProblem.BadRequest(rejections.Select(e => e.Description));
		}

		// One save: the new password, the forced change and the cleared session land with a new security stamp,
		// so JWT access tokens minted under the old password fail per-request revalidation (RECEIPTS-800).
		user.PasswordHash = userManager.PasswordHasher.HashPassword(user, request.NewPassword);
		user.MustResetPassword = true;
		user.RefreshToken = null;
		user.RefreshTokenExpiresAt = null;
		IdentityResult saved = await userManager.UpdateSecurityStampAsync(user);
		if (!saved.Succeeded)
		{
			return ApiProblem.BadRequest(saved.Errors.Select(e => e.Description));
		}
		liveConnections.RevokeUser(user.Id);

		// Force-resetting a password invalidates the old credential; revoke API keys too so
		// they cannot be used to bypass the reset (defense in depth, RECEIPTS-757).
		await apiKeyService.RevokeAllForUserAsync(user.Id);

		await LogAuthEventAsync(nameof(AuthEventType.PasswordChanged), user.Id, user.Email);

		return TypedResults.NoContent();
	}

	private static UserSummaryResponse MapToResponse(UserSummary user) => new()
	{
		Id = user.Id,
		Email = user.Email,
		FirstName = user.FirstName,
		LastName = user.LastName,
		Roles = [.. user.Roles],
		IsDisabled = user.IsDisabled,
		CreatedAt = user.CreatedAt,
		LastLoginAt = user.LastLoginAt,
	};

	private async Task LogAuthEventAsync(string eventType, string? userId, string? username)
	{
		try
		{
			await authAuditService.LogAsync(new Application.Interfaces.Services.AuthAuditEntryDto(
				Guid.NewGuid(),
				eventType,
				userId,
				null,
				username,
				true,
				null,
				HttpContext.Connection.RemoteIpAddress?.ToString(),
				Request.Headers.UserAgent.ToString(),
				timeProvider.GetUtcNow(),
				RoleChangeActor.GetSubject(User) is string actorId ? JsonSerializer.Serialize(new { actorUserId = actorId }) : null));
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to log auth audit event {EventType}", eventType);
		}
	}
}
