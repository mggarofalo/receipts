using Application.Models.Ynab;

namespace Application.Interfaces.Services;

public interface IYnabApiClient
{
	Task<List<YnabBudget>> GetBudgetsAsync(CancellationToken cancellationToken);
	Task<List<YnabAccount>> GetAccountsAsync(string budgetId, CancellationToken cancellationToken);
	Task<List<YnabCategory>> GetCategoriesAsync(string budgetId, CancellationToken cancellationToken);
	Task<YnabTransaction?> GetTransactionAsync(string budgetId, string transactionId, CancellationToken cancellationToken);

	/// <summary>
	/// Looks a transaction up by id and says whether YNAB proves it gone. A not-found answer
	/// costs one extra budget-scoped request to rule out a missing budget.
	/// </summary>
	Task<YnabTransactionLookup> LookUpTransactionAsync(string budgetId, string transactionId, CancellationToken cancellationToken);
	Task<YnabCreateTransactionResponse> CreateTransactionAsync(string budgetId, YnabCreateTransactionRequest request, CancellationToken cancellationToken);
	Task<YnabTransactionsResult> GetTransactionsByDateAsync(string budgetId, DateOnly sinceDate, long? lastKnowledgeOfServer = null, CancellationToken cancellationToken = default);
	Task<string?> FindTransactionByImportIdAsync(string budgetId, string accountId, string importId, DateOnly sinceDate, CancellationToken cancellationToken);
	Task UpdateTransactionMemoAsync(string budgetId, string transactionId, string memo, CancellationToken cancellationToken);
	bool IsConfigured { get; }
}
