using System.Security.Claims;
using API.Hubs;
using Application.Interfaces.Services;
using Common;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;

namespace Presentation.API.Tests.Hubs;

public class EntityHubConnectionsTests
{
	private readonly EntityHubConnections _connections = new();

	private Mock<HubCallerContext> Connect(string connectionId, string userId)
	{
		Mock<HubCallerContext> context = new();
		context.Setup(c => c.ConnectionId).Returns(connectionId);
		context.Setup(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(
			[
				new Claim(ClaimTypes.NameIdentifier, userId),
				new Claim(AuthClaimTypes.SecurityStamp, "stamp-1"),
			],
			"Bearer")));
		_connections.Add(context.Object);
		return context;
	}

	[Fact]
	public void IsOpenFor_OpenConnectionOfThatUser_ReturnsTrue()
	{
		Connect("conn-1", "user-1");

		_connections.IsOpenFor("conn-1", "user-1").Should().BeTrue();
	}

	[Theory]
	[InlineData("conn-unknown", "user-1")]
	[InlineData("conn-1", "user-other")]
	[InlineData("conn-1", "User-1")]
	[InlineData("conn-1", null)]
	public void IsOpenFor_UnknownConnectionOrDifferentUser_ReturnsFalse(string connectionId, string? userId)
	{
		Connect("conn-1", "user-1");

		_connections.IsOpenFor(connectionId, userId).Should().BeFalse();
	}

	[Fact]
	public void IsOpenFor_ClosedConnection_ReturnsFalse()
	{
		Connect("conn-1", "user-1");
		_connections.Remove("conn-1");

		_connections.IsOpenFor("conn-1", "user-1").Should().BeFalse();
	}

	[Fact]
	public void RevokeUser_AbortsAndRemovesEveryConnectionOfThatUserOnly()
	{
		// Arrange — two tabs for the revoked user, one for someone else.
		Mock<HubCallerContext> tab1 = Connect("conn-1", "user-revoked");
		Mock<HubCallerContext> tab2 = Connect("conn-2", "user-revoked");
		Mock<HubCallerContext> other = Connect("conn-3", "user-other");
		ILiveConnectionRevoker revoker = _connections;

		// Act
		revoker.RevokeUser("user-revoked");

		// Assert
		tab1.Verify(c => c.Abort(), Times.Once);
		tab2.Verify(c => c.Abort(), Times.Once);
		other.Verify(c => c.Abort(), Times.Never);
		_connections.Snapshot().Select(c => c.ConnectionId).Should().Equal("conn-3");
	}

	[Fact]
	public void RevokeUser_MatchesTheUserIdExactly()
	{
		// Arrange — ids differing only in case belong to different users.
		Mock<HubCallerContext> connection = Connect("conn-1", "User-1");

		// Act
		_connections.RevokeUser("user-1");

		// Assert
		connection.Verify(c => c.Abort(), Times.Never);
		_connections.Snapshot().Should().ContainSingle();
	}

	[Fact]
	public void RevokeUser_UnknownUser_IsANoOp()
	{
		// Arrange
		Mock<HubCallerContext> connection = Connect("conn-1", "user-1");

		// Act
		Action revoke = () => _connections.RevokeUser("user-unknown");

		// Assert
		revoke.Should().NotThrow();
		connection.Verify(c => c.Abort(), Times.Never);
		_connections.Snapshot().Should().ContainSingle(c => c.ConnectionId == "conn-1");
	}

	[Fact]
	public void RevokeUser_NoConnections_IsANoOp()
	{
		// Act
		Action revoke = () => _connections.RevokeUser("user-1");

		// Assert
		revoke.Should().NotThrow();
		_connections.Snapshot().Should().BeEmpty();
	}

	[Fact]
	public void RevokeUser_Twice_AbortsEachConnectionOnce()
	{
		// Arrange — e.g. a role change and a disable committed back to back.
		Mock<HubCallerContext> connection = Connect("conn-1", "user-1");

		// Act
		_connections.RevokeUser("user-1");
		_connections.RevokeUser("user-1");

		// Assert
		connection.Verify(c => c.Abort(), Times.Once);
	}
}
