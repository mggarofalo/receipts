using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using API.Configuration;
using API.Controllers;
using API.Generated.Dtos;
using Application.Interfaces.Services;
using Application.Models;
using Common;
using FluentAssertions;
using Infrastructure.Entities;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;

namespace Infrastructure.IntegrationTests;

/// <summary>
/// A private PostgreSQL fixture keeps global Admin membership counts independent from other
/// integration classes. Real Identity stores, signed JWTs, API keys, authorization policies,
/// and both production controllers participate; only audit delivery is stubbed.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class RoleManagementTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
	private WebApplication _app = null!;
	private readonly StoreFailure _failure = new();
	private RecordingLiveConnectionRevoker _liveConnections = null!;
	// An enabled Admin, distinct from every target, for service calls that do not test the actor.
	private string _actorId = null!;
	private static readonly IConfiguration Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
	{
		["Jwt:Key"] = "role-tests-signing-key-at-least-32-characters!!",
		["Jwt:Issuer"] = "role-tests",
		["Jwt:Audience"] = "role-tests",
	}).Build();

	public async Task InitializeAsync()
	{
		await using (ApplicationDbContext context = fixture.CreateDbContext())
		{
			await context.ApiKeys.ExecuteDeleteAsync();
			await context.Users.ExecuteDeleteAsync();
		}
		WebApplicationBuilder builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Logging.SetMinimumLevel(LogLevel.Warning);
		builder.Services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new ContextFactory(fixture));
		builder.Services.AddScoped(_ => fixture.CreateDbContext());
		builder.Services.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
		builder.Services.Replace(ServiceDescriptor.Scoped<IUserStore<ApplicationUser>>(provider =>
			new FailingUserStore(provider.GetRequiredService<ApplicationDbContext>(), _failure)));
		builder.Services.AddScoped<IRoleManagementService, RoleManagementService>();
		builder.Services.AddScoped<IUserService, UserService>();
		builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
		builder.Services.AddSingleton<ITokenService>(new TokenService(Configuration, TimeProvider.System));
		builder.Services.AddSingleton(Mock.Of<IAuthAuditService>());
		_liveConnections = new RecordingLiveConnectionRevoker(fixture);
		builder.Services.AddSingleton<ILiveConnectionRevoker>(_liveConnections);
		builder.Services.AddAuthServices(Configuration);
		builder.Services.AddControllers().AddApplicationPart(typeof(UsersController).Assembly);
		_app = builder.Build();
		_app.UseAuthentication();
		_app.UseAuthorization();
		_app.MapControllers();
		_app.MapGet("/ordinary", () => Results.Ok()).RequireAuthorization();
		_app.MapGet("/admin", () => Results.Ok()).RequireAuthorization("RequireAdmin");
		await _app.StartAsync();
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		RoleManager<IdentityRole> roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
		foreach (string role in AppRoles.All)
		{
			if (!await roles.RoleExistsAsync(role))
			{
				(await roles.CreateAsync(new IdentityRole(role))).Succeeded.Should().BeTrue();
			}
		}
		_actorId = (await CreateUserAsync(AppRoles.Admin)).Id;
	}

	public async Task DisposeAsync() => await _app.DisposeAsync();

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Demotion_BothRoutes_ImmediatelyInvalidatesOldJwt_AndApiKeyReadsLiveRoles(bool replace)
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin, AppRoles.User);
		string oldToken = await MintAsync(target.Id);
		string actorToken = await MintAsync(actor.Id);
		CreateApiKeyResult key;
		await using (AsyncServiceScope scope = _app.Services.CreateAsyncScope())
		{
			key = await scope.ServiceProvider.GetRequiredService<IApiKeyService>().CreateApiKeyAsync(target.Id, "role test", null);
		}
		(await GetStatusAsync(oldToken, "/admin")).Should().Be(HttpStatusCode.OK);
		(await GetStatusAsync(key.RawKey, "/admin", apiKey: true)).Should().Be(HttpStatusCode.OK);

		using HttpResponseMessage result = await DemoteAsync(actorToken, target, replace);

		result.StatusCode.Should().Be(HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
		(await GetStatusAsync(oldToken, "/ordinary")).Should().Be(HttpStatusCode.Unauthorized);
		(await GetStatusAsync(oldToken, "/admin")).Should().Be(HttpStatusCode.Unauthorized);
		string freshToken = await MintAsync(target.Id);
		(await GetStatusAsync(freshToken, "/ordinary")).Should().Be(HttpStatusCode.OK);
		(await GetStatusAsync(freshToken, "/admin")).Should().Be(HttpStatusCode.Forbidden);
		(await GetStatusAsync(actorToken, "/admin")).Should().Be(HttpStatusCode.OK);
		(await GetStatusAsync(key.RawKey, "/ordinary", apiKey: true)).Should().Be(HttpStatusCode.OK);
		(await GetStatusAsync(key.RawKey, "/admin", apiKey: true)).Should().Be(HttpStatusCode.Forbidden);
		await using ApplicationDbContext context = fixture.CreateDbContext();
		(await context.ApiKeys.SingleAsync(k => k.Id == key.Id)).IsRevoked.Should().BeFalse();
		List<Entities.Audit.FieldChange> roleChanges = (await context.AuditLogs
				.Where(log => log.EntityType == nameof(ApplicationUser) && log.EntityId == target.Id).ToListAsync())
			.SelectMany(log => log.GetChanges()).Where(change => change.FieldName == RoleManagementService.RolesField).ToList();
		roleChanges.Should().ContainSingle("the change log records the membership change, not the stamps")
			.Which.Should().BeEquivalentTo(new { OldValue = "Admin, User", NewValue = "User" });
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MixedSubjects_NonAdminApiKeyIsRejectedByAdminPolicyBeforeSelfDemotionGuard(bool replace)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser keyOwner = await CreateUserAsync(AppRoles.User);
		await CreateUserAsync(AppRoles.Admin);
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		CreateApiKeyResult key = await scope.ServiceProvider.GetRequiredService<IApiKeyService>().CreateApiKeyAsync(keyOwner.Id, "other subject", null);
		using HttpClient client = Client(await MintAsync(target.Id));
		client.DefaultRequestHeaders.Add("X-API-Key", key.RawKey);

		using HttpResponseMessage result = replace
			? await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest { Email = "changed@example.com", Role = AppRoles.User })
			: await client.DeleteAsync($"/api/users/{target.Id}/roles/Admin");

		result.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		result.Content.Headers.ContentType.Should().BeNull();
		(await result.Content.ReadAsStringAsync()).Should().BeEmpty();
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
	}

	[Fact]
	public async Task SameSubjectJwtAndApiKey_CanManageAnotherUsersRoles()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		CreateApiKeyResult key = await scope.ServiceProvider.GetRequiredService<IApiKeyService>().CreateApiKeyAsync(actor.Id, "same subject", null);
		using HttpClient client = Client(await MintAsync(actor.Id));
		client.DefaultRequestHeaders.Add("X-API-Key", key.RawKey);

		using HttpResponseMessage result = await client.PostAsync($"/api/users/{target.Id}/roles/Admin", null);

		result.StatusCode.Should().Be(HttpStatusCode.NoContent);
		(await GetStatusAsync(await MintAsync(target.Id), "/admin")).Should().Be(HttpStatusCode.OK);
	}

	[Fact]
	public async Task Promotion_InvalidatesOldJwt_AndNewJwtHasAdminRole()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		string oldToken = await MintAsync(target.Id);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.PostAsync($"/api/users/{target.Id}/roles/Admin", null);

		result.StatusCode.Should().Be(HttpStatusCode.NoContent);
		(await GetStatusAsync(oldToken, "/ordinary")).Should().Be(HttpStatusCode.Unauthorized);
		(await GetStatusAsync(await MintAsync(target.Id), "/admin")).Should().Be(HttpStatusCode.OK);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SelfDemotion_BothRoutes_IsRejectedWithoutChangingProfileRolesOrStamp(bool replace)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin, AppRoles.User);
		await CreateUserAsync(AppRoles.Admin);
		string token = await MintAsync(target.Id);

		using HttpResponseMessage result = await DemoteAsync(token, target, replace);

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await result.Content.ReadAsStringAsync()).Should().Contain("Cannot remove your own Admin role");
		await AssertUnchangedAsync(target, [AppRoles.Admin, AppRoles.User]);
		(await GetStatusAsync(token, "/admin")).Should().Be(HttpStatusCode.OK);
	}

	[Theory]
	[InlineData(RoleChangeMode.Add, "User")]
	[InlineData(RoleChangeMode.Remove, "Admin")]
	[InlineData(RoleChangeMode.Replace, "User")]
	public async Task EffectiveNoOp_PreservesStampAndExistingJwt(RoleChangeMode mode, string role)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		string token = await MintAsync(target.Id);
		UserProfileUpdate? profile = mode == RoleChangeMode.Replace ? new(target.Email!, "Edited", "Profile", false) : null;

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, mode, [role], profile);

		result.Status.Should().Be(RoleChangeStatus.Success);
		await using ApplicationDbContext context = fixture.CreateDbContext();
		ApplicationUser stored = await context.Users.SingleAsync(u => u.Id == target.Id);
		stored.SecurityStamp.Should().Be(target.SecurityStamp);
		if (profile is not null)
		{
			stored.FirstName.Should().Be("Edited");
		}

		(await GetStatusAsync(token, "/ordinary")).Should().Be(HttpStatusCode.OK);
	}

	[Theory]
	[InlineData(RoleChangeMode.Remove)]
	[InlineData(RoleChangeMode.Replace)]
	public async Task NonAdminActor_IsRefusedUnderTheLock_AndRejectedProfileDoesNotPersist(RoleChangeMode mode)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser actor = await CreateUserAsync(AppRoles.User);
		UserProfileUpdate? profile = mode == RoleChangeMode.Replace ? new("changed@example.com", "Changed", "Name", false) : null;

		RoleChangeResult result = await ChangeAsync(target.Id, actor.Id, mode,
			mode == RoleChangeMode.Remove ? [AppRoles.Admin] : [AppRoles.User], profile);

		result.Status.Should().Be(RoleChangeStatus.Conflict);
		result.Errors.Should().Contain(NotAnEnabledAdmin);
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
	}

	[Fact]
	public async Task MissingActor_IsRefusedUnderTheLock()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);

		RoleChangeResult result = await DeactivateAsync(target.Id, "deleted-actor");

		result.Status.Should().Be(RoleChangeStatus.Conflict);
		await AssertUnchangedAsync(target, [AppRoles.User]);
	}

	[Fact]
	public async Task SelfDisable_IsRejectedBeforeProfileOrRoleChanges()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		using HttpClient client = Client(await MintAsync(target.Id));

		using HttpResponseMessage result = await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
		{
			Email = "changed@example.com",
			FirstName = "Changed",
			Role = "Admin",
			IsDisabled = true,
		});

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await result.Content.ReadAsStringAsync()).Should().Contain("Cannot disable your own account");
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
	}

	[Fact]
	public async Task DisableThenEnable_PreservesLockoutSupport_AndInvalidatesJwtWhenDisabling()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		string oldToken = await MintAsync(target.Id);
		using HttpClient client = Client(await MintAsync(actor.Id));
		UpdateUserRequest request = new() { Email = target.Email!, Role = AppRoles.User, IsDisabled = true };

		using HttpResponseMessage disabled = await client.PutAsJsonAsync($"/api/users/{target.Id}", request);
		disabled.StatusCode.Should().Be(HttpStatusCode.NoContent);
		await AssertDisabledAsync(target, key.Id);
		(await GetStatusAsync(oldToken, "/ordinary")).Should().Be(HttpStatusCode.Unauthorized);
		(await GetStatusAsync(key.RawKey, "/ordinary", apiKey: true)).Should().Be(HttpStatusCode.Unauthorized);
		request.IsDisabled = false;
		using HttpResponseMessage enabled = await client.PutAsJsonAsync($"/api/users/{target.Id}", request);
		enabled.StatusCode.Should().Be(HttpStatusCode.NoContent);
		await using ApplicationDbContext enabledContext = fixture.CreateDbContext();
		ApplicationUser enabledUser = await enabledContext.Users.SingleAsync(u => u.Id == target.Id);
		enabledUser.LockoutEnabled.Should().BeTrue();
		enabledUser.LockoutEnd.Should().BeNull();
		// Re-enabling revives neither the old refresh session nor the revoked keys.
		enabledUser.RefreshToken.Should().BeNull();
		(await enabledContext.ApiKeys.SingleAsync(k => k.Id == key.Id)).IsRevoked.Should().BeTrue();
		(await GetStatusAsync(key.RawKey, "/ordinary", apiKey: true)).Should().Be(HttpStatusCode.Unauthorized);
		(await GetStatusAsync(await MintAsync(target.Id), "/ordinary")).Should().Be(HttpStatusCode.OK);
	}

	[Fact]
	public async Task Deactivate_HasTheSameSideEffectsAsDisablingThroughUpdate()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		string oldToken = await MintAsync(target.Id);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.DeleteAsync($"/api/users/{target.Id}");

		result.StatusCode.Should().Be(HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
		await AssertDisabledAsync(target, key.Id);
		(await GetStatusAsync(oldToken, "/ordinary")).Should().Be(HttpStatusCode.Unauthorized);
		(await GetStatusAsync(key.RawKey, "/ordinary", apiKey: true)).Should().Be(HttpStatusCode.Unauthorized);
		await using ApplicationDbContext context = fixture.CreateDbContext();
		ApplicationUser stored = await context.Users.SingleAsync(u => u.Id == target.Id);
		stored.FirstName.Should().Be(target.FirstName);
		stored.Email.Should().Be(target.Email);
	}

	[Fact]
	public async Task SelfDeactivate_IsRejectedWithoutChanges()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		await CreateUserAsync(AppRoles.Admin);
		await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		string token = await MintAsync(target.Id);
		using HttpClient client = Client(token);

		using HttpResponseMessage result = await client.DeleteAsync($"/api/users/{target.Id}");

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		result.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		(await result.Content.ReadAsStringAsync()).Should().Contain("Cannot disable your own account");
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
		await AssertKeyRevokedAsync(key.Id, false);
		(await GetStatusAsync(token, "/admin")).Should().Be(HttpStatusCode.OK);
	}

	[Fact]
	public async Task DeactivateMissingUser_ReturnsNotFound()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.DeleteAsync($"/api/users/{Guid.NewGuid()}");

		result.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Fact]
	public async Task ReEnable_OfEnabledUserWithTemporaryLockout_KeepsTheLockoutSessionKeysAndStamp()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		DateTimeOffset lockoutEnd = await LockTemporarilyAsync(target);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
		{
			Email = target.Email!,
			FirstName = "Edited",
			Role = AppRoles.User,
			IsDisabled = false,
		});

		result.StatusCode.Should().Be(HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
		await using ApplicationDbContext context = fixture.CreateDbContext();
		ApplicationUser stored = await context.Users.SingleAsync(u => u.Id == target.Id);
		stored.FirstName.Should().Be("Edited");
		stored.LockoutEnabled.Should().BeTrue();
		stored.LockoutEnd.Should().Be(lockoutEnd);
		stored.SecurityStamp.Should().Be(target.SecurityStamp);
		// An enabled account is not re-enabled, so nothing it holds is ended.
		stored.RefreshToken.Should().Be(target.RefreshToken);
		stored.RefreshTokenExpiresAt.Should().Be(target.RefreshTokenExpiresAt);
		await AssertKeyRevokedAsync(key.Id, false);
	}

	[Fact]
	public async Task ReEnable_OfLegacyDisabledUser_EndsTheSessionKeysAndJwtsTheOldDisableLeft()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		string refreshToken = await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		string oldToken = await MintAsync(target.Id);
		// Older code disabled by lockout alone: the refresh session, keys and stamp survived it.
		await using (ApplicationDbContext context = fixture.CreateDbContext())
		{
			await context.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(update => update
				.SetProperty(u => u.LockoutEnabled, true)
				.SetProperty(u => u.LockoutEnd, ApplicationUser.DisabledLockoutEnd));
		}
		await AssertKeyRevokedAsync(key.Id, false);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
		{
			Email = target.Email!,
			Role = AppRoles.User,
			IsDisabled = false,
		});

		result.StatusCode.Should().Be(HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
		using HttpResponseMessage refresh = await RefreshAsync(refreshToken);
		refresh.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		await AssertKeyRevokedAsync(key.Id, true);
		(await GetStatusAsync(key.RawKey, "/ordinary", apiKey: true)).Should().Be(HttpStatusCode.Unauthorized);
		(await GetStatusAsync(oldToken, "/ordinary")).Should().Be(HttpStatusCode.Unauthorized);
		await using (ApplicationDbContext context = fixture.CreateDbContext())
		{
			ApplicationUser stored = await context.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id);
			stored.IsDisabled.Should().BeFalse();
			stored.LockoutEnd.Should().BeNull();
			stored.RefreshToken.Should().BeNull();
			stored.RefreshTokenExpiresAt.Should().BeNull();
			stored.SecurityStamp.Should().NotBe(target.SecurityStamp);
		}
		(await GetStatusAsync(await MintAsync(target.Id), "/ordinary")).Should().Be(HttpStatusCode.OK, "the re-enabled account can sign in again");
	}

	[Fact]
	public async Task EditWithoutRole_KeepsEveryRoleAndTheStamp()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin, AppRoles.User);
		string targetToken = await MintAsync(target.Id);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
		{
			Email = target.Email!,
			FirstName = "Renamed",
			IsDisabled = false,
		});

		result.StatusCode.Should().Be(HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser stored = (await manager.FindByIdAsync(target.Id))!;
		stored.FirstName.Should().Be("Renamed");
		(await manager.GetRolesAsync(stored)).Should().BeEquivalentTo([AppRoles.Admin, AppRoles.User]);
		stored.SecurityStamp.Should().Be(target.SecurityStamp, "no role or account state changed");
		(await GetStatusAsync(targetToken, "/admin")).Should().Be(HttpStatusCode.OK);
	}

	[Fact]
	public async Task SelfDisable_WithoutRole_IsRejected()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		using HttpClient client = Client(await MintAsync(target.Id));

		using HttpResponseMessage result = await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
		{
			Email = "changed@example.com",
			IsDisabled = true,
		});

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await result.Content.ReadAsStringAsync()).Should().Contain("Cannot disable your own account");
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
	}

	[Fact]
	public async Task PromoteAndDisable_OfANonAdmin_ByTheOnlyEnabledAdmin_Succeeds()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		string actorToken = await MintAsync(actor.Id);
		using HttpClient client = Client(actorToken);

		using HttpResponseMessage result = await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
		{
			Email = target.Email!,
			Role = AppRoles.Admin,
			IsDisabled = true,
		});

		result.StatusCode.Should().Be(HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser stored = (await manager.FindByIdAsync(target.Id))!;
		stored.IsDisabled.Should().BeTrue();
		(await manager.GetRolesAsync(stored)).Should().BeEquivalentTo([AppRoles.Admin]);
		// The count of enabled Admins never dropped: the only one is still enabled and in charge.
		ApplicationUser storedActor = (await manager.FindByIdAsync(actor.Id))!;
		storedActor.IsDisabled.Should().BeFalse();
		(await GetStatusAsync(actorToken, "/admin")).Should().Be(HttpStatusCode.OK);
	}

	[Fact]
	public async Task DisabledAndEnabledAccount_AreReportedOnlyForTheirOwnEdge()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		ApplicationUser deactivated = await CreateUserAsync(AppRoles.User);
		UserProfileUpdate Profile(bool disabled) => new(target.Email!, "Original", "Name", disabled);
		Task<RoleChangeResult> Replace(string role, bool disabled) =>
			ChangeAsync(target.Id, _actorId, RoleChangeMode.Replace, [role], Profile(disabled));

		RoleChangeResult plainEdit = await Replace(AppRoles.User, false);
		RoleChangeResult firstDisable = await Replace(AppRoles.User, true);
		RoleChangeResult repeatDisable = await Replace(AppRoles.User, true);
		RoleChangeResult repeatDeactivate = await DeactivateAsync(target.Id, _actorId);
		RoleChangeResult reEnable = await Replace(AppRoles.User, false);
		RoleChangeResult roleChange = await ChangeAsync(target.Id, _actorId, RoleChangeMode.Add, [AppRoles.Admin]);
		RoleChangeResult firstDeactivate = await DeactivateAsync(deactivated.Id, _actorId);

		RoleChangeResult[] all = [plainEdit, firstDisable, repeatDisable, repeatDeactivate, reEnable, roleChange, firstDeactivate];
		all.Should().OnlyContain(r => r.Status == RoleChangeStatus.Success);
		all.Select(r => r.DisabledAccount).Should().Equal(false, true, false, false, false, false, true);
		all.Select(r => r.EnabledAccount).Should().Equal(false, false, false, false, true, false, false);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task RepeatDisable_OfADisabledUser_LeavesStampSessionAndKeysAlone(bool throughUpdate)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		(await ChangeAsync(target.Id, _actorId, RoleChangeMode.Replace, [AppRoles.User],
			new UserProfileUpdate(target.Email!, "Original", "Name", true))).DisabledAccount.Should().BeTrue();
		// Credentials a disable left behind, as an older lockout-only disable did. A repeat disable
		// is no edge, so it must not end them; the lockout still refuses them until re-enable does.
		string refreshToken = await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		ApplicationUser disabled;
		await using (ApplicationDbContext context = fixture.CreateDbContext())
		{
			disabled = await context.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id);
		}

		RoleChangeResult result = throughUpdate
			? await ChangeAsync(target.Id, _actorId, RoleChangeMode.Replace, [AppRoles.User],
				new UserProfileUpdate(target.Email!, "Original", "Name", true))
			: await DeactivateAsync(target.Id, _actorId);

		result.Status.Should().Be(RoleChangeStatus.Success);
		result.DisabledAccount.Should().BeFalse();
		result.EnabledAccount.Should().BeFalse();
		await using (ApplicationDbContext context = fixture.CreateDbContext())
		{
			ApplicationUser stored = await context.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id);
			stored.IsDisabled.Should().BeTrue();
			stored.SecurityStamp.Should().Be(disabled.SecurityStamp);
			stored.RefreshToken.Should().Be(disabled.RefreshToken);
			stored.RefreshTokenExpiresAt.Should().Be(disabled.RefreshTokenExpiresAt);
		}
		await AssertKeyRevokedAsync(key.Id, false);
		(await GetStatusAsync(key.RawKey, "/ordinary", apiKey: true)).Should().Be(HttpStatusCode.Unauthorized);
		(await GetStatusAsync(await MintAsync(target.Id), "/ordinary")).Should().Be(HttpStatusCode.Unauthorized);
		using HttpResponseMessage refresh = await RefreshAsync(refreshToken);
		refresh.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task GetUser_ReportsDisabled_ForAdministratorDisable_ButNotForTemporaryLockout()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser locked = await CreateUserAsync(AppRoles.User);
		ApplicationUser disabled = await CreateUserAsync(AppRoles.User);
		await LockTemporarilyAsync(locked);
		using HttpClient client = Client(await MintAsync(actor.Id));
		(await client.DeleteAsync($"/api/users/{disabled.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

		UserSummaryResponse? lockedSummary = await client.GetFromJsonAsync<UserSummaryResponse>($"/api/users/{locked.Id}");
		UserSummaryResponse? disabledSummary = await client.GetFromJsonAsync<UserSummaryResponse>($"/api/users/{disabled.Id}");
		UserListResponse? list = await client.GetFromJsonAsync<UserListResponse>("/api/users?limit=100");

		lockedSummary!.IsDisabled.Should().BeFalse();
		disabledSummary!.IsDisabled.Should().BeTrue();
		list!.Data.Single(u => u.Id == locked.Id).IsDisabled.Should().BeFalse();
		list.Data.Single(u => u.Id == disabled.Id).IsDisabled.Should().BeTrue();
	}

	[Theory]
	[InlineData("remove")]
	[InlineData("demote")]
	[InlineData("demote-and-disable")]
	[InlineData("disable")]
	[InlineData("deactivate")]
	[InlineData("promote")]
	public async Task DisabledAdmin_CannotAct_OnAnyRoute(string operation)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser disabled = await CreateUserAsync(AppRoles.Admin);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		(await DeactivateAsync(disabled.Id, _actorId)).Status.Should().Be(RoleChangeStatus.Success);

		RoleChangeResult result = operation switch
		{
			"remove" => await ChangeAsync(target.Id, disabled.Id, RoleChangeMode.Remove, [AppRoles.Admin]),
			"demote" => await ChangeAsync(target.Id, disabled.Id, RoleChangeMode.Replace, [AppRoles.User],
				new UserProfileUpdate(target.Email!, "Changed", "Name", false)),
			"demote-and-disable" => await ChangeAsync(target.Id, disabled.Id, RoleChangeMode.Replace, [AppRoles.User],
				new UserProfileUpdate(target.Email!, "Changed", "Name", true)),
			"disable" => await ChangeAsync(target.Id, disabled.Id, RoleChangeMode.Replace, [AppRoles.Admin],
				new UserProfileUpdate(target.Email!, "Changed", "Name", true)),
			"promote" => await ChangeAsync(target.Id, disabled.Id, RoleChangeMode.Add, [AppRoles.User]),
			_ => await DeactivateAsync(target.Id, disabled.Id),
		};

		result.Status.Should().Be(RoleChangeStatus.Conflict);
		result.Errors.Should().Contain(NotAnEnabledAdmin);
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
		await AssertKeyRevokedAsync(key.Id, false);
	}

	[Fact]
	public async Task RemovingAdminFromADisabledAdmin_Succeeds_WhileAnotherAdminIsEnabled()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser disabled = await CreateUserAsync(AppRoles.Admin, AppRoles.User);
		using HttpClient client = Client(await MintAsync(actor.Id));
		(await client.DeleteAsync($"/api/users/{disabled.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

		using HttpResponseMessage result = await client.DeleteAsync($"/api/users/{disabled.Id}/roles/Admin");

		result.StatusCode.Should().Be(HttpStatusCode.NoContent, await result.Content.ReadAsStringAsync());
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser stored = (await manager.FindByIdAsync(disabled.Id))!;
		(await manager.GetRolesAsync(stored)).Should().BeEquivalentTo([AppRoles.User]);
		stored.IsDisabled.Should().BeTrue("removing a role does not re-enable the account");
	}

	[Fact]
	public async Task RemovingAdminFromALegacyDisabledAdmin_Succeeds()
	{
		ApplicationUser disabled = await CreateUserAsync(AppRoles.Admin);
		await using (ApplicationDbContext context = fixture.CreateDbContext())
		{
			await context.Users.Where(u => u.Id == disabled.Id).ExecuteUpdateAsync(update => update
				.SetProperty(u => u.LockoutEnabled, true)
				.SetProperty(u => u.LockoutEnd, ApplicationUser.DisabledLockoutEnd));
		}

		RoleChangeResult result = await ChangeAsync(disabled.Id, _actorId, RoleChangeMode.Remove, [AppRoles.Admin]);

		result.Status.Should().Be(RoleChangeStatus.Success);
	}

	[Fact]
	public async Task DisabledUser_CannotRefresh_AndReEnablingDoesNotReviveTheOldRefreshToken()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		string seeded = await SeedRefreshSessionAsync(target);
		using HttpResponseMessage beforeDisable = await RefreshAsync(seeded);
		beforeDisable.StatusCode.Should().Be(HttpStatusCode.OK, "the harness must be able to refresh a live session");
		string refreshToken = (await beforeDisable.Content.ReadFromJsonAsync<TokenResponse>())!.RefreshToken;
		using HttpClient client = Client(await MintAsync(actor.Id));
		UpdateUserRequest request = new() { Email = target.Email!, Role = AppRoles.User, IsDisabled = true };
		(await client.PutAsJsonAsync($"/api/users/{target.Id}", request)).StatusCode.Should().Be(HttpStatusCode.NoContent);

		using HttpResponseMessage whileDisabled = await RefreshAsync(refreshToken);
		request.IsDisabled = false;
		(await client.PutAsJsonAsync($"/api/users/{target.Id}", request)).StatusCode.Should().Be(HttpStatusCode.NoContent);
		using HttpResponseMessage afterEnable = await RefreshAsync(refreshToken);

		whileDisabled.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		afterEnable.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task TemporarilyLockedUser_CannotRefresh_ButKeepsTheSessionForAfterTheLockout()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		string refreshToken = await SeedRefreshSessionAsync(target);
		await LockTemporarilyAsync(target);

		using HttpResponseMessage whileLocked = await RefreshAsync(refreshToken);
		await using (ApplicationDbContext context = fixture.CreateDbContext())
		{
			(await context.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id)).RefreshToken.Should().Be(target.RefreshToken);
			await context.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(update => update.SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null));
		}
		using HttpResponseMessage afterLockout = await RefreshAsync(refreshToken);

		whileLocked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		afterLockout.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Theory]
	[InlineData(1)] // Profile update.
	[InlineData(2)] // Remove previous membership, after profile was persisted inside the transaction.
	[InlineData(3)] // Add replacement membership, after the previous membership was removed.
	[InlineData(4)] // Security stamp, after both role writes.
	public async Task IdentityFailure_AtEveryReplacementStage_RollsBackProfileRolesAndStamp(int failingUpdate)
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		_failure.Arm(target.Id, failingUpdate);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
		{
			Email = "changed@example.com",
			FirstName = "Changed",
			LastName = "Profile",
			Role = AppRoles.User,
			IsDisabled = true,
		});

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await result.Content.ReadAsStringAsync()).Should().Contain("Injected Identity failure");
		_failure.Updates.Should().Be(failingUpdate, "later Identity operations must stop after failure");
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
		await AssertKeyRevokedAsync(key.Id, false);
	}

	[Theory]
	[InlineData(1)] // Lockout and cleared refresh session.
	[InlineData(2)] // Security stamp, after the lockout was persisted inside the transaction.
	public async Task IdentityFailure_DuringDeactivate_RollsBackAndLeavesApiKeysActive(int failingUpdate)
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		await SeedRefreshSessionAsync(target);
		CreateApiKeyResult key = await CreateApiKeyAsync(target.Id);
		_failure.Arm(target.Id, failingUpdate);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = await client.DeleteAsync($"/api/users/{target.Id}");

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await result.Content.ReadAsStringAsync()).Should().Contain("Injected Identity failure");
		_failure.Updates.Should().Be(failingUpdate, "later Identity operations must stop after failure");
		await AssertUnchangedAsync(target, [AppRoles.User]);
		await AssertKeyRevokedAsync(key.Id, false);
		(await GetStatusAsync(key.RawKey, "/ordinary", apiKey: true)).Should().Be(HttpStatusCode.OK);
	}

	[Theory]
	[InlineData(RoleChangeMode.Add)]
	[InlineData(RoleChangeMode.Remove)]
	public async Task SingleRoleRoute_ReportsIdentityFailure_WithoutPartialMembershipOrStampChange(RoleChangeMode mode)
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(mode == RoleChangeMode.Add ? AppRoles.User : AppRoles.Admin);
		_failure.Arm(target.Id, 1);
		using HttpClient client = Client(await MintAsync(actor.Id));

		using HttpResponseMessage result = mode == RoleChangeMode.Add
			? await client.PostAsync($"/api/users/{target.Id}/roles/Admin", null)
			: await client.DeleteAsync($"/api/users/{target.Id}/roles/Admin");

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await result.Content.ReadAsStringAsync()).Should().Contain("Injected Identity failure");
		await AssertUnchangedAsync(target, [mode == RoleChangeMode.Add ? AppRoles.User : AppRoles.Admin]);
	}

	[Fact]
	public async Task IdentityConcurrencyFailure_ReturnsConflict_AndRollsBackEarlierWrites()
	{
		ApplicationUser actor = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		_failure.Arm(target.Id, 3, concurrency: true);
		using HttpResponseMessage result = await DemoteAsync(await MintAsync(actor.Id), target, replace: true);

		result.StatusCode.Should().Be(HttpStatusCode.Conflict);
		(await result.Content.ReadAsStringAsync()).Should().Contain("Injected Identity failure");
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
	}

	[Fact]
	public async Task ConcurrentExternalUserUpdate_ReturnsConflict_AndDoesNotOverwriteNewStateOrAddMembership()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		_failure.BeforeUpdate = async () =>
		{
			await using ApplicationDbContext otherContext = fixture.CreateDbContext();
			await otherContext.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(update => update
				.SetProperty(u => u.FirstName, "Concurrent edit")
				.SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()));
		};

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, RoleChangeMode.Add, [AppRoles.Admin]);

		result.Status.Should().Be(RoleChangeStatus.Conflict);
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser stored = (await manager.FindByIdAsync(target.Id))!;
		stored.FirstName.Should().Be("Concurrent edit");
		stored.SecurityStamp.Should().Be(target.SecurityStamp);
		(await manager.GetRolesAsync(stored)).Should().BeEquivalentTo([AppRoles.User]);
	}

	[Fact]
	public async Task DuplicateUserName_IsRejectedByRealIdentityValidation_WithoutProfileOrRoleChanges()
	{
		ApplicationUser existing = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser target = await CreateUserAsync(AppRoles.User);

		RoleChangeResult result = await ChangeAsync(target.Id, existing.Id, RoleChangeMode.Replace, [AppRoles.Admin],
			new UserProfileUpdate(existing.Email!, "Changed", "Profile", false));

		result.Status.Should().Be(RoleChangeStatus.Invalid);
		result.Errors.Should().Contain(error => error.Contains("already taken"));
		await AssertUnchangedAsync(target, [AppRoles.User]);
	}

	[Theory]
	[InlineData("deactivate")]
	[InlineData("demote")]
	[InlineData("demote-and-disable")]
	public async Task ConcurrentOpposingChanges_ByTwoOfThreeAdmins_CommitOnlyOne_AndRefuseTheOther(string operation)
	{
		// _actorId is the third, uninvolved Admin, so the last-Admin rule cannot decide this race.
		ApplicationUser first = await CreateUserAsync(AppRoles.Admin);
		ApplicationUser second = await CreateUserAsync(AppRoles.Admin);
		await using AsyncServiceScope firstScope = _app.Services.CreateAsyncScope();
		await using AsyncServiceScope secondScope = _app.Services.CreateAsyncScope();
		// Authentication has loaded each actor, and possibly the target, before the serialized operation begins.
		foreach (AsyncServiceScope scope in new[] { firstScope, secondScope })
		{
			UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
			await manager.FindByIdAsync(first.Id);
			await manager.FindByIdAsync(second.Id);
		}

		Task<RoleChangeResult> Act(AsyncServiceScope scope, ApplicationUser actor, ApplicationUser target)
		{
			IRoleManagementService service = scope.ServiceProvider.GetRequiredService<IRoleManagementService>();
			return operation switch
			{
				"deactivate" => service.DeactivateAsync(target.Id, actor.Id),
				"demote" => service.ChangeAsync(target.Id, actor.Id, RoleChangeMode.Remove, [AppRoles.Admin]),
				_ => service.ChangeAsync(target.Id, actor.Id, RoleChangeMode.Replace, [AppRoles.User],
					new UserProfileUpdate(target.Email!, target.FirstName, target.LastName, true)),
			};
		}

		RoleChangeResult[] results = await Task.WhenAll(Act(firstScope, first, second), Act(secondScope, second, first))
			.WaitAsync(TimeSpan.FromSeconds(15));

		results.Count(r => r.Status == RoleChangeStatus.Success).Should().Be(1);
		RoleChangeResult refused = results.Single(r => r.Status != RoleChangeStatus.Success);
		refused.Status.Should().Be(RoleChangeStatus.Conflict);
		refused.Errors.Should().Contain(NotAnEnabledAdmin);
		ApplicationUser winner = results[0].Status == RoleChangeStatus.Success ? first : second;
		ApplicationUser loser = winner == first ? second : first;
		await using AsyncServiceScope verify = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> users = verify.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser storedWinner = (await users.FindByIdAsync(winner.Id))!;
		ApplicationUser storedLoser = (await users.FindByIdAsync(loser.Id))!;
		// The refused change wrote nothing: the actor that committed is untouched.
		storedWinner.IsDisabled.Should().BeFalse();
		storedWinner.SecurityStamp.Should().Be(winner.SecurityStamp);
		(await users.GetRolesAsync(storedWinner)).Should().BeEquivalentTo([AppRoles.Admin]);
		storedLoser.SecurityStamp.Should().NotBe(loser.SecurityStamp);
		bool loserIsEnabledAdmin = !storedLoser.IsDisabled && (await users.GetRolesAsync(storedLoser)).Contains(AppRoles.Admin);
		loserIsEnabledAdmin.Should().BeFalse();
		_liveConnections.Revoked.Select(r => r.UserId).Should().Equal(loser.Id);
	}

	[Fact]
	public async Task MissingUser_AndInvalidRole_AreReportedWithoutChangingOtherMembership()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		(await ChangeAsync("missing", target.Id, RoleChangeMode.Add, [AppRoles.User])).Status.Should().Be(RoleChangeStatus.NotFound);
		(await ChangeAsync(target.Id, "other", RoleChangeMode.Add, ["admin"])).Status.Should().Be(RoleChangeStatus.Invalid);
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
	}

	[Theory]
	[InlineData("", RoleChangeMode.Add, false)]
	[InlineData("other", (RoleChangeMode)99, false)]
	[InlineData("other", RoleChangeMode.Add, true)]
	public async Task InvalidOperationArguments_AreRejectedWithoutWrites(string actor, RoleChangeMode mode, bool includeProfile)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);

		RoleChangeResult result = await ChangeAsync(target.Id, actor, mode, [AppRoles.Admin],
			includeProfile ? new UserProfileUpdate("changed@example.com", "Changed", "Profile", false) : null);

		result.Status.Should().Be(RoleChangeStatus.Invalid);
		await AssertUnchangedAsync(target, [AppRoles.User]);
	}

	// RECEIPTS-1181: a committed change that rotates the stamp also closes the user's open hub sockets.

	[Fact]
	public async Task Deactivate_ClosesTheUsersLiveConnectionsOnce_AfterTheNewStampCommitted()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);

		RoleChangeResult result = await DeactivateAsync(target.Id, _actorId);

		result.Should().Be(RoleChangeResult.SuccessDisabledAccount);
		RevokedUser revoked = _liveConnections.Revoked.Should().ContainSingle().Subject;
		revoked.UserId.Should().Be(target.Id);
		revoked.CommittedStamp.Should().NotBe(target.SecurityStamp, "the revoke runs after the rotated stamp is committed");
	}

	[Fact]
	public async Task DisableThroughUpdate_ClosesTheUsersLiveConnectionsOnce()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, RoleChangeMode.Replace, [AppRoles.User],
			new UserProfileUpdate(target.Email!, target.FirstName, target.LastName, true));

		result.Should().Be(RoleChangeResult.SuccessDisabledAccount);
		_liveConnections.Revoked.Select(r => r.UserId).Should().Equal(target.Id);
	}

	[Fact]
	public async Task Enable_ClosesTheUsersLiveConnectionsOnce()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		(await DeactivateAsync(target.Id, _actorId)).Should().Be(RoleChangeResult.SuccessDisabledAccount);
		_liveConnections.Clear();

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, RoleChangeMode.Replace, [AppRoles.User],
			new UserProfileUpdate(target.Email!, target.FirstName, target.LastName, false));

		result.Should().Be(RoleChangeResult.SuccessEnabledAccount);
		_liveConnections.Revoked.Select(r => r.UserId).Should().Equal(target.Id);
	}

	[Theory]
	[InlineData(RoleChangeMode.Add, AppRoles.Admin)]
	[InlineData(RoleChangeMode.Remove, AppRoles.User)]
	[InlineData(RoleChangeMode.Replace, AppRoles.Admin)]
	public async Task RoleChange_ClosesTheUsersLiveConnectionsOnce(RoleChangeMode mode, string role)
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		UserProfileUpdate? profile = mode == RoleChangeMode.Replace ? new(target.Email!, target.FirstName, target.LastName, false) : null;

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, mode, [role], profile);

		result.Should().Be(RoleChangeResult.Success);
		RevokedUser revoked = _liveConnections.Revoked.Should().ContainSingle().Subject;
		revoked.UserId.Should().Be(target.Id);
		revoked.CommittedStamp.Should().NotBe(target.SecurityStamp);
	}

	[Fact]
	public async Task ProfileOnlyChange_LeavesLiveConnectionsOpen()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, RoleChangeMode.Replace, [AppRoles.User],
			new UserProfileUpdate(target.Email!, "Edited", "Profile", false));

		result.Should().Be(RoleChangeResult.Success);
		_liveConnections.Revoked.Should().BeEmpty();
	}

	[Fact]
	public async Task RepeatDisable_LeavesLiveConnectionsAlone()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		(await DeactivateAsync(target.Id, _actorId)).Should().Be(RoleChangeResult.SuccessDisabledAccount);
		_liveConnections.Clear();

		RoleChangeResult result = await DeactivateAsync(target.Id, _actorId);

		result.Should().Be(RoleChangeResult.Success);
		_liveConnections.Revoked.Should().BeEmpty();
	}

	[Fact]
	public async Task FailedChange_LeavesLiveConnectionsOpen()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);
		await CreateUserAsync(AppRoles.Admin);
		_failure.Arm(target.Id, 4); // The stamp write fails after both role writes.

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, RoleChangeMode.Replace, [AppRoles.User],
			new UserProfileUpdate(target.Email!, target.FirstName, target.LastName, true));

		result.Status.Should().Be(RoleChangeStatus.Invalid);
		_liveConnections.Revoked.Should().BeEmpty();
		await AssertUnchangedAsync(target, [AppRoles.Admin]);
	}

	[Fact]
	public async Task RejectedChange_LeavesLiveConnectionsOpen()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.Admin);

		RoleChangeResult result = await ChangeAsync(target.Id, target.Id, RoleChangeMode.Remove, [AppRoles.Admin]);

		result.Status.Should().Be(RoleChangeStatus.Invalid);
		_liveConnections.Revoked.Should().BeEmpty();
	}

	[Fact]
	public async Task ConflictingChange_LeavesLiveConnectionsOpen()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		_failure.BeforeUpdate = async () =>
		{
			await using ApplicationDbContext otherContext = fixture.CreateDbContext();
			await otherContext.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(update => update
				.SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()));
		};

		RoleChangeResult result = await ChangeAsync(target.Id, _actorId, RoleChangeMode.Add, [AppRoles.Admin]);

		result.Status.Should().Be(RoleChangeStatus.Conflict);
		_liveConnections.Revoked.Should().BeEmpty();
	}

	private const string NotAnEnabledAdmin = "You are no longer an enabled Admin.";

	[Fact]
	public async Task AdminResetPassword_RejectedByIdentity_KeepsTheOldPassword_AndAnAcceptedOneReplacesIt()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		await using (AsyncServiceScope scope = _app.Services.CreateAsyncScope())
		{
			UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
			(await manager.AddPasswordAsync((await manager.FindByIdAsync(target.Id))!, "Original#Pass1")).Succeeded.Should().BeTrue();
		}
		using HttpClient client = Client(await MintAsync(_actorId));

		// Eight characters pass the request check; Identity's rules reject a password with no uppercase letter or symbol.
		using HttpResponseMessage rejected = await client.PostAsJsonAsync($"/api/users/{target.Id}/reset-password", new AdminResetPasswordRequest { NewPassword = "password1" });
		using HttpResponseMessage accepted = await client.PostAsJsonAsync($"/api/users/{target.Id}/reset-password", new AdminResetPasswordRequest { NewPassword = "Temp#Pass9" });

		rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest, await rejected.Content.ReadAsStringAsync());
		accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync());
		await using AsyncServiceScope check = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> users = check.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser reset = (await users.FindByIdAsync(target.Id))!;
		(await users.CheckPasswordAsync(reset, "Temp#Pass9")).Should().BeTrue();
		(await users.CheckPasswordAsync(reset, "Original#Pass1")).Should().BeFalse();
		reset.MustResetPassword.Should().BeTrue();
	}

	[Fact]
	public async Task AdminResetPassword_RejectedByIdentity_LeavesTheAccountAsItWas()
	{
		ApplicationUser target = await CreateUserAsync(AppRoles.User);
		string stampBefore;
		await using (AsyncServiceScope scope = _app.Services.CreateAsyncScope())
		{
			UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
			ApplicationUser user = (await manager.FindByIdAsync(target.Id))!;
			(await manager.AddPasswordAsync(user, "Original#Pass1")).Succeeded.Should().BeTrue();
			stampBefore = user.SecurityStamp!;
		}
		using HttpClient client = Client(await MintAsync(_actorId));

		using HttpResponseMessage result = await client.PostAsJsonAsync($"/api/users/{target.Id}/reset-password", new AdminResetPasswordRequest { NewPassword = "password1" });

		result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		await using AsyncServiceScope check = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> users = check.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser after = (await users.FindByIdAsync(target.Id))!;
		(await users.CheckPasswordAsync(after, "Original#Pass1")).Should().BeTrue();
		after.MustResetPassword.Should().BeFalse();
		after.SecurityStamp.Should().Be(stampBefore);
	}

	private async Task<ApplicationUser> CreateUserAsync(params string[] roles)
	{
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		string email = $"{Guid.NewGuid():N}@example.com";
		ApplicationUser user = new() { Email = email, UserName = email, FirstName = "Original", LastName = "Name", CreatedAt = DateTimeOffset.UtcNow };
		(await manager.CreateAsync(user)).Succeeded.Should().BeTrue();
		(await manager.AddToRolesAsync(user, roles)).Succeeded.Should().BeTrue();
		return user;
	}

	private async Task<string> MintAsync(string userId)
	{
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser user = (await manager.FindByIdAsync(userId))!;
		return new TokenService(Configuration, TimeProvider.System).GenerateAccessToken(user.Id, user.Email!, await manager.GetRolesAsync(user), false, user.SecurityStamp!);
	}

	private HttpClient Client(string credential, bool apiKey = false)
	{
		HttpClient client = _app.GetTestClient();
		if (apiKey)
		{
			client.DefaultRequestHeaders.Add("X-API-Key", credential);
		}
		else
		{
			client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
		}

		return client;
	}

	private async Task<HttpStatusCode> GetStatusAsync(string credential, string route, bool apiKey = false)
	{
		using HttpClient client = Client(credential, apiKey);
		using HttpResponseMessage response = await client.GetAsync(route);
		return response.StatusCode;
	}

	private async Task<HttpResponseMessage> DemoteAsync(string actorToken, ApplicationUser target, bool replace)
	{
		using HttpClient client = Client(actorToken);
		return replace
			? await client.PutAsJsonAsync($"/api/users/{target.Id}", new UpdateUserRequest
			{
				Email = "changed@example.com",
				FirstName = "Changed",
				LastName = "Name",
				Role = AppRoles.User,
				IsDisabled = false,
			})
			: await client.DeleteAsync($"/api/users/{target.Id}/roles/Admin");
	}

	private async Task<CreateApiKeyResult> CreateApiKeyAsync(string userId)
	{
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		return await scope.ServiceProvider.GetRequiredService<IApiKeyService>().CreateApiKeyAsync(userId, "disable test", null);
	}

	/// <summary>Gives the user a live refresh session, as login would, and returns the raw token.</summary>
	private async Task<string> SeedRefreshSessionAsync(ApplicationUser user)
	{
		string raw = $"refresh-{Guid.NewGuid():N}";
		await using ApplicationDbContext context = fixture.CreateDbContext();
		string hash = new UserService(context).HashRefreshToken(raw);
		DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddDays(30);
		await context.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(update => update
			.SetProperty(u => u.RefreshToken, hash)
			.SetProperty(u => u.RefreshTokenExpiresAt, expiresAt));
		user.RefreshToken = hash;
		user.RefreshTokenExpiresAt = (await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).RefreshTokenExpiresAt;
		return raw;
	}

	/// <summary>Applies a failed-login lockout that is still running, and returns its stored end.</summary>
	private async Task<DateTimeOffset> LockTemporarilyAsync(ApplicationUser user)
	{
		DateTimeOffset lockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
		await using ApplicationDbContext context = fixture.CreateDbContext();
		await context.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(update => update
			.SetProperty(u => u.LockoutEnabled, true)
			.SetProperty(u => u.LockoutEnd, lockoutEnd));
		user.LockoutEnd = (await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).LockoutEnd;
		return user.LockoutEnd!.Value;
	}

	private async Task<HttpResponseMessage> RefreshAsync(string refreshToken)
	{
		using HttpClient client = _app.GetTestClient();
		return await client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest { RefreshToken = refreshToken });
	}

	private async Task AssertDisabledAsync(ApplicationUser original, Guid keyId)
	{
		await using ApplicationDbContext context = fixture.CreateDbContext();
		ApplicationUser stored = await context.Users.AsNoTracking().SingleAsync(u => u.Id == original.Id);
		stored.LockoutEnabled.Should().BeTrue();
		stored.LockoutEnd.Should().Be(ApplicationUser.DisabledLockoutEnd);
		stored.RefreshToken.Should().BeNull();
		stored.RefreshTokenExpiresAt.Should().BeNull();
		stored.SecurityStamp.Should().NotBe(original.SecurityStamp);
		(await context.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == keyId)).IsRevoked.Should().BeTrue();
	}

	private async Task AssertKeyRevokedAsync(Guid keyId, bool revoked)
	{
		await using ApplicationDbContext context = fixture.CreateDbContext();
		(await context.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == keyId)).IsRevoked.Should().Be(revoked);
	}

	private async Task<RoleChangeResult> DeactivateAsync(string target, string actor)
	{
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		return await scope.ServiceProvider.GetRequiredService<IRoleManagementService>().DeactivateAsync(target, actor);
	}

	private async Task<RoleChangeResult> ChangeAsync(string target, string actor, RoleChangeMode mode, string[] roles, UserProfileUpdate? profile = null)
	{
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		return await scope.ServiceProvider.GetRequiredService<IRoleManagementService>().ChangeAsync(target, actor, mode, roles, profile);
	}

	private async Task AssertUnchangedAsync(ApplicationUser original, string[] roles)
	{
		await using AsyncServiceScope scope = _app.Services.CreateAsyncScope();
		UserManager<ApplicationUser> manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		ApplicationUser stored = (await manager.FindByIdAsync(original.Id))!;
		stored.Email.Should().Be(original.Email);
		stored.UserName.Should().Be(original.UserName);
		stored.FirstName.Should().Be(original.FirstName);
		stored.LastName.Should().Be(original.LastName);
		stored.LockoutEnd.Should().Be(original.LockoutEnd);
		stored.LockoutEnabled.Should().Be(original.LockoutEnabled);
		stored.SecurityStamp.Should().Be(original.SecurityStamp);
		stored.RefreshToken.Should().Be(original.RefreshToken);
		stored.RefreshTokenExpiresAt.Should().Be(original.RefreshTokenExpiresAt);
		(await manager.GetRolesAsync(stored)).Should().BeEquivalentTo(roles);
	}

	private sealed record RevokedUser(string UserId, string? CommittedStamp);

	/// <summary>Records each revoke with the stamp another connection sees at that moment.</summary>
	private sealed class RecordingLiveConnectionRevoker(PostgresFixture database) : ILiveConnectionRevoker
	{
		private readonly List<RevokedUser> _revoked = [];

		public IReadOnlyList<RevokedUser> Revoked
		{
			get
			{
				lock (_revoked)
				{
					return [.. _revoked];
				}
			}
		}

		public void RevokeUser(string userId)
		{
			using ApplicationDbContext context = database.CreateDbContext();
			string? committedStamp = context.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.SecurityStamp).SingleOrDefault();
			lock (_revoked)
			{
				_revoked.Add(new RevokedUser(userId, committedStamp));
			}
		}

		public void Clear()
		{
			lock (_revoked)
			{
				_revoked.Clear();
			}
		}
	}

	private sealed class ContextFactory(PostgresFixture database) : IDbContextFactory<ApplicationDbContext>
	{
		public ApplicationDbContext CreateDbContext() => database.CreateDbContext();
	}

	private sealed class StoreFailure
	{
		public string? UserId { get; private set; }
		public int AtUpdate { get; private set; }
		public int Updates { get; set; }
		public bool Concurrency { get; private set; }
		public Func<Task>? BeforeUpdate { get; set; }
		public void Arm(string userId, int atUpdate, bool concurrency = false)
		{
			UserId = userId;
			AtUpdate = atUpdate;
			Updates = 0;
			Concurrency = concurrency;
		}
	}

	private sealed class FailingUserStore(ApplicationDbContext context, StoreFailure failure) : UserStore<ApplicationUser>(context)
	{
		public override async Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken = default)
		{
			if (failure.BeforeUpdate is { } beforeUpdate)
			{
				failure.BeforeUpdate = null;
				await beforeUpdate();
			}
			if (user.Id == failure.UserId && ++failure.Updates == failure.AtUpdate)
			{
				return IdentityResult.Failed(new IdentityError
				{
					Code = failure.Concurrency ? nameof(IdentityErrorDescriber.ConcurrencyFailure) : "InjectedFailure",
					Description = "Injected Identity failure",
				});
			}
			return await base.UpdateAsync(user, cancellationToken);
		}
	}
}
