using System.Net;
using System.Net.Http.Json;
using API.Configuration;
using API.Controllers;
using API.Mapping.Core;
using API.Services;
using Application.Exceptions;
using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Presentation.API.Tests.Configuration;

/// <summary>
/// B10. Pins what the YNAB endpoints send on the wire — status, media type and body — through
/// the real Mediator pipeline with only the Application ports faked. The expected bodies were
/// captured before the controller stopped reading YNAB data around Mediator. The 503s are
/// bodiless (task pool P4).
/// </summary>
public class YnabWireTests
{
	private const string SelectedBudget = "11111111-1111-1111-1111-111111111111";
	private const string OtherBudget = "22222222-2222-2222-2222-222222222222";
	private static readonly Guid MappingId = Guid.Parse("33333333-3333-3333-3333-333333333333");
	private static readonly Guid ReceiptsAccountId = Guid.Parse("44444444-4444-4444-4444-444444444444");
	private static readonly Guid ReceiptId = Guid.Parse("55555555-5555-5555-5555-555555555555");

	private readonly Mock<IYnabApiClient> _client = new();
	private readonly Mock<IYnabBudgetSelectionService> _selection = new();
	private readonly Mock<IYnabAccountMappingService> _mappings = new();
	private readonly Mock<IYnabMemoSyncService> _memoSync = new();

	public YnabWireTests()
	{
		_client.SetupGet(c => c.IsConfigured).Returns(true);
		_selection.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(SelectedBudget);
	}

	[Fact]
	public async Task Accounts_ListsOnlyOpenAccountsOfTheSelectedBudget()
	{
		// Arrange
		_client.Setup(c => c.GetAccountsAsync(SelectedBudget, It.IsAny<CancellationToken>())).ReturnsAsync(
		[
			new YnabAccount("acc-open", "Checking", "checking", true, false, 12340),
			new YnabAccount("acc-closed", "Old card", "creditCard", true, true, 0),
		]);

		// Act
		(HttpStatusCode status, string? mediaType, string body) = await GetAsync("/api/ynab/accounts");

		// Assert
		status.Should().Be(HttpStatusCode.OK, body);
		mediaType.Should().Be("application/json");
		body.Should().Be("{\"data\":[{\"id\":\"acc-open\",\"name\":\"Checking\",\"type\":\"checking\",\"onBudget\":true,\"closed\":false,\"balance\":12340}]}");
	}

	[Fact]
	public async Task Accounts_AreEmptyWithoutCallingYnab_WhenNoBudgetIsSelected()
	{
		// Arrange
		_selection.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

		// Act
		(HttpStatusCode status, string? mediaType, string body) = await GetAsync("/api/ynab/accounts");

		// Assert
		status.Should().Be(HttpStatusCode.OK, body);
		mediaType.Should().Be("application/json");
		body.Should().Be("{\"data\":[]}");
		_client.Verify(c => c.GetAccountsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Categories_ListOnlyVisibleCategoriesOfTheSelectedBudget()
	{
		// Arrange
		_client.Setup(c => c.GetCategoriesAsync(SelectedBudget, It.IsAny<CancellationToken>())).ReturnsAsync(
		[
			new YnabCategory("cat-1", "Groceries", "group-1", "Needs", false),
			new YnabCategory("cat-2", "Hidden", "group-2", "Other", true),
		]);

		// Act
		(HttpStatusCode status, string? mediaType, string body) = await GetAsync("/api/ynab/categories");

		// Assert
		status.Should().Be(HttpStatusCode.OK, body);
		mediaType.Should().Be("application/json");
		body.Should().Be("{\"data\":[{\"id\":\"cat-1\",\"name\":\"Groceries\",\"categoryGroupId\":\"group-1\",\"categoryGroupName\":\"Needs\",\"hidden\":false}]}");
	}

	[Fact]
	public async Task Categories_AreABodiless503WithoutCallingYnab_WhenNoBudgetIsSelected()
	{
		// Arrange
		_selection.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(string.Empty);

		// Act
		(HttpStatusCode status, string? mediaType, string body) = await GetAsync("/api/ynab/categories");

		// Assert
		status.Should().Be(HttpStatusCode.ServiceUnavailable);
		mediaType.Should().BeNull();
		body.Should().BeEmpty();
		_client.Verify(c => c.GetCategoriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData("GET", "/api/ynab/budgets")]
	[InlineData("GET", "/api/ynab/accounts")]
	[InlineData("GET", "/api/ynab/categories")]
	[InlineData("POST", "/api/ynab/sync-memos")]
	[InlineData("POST", "/api/ynab/sync-memos/bulk")]
	[InlineData("POST", "/api/ynab/sync-memos/resolve")]
	public async Task YnabAuthenticationFailure_IsABodiless503(string method, string path)
	{
		// Arrange
		YnabAuthException failure = new("YNAB authentication failed. Check your personal access token.");
		_client.Setup(c => c.GetBudgetsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(failure);
		_client.Setup(c => c.GetAccountsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
		_client.Setup(c => c.GetCategoriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
		_memoSync.Setup(s => s.SyncMemosByReceiptAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
		_memoSync.Setup(s => s.SyncMemosBulkAsync(It.IsAny<List<Guid>>(), It.IsAny<YnabMemoBulkBudget>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
		_memoSync.Setup(s => s.ResolveMemoSyncAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
		object? payload = path switch
		{
			"/api/ynab/sync-memos" => new { receiptId = ReceiptId },
			"/api/ynab/sync-memos/bulk" => new { receiptIds = new[] { ReceiptId } },
			"/api/ynab/sync-memos/resolve" => new { localTransactionId = ReceiptId, ynabTransactionId = "ynab-tx" },
			_ => null,
		};

		// Act
		(HttpStatusCode status, string? mediaType, string body) = await SendAsync(new HttpMethod(method), path, payload);

		// Assert
		status.Should().Be(HttpStatusCode.ServiceUnavailable, body);
		mediaType.Should().BeNull();
		body.Should().BeEmpty();
	}

	[Theory]
	[InlineData("PUT")]
	[InlineData("DELETE")]
	public async Task AccountMappingOfAnotherBudget_IsABodiless404(string method)
	{
		// Arrange
		_mappings.Setup(s => s.GetByIdAsync(MappingId, It.IsAny<CancellationToken>())).ReturnsAsync(Mapping(OtherBudget));

		// Act
		(HttpStatusCode status, string? mediaType, string body) = await SendAsync(
			new HttpMethod(method), $"/api/ynab/account-mappings/{MappingId}", method == "PUT" ? UpdatePayload() : null);

		// Assert
		status.Should().Be(HttpStatusCode.NotFound, body);
		mediaType.Should().BeNull();
		body.Should().BeEmpty();
		_mappings.Verify(s => s.UpdateAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		_mappings.Verify(s => s.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData("PUT")]
	[InlineData("DELETE")]
	public async Task AccountMappingOfTheSelectedBudget_IsChanged(string method)
	{
		// Arrange
		_mappings.Setup(s => s.GetByIdAsync(MappingId, It.IsAny<CancellationToken>())).ReturnsAsync(Mapping(SelectedBudget));

		// Act
		(HttpStatusCode status, string? mediaType, string body) = await SendAsync(
			new HttpMethod(method), $"/api/ynab/account-mappings/{MappingId}", method == "PUT" ? UpdatePayload() : null);

		// Assert
		status.Should().Be(HttpStatusCode.NoContent, body);
		mediaType.Should().BeNull();
		body.Should().BeEmpty();
	}

	private static YnabAccountMappingDto Mapping(string budgetId) =>
		new(MappingId, ReceiptsAccountId, "acc-open", "Checking", budgetId, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

	private static object UpdatePayload() =>
		new { ynabAccountId = "acc-open", ynabAccountName = "Checking", ynabBudgetId = Guid.Parse(SelectedBudget) };

	private Task<(HttpStatusCode, string?, string)> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

	private async Task<(HttpStatusCode, string?, string)> SendAsync(HttpMethod method, string path, object? payload)
	{
		await using WebApplication app = await StartAsync();
		using HttpClient client = app.GetTestClient();
		using HttpRequestMessage request = new(method, path);
		if (payload is not null)
		{
			request.Content = JsonContent.Create(payload);
		}

		using HttpResponseMessage response = await client.SendAsync(request);
		string body = await response.Content.ReadAsStringAsync();
		return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, body);
	}

	private async Task<WebApplication> StartAsync()
	{
		WebApplicationBuilder builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Logging.SetMinimumLevel(LogLevel.Warning);
		builder.Services.AddVersioningServices().AddApplicationServices(builder.Configuration).RegisterApplicationServices();
		builder.Services.AddAuthorization();
		builder.Services.AddControllers().AddApplicationPart(typeof(YnabController).Assembly);
		builder.Services.AddSingleton(_client.Object);
		builder.Services.AddSingleton(_selection.Object);
		builder.Services.AddSingleton(_mappings.Object);
		builder.Services.AddSingleton(_memoSync.Object);
		builder.Services.AddSingleton(Mock.Of<IYnabRateLimitTracker>(t => t.CanMakeRequests(It.IsAny<int>())
			&& t.GetStatus() == new YnabRateLimitStatus(200, 200, 0, null, null)));
		builder.Services.AddSingleton<YnabMapper>();
		builder.Services.AddSingleton<EnvelopeMapper>();
		builder.Services.AddSingleton(Mock.Of<IEntityChangeNotifier>());
		WebApplication app = builder.Build();
		app.UseAuthorization();
		app.MapControllers().AllowAnonymous();
		await app.StartAsync();
		return app;
	}
}
