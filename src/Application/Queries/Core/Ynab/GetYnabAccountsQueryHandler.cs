using Application.Interfaces.Services;
using Application.Models.Ynab;
using Mediator;

namespace Application.Queries.Core.Ynab;

public class GetYnabAccountsQueryHandler(IYnabApiClient ynabApiClient) : IRequestHandler<GetYnabAccountsQuery, List<YnabAccount>>
{
	public async ValueTask<List<YnabAccount>> Handle(GetYnabAccountsQuery request, CancellationToken cancellationToken)
	{
		List<YnabAccount> accounts = await ynabApiClient.GetAccountsAsync(request.BudgetId, cancellationToken);
		return accounts.Where(account => !account.Closed).ToList();
	}
}
