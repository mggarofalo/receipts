using System.Security.Claims;
using API.Hubs;
using Common;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;

namespace Presentation.API.Tests.Hubs;

public class EntityHubTests
{
	private readonly Mock<IHubCallerClients<IEntityHubClient>> _mockClients;
	private readonly Mock<IEntityHubClient> _mockClientProxy;
	private readonly Mock<HubCallerContext> _mockContext;
	private readonly EntityHubConnections _connections;
	private readonly EntityHub _hub;

	public EntityHubTests()
	{
		_mockClients = new Mock<IHubCallerClients<IEntityHubClient>>();
		_mockClientProxy = new Mock<IEntityHubClient>();
		_mockClients.Setup(clients => clients.All).Returns(_mockClientProxy.Object);

		ClaimsPrincipal user = new(new ClaimsIdentity(
			[
				new Claim(ClaimTypes.NameIdentifier, "user-123"),
				new Claim(AuthClaimTypes.SecurityStamp, "stamp-abc"),
			],
			"Bearer"));
		_mockContext = new Mock<HubCallerContext>();
		_mockContext.Setup(c => c.ConnectionId).Returns("conn-1");
		_mockContext.Setup(c => c.User).Returns(user);

		_connections = new EntityHubConnections();
		_hub = new EntityHub(_connections)
		{
			Clients = _mockClients.Object,
			Context = _mockContext.Object
		};
	}

	[Fact]
	public async Task OnConnectedAsync_CompletesSuccessfully()
	{
		// Act & Assert - should not throw
		await _hub.OnConnectedAsync();
	}

	[Fact]
	public async Task OnDisconnectedAsync_CompletesSuccessfully()
	{
		// Act & Assert - should not throw
		await _hub.OnDisconnectedAsync(null);
	}

	[Fact]
	public async Task OnConnectedAsync_RegistersConnectionWithUserIdAndSecurityStamp()
	{
		// Act
		await _hub.OnConnectedAsync();

		// Assert
		EntityHubConnection connection = _connections.Snapshot().Should().ContainSingle().Subject;
		connection.ConnectionId.Should().Be("conn-1");
		connection.UserId.Should().Be("user-123");
		connection.SecurityStamp.Should().Be("stamp-abc");
	}

	[Fact]
	public async Task OnConnectedAsync_RegisteredAbortClosesTheConnection()
	{
		// Act
		await _hub.OnConnectedAsync();
		_connections.Snapshot().Single().Abort();

		// Assert — the registry's Abort is the hub context's, so the audience can close the socket.
		_mockContext.Verify(c => c.Abort(), Times.Once);
	}

	[Fact]
	public async Task OnDisconnectedAsync_RemovesTheConnection()
	{
		// Arrange
		await _hub.OnConnectedAsync();

		// Act
		await _hub.OnDisconnectedAsync(null);

		// Assert
		_connections.Snapshot().Should().BeEmpty();
	}

	[Fact]
	public async Task OnDisconnectedAsync_WithError_StillRemovesTheConnection()
	{
		// Arrange
		await _hub.OnConnectedAsync();

		// Act
		await _hub.OnDisconnectedAsync(new InvalidOperationException("transport dropped"));

		// Assert
		_connections.Snapshot().Should().BeEmpty();
	}
}
