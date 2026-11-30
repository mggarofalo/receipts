using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Claims;
using API.Authentication;
using API.Configuration;
using API.Hubs;
using Application.Interfaces.Services;
using Common;
using FluentAssertions;
using Infrastructure.Entities;
using Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.API.Tests.Fixtures;

namespace Presentation.API.Tests.Authentication;

/// <summary>
/// The entity hub accepts JWT callers only. Its connections are revalidated by the token's security
/// stamp, which an API-key principal does not carry. An unnamed <c>[Authorize]</c> on the hub would be
/// combined with the default JWT-or-API-key policy, which let API-key clients connect (RECEIPTS-1181).
/// </summary>
public class EntityHubAuthorizationPolicyTests
{
	private const string ValidApiKey = "valid-api-key";
	private const string UserId = "user-123";
	private const string Stamp = "stamp-current";

	private static readonly Dictionary<string, string?> JwtConfig = new()
	{
		["Jwt:Key"] = "test-signing-key-that-is-at-least-32-chars!!",
		["Jwt:Issuer"] = "test-issuer",
		["Jwt:Audience"] = "test-audience",
	};

	[Fact]
	public async Task EntityHubAuthorizeData_CombinesToJwtBearerOnlyAndRequiresTheSecurityStamp()
	{
		// Arrange — the options AuthConfiguration builds, and the hub's own [Authorize] data.
		ServiceCollection services = new();
		services.AddLogging();
		services.AddAuthServices(new ConfigurationBuilder().AddInMemoryCollection(JwtConfig).Build());
		await using ServiceProvider provider = services.BuildServiceProvider();
		IAuthorizationPolicyProvider policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
		IAuthorizeData[] authorizeData = [.. typeof(EntityHub).GetCustomAttributes<AuthorizeAttribute>(inherit: true)];

		// Act
		AuthorizationPolicy? policy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizeData);

		// Assert
		policy.Should().NotBeNull();
		policy!.AuthenticationSchemes.Should().Equal(JwtBearerDefaults.AuthenticationScheme);
		policy.Requirements.Should().ContainSingle(r => r is DenyAnonymousAuthorizationRequirement);
		policy.Requirements.OfType<ClaimsAuthorizationRequirement>().Should().ContainSingle()
			.Which.ClaimType.Should().Be(AuthClaimTypes.SecurityStamp);
	}

	[Fact]
	public async Task Negotiate_WithValidApiKey_Returns401()
	{
		// Arrange
		await using WebApplication app = BuildHost();
		await app.StartAsync();
		HttpClient client = app.GetTestClient();

		// Act
		HttpResponseMessage response = await client.SendAsync(WithApiKey(HttpMethod.Post, "/hubs/entities/negotiate?negotiateVersion=1"));

		// Assert
		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task DefaultPolicyEndpoint_WithTheSameApiKey_Returns200()
	{
		// Arrange — control for the case above: the key itself is valid, so the hub's 401 is the policy.
		await using WebApplication app = BuildHost();
		await app.StartAsync();
		HttpClient client = app.GetTestClient();

		// Act
		HttpResponseMessage response = await client.SendAsync(WithApiKey(HttpMethod.Get, "/default-policy"));

		// Assert
		response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Fact]
	public async Task Negotiate_WithJwtCarryingTheCurrentStamp_Succeeds()
	{
		// Arrange
		await using WebApplication app = BuildHost();
		await app.StartAsync();
		HttpClient client = app.GetTestClient();
		string token = new TokenService(new ConfigurationBuilder().AddInMemoryCollection(JwtConfig).Build(), TimeProvider.System)
			.GenerateAccessToken(UserId, "test@example.com", new List<string> { "User" }, false, Stamp);
		HttpRequestMessage request = new(HttpMethod.Post, "/hubs/entities/negotiate?negotiateVersion=1");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

		// Act
		HttpResponseMessage response = await client.SendAsync(request);

		// Assert
		response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	private static HttpRequestMessage WithApiKey(HttpMethod method, string path)
	{
		HttpRequestMessage request = new(method, path);
		request.Headers.Add("X-API-Key", ValidApiKey);
		return request;
	}

	private static WebApplication BuildHost()
	{
		ApplicationUser user = new() { Id = UserId, Email = "test@example.com", SecurityStamp = Stamp };
		Mock<UserManager<ApplicationUser>> userManagerMock = new(
			new Mock<IUserStore<ApplicationUser>>().Object,
			new Mock<IOptions<IdentityOptions>>().Object,
			new Mock<IPasswordHasher<ApplicationUser>>().Object,
			Array.Empty<IUserValidator<ApplicationUser>>(),
			Array.Empty<IPasswordValidator<ApplicationUser>>(),
			new Mock<ILookupNormalizer>().Object,
			new Mock<IdentityErrorDescriber>().Object,
			new Mock<IServiceProvider>().Object,
			new Mock<ILogger<UserManager<ApplicationUser>>>().Object);
		userManagerMock.Setup(m => m.FindByIdAsync(UserId)).ReturnsAsync(user);
		userManagerMock.Setup(m => m.IsLockedOutAsync(user)).ReturnsAsync(false);
		userManagerMock.Setup(m => m.GetRolesAsync(user)).ReturnsAsync(new List<string> { "User" });

		Mock<IApiKeyService> apiKeyServiceMock = new();
		apiKeyServiceMock
			.Setup(s => s.GetUserIdByApiKeyAsync(ValidApiKey, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new ApiKeyValidationResult(UserId, Guid.NewGuid(), false));

		WebApplicationBuilder appBuilder = ConfiguredApiTestHost.CreateBuilder(JwtConfig);
		appBuilder.Services.AddAuthServices(appBuilder.Configuration);
		appBuilder.Services.AddScoped(_ => userManagerMock.Object);
		appBuilder.Services.AddSingleton(apiKeyServiceMock.Object);
		appBuilder.Services.AddSingleton(Mock.Of<IAuthAuditService>());
		appBuilder.Services.AddSignalR();
		appBuilder.Services.AddSingleton<EntityHubConnections>();

		WebApplication app = appBuilder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapHub<EntityHub>("/hubs/entities");
		app.MapGet("/default-policy", (ClaimsPrincipal principal) => Results.Ok(principal.Identity?.AuthenticationType))
			.RequireAuthorization();
		return app;
	}
}
