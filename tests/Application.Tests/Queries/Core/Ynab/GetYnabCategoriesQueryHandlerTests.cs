using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Queries.Core.Ynab;
using FluentAssertions;
using Moq;

namespace Application.Tests.Queries.Core.Ynab;

public class GetYnabCategoriesQueryHandlerTests
{
	[Fact]
	public async Task Handle_ReturnsOnlyVisibleCategoriesOfTheRequestedBudget()
	{
		// Arrange
		Mock<IYnabApiClient> mockApiClient = new();
		GetYnabCategoriesQueryHandler handler = new(mockApiClient.Object);
		string budgetId = "budget-1";

		YnabCategory groceries = new("cat-1", "Groceries", "group-1", "Immediate Obligations", false);
		YnabCategory rent = new("cat-2", "Rent", "group-1", "Immediate Obligations", false);
		YnabCategory hidden = new("cat-3", "Hidden", "group-2", "Hidden Categories", true);

		mockApiClient.Setup(c => c.GetCategoriesAsync(budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([groceries, hidden, rent]);

		// Act
		List<YnabCategory> result = await handler.Handle(new GetYnabCategoriesQuery(budgetId), CancellationToken.None);

		// Assert
		result.Should().Equal(groceries, rent);
	}
}
