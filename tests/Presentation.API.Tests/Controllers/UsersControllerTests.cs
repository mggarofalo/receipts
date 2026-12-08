using System.Security.Claims;
using API.Authentication;
using API.Controllers;
using API.Generated.Dtos;
using API.Http;
using Application.Interfaces.Services;
using Application.Models;
using Common;
using FluentAssertions;
using Infrastructure.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace Presentation.API.Tests.Controllers;

public class UsersControllerTests
{
	private readonly Mock<UserManager<ApplicationUser>> _userManagerMock;
	private readonly Mock<IUserService> _userServiceMock;
	private readonly Mock<IAuthAuditService> _authAuditServiceMock;
	private readonly Mock<IApiKeyService> _apiKeyServiceMock;
	private readonly Mock<ILogger<UsersController>> _loggerMock;
	private readonly Mock<IRoleManagementService> _roleManagementServiceMock = new();
	private readonly Mock<ILiveConnectionRevoker> _liveConnectionsMock = new();
	private readonly UsersController _controller;

	public UsersControllerTests()
	{
		Mock<IUserStore<ApplicationUser>> userStoreMock = new();
		_userManagerMock = new Mock<UserManager<ApplicationUser>>(
			userStoreMock.Object,
			new Mock<IOptions<IdentityOptions>>().Object,
			new Mock<IPasswordHasher<ApplicationUser>>().Object,
			Array.Empty<IUserValidator<ApplicationUser>>(),
			Array.Empty<IPasswordValidator<ApplicationUser>>(),
			new Mock<ILookupNormalizer>().Object,
			new Mock<IdentityErrorDescriber>().Object,
			new Mock<IServiceProvider>().Object,
			new Mock<ILogger<UserManager<ApplicationUser>>>().Object);

		_userServiceMock = new Mock<IUserService>();
		_authAuditServiceMock = new Mock<IAuthAuditService>();
		_apiKeyServiceMock = new Mock<IApiKeyService>();
		_loggerMock = ControllerTestHelpers.GetLoggerMock<UsersController>();

		_controller = new UsersController(
			_userServiceMock.Object,
			_userManagerMock.Object,
			_authAuditServiceMock.Object,
			_apiKeyServiceMock.Object,
			_loggerMock.Object,
			_roleManagementServiceMock.Object,
			_liveConnectionsMock.Object,
			TimeProvider.System);

		_controller.ControllerContext = new ControllerContext
		{
			HttpContext = new DefaultHttpContext()
		};
		SetupUserClaims("admin-1");
	}

	private void SetupUserClaims(string userId)
	{
		List<Claim> claims = [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, "Admin")];
		ClaimsIdentity identity = new(claims, "TestAuth");
		ClaimsPrincipal principal = new(identity);
		_controller.ControllerContext.HttpContext.User = principal;
	}

	private static ApplicationUser CreateTestUser(string id = "user-123", string email = "test@example.com")
	{
		return new ApplicationUser
		{
			Id = id,
			Email = email,
			UserName = email,
			FirstName = "Test",
			LastName = "User",
			CreatedAt = DateTimeOffset.UtcNow,
		};
	}

	// ── ListUsers ───────────────────────────────────────────

	[Theory]
	[InlineData(-1, 50)]
	[InlineData(-100, 50)]
	public async Task ListUsers_ReturnsBadRequest_WhenOffsetIsNegative(int offset, int limit)
	{
		Results<Ok<UserListResponse>, BadRequestProblem> result = await _controller.ListUsers(offset, limit, null, null);

		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("offset must be >= 0");
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(0, -1)]
	[InlineData(0, 501)]
	public async Task ListUsers_ReturnsBadRequest_WhenLimitIsOutOfRange(int offset, int limit)
	{
		Results<Ok<UserListResponse>, BadRequestProblem> result = await _controller.ListUsers(offset, limit, null, null);

		BadRequestProblem badRequestResult = Assert.IsType<BadRequestProblem>(result.Result);
		badRequestResult.Value!.Detail.Should().Be("limit must be between 1 and 500");
	}

	[Fact]
	public async Task ListUsers_ReturnsOk_WithUserList()
	{
		List<UserSummary> users =
		[
			new("u1", "a@b.com", "A", "B", ["Admin"], false, DateTimeOffset.UtcNow, null),
			new("u2", "c@d.com", "C", "D", ["User"], false, DateTimeOffset.UtcNow, null),
		];
		_userServiceMock.Setup(s => s.ListUsersAsync(0, 50, It.IsAny<SortParams>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<UserSummary>(users, 2, 0, 50));

		Results<Ok<UserListResponse>, BadRequestProblem> rawResult = await _controller.ListUsers(0, 50, null, null);

		Ok<UserListResponse> result = Assert.IsType<Ok<UserListResponse>>(rawResult.Result);
		UserListResponse response = result.Value!;
		response.Data.Should().HaveCount(2);
		response.Total.Should().Be(2);
	}

	// ── GetUser ─────────────────────────────────────────────

	[Fact]
	public async Task GetUser_ReturnsOk_WhenUserExists()
	{
		ApplicationUser user = CreateTestUser();
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "Admin" });

		Results<Ok<UserSummaryResponse>, NotFound> result = await _controller.GetUser(user.Id);

		Ok<UserSummaryResponse> okResult = Assert.IsType<Ok<UserSummaryResponse>>(result.Result);
		okResult.Value!.Email.Should().Be(user.Email);
	}

	[Fact]
	public async Task GetUser_ReturnsNotFound_WhenUserDoesNotExist()
	{
		_userManagerMock.Setup(m => m.FindByIdAsync("missing")).ReturnsAsync((ApplicationUser?)null);

		Results<Ok<UserSummaryResponse>, NotFound> result = await _controller.GetUser("missing");

		Assert.IsType<NotFound>(result.Result);
	}

	// ── CreateUser ──────────────────────────────────────────

	[Fact]
	public async Task CreateUser_ReturnsOk_WhenSuccessful()
	{
		_userManagerMock.Setup(m => m.CreateAsync(It.IsAny<ApplicationUser>(), "Password1!"))
			.ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.AddToRoleAsync(It.IsAny<ApplicationUser>(), "User"))
			.ReturnsAsync(IdentityResult.Success);

		Results<Ok<UserSummaryResponse>, BadRequestProblem> result = await _controller.CreateUser(
			new CreateUserRequest { Email = "new@example.com", Password = "Password1!", FirstName = "New", LastName = "User", Role = "User" });

		Ok<UserSummaryResponse> okResult = Assert.IsType<Ok<UserSummaryResponse>>(result.Result);
		okResult.Value!.Email.Should().Be("new@example.com");
	}

	[Fact]
	public async Task CreateUser_ReturnsBadRequest_WhenCreateFails()
	{
		_userManagerMock.Setup(m => m.CreateAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Password too weak" }));

		Results<Ok<UserSummaryResponse>, BadRequestProblem> result = await _controller.CreateUser(
			new CreateUserRequest { Email = "new@example.com", Password = "weak", FirstName = "New", LastName = "User", Role = "User" });

		BadRequestProblem badRequest = Assert.IsType<BadRequestProblem>(result.Result);
		badRequest.Value!.Detail.Should().Contain("Password too weak");
	}

	[Fact]
	public async Task CreateUser_ReturnsBadRequest_WhenRoleAssignmentFails()
	{
		_userManagerMock.Setup(m => m.CreateAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
			.ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.AddToRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Role not found" }));

		Results<Ok<UserSummaryResponse>, BadRequestProblem> result = await _controller.CreateUser(
			new CreateUserRequest { Email = "new@example.com", Password = "Password1!", FirstName = "New", LastName = "User", Role = "BadRole" });

		BadRequestProblem badRequest = Assert.IsType<BadRequestProblem>(result.Result);
		badRequest.Value!.Detail.Should().Contain("Role not found");
	}

	// Role/profile policy and Identity atomicity are exercised with PostgreSQL in
	// RoleManagementTests. These tests check the controller boundary and key side effect.
	[Fact]
	public async Task UpdateUser_ForwardsActorProfileAndCancellation_AsOneRoleChange()
	{
		SetupUserClaims("admin-1");
		using CancellationTokenSource cancellation = new();
		_controller.HttpContext.RequestAborted = cancellation.Token;
		UserProfileUpdate profile = new("updated@example.com", "Up", "Dated", false);
		_roleManagementServiceMock.Setup(s => s.ChangeAsync("user-123", "admin-1", RoleChangeMode.Replace,
			It.Is<IReadOnlyCollection<string>>(roles => roles.SequenceEqual(new[] { "Admin" })), profile, cancellation.Token))
			.ReturnsAsync(RoleChangeResult.Success);

		var result = await _controller.UpdateUser("user-123", new UpdateUserRequest
		{
			Email = profile.Email,
			FirstName = profile.FirstName,
			LastName = profile.LastName,
			Role = "Admin",
			IsDisabled = false,
		});

		Assert.IsType<NoContent>(result.Result);
		_roleManagementServiceMock.VerifyAll();
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_apiKeyServiceMock.Verify(s => s.RevokeAllForUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task UpdateUser_WithoutRole_UpdatesTheProfileAndLeavesRolesAlone()
	{
		SetupUserClaims("admin-1");
		using CancellationTokenSource cancellation = new();
		_controller.HttpContext.RequestAborted = cancellation.Token;
		UserProfileUpdate profile = new("updated@example.com", "Up", "Dated", false);
		_roleManagementServiceMock.Setup(s => s.UpdateProfileAsync("user-123", "admin-1", profile, cancellation.Token))
			.ReturnsAsync(RoleChangeResult.Success);

		var result = await _controller.UpdateUser("user-123", new UpdateUserRequest
		{
			Email = profile.Email,
			FirstName = profile.FirstName,
			LastName = profile.LastName,
			IsDisabled = false,
		});

		Assert.IsType<NoContent>(result.Result);
		_roleManagementServiceMock.VerifyAll();
		_roleManagementServiceMock.Verify(s => s.ChangeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RoleChangeMode>(),
			It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<UserProfileUpdate>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData(RoleChangeStatus.Success, 204)]
	[InlineData(RoleChangeStatus.NotFound, 404)]
	[InlineData(RoleChangeStatus.Invalid, 400)]
	[InlineData(RoleChangeStatus.Conflict, 409)]
	public async Task UpdateUser_MapsResult_AndLeavesKeyRevocationToRoleManagement(RoleChangeStatus status, int expectedStatus)
	{
		_roleManagementServiceMock.Setup(s => s.ChangeAsync(It.IsAny<string>(), It.IsAny<string>(), RoleChangeMode.Replace,
			It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<UserProfileUpdate>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new RoleChangeResult(status, ["Role update rejected"]));

		var result = await _controller.UpdateUser("user-123", new UpdateUserRequest
		{
			Email = "updated@example.com",
			Role = "User",
			IsDisabled = true,
		});

		((IStatusCodeHttpResult)result.Result).StatusCode.Should().Be(expectedStatus);
		if (status is RoleChangeStatus.Invalid or RoleChangeStatus.Conflict)
		{
			((IValueHttpResult<ProblemDetails>)result.Result).Value!.Detail.Should().Contain("Role update rejected");
		}
		// The disable transaction revokes keys itself; a second revocation here would run outside it.
		_apiKeyServiceMock.Verify(s => s.RevokeAllForUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData("disabled", true, 1, 0)]
	[InlineData("already-disabled", true, 0, 0)]
	[InlineData("enabled", false, 0, 1)]
	[InlineData("already-enabled", false, 0, 0)]
	[InlineData("invalid", true, 0, 0)]
	[InlineData("invalid", false, 0, 0)]
	public async Task UpdateUser_LogsAccountDisabledOrEnabled_ExactlyForTheEdgeTheChangeCrossed(string outcome, bool isDisabled, int expectedDisabledLogs, int expectedEnabledLogs)
	{
		_roleManagementServiceMock.Setup(s => s.ChangeAsync("user-123", "admin-1", RoleChangeMode.Replace,
			It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<UserProfileUpdate>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(Outcome(outcome));

		await _controller.UpdateUser("user-123", new UpdateUserRequest
		{
			Email = "target@example.com",
			Role = "User",
			IsDisabled = isDisabled,
		});

		_authAuditServiceMock.Verify(s => s.LogAsync(
			It.Is<Application.Interfaces.Services.AuthAuditEntryDto>(e => e.EventType == nameof(AuthEventType.AccountDisabled) && e.UserId == "user-123" && e.Username == "target@example.com"),
			It.IsAny<CancellationToken>()), Times.Exactly(expectedDisabledLogs));
		_authAuditServiceMock.Verify(s => s.LogAsync(
			It.Is<Application.Interfaces.Services.AuthAuditEntryDto>(e => e.EventType == nameof(AuthEventType.AccountEnabled) && e.UserId == "user-123" && e.Username == "target@example.com"),
			It.IsAny<CancellationToken>()), Times.Exactly(expectedEnabledLogs));
		_authAuditServiceMock.Verify(s => s.LogAsync(
			It.IsAny<Application.Interfaces.Services.AuthAuditEntryDto>(), It.IsAny<CancellationToken>()), Times.Exactly(expectedDisabledLogs + expectedEnabledLogs));
	}

	// ── DeactivateUser ──────────────────────────────────────

	// Disable side effects and policy are exercised with PostgreSQL in RoleManagementTests.
	[Fact]
	public async Task DeactivateUser_ForwardsActorAndCancellation_ToDeactivate()
	{
		SetupUserClaims("admin-1");
		using CancellationTokenSource cancellation = new();
		_controller.HttpContext.RequestAborted = cancellation.Token;
		_roleManagementServiceMock.Setup(s => s.DeactivateAsync("user-123", "admin-1", cancellation.Token))
			.ReturnsAsync(RoleChangeResult.Success);

		var result = await _controller.DeactivateUser("user-123");

		Assert.IsType<NoContent>(result.Result);
		_roleManagementServiceMock.VerifyAll();
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_userManagerMock.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_apiKeyServiceMock.Verify(s => s.RevokeAllForUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData(RoleChangeStatus.Success, 204)]
	[InlineData(RoleChangeStatus.NotFound, 404)]
	[InlineData(RoleChangeStatus.Invalid, 400)]
	[InlineData(RoleChangeStatus.Conflict, 409)]
	public async Task DeactivateUser_MapsResult(RoleChangeStatus status, int expectedStatus)
	{
		_roleManagementServiceMock.Setup(s => s.DeactivateAsync("user-123", "admin-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(new RoleChangeResult(status, ["Deactivation rejected"]));

		var result = await _controller.DeactivateUser("user-123");

		((IStatusCodeHttpResult)result.Result).StatusCode.Should().Be(expectedStatus);
		if (status is RoleChangeStatus.Invalid or RoleChangeStatus.Conflict)
		{
			((IValueHttpResult<ProblemDetails>)result.Result).Value!.Detail.Should().Contain("Deactivation rejected");
		}
	}

	[Theory]
	[InlineData("disabled", 1)]
	[InlineData("already-disabled", 0)]
	[InlineData("invalid", 0)]
	public async Task DeactivateUser_LogsAccountDisabled_ExactlyWhenTheAccountWasDisabled(string outcome, int expectedLogs)
	{
		ApplicationUser user = CreateTestUser("user-123", "target@example.com");
		_userManagerMock.Setup(m => m.FindByIdAsync("user-123")).ReturnsAsync(user);
		_roleManagementServiceMock.Setup(s => s.DeactivateAsync("user-123", "admin-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(Outcome(outcome));

		await _controller.DeactivateUser("user-123");

		_authAuditServiceMock.Verify(s => s.LogAsync(
			It.Is<Application.Interfaces.Services.AuthAuditEntryDto>(e => e.EventType == nameof(AuthEventType.AccountDisabled) && e.UserId == "user-123" && e.Username == "target@example.com"),
			It.IsAny<CancellationToken>()), Times.Exactly(expectedLogs));
		_authAuditServiceMock.Verify(s => s.LogAsync(
			It.IsAny<Application.Interfaces.Services.AuthAuditEntryDto>(), It.IsAny<CancellationToken>()), Times.Exactly(expectedLogs));
	}

	/// <summary>The service results a disable or enable request can produce, by what happened to the account.</summary>
	private static RoleChangeResult Outcome(string outcome) => outcome switch
	{
		"disabled" => RoleChangeResult.SuccessDisabledAccount,
		"enabled" => RoleChangeResult.SuccessEnabledAccount,
		"invalid" => RoleChangeResult.Invalid("Cannot disable the last enabled Admin."),
		_ => RoleChangeResult.Success,
	};

	[Fact]
	public async Task DeactivateUser_ReturnsBadRequest_WithoutCallingService_WhenActorMissing()
	{
		_controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());

		var result = await _controller.DeactivateUser("user-123");

		BadRequestProblem badRequest = Assert.IsType<BadRequestProblem>(result.Result);
		badRequest.Value!.Detail.Should().Be(RoleChangeActor.InvalidCredentials);
		_roleManagementServiceMock.Verify(s => s.DeactivateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task DeactivateUser_ReturnsBadRequest_WithoutCallingService_WhenActorAmbiguous()
	{
		// A JWT and an API key for different subjects: neither may be used as the actor.
		_controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(
		[
			new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-1"), new Claim(ClaimTypes.Role, "Admin")], "Jwt"),
			new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-123")], "ApiKey"),
		]);

		var result = await _controller.DeactivateUser("user-123");

		BadRequestProblem badRequest = Assert.IsType<BadRequestProblem>(result.Result);
		badRequest.Value!.Detail.Should().Be(RoleChangeActor.InvalidCredentials);
		_roleManagementServiceMock.Verify(s => s.DeactivateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	// ── AdminResetPassword ──────────────────────────────────

	private const string AcceptedPassword = "NewPassword1!";

	private ApplicationUser ArrangeResettableUser()
	{
		ApplicationUser user = CreateTestUser();
		user.PasswordHash = "old-hash";
		user.RefreshToken = "refresh";
		user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(1);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.UpdateSecurityStampAsync(user)).ReturnsAsync(IdentityResult.Success);
		return user;
	}

	private void RejectPassword(string password, string description)
	{
		Mock<IPasswordValidator<ApplicationUser>> validator = new();
		validator.Setup(v => v.ValidateAsync(It.IsAny<UserManager<ApplicationUser>>(), It.IsAny<ApplicationUser>(), It.IsAny<string?>()))
			.ReturnsAsync(IdentityResult.Success);
		validator.Setup(v => v.ValidateAsync(It.IsAny<UserManager<ApplicationUser>>(), It.IsAny<ApplicationUser>(), password))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = description }));
		_userManagerMock.Object.PasswordValidators.Add(validator.Object);
	}

	[Fact]
	public async Task AdminResetPassword_ReturnsNoContent_WhenSuccessful()
	{
		ApplicationUser user = ArrangeResettableUser();

		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.AdminResetPassword(
			user.Id,
			new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		Assert.IsType<NoContent>(result.Result);
	}

	[Fact]
	public async Task AdminResetPassword_SavesPasswordForcedChangeAndClearedSessionInOneStampSave()
	{
		ApplicationUser user = ArrangeResettableUser();
		_userManagerMock.Object.PasswordHasher = new PasswordHasher<ApplicationUser>();
		(string? Hash, bool MustReset, string? RefreshToken)? atSave = null;
		_userManagerMock.Setup(m => m.UpdateSecurityStampAsync(user))
			.Callback(() => atSave = (user.PasswordHash, user.MustResetPassword, user.RefreshToken))
			.ReturnsAsync(IdentityResult.Success);

		await _controller.AdminResetPassword(user.Id, new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		// Access tokens minted under the old password must die immediately (RECEIPTS-800).
		_userManagerMock.Verify(m => m.UpdateSecurityStampAsync(user), Times.Once);
		atSave.Should().NotBeNull();
		atSave!.Value.MustReset.Should().BeTrue();
		atSave.Value.RefreshToken.Should().BeNull();
		new PasswordHasher<ApplicationUser>().VerifyHashedPassword(user, atSave.Value.Hash!, AcceptedPassword)
			.Should().NotBe(PasswordVerificationResult.Failed);
		_userManagerMock.Verify(m => m.RemovePasswordAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_userManagerMock.Verify(m => m.AddPasswordAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
	}

	[Fact]
	public async Task AdminResetPassword_RevokesAllApiKeys_WhenSuccessful()
	{
		ApplicationUser user = ArrangeResettableUser();

		await _controller.AdminResetPassword(user.Id, new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		_apiKeyServiceMock.Verify(s => s.RevokeAllForUserAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task AdminResetPassword_RecordsTheActingAdmin()
	{
		ApplicationUser user = ArrangeResettableUser();

		await _controller.AdminResetPassword(user.Id, new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		_authAuditServiceMock.Verify(s => s.LogAsync(
			It.Is<Application.Interfaces.Services.AuthAuditEntryDto>(e => e.EventType == nameof(AuthEventType.PasswordChanged) && e.UserId == user.Id
				&& e.MetadataJson == "{\"actorUserId\":\"admin-1\"}"),
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task AdminResetPassword_ClosesOnlyThatUsersLiveConnections_AfterRotatingTheStamp()
	{
		ApplicationUser user = ArrangeResettableUser();
		bool stampRotated = false;
		bool stampRotatedBeforeRevoke = false;
		_userManagerMock.Setup(m => m.UpdateSecurityStampAsync(user))
			.Callback(() => stampRotated = true)
			.ReturnsAsync(IdentityResult.Success);
		_liveConnectionsMock.Setup(r => r.RevokeUser(user.Id)).Callback(() => stampRotatedBeforeRevoke = stampRotated);

		await _controller.AdminResetPassword(user.Id, new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		// A socket that reconnected between the revoke and the rotation would carry the old stamp (RECEIPTS-1181).
		_liveConnectionsMock.Verify(r => r.RevokeUser(user.Id), Times.Once);
		_liveConnectionsMock.VerifyNoOtherCalls();
		stampRotatedBeforeRevoke.Should().BeTrue();
	}

	[Fact]
	public async Task AdminResetPassword_UserNotFound_LeavesLiveConnectionsOpen()
	{
		_userManagerMock.Setup(m => m.FindByIdAsync("missing")).ReturnsAsync((ApplicationUser?)null);

		await _controller.AdminResetPassword("missing", new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		_liveConnectionsMock.Verify(r => r.RevokeUser(It.IsAny<string>()), Times.Never);
	}

	[Fact]
	public async Task AdminResetPassword_ReturnsNotFound_WhenUserDoesNotExist()
	{
		_userManagerMock.Setup(m => m.FindByIdAsync("missing")).ReturnsAsync((ApplicationUser?)null);

		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.AdminResetPassword(
			"missing",
			new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		Assert.IsType<NotFound>(result.Result);
	}

	[Fact]
	public async Task AdminResetPassword_RejectedPassword_ReturnsBadRequestAndChangesNothing()
	{
		ApplicationUser user = ArrangeResettableUser();
		RejectPassword("weakpass", "Password too weak");

		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.AdminResetPassword(
			user.Id,
			new AdminResetPasswordRequest { NewPassword = "weakpass" });

		BadRequestProblem badRequest = Assert.IsType<BadRequestProblem>(result.Result);
		badRequest.Value!.Detail.Should().Contain("Password too weak");
		user.PasswordHash.Should().Be("old-hash");
		user.MustResetPassword.Should().BeFalse();
		user.RefreshToken.Should().Be("refresh");
		_userManagerMock.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_userManagerMock.Verify(m => m.RemovePasswordAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_apiKeyServiceMock.Verify(s => s.RevokeAllForUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		_liveConnectionsMock.Verify(r => r.RevokeUser(It.IsAny<string>()), Times.Never);
		_authAuditServiceMock.Verify(s => s.LogAsync(It.IsAny<Application.Interfaces.Services.AuthAuditEntryDto>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task AdminResetPassword_PasswordFailingIdentityRules_KeepsTheOldPassword()
	{
		// The request validator accepts any 8 characters; Identity's default rules also need an uppercase letter and a symbol.
		ApplicationUser user = ArrangeResettableUser();
		_userManagerMock.Object.PasswordValidators.Add(new PasswordValidator<ApplicationUser>());

		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.AdminResetPassword(
			user.Id,
			new AdminResetPasswordRequest { NewPassword = "password1" });

		Assert.IsType<BadRequestProblem>(result.Result);
		user.PasswordHash.Should().Be("old-hash");
		_userManagerMock.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
	}

	[Fact]
	public async Task AdminResetPassword_FailedSave_ReturnsBadRequestWithoutSideEffects()
	{
		ApplicationUser user = ArrangeResettableUser();
		_userManagerMock.Setup(m => m.UpdateSecurityStampAsync(user))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Optimistic concurrency failure" }));

		Results<NoContent, NotFound, BadRequestProblem> result = await _controller.AdminResetPassword(
			user.Id,
			new AdminResetPasswordRequest { NewPassword = AcceptedPassword });

		Assert.IsType<BadRequestProblem>(result.Result);
		_apiKeyServiceMock.Verify(s => s.RevokeAllForUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		_liveConnectionsMock.Verify(r => r.RevokeUser(It.IsAny<string>()), Times.Never);
		_authAuditServiceMock.Verify(s => s.LogAsync(It.IsAny<Application.Interfaces.Services.AuthAuditEntryDto>(), It.IsAny<CancellationToken>()), Times.Never);
	}
}
