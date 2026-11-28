using System.Security.Claims;
using API.Authentication;
using FluentAssertions;

namespace Presentation.API.Tests.Authentication;

public class UserClaimsTests
{
	[Fact]
	public void FindUserId_ReturnsNameIdentifierClaim()
	{
		// Arrange
		ClaimsPrincipal principal = Principal("user-1");

		// Act
		string? actual = principal.FindUserId();

		// Assert
		actual.Should().Be("user-1");
	}

	[Fact]
	public void FindUserId_ReturnsFirstNameIdentifierAcrossIdentities()
	{
		// Arrange
		ClaimsPrincipal principal = new([Identity("first"), Identity("second")]);

		// Act
		string? actual = principal.FindUserId();

		// Assert
		actual.Should().Be("first");
	}

	[Fact]
	public void FindUserId_IgnoresOtherClaimTypes()
	{
		// Arrange
		ClaimsPrincipal principal = new(new ClaimsIdentity([new Claim("sub", "user-1"), new Claim(ClaimTypes.Name, "alice")], "test"));

		// Act
		string? actual = principal.FindUserId();

		// Assert
		actual.Should().BeNull();
	}

	[Fact]
	public void FindUserId_NullPrincipal_ReturnsNull()
	{
		// Arrange
		ClaimsPrincipal? principal = null;

		// Act
		string? actual = principal.FindUserId();

		// Assert
		actual.Should().BeNull();
	}

	[Fact]
	public void FindUserId_OnIdentity_ReturnsThatIdentitysClaim()
	{
		// Arrange
		ClaimsIdentity identity = Identity("user-2");

		// Act
		string? actual = identity.FindUserId();

		// Assert
		actual.Should().Be("user-2");
	}

	[Fact]
	public void FindUserId_OnIdentityWithoutClaim_ReturnsNull()
	{
		// Arrange
		ClaimsIdentity identity = new("test");

		// Act
		string? actual = identity.FindUserId();

		// Assert
		actual.Should().BeNull();
	}

	[Fact]
	public void ActorId_ReturnsUserId()
	{
		// Arrange
		ClaimsPrincipal principal = Principal("user-1");

		// Act
		string actual = principal.ActorId();

		// Assert
		actual.Should().Be("user-1");
	}

	[Fact]
	public void ActorId_MissingClaim_ReturnsEmpty()
	{
		// Arrange
		ClaimsPrincipal principal = new(new ClaimsIdentity());

		// Act
		string actual = principal.ActorId();

		// Assert
		actual.Should().BeEmpty();
	}

	[Fact]
	public void ActorId_NullPrincipal_ReturnsEmpty()
	{
		// Arrange
		ClaimsPrincipal? principal = null;

		// Act
		string actual = principal.ActorId();

		// Assert
		actual.Should().BeEmpty();
	}

	private static ClaimsPrincipal Principal(string userId) => new(Identity(userId));

	private static ClaimsIdentity Identity(string userId) =>
		new([new Claim(ClaimTypes.NameIdentifier, userId)], "test");
}
