using System.Net;
using API.Configuration;
using API.Controllers;
using API.Mapping.Core;
using API.Services;
using Application.Commands.Account.Delete;
using Application.Commands.Card.Delete;
using Application.Commands.Category.Delete;
using Application.Commands.Subcategory.Delete;
using Application.Exceptions;
using Application.Interfaces.Services;
using Application.Models;
using Application.Queries.Core.Category;
using Application.Queries.Core.Subcategory;
using Domain.Core;
using FluentAssertions;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Presentation.API.Tests.Configuration;

/// <summary>
/// B9. Pins the exact 409 body each delete-in-use guard writes: status, media type and every
/// byte of the body except the per-request <c>traceId</c> member. The expected bodies were
/// captured from the controllers before the guards moved into the delete path.
/// </summary>
public class DeleteInUseWireTests
{
	private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private static readonly Guid CardId = Guid.Parse("22222222-2222-2222-2222-222222222222");
	private static readonly Guid CategoryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
	private static readonly Guid SubcategoryId = Guid.Parse("44444444-4444-4444-4444-444444444444");
	private static readonly Guid ReceiptId = Guid.Parse("55555555-5555-5555-5555-555555555555");

	private const string Conflict = "\"type\":\"https://tools.ietf.org/html/rfc9110#section-15.5.10\",\"title\":\"Conflict\",\"status\":409";

	[Theory]
	[InlineData("account-cards", "/api/accounts/11111111-1111-1111-1111-111111111111",
		"{" + Conflict + ",\"detail\":\"Cannot delete — 2 card(s) reference this account\",\"cardCount\":2}")]
	[InlineData("account-transactions", "/api/accounts/11111111-1111-1111-1111-111111111111",
		"{" + Conflict + ",\"detail\":\"Cannot delete — 7 transaction(s) reference this account\",\"transactionCount\":7}")]
	[InlineData("card", "/api/cards/22222222-2222-2222-2222-222222222222",
		"{" + Conflict + ",\"detail\":\"Cannot delete — 3 transaction(s) reference this card\",\"transactionCount\":3}")]
	[InlineData("category", "/api/categories/33333333-3333-3333-3333-333333333333",
		"{" + Conflict + ",\"detail\":\"Cannot delete — 4 receipt item(s) use this category\",\"receiptItemCount\":4}")]
	[InlineData("subcategory", "/api/subcategories/44444444-4444-4444-4444-444444444444",
		"{" + Conflict + ",\"detail\":\"Cannot delete — 5 receipt item(s) use this subcategory\",\"receiptItemCount\":5,"
		+ "\"affectedReceipts\":[{\"id\":\"55555555-5555-5555-5555-555555555555\",\"date\":\"2024-03-09\",\"location\":\"Corner Store\",\"isDeleted\":true}]}")]
	public async Task DeleteInUse_WritesTheSameProblemBody(string scenario, string path, string expectedBody)
	{
		// Arrange
		await using WebApplication app = await StartAsync(scenario);
		using HttpClient client = app.GetTestClient();

		// Act
		using HttpResponseMessage response = await client.DeleteAsync(path);

		// Assert
		string body = await response.Content.ReadAsStringAsync();
		response.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		WithoutTraceId(body).Should().Be(expectedBody);
	}

	private static string WithoutTraceId(string body) =>
		System.Text.RegularExpressions.Regex.Replace(body, ",\"traceId\":\"[^\"]*\"", string.Empty);

	private static async Task<WebApplication> StartAsync(string scenario)
	{
		WebApplicationBuilder builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Logging.SetMinimumLevel(LogLevel.Warning);
		builder.Services.AddVersioningServices().AddApplicationServices(builder.Configuration).AddOpenApiServices();
		builder.Services.AddAuthorization(options => options.AddPolicy("RequireAdmin", policy => policy.RequireAssertion(_ => true)));
		builder.Services.AddControllers().AddApplicationPart(typeof(BackupController).Assembly);

		Mock<IMediator> mediator = new();
		mediator.Setup(m => m.Send(It.IsAny<GetCategoryByIdQuery>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new Category(CategoryId, "Groceries"));
		mediator.Setup(m => m.Send(It.IsAny<GetSubcategoryByIdQuery>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new Subcategory(SubcategoryId, "Produce", CategoryId));
		mediator.Setup(m => m.Send(It.IsAny<DeleteAccountCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(scenario == "account-cards" ? ResourceInUseException.AccountHasCards(2) : ResourceInUseException.AccountHasTransactions(7));
		mediator.Setup(m => m.Send(It.IsAny<DeleteCardCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ResourceInUseException.CardHasTransactions(3));
		mediator.Setup(m => m.Send(It.IsAny<DeleteCategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ResourceInUseException.CategoryHasReceiptItems(4));
		mediator.Setup(m => m.Send(It.IsAny<DeleteSubcategoryCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(ResourceInUseException.SubcategoryHasReceiptItems(
				new SubcategoryUsage(5, [new SubcategoryAffectedReceipt(ReceiptId, new DateOnly(2024, 3, 9), "Corner Store", true)])));

		builder.Services.AddSingleton(mediator.Object);
		builder.Services.AddSingleton(TimeProvider.System);
		builder.Services.AddSingleton(Mock.Of<IAccountService>());
		builder.Services.AddSingleton<AccountMapper>();
		builder.Services.AddSingleton<CardMapper>();
		builder.Services.AddSingleton<CategoryMapper>();
		builder.Services.AddSingleton<SubcategoryMapper>();
		builder.Services.AddSingleton(Mock.Of<IEntityChangeNotifier>());
		WebApplication app = builder.Build();
		app.UseAuthorization();
		app.MapControllers().AllowAnonymous();
		await app.StartAsync();
		return app;
	}
}
