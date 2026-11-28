using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Queries.Core.Ynab;
using FluentAssertions;
using Moq;

namespace Application.Tests.Queries.Core.Ynab;

public class GetYnabAccountsQueryHandlerTests
{
	[Fact]
	public async Task Handle_ReturnsOnlyOpenAccountsOfTheRequestedBudget()
	{
		// Arrange
		Mock<IYnabApiClient> mockApiClient = new();
		GetYnabAccountsQueryHandler handler = new(mockApiClient.Object);
		YnabAccount open = new("acc-1", "Checking", "checking", true, false, 1000);
		YnabAccount closed = new("acc-2", "Old card", "creditCard", true, true, 0);
		mockApiClient.Setup(c => c.GetAccountsAsync("budget-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync([open, closed]);

		// Act
		List<YnabAccount> result = await handler.Handle(new GetYnabAccountsQuery("budget-1"), CancellationToken.None);

		// Assert
		result.Should().Equal(open);
	}
}
