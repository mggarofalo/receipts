using System.Security.Claims;
using API.Authentication;
using API.Hubs;
using API.Services;
using Application.Models.CommittedChanges;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Moq;

namespace Presentation.API.Tests.Services;

public class EntityChangeNotifierTests : IDisposable
{
	private readonly Mock<IHubContext<EntityHub, IEntityHubClient>> _hubContextMock;
	private readonly Mock<IEntityHubClient> _clientMock;
	private readonly Mock<IHttpContextAccessor> _httpContextAccessorMock;
	private readonly Mock<IEntityHubAudience> _audienceMock;
	private readonly EntityHubConnections _connections = new();
	private readonly EntityChangeNotifier _notifier;

	private static readonly IReadOnlyList<string> AuthorizedIds = ["conn-authorized-1", "conn-authorized-2"];

	public EntityChangeNotifierTests()
	{
		_clientMock = new Mock<IEntityHubClient>();
		_clientMock.Setup(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()))
			.Returns(Task.CompletedTask);

		_hubContextMock = CreateHubContext(_clientMock.Object);

		_httpContextAccessorMock = new Mock<IHttpContextAccessor>();
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns((HttpContext?)null);

		_audienceMock = CreateAudience(AuthorizedIds);

		// Use a very long flush interval so the timer never fires during tests
		_notifier = new EntityChangeNotifier(_hubContextMock.Object, _audienceMock.Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1));
	}

	// The notifier addresses the connections the audience authorized, never Clients.All (RECEIPTS-1181).
	private static Mock<IHubContext<EntityHub, IEntityHubClient>> CreateHubContext(IEntityHubClient client)
	{
		Mock<IHubClients<IEntityHubClient>> hubClientsMock = new();
		hubClientsMock.Setup(c => c.Clients(It.IsAny<IReadOnlyList<string>>())).Returns(client);

		Mock<IHubContext<EntityHub, IEntityHubClient>> hubContextMock = new();
		hubContextMock.Setup(h => h.Clients).Returns(hubClientsMock.Object);
		return hubContextMock;
	}

	private static Mock<IEntityHubAudience> CreateAudience(IReadOnlyList<string> connectionIds)
	{
		Mock<IEntityHubAudience> audienceMock = new();
		audienceMock.Setup(a => a.AuthorizedConnectionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(connectionIds);
		return audienceMock;
	}

	// Registers an open hub connection the way EntityHub.OnConnectedAsync does.
	private void OpenConnection(string connectionId, string userId)
	{
		Mock<HubCallerContext> context = new();
		context.Setup(c => c.ConnectionId).Returns(connectionId);
		context.Setup(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(ClaimTypes.NameIdentifier, userId)],
			"Bearer")));
		_connections.Add(context.Object);
	}

	public void Dispose()
	{
		_notifier.Dispose();
		GC.SuppressFinalize(this);
	}

	private static DefaultHttpContext CreateJwtHttpContext(string userId, string? connectionId = null)
	{
		var claims = new List<Claim>
		{
			new(ClaimTypes.NameIdentifier, userId),
		};
		var identity = new ClaimsIdentity(claims, "Bearer");
		var context = new DefaultHttpContext
		{
			User = new ClaimsPrincipal(identity),
		};
		if (connectionId is not null)
		{
			context.Request.Headers["X-SignalR-Connection-Id"] = connectionId;
		}
		return context;
	}

	private static DefaultHttpContext CreateApiKeyHttpContext(string userId, string? connectionId = null)
	{
		var claims = new List<Claim>
		{
			new(ClaimTypes.NameIdentifier, userId),
		};
		var identity = new ClaimsIdentity(claims, ApiKeyAuthenticationDefaults.AuthenticationScheme);
		var context = new DefaultHttpContext
		{
			User = new ClaimsPrincipal(identity),
		};
		if (connectionId is not null)
		{
			context.Request.Headers["X-SignalR-Connection-Id"] = connectionId;
		}
		return context;
	}

	[Fact]
	public async Task NotifyCreated_EnqueuesAndFlushSendsNotificationWithCount1()
	{
		// Arrange
		Guid id = Guid.NewGuid();

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, id);
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "receipt" &&
				n.ChangeType == "created" &&
				n.Count == 1)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyUpdated_EnqueuesAndFlushSendsNotificationWithCount1()
	{
		// Arrange
		Guid id = Guid.NewGuid();

		// Act
		await _notifier.NotifyUpdated(CommittedEntityType.Account, id);
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "account" &&
				n.ChangeType == "updated" &&
				n.Count == 1)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyDeleted_EnqueuesAndFlushSendsNotificationWithCount1()
	{
		// Arrange
		Guid id = Guid.NewGuid();

		// Act
		await _notifier.NotifyDeleted(CommittedEntityType.Category, id);
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "category" &&
				n.ChangeType == "deleted" &&
				n.Count == 1)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyBulkChanged_With3Ids_SendsOneNotificationWithCount3()
	{
		// Arrange
		List<Guid> ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

		// Act
		await _notifier.NotifyBulkChanged(CommittedEntityType.Transaction, CommittedChangeType.Created, ids);
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "transaction" &&
				n.ChangeType == "created" &&
				n.Count == 3)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Once);
	}

	[Fact]
	public async Task NotifyBulkChanged_WithEmptyIds_SendsNothingOnFlush()
	{
		// Act
		await _notifier.NotifyBulkChanged(CommittedEntityType.Receipt, CommittedChangeType.Deleted, []);
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Never);
	}

	[Fact]
	public async Task NotifyAllChanged_SendsNotificationWithCount1AndNullId()
	{
		// Act
		await _notifier.NotifyAllChanged(CommittedEntityType.Category, CommittedChangeType.Updated);
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "category" &&
				n.ChangeType == "updated" &&
				n.Id == null &&
				n.Count == 1)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyAllChanged_SilentAndVisibleEvents_DoNotCoalesce()
	{
		await _notifier.NotifyAllChanged(CommittedEntityType.ItemEmbedding, CommittedChangeType.Updated, suppressToast: true);
		await _notifier.NotifyAllChanged(CommittedEntityType.ItemEmbedding, CommittedChangeType.Updated, suppressToast: false);

		await _notifier.FlushAsync();

		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "item-embedding"
				&& n.ChangeType == "updated"
				&& n.SuppressToast
				&& n.Count == 1)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "item-embedding"
				&& n.ChangeType == "updated"
				&& !n.SuppressToast
				&& n.Count == 1)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Exactly(2));
	}

	[Fact]
	public async Task MultipleDifferentPairs_ProduceSeparateNotificationsOnFlush()
	{
		// Arrange
		Guid id1 = Guid.NewGuid();
		Guid id2 = Guid.NewGuid();

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, id1);
		await _notifier.NotifyDeleted(CommittedEntityType.Category, id2);
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "receipt" &&
				n.ChangeType == "created" &&
				n.Count == 1)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "category" &&
				n.ChangeType == "deleted" &&
				n.Count == 1)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Exactly(2));
	}

	[Fact]
	public async Task Dispose_FlushesPendingNotifications()
	{
		// Arrange — use a separate notifier for this test so Dispose actually flushes
		var clientMock = new Mock<IEntityHubClient>();
		clientMock.Setup(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()))
			.Returns(Task.CompletedTask);
		Mock<IHubContext<EntityHub, IEntityHubClient>> hubContextMock = CreateHubContext(clientMock.Object);
		Mock<IHttpContextAccessor> httpContextAccessorMock = new();
		httpContextAccessorMock.Setup(a => a.HttpContext).Returns((HttpContext?)null);
		var notifier = new EntityChangeNotifier(hubContextMock.Object, CreateAudience(AuthorizedIds).Object, new EntityHubConnections(), httpContextAccessorMock.Object, TimeSpan.FromHours(1));

		Guid id = Guid.NewGuid();
		await notifier.NotifyCreated(CommittedEntityType.Receipt, id);

		// Act
		notifier.Dispose();

		// Assert
		clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "receipt" &&
				n.ChangeType == "created" &&
				n.Count == 1)),
			Times.Once);
	}

	[Fact]
	public async Task FlushAsync_WithNoPendingItems_SendsNothing()
	{
		// Act
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Never);
	}

	[Fact]
	public async Task NotifyCreated_WithJwtContext_SetsOriginFields()
	{
		// Arrange
		OpenConnection("conn-abc", "user-123");
		var context = CreateJwtHttpContext("user-123", "conn-abc");
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(context);

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.UserId == "user-123" &&
				n.AuthMethod == "jwt" &&
				n.ConnectionId == "conn-abc")),
			Times.Once);
	}

	// RECEIPTS-1192: the connection-id header is client-supplied and is part of the batch key, so only
	// an id naming one of the caller's own open hub connections is kept.

	[Fact]
	public async Task NotifyCreated_WithConnectionIdThatIsNotOpen_DropsConnectionId()
	{
		// Arrange
		var context = CreateJwtHttpContext("user-123", "conn-forged");
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(context);

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.UserId == "user-123" &&
				n.ConnectionId == null)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyCreated_WithAnotherUsersConnectionId_DropsConnectionId()
	{
		// Arrange — the id is open, but it belongs to someone else.
		OpenConnection("conn-victim", "user-victim");
		var context = CreateJwtHttpContext("user-123", "conn-victim");
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(context);

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.UserId == "user-123" &&
				n.ConnectionId == null)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyCreated_WithManyDistinctUnknownConnectionIds_CoalescesIntoOneBatch()
	{
		// Arrange — one open connection, plus a caller cycling through made-up ids.
		OpenConnection("conn-real", "user-123");
		for (int i = 0; i < 100; i++)
		{
			_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(CreateJwtHttpContext("user-123", $"conn-made-up-{i}"));
			await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		}

		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(CreateJwtHttpContext("user-123", "conn-real"));
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());

		// Act
		await _notifier.FlushAsync();

		// Assert — the made-up ids share one bucket; only the real connection gets its own.
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n => n.ConnectionId == null && n.Count == 100)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n => n.ConnectionId == "conn-real" && n.Count == 1)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Exactly(2));
	}

	[Fact]
	public async Task NotifyCreated_WithApiKeyContext_SetsAuthMethodToApikey()
	{
		// Arrange
		var context = CreateApiKeyHttpContext("user-456");
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(context);

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Account, Guid.NewGuid());
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.UserId == "user-456" &&
				n.AuthMethod == "apikey" &&
				n.ConnectionId == null)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyCreated_WithNoHttpContext_SetsNullOriginFields()
	{
		// Arrange — default mock already returns null HttpContext

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.UserId == null &&
				n.AuthMethod == null &&
				n.ConnectionId == null)),
			Times.Once);
	}

	[Fact]
	public async Task NotifyCreated_WithUnauthenticatedIdentity_SetsAuthMethodToNull()
	{
		// Arrange — HttpContext exists but identity has no AuthenticationType
		var context = new DefaultHttpContext();
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(context);

		// Act
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await _notifier.FlushAsync();

		// Assert
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.UserId == null &&
				n.AuthMethod == null)),
			Times.Once);
	}

	// RECEIPTS-794: a send failure mid-flush must be logged and must NOT permanently drop
	// notifications that were already dequeued.
	private static (Mock<IHubContext<EntityHub, IEntityHubClient>> HubContext, List<EntityChangeNotification> Delivered) BuildFailableHub(Func<bool> shouldFail)
	{
		List<EntityChangeNotification> delivered = [];
		var clientMock = new Mock<IEntityHubClient>();
		clientMock
			.Setup(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()))
			.Returns((EntityChangeNotification n) =>
			{
				if (shouldFail())
				{
					return Task.FromException(new InvalidOperationException("hub transport failure"));
				}

				delivered.Add(n);
				return Task.CompletedTask;
			});

		return (CreateHubContext(clientMock.Object), delivered);
	}

	private EntityChangeNotifier CreateNotifier(Mock<IHubContext<EntityHub, IEntityHubClient>> hubContext, Mock<ILogger<EntityChangeNotifier>> logger)
	{
		// Very long flush interval so the timer never fires; tests drive FlushAsync directly.
		return new EntityChangeNotifier(hubContext.Object, _audienceMock.Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1), logger.Object);
	}

	[Fact]
	public async Task FlushAsync_WhenSendThrows_LogsErrorAndDoesNotThrow()
	{
		// Arrange
		bool fail = true;
		var (hubContext, _) = BuildFailableHub(() => fail);
		var loggerMock = new Mock<ILogger<EntityChangeNotifier>>();
		using EntityChangeNotifier notifier = CreateNotifier(hubContext, loggerMock);
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());

		// Act — the hub throws while sending; FlushAsync must swallow and log, not propagate.
		Func<Task> act = notifier.FlushAsync;

		// Assert
		await act.Should().NotThrowAsync();
		loggerMock.Verify(
			x => x.Log(
				LogLevel.Error,
				It.IsAny<EventId>(),
				It.IsAny<It.IsAnyType>(),
				It.IsAny<Exception>(),
				It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
			Times.AtLeastOnce);
	}

	[Fact]
	public async Task FlushAsync_WhenSendThrows_RequeuesSoNotificationIsDeliveredOnRetry()
	{
		// Arrange
		bool fail = true;
		var (hubContext, delivered) = BuildFailableHub(() => fail);
		var loggerMock = new Mock<ILogger<EntityChangeNotifier>>();
		using EntityChangeNotifier notifier = CreateNotifier(hubContext, loggerMock);
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());

		// Act — first flush fails (nothing delivered), then the hub recovers and we flush again.
		await notifier.FlushAsync();
		delivered.Should().BeEmpty("the send failed, so nothing was delivered yet");

		fail = false;
		await notifier.FlushAsync();

		// Assert — the notification was re-enqueued on failure and delivered on the retry,
		// with its original aggregated count, rather than being permanently dropped.
		delivered.Should().ContainSingle();
		delivered[0].EntityType.Should().Be("receipt");
		delivered[0].ChangeType.Should().Be("created");
		delivered[0].Count.Should().Be(1);
	}

	[Fact]
	public async Task FlushAsync_WhenSendThrows_PreservesNotYetAttemptedBuckets()
	{
		// Arrange — two distinct pending notifications; the first send throws.
		bool fail = true;
		var (hubContext, delivered) = BuildFailableHub(() => fail);
		var loggerMock = new Mock<ILogger<EntityChangeNotifier>>();
		using EntityChangeNotifier notifier = CreateNotifier(hubContext, loggerMock);
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await notifier.NotifyDeleted(CommittedEntityType.Category, Guid.NewGuid());

		// Act — failing flush must re-enqueue BOTH the failed bucket and the one never attempted.
		await notifier.FlushAsync();
		fail = false;
		await notifier.FlushAsync();

		// Assert — both notifications survive and are delivered on retry.
		delivered.Should().HaveCount(2);
		delivered.Should().ContainSingle(n => n.EntityType == "receipt" && n.ChangeType == "created");
		delivered.Should().ContainSingle(n => n.EntityType == "category" && n.ChangeType == "deleted");
	}

	[Fact]
	public async Task FlushAsync_WhenSilentSendThrows_RequeuePreservesSuppressionAndSeparation()
	{
		bool fail = true;
		var (hubContext, delivered) = BuildFailableHub(() => fail);
		var loggerMock = new Mock<ILogger<EntityChangeNotifier>>();
		using EntityChangeNotifier notifier = CreateNotifier(hubContext, loggerMock);
		await notifier.NotifyAllChanged(CommittedEntityType.ItemEmbedding, CommittedChangeType.Updated, suppressToast: true);
		await notifier.NotifyAllChanged(CommittedEntityType.ItemEmbedding, CommittedChangeType.Updated, suppressToast: false);

		await notifier.FlushAsync();
		fail = false;
		await notifier.FlushAsync();

		delivered.Should().HaveCount(2);
		delivered.Should().ContainSingle(notification =>
			notification.SuppressToast && notification.Count == 1);
		delivered.Should().ContainSingle(notification =>
			!notification.SuppressToast && notification.Count == 1);
	}

	[Fact]
	public async Task SameEntityAndChange_DifferentOrigin_ProducesSeparateNotifications()
	{
		// Arrange — first call with user A
		var contextA = CreateJwtHttpContext("user-A", "conn-1");
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(contextA);
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());

		// Second call with user B
		var contextB = CreateJwtHttpContext("user-B", "conn-2");
		_httpContextAccessorMock.Setup(a => a.HttpContext).Returns(contextB);
		await _notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());

		// Act
		await _notifier.FlushAsync();

		// Assert — two separate notifications for the same entity/change but different origins
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "receipt" &&
				n.ChangeType == "created" &&
				n.UserId == "user-A")),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n =>
				n.EntityType == "receipt" &&
				n.ChangeType == "created" &&
				n.UserId == "user-B")),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Exactly(2));
	}

	// RECEIPTS-1181: recipients are the connections the audience still authorizes, resolved at send time.

	[Fact]
	public async Task FlushAsync_SendsOnlyToConnectionsTheAudienceAuthorized()
	{
		// Arrange
		IReadOnlyList<string>? addressed = null;
		Mock<IHubClients<IEntityHubClient>> hubClientsMock = new();
		hubClientsMock
			.Setup(c => c.Clients(It.IsAny<IReadOnlyList<string>>()))
			.Callback((IReadOnlyList<string> ids) => addressed = ids)
			.Returns(_clientMock.Object);
		Mock<IHubContext<EntityHub, IEntityHubClient>> hubContextMock = new();
		hubContextMock.Setup(h => h.Clients).Returns(hubClientsMock.Object);
		using EntityChangeNotifier notifier = new(hubContextMock.Object, _audienceMock.Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1));
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await notifier.NotifyDeleted(CommittedEntityType.Category, Guid.NewGuid());

		// Act
		await notifier.FlushAsync();

		// Assert — both notifications go to exactly the authorized ids; nothing is broadcast to All.
		addressed.Should().BeEquivalentTo(AuthorizedIds);
		hubClientsMock.Verify(c => c.All, Times.Never);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Exactly(2));
		_audienceMock.Verify(a => a.AuthorizedConnectionIdsAsync(It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task FlushAsync_WithNoPendingItems_DoesNotConsultAudience()
	{
		// Act
		await _notifier.FlushAsync();

		// Assert
		_audienceMock.Verify(a => a.AuthorizedConnectionIdsAsync(It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task FlushAsync_WhenAudienceIsEmpty_SendsNothing()
	{
		// Arrange
		Mock<IHubClients<IEntityHubClient>> hubClientsMock = new();
		Mock<IHubContext<EntityHub, IEntityHubClient>> hubContextMock = new();
		hubContextMock.Setup(h => h.Clients).Returns(hubClientsMock.Object);
		using EntityChangeNotifier notifier = new(hubContextMock.Object, CreateAudience([]).Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1));
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());

		// Act
		await notifier.FlushAsync();

		// Assert — no client proxy is even requested, so nothing can be broadcast.
		hubClientsMock.Verify(c => c.Clients(It.IsAny<IReadOnlyList<string>>()), Times.Never);
		hubClientsMock.Verify(c => c.All, Times.Never);
	}

	[Fact]
	public async Task FlushAsync_WhenAudienceIsEmpty_DropsNotificationRatherThanBacklogging()
	{
		// Arrange — nobody authorized is listening on the first flush; someone connects before the second.
		bool anyoneListening = false;
		Mock<IEntityHubAudience> audienceMock = new();
		audienceMock
			.Setup(a => a.AuthorizedConnectionIdsAsync(It.IsAny<CancellationToken>()))
			.ReturnsAsync(() => anyoneListening ? AuthorizedIds : []);
		using EntityChangeNotifier notifier = new(_hubContextMock.Object, audienceMock.Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1));
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());

		// Act
		await notifier.FlushAsync();
		anyoneListening = true;
		await notifier.FlushAsync();

		// Assert — change notifications are live hints; the earlier one is not replayed.
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Never);
	}

	[Fact]
	public async Task FlushAsync_WhenAudienceThrows_LogsErrorAndDeliversOnLaterFlush()
	{
		// Arrange
		bool audienceFails = true;
		Mock<IEntityHubAudience> audienceMock = new();
		audienceMock
			.Setup(a => a.AuthorizedConnectionIdsAsync(It.IsAny<CancellationToken>()))
			.Returns(() => audienceFails
				? Task.FromException<IReadOnlyList<string>>(new InvalidOperationException("identity store unavailable"))
				: Task.FromResult(AuthorizedIds));
		var loggerMock = new Mock<ILogger<EntityChangeNotifier>>();
		using EntityChangeNotifier notifier = new(_hubContextMock.Object, audienceMock.Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1), loggerMock.Object);
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		await notifier.NotifyBulkChanged(CommittedEntityType.Transaction, CommittedChangeType.Updated, [Guid.NewGuid(), Guid.NewGuid()]);

		// Act — the first flush cannot resolve recipients; it must not throw.
		Func<Task> firstFlush = notifier.FlushAsync;
		await firstFlush.Should().NotThrowAsync();

		// Assert — logged, nothing sent yet.
		loggerMock.Verify(
			x => x.Log(
				LogLevel.Error,
				It.IsAny<EventId>(),
				It.IsAny<It.IsAnyType>(),
				It.IsAny<InvalidOperationException>(),
				It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Never);

		// Act — the audience recovers.
		audienceFails = false;
		await notifier.FlushAsync();

		// Assert — every requeued batch is delivered once, with its original count.
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n => n.EntityType == "receipt" && n.ChangeType == "created" && n.Count == 1)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(
			It.Is<EntityChangeNotification>(n => n.EntityType == "transaction" && n.ChangeType == "updated" && n.Count == 2)),
			Times.Once);
		_clientMock.Verify(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()), Times.Exactly(2));
	}

	// RECEIPTS-1181: flushes are serialized. Each one queries the identity store for its audience.

	// The first audience lookup blocks until released; later ones answer at once.
	private static (Mock<IEntityHubAudience> Audience, TaskCompletionSource<IReadOnlyList<string>> FirstLookup, Func<int> Lookups) CreateBlockingAudience()
	{
		TaskCompletionSource<IReadOnlyList<string>> firstLookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
		int lookups = 0;
		Mock<IEntityHubAudience> audienceMock = new();
		audienceMock
			.Setup(a => a.AuthorizedConnectionIdsAsync(It.IsAny<CancellationToken>()))
			.Returns(() => Interlocked.Increment(ref lookups) == 1 ? firstLookup.Task : Task.FromResult(AuthorizedIds));
		return (audienceMock, firstLookup, () => Volatile.Read(ref lookups));
	}

	private static (Mock<IHubContext<EntityHub, IEntityHubClient>> HubContext, List<string> Delivered) CreateOrderRecordingHub()
	{
		List<string> delivered = [];
		Mock<IEntityHubClient> clientMock = new();
		clientMock
			.Setup(c => c.EntityChanged(It.IsAny<EntityChangeNotification>()))
			.Returns((EntityChangeNotification n) =>
			{
				lock (delivered)
				{
					delivered.Add($"{n.EntityType}:{n.ChangeType}");
				}

				return Task.CompletedTask;
			});
		return (CreateHubContext(clientMock.Object), delivered);
	}

	[Fact]
	public async Task TimerFlushAsync_WhileAFlushIsRunning_SkipsWithoutConsultingTheAudience()
	{
		// Arrange
		var (audienceMock, firstLookup, lookups) = CreateBlockingAudience();
		var (hubContext, delivered) = CreateOrderRecordingHub();
		using EntityChangeNotifier notifier = new(hubContext.Object, audienceMock.Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1));
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		Task running = notifier.TimerFlushAsync();
		lookups().Should().Be(1);

		// Act — a change arrives and the next tick fires while the first flush is still waiting on the store.
		await notifier.NotifyDeleted(CommittedEntityType.Category, Guid.NewGuid());
		Task overlapping = notifier.TimerFlushAsync();

		// Assert — the overlapping tick returned at once and did not repeat the lookup.
		overlapping.IsCompleted.Should().BeTrue();
		await overlapping;
		lookups().Should().Be(1);
		running.IsCompleted.Should().BeFalse();

		// Act — the store answers.
		firstLookup.SetResult(AuthorizedIds);
		await running;

		// Assert — the first flush sent only what it had dequeued; the audience was asked once.
		lookups().Should().Be(1);
		delivered.Should().Equal("receipt:created");

		// Act — the next tick.
		await notifier.TimerFlushAsync();

		// Assert — the change enqueued during the overlap goes out now.
		lookups().Should().Be(2);
		delivered.Should().Equal("receipt:created", "category:deleted");
	}

	[Fact]
	public async Task FlushAsync_WhileAFlushIsRunning_WaitsForItAndDeliversInOrder()
	{
		// Arrange
		var (audienceMock, firstLookup, lookups) = CreateBlockingAudience();
		var (hubContext, delivered) = CreateOrderRecordingHub();
		using EntityChangeNotifier notifier = new(hubContext.Object, audienceMock.Object, _connections, _httpContextAccessorMock.Object, TimeSpan.FromHours(1));
		await notifier.NotifyCreated(CommittedEntityType.Receipt, Guid.NewGuid());
		Task running = notifier.TimerFlushAsync();

		// Act — an explicit flush (Dispose's drain) is requested while the timer flush is blocked.
		await notifier.NotifyDeleted(CommittedEntityType.Category, Guid.NewGuid());
		Task waiting = notifier.FlushAsync();

		// Assert — it does not skip, and does not start a second lookup while the first is running.
		waiting.IsCompleted.Should().BeFalse();
		lookups().Should().Be(1);

		// Act
		firstLookup.SetResult(AuthorizedIds);
		await running;
		await waiting;

		// Assert — the waiting flush ran after the first one, so delivery stays in enqueue order.
		lookups().Should().Be(2);
		delivered.Should().Equal("receipt:created", "category:deleted");
	}
}
