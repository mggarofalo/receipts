using System.Security.Claims;
using API.Hubs;
using Common;
using FluentAssertions;
using Infrastructure.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Presentation.API.Tests.Hubs;

public class EntityHubAudienceTests : IDisposable
{
	private readonly Mock<UserManager<ApplicationUser>> _userManagerMock;
	private readonly UsersDbContext _db = new(new DbContextOptionsBuilder<UsersDbContext>()
		.UseInMemoryDatabase($"entity-hub-audience-{Guid.NewGuid()}")
		.Options);
	private int _userQueries;
	private readonly ServiceProvider _provider;
	private readonly Mock<IServiceScopeFactory> _scopeFactoryMock;
	private readonly EntityHubConnections _connections = new();
	private readonly EntityHubAudience _audience;

	public EntityHubAudienceTests()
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
		// The audience loads every user it needs through one query on Users; count how often it asks.
		_userManagerMock.Setup(m => m.Users).Returns(() =>
		{
			_userQueries++;
			return _db.Users;
		});

		ServiceCollection services = new();
		services.AddScoped(_ => _userManagerMock.Object);
		_provider = services.BuildServiceProvider();

		// Delegate to the real container, but observe how many scopes the audience opens.
		IServiceScopeFactory realFactory = _provider.GetRequiredService<IServiceScopeFactory>();
		_scopeFactoryMock = new Mock<IServiceScopeFactory>();
		_scopeFactoryMock.Setup(f => f.CreateScope()).Returns(() => realFactory.CreateScope());

		_audience = new EntityHubAudience(_connections, _scopeFactoryMock.Object, NullLogger<EntityHubAudience>.Instance);
	}

	public void Dispose()
	{
		_provider.Dispose();
		_db.Dispose();
		GC.SuppressFinalize(this);
	}

	private Mock<HubCallerContext> Connect(string connectionId, string? userId, string? stamp)
	{
		List<Claim> claims = [];
		if (userId is not null)
		{
			claims.Add(new Claim(ClaimTypes.NameIdentifier, userId));
		}

		if (stamp is not null)
		{
			claims.Add(new Claim(AuthClaimTypes.SecurityStamp, stamp));
		}

		Mock<HubCallerContext> context = new();
		context.Setup(c => c.ConnectionId).Returns(connectionId);
		context.Setup(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")));
		_connections.Add(context.Object);
		return context;
	}

	private ApplicationUser GivenUser(string id, string stamp, bool lockedOut = false)
	{
		ApplicationUser user = new()
		{
			Id = id,
			Email = $"{id}@example.com",
			UserName = $"{id}@example.com",
			SecurityStamp = stamp,
		};
		_db.Users.Add(user);
		_db.SaveChanges();
		_userManagerMock.Setup(m => m.IsLockedOutAsync(It.Is<ApplicationUser>(u => u.Id == id))).ReturnsAsync(lockedOut);
		return user;
	}

	private void AssertNoPerUserLookup() =>
		_userManagerMock.Verify(m => m.FindByIdAsync(It.IsAny<string>()), Times.Never);

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_ValidConnection_IsReturnedAndNotAborted()
	{
		// Arrange
		GivenUser("user-1", "stamp-current");
		Mock<HubCallerContext> connection = Connect("conn-1", "user-1", "stamp-current");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().Equal("conn-1");
		connection.Verify(c => c.Abort(), Times.Never);
		_connections.Snapshot().Should().ContainSingle(c => c.ConnectionId == "conn-1");
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_StampRotated_AbortsRemovesAndExcludes()
	{
		// Arrange — the user's stamp changed (disable, role change, password reset) after the socket opened.
		GivenUser("user-1", "stamp-rotated");
		Mock<HubCallerContext> connection = Connect("conn-1", "user-1", "stamp-old");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().BeEmpty();
		connection.Verify(c => c.Abort(), Times.Once);
		_connections.Snapshot().Should().BeEmpty();
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_UserLockedOut_AbortsRemovesAndExcludes()
	{
		// Arrange — stamp still matches, but the account is locked out.
		GivenUser("user-1", "stamp-current", lockedOut: true);
		Mock<HubCallerContext> connection = Connect("conn-1", "user-1", "stamp-current");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().BeEmpty();
		connection.Verify(c => c.Abort(), Times.Once);
		_connections.Snapshot().Should().BeEmpty();
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_UserDeleted_AbortsRemovesAndExcludes()
	{
		// Arrange — nobody with this id is in the store.
		GivenUser("user-other", "stamp-current");
		Mock<HubCallerContext> connection = Connect("conn-1", "user-gone", "stamp-current");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().BeEmpty();
		connection.Verify(c => c.Abort(), Times.Once);
		_connections.Snapshot().Should().BeEmpty();
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_MissingStampClaim_AbortsRemovesAndExcludesWithoutLookup()
	{
		// Arrange — a token minted before security stamps existed fails closed.
		GivenUser("user-1", "stamp-current");
		Mock<HubCallerContext> connection = Connect("conn-1", "user-1", stamp: null);

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().BeEmpty();
		connection.Verify(c => c.Abort(), Times.Once);
		_connections.Snapshot().Should().BeEmpty();
		_userQueries.Should().Be(0);
		AssertNoPerUserLookup();
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_MixedConnections_KeepsOnlyTheValidOnes()
	{
		// Arrange
		GivenUser("user-ok", "stamp-ok");
		GivenUser("user-revoked", "stamp-new");
		Mock<HubCallerContext> valid = Connect("conn-ok", "user-ok", "stamp-ok");
		Mock<HubCallerContext> revoked = Connect("conn-revoked", "user-revoked", "stamp-old");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().Equal("conn-ok");
		valid.Verify(c => c.Abort(), Times.Never);
		revoked.Verify(c => c.Abort(), Times.Once);
		_connections.Snapshot().Select(c => c.ConnectionId).Should().Equal("conn-ok");
		_userQueries.Should().Be(1);
		AssertNoPerUserLookup();
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_TwoConnectionsOfSameUser_QueriesUsersOnce()
	{
		// Arrange — e.g. two browser tabs.
		GivenUser("user-1", "stamp-current");
		Connect("conn-tab-1", "user-1", "stamp-current");
		Connect("conn-tab-2", "user-1", "stamp-current");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().BeEquivalentTo(["conn-tab-1", "conn-tab-2"]);
		_userQueries.Should().Be(1);
		AssertNoPerUserLookup();
		_scopeFactoryMock.Verify(f => f.CreateScope(), Times.Once);
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_SameUserWithOldAndNewStamp_OneQueryClosesOnlyTheStaleSocket()
	{
		// Arrange — one tab reconnected after a password change; the other still holds the old token.
		GivenUser("user-1", "stamp-new");
		Mock<HubCallerContext> fresh = Connect("conn-fresh", "user-1", "stamp-new");
		Mock<HubCallerContext> stale = Connect("conn-stale", "user-1", "stamp-old");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().Equal("conn-fresh");
		fresh.Verify(c => c.Abort(), Times.Never);
		stale.Verify(c => c.Abort(), Times.Once);
		_userQueries.Should().Be(1);
		AssertNoPerUserLookup();
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_ManyUsers_LoadsThemAllInOneQuery()
	{
		// Arrange
		GivenUser("user-a", "stamp-a");
		GivenUser("user-b", "stamp-b");
		GivenUser("user-c", "stamp-c");
		Connect("conn-a", "user-a", "stamp-a");
		Connect("conn-b", "user-b", "stamp-b");
		Connect("conn-c", "user-c", "stamp-c");

		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().BeEquivalentTo(["conn-a", "conn-b", "conn-c"]);
		_userQueries.Should().Be(1);
		AssertNoPerUserLookup();
	}

	[Fact]
	public async Task AuthorizedConnectionIdsAsync_NoConnections_ReturnsEmptyWithoutCreatingScope()
	{
		// Act
		IReadOnlyList<string> authorized = await _audience.AuthorizedConnectionIdsAsync();

		// Assert
		authorized.Should().BeEmpty();
		_scopeFactoryMock.Verify(f => f.CreateScope(), Times.Never);
		_userQueries.Should().Be(0);
		AssertNoPerUserLookup();
	}

	// Only the identity columns the audience reads; ApplicationUser's API-key navigation stays out.
	private sealed class UsersDbContext(DbContextOptions<UsersDbContext> options) : DbContext(options)
	{
		public DbSet<ApplicationUser> Users => Set<ApplicationUser>();

		protected override void OnModelCreating(ModelBuilder modelBuilder) =>
			modelBuilder.Entity<ApplicationUser>().Ignore(user => user.ApiKeys);
	}
}
