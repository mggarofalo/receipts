using System.Security.Claims;
using API.Controllers;
using API.Generated.Dtos;
using Application.Interfaces.Services;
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

public class AuthControllerTests
{
	private readonly Mock<UserManager<ApplicationUser>> _userManagerMock;
	private readonly Mock<IPasswordHasher<ApplicationUser>> _passwordHasherMock;
	private readonly Mock<ITokenService> _tokenServiceMock;
	private readonly Mock<IUserService> _userServiceMock;
	private readonly Mock<IAuthAuditService> _authAuditServiceMock;
	private readonly Mock<ILiveConnectionRevoker> _liveConnectionsMock = new();
	private readonly AuthController _controller;

	public AuthControllerTests()
	{
		Mock<IUserStore<ApplicationUser>> userStoreMock = new();
		_passwordHasherMock = new Mock<IPasswordHasher<ApplicationUser>>();
		_userManagerMock = new Mock<UserManager<ApplicationUser>>(
			userStoreMock.Object,
			new Mock<IOptions<IdentityOptions>>().Object,
			_passwordHasherMock.Object,
			Array.Empty<IUserValidator<ApplicationUser>>(),
			Array.Empty<IPasswordValidator<ApplicationUser>>(),
			new Mock<ILookupNormalizer>().Object,
			new Mock<IdentityErrorDescriber>().Object,
			new Mock<IServiceProvider>().Object,
			new Mock<ILogger<UserManager<ApplicationUser>>>().Object);

		_tokenServiceMock = new Mock<ITokenService>();
		_userServiceMock = new Mock<IUserService>();
		// Refresh tokens are persisted hashed. Model the hash deterministically so tests can assert the
		// stored value differs from the plaintext returned to the client.
		_userServiceMock.Setup(s => s.HashRefreshToken(It.IsAny<string>())).Returns<string>(t => "hashed:" + t);
		_authAuditServiceMock = new Mock<IAuthAuditService>();
		Mock<ILogger<AuthController>> loggerMock = ControllerTestHelpers.GetLoggerMock<AuthController>();

		_controller = new AuthController(
			_userManagerMock.Object,
			_tokenServiceMock.Object,
			_userServiceMock.Object,
			_authAuditServiceMock.Object,
			_liveConnectionsMock.Object,
			loggerMock.Object,
			TimeProvider.System);

		_controller.ControllerContext = new ControllerContext
		{
			HttpContext = new DefaultHttpContext()
		};
	}

	private void SetupUserClaims(string userId)
	{
		List<Claim> claims = [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(Common.AuthClaimTypes.SecurityStamp, "stamp-1")];
		ClaimsIdentity identity = new(claims, "TestAuth");
		ClaimsPrincipal principal = new(identity);
		_controller.ControllerContext.HttpContext.User = principal;
	}

	private ApplicationUser CreateTestUser(string id = "user-123", string email = "test@example.com")
	{
		return new ApplicationUser
		{
			Id = id,
			Email = email,
			UserName = email,
			RefreshToken = "hashed:valid-refresh-token",
			RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
			MustResetPassword = false,
			CreatedAt = DateTimeOffset.UtcNow,
			// Non-null so the token-issuing paths embed this stamp directly instead of taking the
			// backfill branch (which would call UpdateSecurityStampAsync for legacy null-stamp accounts).
			SecurityStamp = "stamp-1",
		};
	}

	// ── Login ────────────────────────────────────────────────

	[Fact]
	public async Task Login_ReturnsTokenResponse_WithTokenTypeAndScope()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		Guid previousFamily = Guid.NewGuid();
		user.RefreshSessionId = previousFamily;
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.CheckPasswordAsync(user, "password")).ReturnsAsync(true);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "Admin", "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "password" });

		// Assert
		Ok<TokenResponse> okResult = Assert.IsType<Ok<TokenResponse>>(result.Result);
		TokenResponse response = okResult.Value!;
		response.TokenType.Should().Be("Bearer");
		response.Scope.Should().Be("Admin User");
		user.RefreshSessionId.Should().NotBeNull().And.NotBe(previousFamily);
		_tokenServiceMock.Verify(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), user.RefreshSessionId), Times.Once);
		response.AccessToken.Should().Be("access-token");
		response.RefreshToken.Should().Be("refresh-token");
		user.RefreshSessionId.Should().NotBeNull();
		response.ExpiresIn.Should().Be(3600);
	}

	[Fact]
	public async Task Login_InvalidCredentials_ReturnsOAuthErrorResponse()
	{
		// Arrange
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync((ApplicationUser?)null);

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "wrong" });

		// Assert
		JsonHttpResult<OAuthErrorResponse> errorResult = Assert.IsType<JsonHttpResult<OAuthErrorResponse>>(result.Result);
		errorResult.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
		errorResult.Value!.Error.Should().Be(OAuthErrorResponseError.Invalid_grant);
		errorResult.Value!.Error_description.Should().Be("Invalid email or password");
	}

	[Fact]
	public async Task Login_UnknownEmail_PerformsDummyHash_AndReturnsGenericError()
	{
		// Arrange — no user with this email.
		_userManagerMock.Setup(m => m.FindByEmailAsync("ghost@example.com")).ReturnsAsync((ApplicationUser?)null);

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "ghost@example.com", Password = "whatever" });

		// Assert — a password verification still runs (timing-safe), and the response is the same generic
		// error the wrong-password path returns, so neither timing nor wording reveals the email is unknown.
		_passwordHasherMock.Verify(
			h => h.VerifyHashedPassword(It.IsAny<ApplicationUser>(), It.IsAny<string>(), "whatever"),
			Times.Once);
		JsonHttpResult<OAuthErrorResponse> errorResult = Assert.IsType<JsonHttpResult<OAuthErrorResponse>>(result.Result);
		errorResult.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
		errorResult.Value!.Error.Should().Be(OAuthErrorResponseError.Invalid_grant);
		errorResult.Value!.Error_description.Should().Be("Invalid email or password");
	}

	[Fact]
	public async Task Login_LockedOut_ReturnsOAuthErrorResponse()
	{
		// Arrange — a locked/disabled account is rejected before the password is even checked.
		ApplicationUser user = CreateTestUser();
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(true);

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "password" });

		// Assert
		JsonHttpResult<OAuthErrorResponse> errorResult = Assert.IsType<JsonHttpResult<OAuthErrorResponse>>(result.Result);
		errorResult.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
		errorResult.Value!.Error.Should().Be(OAuthErrorResponseError.Invalid_grant);
		errorResult.Value!.Error_description.Should().Be("Account is locked. Try again later or contact an administrator.");
		// The password is never verified for a locked account.
		_userManagerMock.Verify(m => m.CheckPasswordAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
	}

	[Fact]
	public async Task Login_WrongPassword_IncrementsAccessFailedCount()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.CheckPasswordAsync(user, "wrong")).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.AccessFailedAsync(user)).ReturnsAsync(IdentityResult.Success);

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "wrong" });

		// Assert — generic error, and the failed-attempt counter was incremented (this is what engages lockout).
		JsonHttpResult<OAuthErrorResponse> errorResult = Assert.IsType<JsonHttpResult<OAuthErrorResponse>>(result.Result);
		errorResult.Value!.Error_description.Should().Be("Invalid email or password");
		_userManagerMock.Verify(m => m.AccessFailedAsync(user), Times.Once);
	}

	[Fact]
	public async Task Login_WrongPassword_WhenThresholdReached_ReturnsLocked()
	{
		// Arrange — the account is not locked before this attempt, but AccessFailedAsync trips the lockout.
		ApplicationUser user = CreateTestUser();
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.SetupSequence(m => m.IsLockedOutAsync(user))
			.ReturnsAsync(false)  // pre-check before verifying the password
			.ReturnsAsync(true);  // post-check after AccessFailedAsync crosses the threshold
		_userManagerMock.Setup(m => m.CheckPasswordAsync(user, "wrong")).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.AccessFailedAsync(user)).ReturnsAsync(IdentityResult.Success);

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "wrong" });

		// Assert
		JsonHttpResult<OAuthErrorResponse> errorResult = Assert.IsType<JsonHttpResult<OAuthErrorResponse>>(result.Result);
		errorResult.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
		errorResult.Value!.Error_description.Should().Be("Account is locked. Try again later or contact an administrator.");
		_userManagerMock.Verify(m => m.AccessFailedAsync(user), Times.Once);
	}

	[Fact]
	public async Task Login_Success_ResetsAccessFailedCount()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.CheckPasswordAsync(user, "password")).ReturnsAsync(true);
		_userManagerMock.Setup(m => m.ResetAccessFailedCountAsync(user)).ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "password" });

		// Assert
		Assert.IsType<Ok<TokenResponse>>(result.Result);
		_userManagerMock.Verify(m => m.ResetAccessFailedCountAsync(user), Times.Once);
		_userManagerMock.Verify(m => m.AccessFailedAsync(It.IsAny<ApplicationUser>()), Times.Never);
	}

	[Fact]
	public async Task Login_StoresHashedRefreshToken_NotPlaintext()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.CheckPasswordAsync(user, "password")).ReturnsAsync(true);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("plaintext-refresh");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "password" });

		// Assert — the client receives the plaintext token, but only the hash is persisted.
		Ok<TokenResponse> okResult = Assert.IsType<Ok<TokenResponse>>(result.Result);
		okResult.Value!.RefreshToken.Should().Be("plaintext-refresh");
		user.RefreshToken.Should().Be("hashed:plaintext-refresh");
		user.RefreshToken.Should().NotBe("plaintext-refresh");
	}

	[Fact]
	public async Task Login_ThreadsSecurityStampIntoAccessToken_WithoutRotating()
	{
		// Arrange — the account already has a security stamp.
		ApplicationUser user = CreateTestUser(); // SecurityStamp = "stamp-1"
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.CheckPasswordAsync(user, "password")).ReturnsAsync(true);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, "stamp-1", It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "password" });

		// Assert — the live stamp is baked into the token, and it is NOT needlessly rotated.
		Assert.IsType<Ok<TokenResponse>>(result.Result);
		_tokenServiceMock.Verify(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, "stamp-1", It.IsAny<Guid?>()), Times.Once);
		_userManagerMock.Verify(m => m.UpdateSecurityStampAsync(It.IsAny<ApplicationUser>()), Times.Never);
	}

	[Fact]
	public async Task Login_BackfillsSecurityStamp_WhenUserStampIsNull()
	{
		// Arrange — a legacy account created before security stamps were populated has a null stamp.
		ApplicationUser user = CreateTestUser();
		user.SecurityStamp = null;
		_userManagerMock.Setup(m => m.FindByEmailAsync("test@example.com")).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.CheckPasswordAsync(user, "password")).ReturnsAsync(true);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.UpdateSecurityStampAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>> result = await _controller.Login(new LoginRequest { Email = "test@example.com", Password = "password" });

		// Assert — the stamp is generated so the emitted claim is never empty.
		Assert.IsType<Ok<TokenResponse>>(result.Result);
		_userManagerMock.Verify(m => m.UpdateSecurityStampAsync(user), Times.Once);
	}

	// ── Refresh ──────────────────────────────────────────────

	[Fact]
	public async Task RefreshToken_ReturnsTokenResponse_WithTokenTypeAndScope()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		Guid family = Guid.NewGuid();
		user.RefreshSessionId = family;
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("valid-refresh-token", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("new-access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("new-refresh-token");

		// Act
		Results<Ok<TokenResponse>, UnauthorizedHttpResult> result = await _controller.RefreshToken(new RefreshTokenRequest { RefreshToken = "valid-refresh-token" }, CancellationToken.None);

		// Assert
		Ok<TokenResponse> okResult = Assert.IsType<Ok<TokenResponse>>(result.Result);
		TokenResponse response = okResult.Value!;
		response.TokenType.Should().Be("Bearer");
		response.Scope.Should().Be("User");
		user.RefreshSessionId.Should().Be(family);
		_tokenServiceMock.Verify(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, "stamp-1", family), Times.Once);
	}

	[Fact]
	public async Task RefreshToken_ConcurrencyFailure_ReturnsUnauthorized()
	{
		// Arrange — two refresh requests race; this one loses the ConcurrencyStamp check on UpdateAsync.
		ApplicationUser user = CreateTestUser();
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("valid-refresh-token", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("new-access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("new-refresh-token");
		_userManagerMock.Setup(m => m.UpdateAsync(user))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Code = "ConcurrencyFailure", Description = "Optimistic concurrency failure." }));

		// Act
		Results<Ok<TokenResponse>, UnauthorizedHttpResult> result = await _controller.RefreshToken(new RefreshTokenRequest { RefreshToken = "valid-refresh-token" }, CancellationToken.None);

		// Assert — the caller must NOT receive a token that was never persisted.
		Assert.IsType<UnauthorizedHttpResult>(result.Result);
	}

	[Fact]
	public async Task RefreshToken_LockedOutUser_ReturnsUnauthorized_AndKeepsStoredToken()
	{
		// Arrange — a valid, unexpired refresh token for an account that is disabled or locked out.
		ApplicationUser user = CreateTestUser();
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("valid-refresh-token", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(true);

		// Act
		Results<Ok<TokenResponse>, UnauthorizedHttpResult> result = await _controller.RefreshToken(new RefreshTokenRequest { RefreshToken = "valid-refresh-token" }, CancellationToken.None);

		// Assert — no session renewal, and a temporary lockout must not destroy the session either.
		Assert.IsType<UnauthorizedHttpResult>(result.Result);
		user.RefreshToken.Should().Be("hashed:valid-refresh-token");
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_tokenServiceMock.Verify(t => t.GenerateAccessToken(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IList<string>>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<Guid?>()), Times.Never);
		_tokenServiceMock.Verify(t => t.GenerateRefreshToken(), Times.Never);
	}

	// ── ChangePassword ───────────────────────────────────────

	[Fact]
	public async Task ChangePassword_ReturnsTokenResponse_WithTokenTypeAndScope()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		Guid previousFamily = Guid.NewGuid();
		user.RefreshSessionId = previousFamily;
		SetupUserClaims(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.ChangePasswordAsync(user, "old", "new")).ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "Admin" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>, UnauthorizedHttpResult> result = await _controller.ChangePassword(new ChangePasswordRequest { CurrentPassword = "old", NewPassword = "new" });

		// Assert
		Ok<TokenResponse> okResult = Assert.IsType<Ok<TokenResponse>>(result.Result);
		TokenResponse response = okResult.Value!;
		response.TokenType.Should().Be("Bearer");
		response.Scope.Should().Be("Admin");
		user.RefreshSessionId.Should().NotBeNull().And.NotBe(previousFamily);
		_tokenServiceMock.Verify(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), user.RefreshSessionId), Times.Once);
	}

	[Fact]
	public async Task ChangePassword_Succeeded_ClosesTheUsersLiveConnections()
	{
		// Arrange — the password change rotates the stamp, so open hub sockets carry a stale one (RECEIPTS-1181).
		ApplicationUser user = CreateTestUser();
		SetupUserClaims(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.ChangePasswordAsync(user, "old", "new")).ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>, UnauthorizedHttpResult> result = await _controller.ChangePassword(new ChangePasswordRequest { CurrentPassword = "old", NewPassword = "new" });

		// Assert
		Assert.IsType<Ok<TokenResponse>>(result.Result);
		_liveConnectionsMock.Verify(r => r.RevokeUser(user.Id), Times.Once);
		_liveConnectionsMock.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task ChangePassword_WrongCurrentPassword_LeavesLiveConnectionsOpen()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		SetupUserClaims(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.ChangePasswordAsync(user, "wrong", "new"))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Code = "PasswordMismatch", Description = "Incorrect password." }));

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>, UnauthorizedHttpResult> result = await _controller.ChangePassword(new ChangePasswordRequest { CurrentPassword = "wrong", NewPassword = "new" });

		// Assert
		Assert.IsType<JsonHttpResult<OAuthErrorResponse>>(result.Result);
		_liveConnectionsMock.Verify(r => r.RevokeUser(It.IsAny<string>()), Times.Never);
	}

	[Fact]
	public async Task ChangePassword_UserNotFound_LeavesLiveConnectionsOpen()
	{
		// Arrange
		SetupUserClaims("user-gone");
		_userManagerMock.Setup(m => m.FindByIdAsync("user-gone")).ReturnsAsync((ApplicationUser?)null);

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>, UnauthorizedHttpResult> result = await _controller.ChangePassword(new ChangePasswordRequest { CurrentPassword = "old", NewPassword = "new" });

		// Assert
		Assert.IsType<UnauthorizedHttpResult>(result.Result);
		_liveConnectionsMock.Verify(r => r.RevokeUser(It.IsAny<string>()), Times.Never);
	}

	[Fact]
	public async Task ChangePassword_SessionSaveFails_LeavesLiveConnectionsOpen()
	{
		// Arrange — the password persisted but the new session did not, so the endpoint fails closed.
		// Closing sockets here would reconnect them into a refresh that races the caller's re-login.
		ApplicationUser user = CreateTestUser();
		SetupUserClaims(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.ChangePasswordAsync(user, "old", "new")).ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Code = "ConcurrencyFailure", Description = "Optimistic concurrency failure." }));
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>, UnauthorizedHttpResult> result = await _controller.ChangePassword(new ChangePasswordRequest { CurrentPassword = "old", NewPassword = "new" });

		// Assert
		Assert.IsType<UnauthorizedHttpResult>(result.Result);
		_userManagerMock.Verify(m => m.UpdateAsync(user), Times.Once);
		_liveConnectionsMock.Verify(r => r.RevokeUser(It.IsAny<string>()), Times.Never);
	}

	[Fact]
	public async Task ChangePassword_Succeeded_ClosesLiveConnectionsOnlyAfterTheSessionIsSaved()
	{
		// Arrange — a socket closed before the save reconnects and refreshes with the old refresh token,
		// rotating the user row so the save fails and a successful change returns 401 (RECEIPTS-1181).
		ApplicationUser user = CreateTestUser();
		SetupUserClaims(user.Id);
		List<string> calls = [];
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.ChangePasswordAsync(user, "old", "new")).ReturnsAsync(IdentityResult.Success);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });
		_userManagerMock.Setup(m => m.UpdateAsync(user))
			.Callback(() => calls.Add("UpdateAsync"))
			.ReturnsAsync(IdentityResult.Success);
		_liveConnectionsMock.Setup(r => r.RevokeUser(user.Id))
			.Callback(() => calls.Add("RevokeUser"));
		_tokenServiceMock.Setup(t => t.GenerateAccessToken(user.Id, user.Email!, It.IsAny<IList<string>>(), false, It.IsAny<string>(), It.IsAny<Guid?>())).Returns("access-token");
		_tokenServiceMock.Setup(t => t.GenerateRefreshToken()).Returns("refresh-token");

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>, UnauthorizedHttpResult> result = await _controller.ChangePassword(new ChangePasswordRequest { CurrentPassword = "old", NewPassword = "new" });

		// Assert
		Assert.IsType<Ok<TokenResponse>>(result.Result);
		calls.Should().Equal("UpdateAsync", "RevokeUser");
	}

	[Fact]
	public async Task ChangePassword_Failed_ReturnsOAuthErrorResponse()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		SetupUserClaims(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.ChangePasswordAsync(user, "old", "bad"))
			.ReturnsAsync(IdentityResult.Failed(new IdentityError { Code = "PasswordTooShort", Description = "Password too short" }));

		// Act
		Results<Ok<TokenResponse>, JsonHttpResult<OAuthErrorResponse>, UnauthorizedHttpResult> result = await _controller.ChangePassword(new ChangePasswordRequest { CurrentPassword = "old", NewPassword = "bad" });

		// Assert
		JsonHttpResult<OAuthErrorResponse> errorResult = Assert.IsType<JsonHttpResult<OAuthErrorResponse>>(result.Result);
		errorResult.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
		errorResult.Value!.Error.Should().Be(OAuthErrorResponseError.Invalid_request);
		errorResult.Value!.Error_description.Should().Contain("Password too short");
	}

	// ── Introspect ───────────────────────────────────────────

	[Fact]
	public async Task IntrospectToken_ValidAccessToken_ReturnsActive()
	{
		// Arrange
		SetupUserClaims("user-123");
		ArrangeIntrospectedAccessToken("valid-access-token", tokenStamp: "stamp-1", liveStamp: "stamp-1");

		// Act
		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "valid-access-token", TokenTypeHint = TokenIntrospectionRequestTokenTypeHint.AccessToken },
			CancellationToken.None);

		// Assert
		TokenIntrospectionResponse response = result.Value!;
		response.Active.Should().BeTrue();
		response.Scope.Should().Be("Admin");
		response.Username.Should().Be("test@example.com");
		response.TokenType.Should().Be("Bearer");
		response.Sub.Should().Be("user-123");
	}

	private ApplicationUser ArrangeIntrospectedAccessToken(string token, string tokenStamp, string liveStamp, bool lockedOut = false)
	{
		ApplicationUser user = CreateTestUser();
		user.Id = "user-123";
		user.SecurityStamp = liveStamp;
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(lockedOut);
		_tokenServiceMock.Setup(t => t.IntrospectAccessToken(token))
			.Returns(new TokenIntrospectionResult(true, "Admin", "test@example.com", "Bearer", 1700000000, 1699990000, user.Id, tokenStamp));
		return user;
	}

	[Fact]
	public async Task IntrospectToken_AccessTokenWithAnOldSecurityStamp_ReturnsInactive()
	{
		// A password change or Admin reset rotates the stamp; request authentication then refuses the token.
		SetupUserClaims("user-123");
		ArrangeIntrospectedAccessToken("old-stamp-token", tokenStamp: "stamp-1", liveStamp: "stamp-2");

		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "old-stamp-token" },
			CancellationToken.None);

		result.Value!.Active.Should().BeFalse();
		result.Value.Sub.Should().BeNullOrEmpty();
	}

	[Fact]
	public async Task IntrospectToken_AccessTokenOfALockedOutUser_ReturnsInactive()
	{
		SetupUserClaims("user-123");
		ArrangeIntrospectedAccessToken("locked-token", tokenStamp: "stamp-1", liveStamp: "stamp-1", lockedOut: true);

		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "locked-token" },
			CancellationToken.None);

		result.Value!.Active.Should().BeFalse();
	}

	[Fact]
	public async Task IntrospectToken_AccessTokenOfADeletedUser_ReturnsInactive()
	{
		SetupUserClaims("user-123");
		_tokenServiceMock.Setup(t => t.IntrospectAccessToken("orphan-token"))
			.Returns(new TokenIntrospectionResult(true, "Admin", "gone@example.com", "Bearer", 1700000000, 1699990000, "gone-user", "stamp-1"));
		_userManagerMock.Setup(m => m.FindByIdAsync("gone-user")).ReturnsAsync((ApplicationUser?)null);

		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "orphan-token" },
			CancellationToken.None);

		result.Value!.Active.Should().BeFalse();
	}

	[Fact]
	public async Task IntrospectToken_RefreshTokenOfALockedOutUser_ReturnsInactive()
	{
		SetupUserClaims("user-123");
		ApplicationUser user = CreateTestUser();
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("locked-refresh", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(true);

		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "locked-refresh", TokenTypeHint = TokenIntrospectionRequestTokenTypeHint.RefreshToken },
			CancellationToken.None);

		result.Value!.Active.Should().BeFalse();
	}

	[Fact]
	public async Task IntrospectToken_ExpiredAccessToken_ReturnsInactive()
	{
		// Arrange
		SetupUserClaims("user-123");
		_tokenServiceMock.Setup(t => t.IntrospectAccessToken("expired-token"))
			.Returns(new TokenIntrospectionResult(false, null, null, null, null, null, null));

		// Act
		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "expired-token", TokenTypeHint = TokenIntrospectionRequestTokenTypeHint.AccessToken },
			CancellationToken.None);

		// Assert
		TokenIntrospectionResponse response = result.Value!;
		response.Active.Should().BeFalse();
	}

	[Fact]
	public async Task IntrospectToken_InvalidAccessToken_ReturnsInactive()
	{
		// Arrange
		SetupUserClaims("user-123");
		_tokenServiceMock.Setup(t => t.IntrospectAccessToken("garbage"))
			.Returns(new TokenIntrospectionResult(false, null, null, null, null, null, null));

		// Act
		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "garbage" },
			CancellationToken.None);

		// Assert
		TokenIntrospectionResponse response = result.Value!;
		response.Active.Should().BeFalse();
	}

	[Fact]
	public async Task IntrospectToken_ValidRefreshToken_ReturnsActive()
	{
		// Arrange
		SetupUserClaims("user-123");
		ApplicationUser user = CreateTestUser();
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("valid-refresh", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });

		// Act
		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "valid-refresh", TokenTypeHint = TokenIntrospectionRequestTokenTypeHint.RefreshToken },
			CancellationToken.None);

		// Assert
		TokenIntrospectionResponse response = result.Value!;
		response.Active.Should().BeTrue();
		response.TokenType.Should().Be("refresh_token");
		response.Sub.Should().Be(user.Id);
		response.Scope.Should().Be("User");
	}

	[Fact]
	public async Task IntrospectToken_ExpiredRefreshToken_ReturnsInactive()
	{
		// Arrange
		SetupUserClaims("user-123");
		ApplicationUser user = CreateTestUser();
		user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(-1);
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("expired-refresh", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

		// Act
		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "expired-refresh", TokenTypeHint = TokenIntrospectionRequestTokenTypeHint.RefreshToken },
			CancellationToken.None);

		// Assert
		TokenIntrospectionResponse response = result.Value!;
		response.Active.Should().BeFalse();
	}

	[Fact]
	public async Task IntrospectToken_UnknownRefreshToken_ReturnsInactive()
	{
		// Arrange
		SetupUserClaims("user-123");
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("unknown", It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

		// Act
		Ok<TokenIntrospectionResponse> result = await _controller.IntrospectToken(
			new TokenIntrospectionRequest { Token = "unknown", TokenTypeHint = TokenIntrospectionRequestTokenTypeHint.RefreshToken },
			CancellationToken.None);

		// Assert
		TokenIntrospectionResponse response = result.Value!;
		response.Active.Should().BeFalse();
	}

	// ── Revoke ───────────────────────────────────────────────

	[Fact]
	public async Task RevokeToken_ValidRefreshToken_ReturnsOk()
	{
		// Arrange
		SetupUserClaims("user-123");
		ApplicationUser user = CreateTestUser();
		user.RefreshToken = "hashed:valid-refresh";
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("valid-refresh", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

		// Act
		Ok result = await _controller.RevokeToken(
			new TokenRevocationRequest { Token = "valid-refresh" },
			CancellationToken.None);

		// Assert
		Assert.IsType<Ok>(result);
		user.RefreshToken.Should().BeNull();
		user.RefreshTokenExpiresAt.Should().BeNull();
	}

	[Fact]
	public async Task RevokeToken_InvalidToken_ReturnsOk()
	{
		// Arrange
		SetupUserClaims("user-123");
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("invalid", It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

		// Act
		Ok result = await _controller.RevokeToken(
			new TokenRevocationRequest { Token = "invalid" },
			CancellationToken.None);

		// Assert
		Assert.IsType<Ok>(result);
	}

	// ── Logout ──────────────────────────────────────────────

	[Fact]
	public async Task Logout_LegacySession_RevokesOnlyLegacyFamily()
	{
		// Arrange
		ApplicationUser user = CreateTestUser();
		SetupUserClaims(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);
		_userManagerMock.Setup(m => m.UpdateAsync(user)).ReturnsAsync(IdentityResult.Success);

		// Act
		Results<NoContent, UnauthorizedHttpResult> result = await _controller.Logout();

		// Assert
		Assert.IsType<NoContent>(result.Result);
		_userServiceMock.Verify(s => s.RevokeRefreshSessionAsync(user.Id, null, It.IsAny<CancellationToken>()), Times.Once);
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
	}

	[Fact]
	public async Task Logout_ReturnsUnauthorized_WhenNoClaims()
	{
		// Act
		Results<NoContent, UnauthorizedHttpResult> result = await _controller.Logout();

		// Assert
		Assert.IsType<UnauthorizedHttpResult>(result.Result);
	}

	[Fact]
	public async Task Logout_UsesCapturedFamilyInsteadOfLatestUserSession()
	{
		Guid capturedFamily = Guid.NewGuid();
		SetupUserClaims("user-123");
		((ClaimsIdentity)_controller.User.Identity!).AddClaim(new(Common.AuthClaimTypes.RefreshSessionId, capturedFamily.ToString()));

		Assert.IsType<NoContent>((await _controller.Logout()).Result);

		_userServiceMock.Verify(s => s.RevokeRefreshSessionAsync("user-123", capturedFamily, It.IsAny<CancellationToken>()), Times.Once);
		_userManagerMock.Verify(m => m.FindByIdAsync(It.IsAny<string>()), Times.Never);
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
	}

	[Theory]
	[InlineData("ApiKey")]
	[InlineData("OtherAuthentication")]
	public async Task Logout_NonSessionIdentity_DoesNotRevokeBrowserSession(string authenticationType)
	{
		_controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(ClaimTypes.NameIdentifier, "user-123")], authenticationType));

		Assert.IsType<NoContent>((await _controller.Logout()).Result);

		_userServiceMock.Verify(s => s.RevokeRefreshSessionAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Logout_MixedPrincipal_UsesSubjectFromSessionIdentity()
	{
		SetupUserClaims("jwt-user");
		_controller.HttpContext.User = new ClaimsPrincipal(new[]
		{
			new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "api-key-user")], "ApiKey"),
			(ClaimsIdentity)_controller.User.Identity!,
		});

		Assert.IsType<NoContent>((await _controller.Logout()).Result);

		_userServiceMock.Verify(s => s.RevokeRefreshSessionAsync("jwt-user", null, It.IsAny<CancellationToken>()), Times.Once);
	}

	[Theory]
	[InlineData("")]
	[InlineData("invalid-family")]
	public async Task Logout_MalformedFamily_CannotRevokeLegacySession(string family)
	{
		SetupUserClaims("user-123");
		((ClaimsIdentity)_controller.User.Identity!).AddClaim(new(Common.AuthClaimTypes.RefreshSessionId, family));

		Assert.IsType<UnauthorizedHttpResult>((await _controller.Logout()).Result);
		_userServiceMock.Verify(s => s.RevokeRefreshSessionAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("hashed:new-login-token")]
	public async Task RefreshToken_ChangedBetweenLookupAndLoad_CannotReplaceNewSession(string? storedToken)
	{
		ApplicationUser user = CreateTestUser();
		user.RefreshToken = storedToken;
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("valid-refresh-token", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

		Assert.IsType<UnauthorizedHttpResult>((await _controller.RefreshToken(
			new RefreshTokenRequest { RefreshToken = "valid-refresh-token" }, CancellationToken.None)).Result);

		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
		_tokenServiceMock.Verify(t => t.GenerateRefreshToken(), Times.Never);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("hashed:newer-refresh")]
	public async Task RevokeToken_ChangedBetweenLookupAndLoad_DoesNotRevokeReplacement(string? storedToken)
	{
		ApplicationUser user = CreateTestUser();
		user.RefreshToken = storedToken;
		_userServiceMock.Setup(s => s.FindUserIdByRefreshTokenAsync("old-refresh", It.IsAny<CancellationToken>())).ReturnsAsync(user.Id);
		_userManagerMock.Setup(m => m.FindByIdAsync(user.Id)).ReturnsAsync(user);

		await _controller.RevokeToken(new TokenRevocationRequest { Token = "old-refresh" }, CancellationToken.None);

		user.RefreshToken.Should().Be(storedToken);
		_userManagerMock.Verify(m => m.UpdateAsync(It.IsAny<ApplicationUser>()), Times.Never);
	}
}
