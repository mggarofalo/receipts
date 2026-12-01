using System.Net;
using System.Text.Json;
using Application.Interfaces.Services;
using Application.Models.Ynab;
using FluentAssertions;
using Infrastructure.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace Infrastructure.Tests.Services;

public class YnabApiClientLookUpTransactionTests
{
	private const string TransactionPath = "/v1/budgets/budget-1/transactions/tx-1";
	private const string SettingsPath = "/v1/budgets/budget-1/settings";
	private const string NotFoundBody = """{"error":{"id":"404.2","name":"resource_not_found","detail":"Resource not found"}}""";

	[Fact]
	public async Task LookUpTransactionAsync_LiveTransaction_IsFoundWithoutCheckingTheBudget()
	{
		// Arrange
		RoutingHandler handler = new(new()
		{
			[TransactionPath] = (HttpStatusCode.OK, TransactionJson(deleted: false)),
		});

		// Act
		YnabTransactionLookup result = await CreateClient(handler).LookUpTransactionAsync("budget-1", "tx-1", CancellationToken.None);

		// Assert
		result.Should().BeOfType<YnabTransactionLookup.Found>().Which.Transaction.Id.Should().Be("tx-1");
		handler.Requested.Should().Equal(TransactionPath);
	}

	[Fact]
	public async Task LookUpTransactionAsync_DeletedTransaction_IsGoneWithoutCheckingTheBudget()
	{
		// Arrange: YNAB still serves a deleted transaction by id, flagged deleted.
		RoutingHandler handler = new(new()
		{
			[TransactionPath] = (HttpStatusCode.OK, TransactionJson(deleted: true)),
		});

		// Act
		YnabTransactionLookup result = await CreateClient(handler).LookUpTransactionAsync("budget-1", "tx-1", CancellationToken.None);

		// Assert
		result.Should().BeOfType<YnabTransactionLookup.Gone>();
		handler.Requested.Should().Equal(TransactionPath);
	}

	[Fact]
	public async Task LookUpTransactionAsync_NotFoundInABudgetThatExists_IsGone()
	{
		// Arrange
		RoutingHandler handler = new(new()
		{
			[TransactionPath] = (HttpStatusCode.NotFound, NotFoundBody),
			[SettingsPath] = (HttpStatusCode.OK, """{"data":{"settings":{}}}"""),
		});

		// Act
		YnabTransactionLookup result = await CreateClient(handler).LookUpTransactionAsync("budget-1", "tx-1", CancellationToken.None);

		// Assert
		result.Should().BeOfType<YnabTransactionLookup.Gone>();
		handler.Requested.Should().Equal(TransactionPath, SettingsPath);
	}

	[Fact]
	public async Task LookUpTransactionAsync_NotFoundAndBudgetMissing_IsUnconfirmed()
	{
		// Arrange: YNAB returns the same 404 for a missing budget, so nothing proves the
		// transaction is gone.
		RoutingHandler handler = new(new()
		{
			[TransactionPath] = (HttpStatusCode.NotFound, NotFoundBody),
			[SettingsPath] = (HttpStatusCode.NotFound, NotFoundBody),
		});

		// Act
		YnabTransactionLookup result = await CreateClient(handler).LookUpTransactionAsync("budget-1", "tx-1", CancellationToken.None);

		// Assert
		result.Should().BeOfType<YnabTransactionLookup.Unconfirmed>();
	}

	[Fact]
	public async Task LookUpTransactionAsync_NotFoundAndBudgetCheckFails_Throws()
	{
		// Arrange: a failed budget check proves nothing either way.
		RoutingHandler handler = new(new()
		{
			[TransactionPath] = (HttpStatusCode.NotFound, NotFoundBody),
			[SettingsPath] = (HttpStatusCode.BadRequest, """{"error":{"id":"400","name":"bad_request","detail":"Bad request"}}"""),
		});

		// Act
		Func<Task> act = () => CreateClient(handler).LookUpTransactionAsync("budget-1", "tx-1", CancellationToken.None);

		// Assert
		await act.Should().ThrowAsync<HttpRequestException>();
	}

	[Fact]
	public async Task GetTransactionAsync_NotFound_ReturnsNullWithoutCheckingTheBudget()
	{
		// Arrange
		RoutingHandler handler = new(new()
		{
			[TransactionPath] = (HttpStatusCode.NotFound, NotFoundBody),
		});

		// Act
		YnabTransaction? result = await CreateClient(handler).GetTransactionAsync("budget-1", "tx-1", CancellationToken.None);

		// Assert
		result.Should().BeNull();
		handler.Requested.Should().Equal(TransactionPath);
	}

	private static string TransactionJson(bool deleted) => JsonSerializer.Serialize(new
	{
		data = new
		{
			transaction = new
			{
				id = "tx-1",
				date = "2026-04-01",
				amount = -5000,
				memo = (string?)null,
				cleared = "cleared",
				approved = true,
				account_id = "acc-1",
				category_id = (string?)null,
				category_name = (string?)null,
				payee_name = (string?)null,
				deleted,
			},
		},
	});

	private static YnabApiClient CreateClient(HttpMessageHandler handler)
	{
		HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://api.ynab.com/v1/") };
		IMemoryCache cache = new MemoryCache(new MemoryCacheOptions());
		Mock<IYnabRateLimitTracker> rateLimitTracker = new();
		IConfiguration configuration = new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { ["YNAB_PAT"] = "test-pat" })
			.Build();
		Mock<ILogger<YnabApiClient>> logger = new();
		return new YnabApiClient(httpClient, cache, configuration, rateLimitTracker.Object, new YnabResponseContext(), logger.Object);
	}

	private sealed class RoutingHandler(Dictionary<string, (HttpStatusCode Status, string Body)> routes) : HttpMessageHandler
	{
		public List<string> Requested { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			string path = request.RequestUri!.AbsolutePath;
			Requested.Add(path);
			(HttpStatusCode status, string body) = routes[path];
			return Task.FromResult(new HttpResponseMessage(status)
			{
				Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
			});
		}
	}
}
