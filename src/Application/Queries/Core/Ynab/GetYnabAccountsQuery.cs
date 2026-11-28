using Application.Interfaces;
using Application.Models.Ynab;

namespace Application.Queries.Core.Ynab;

/// <summary>The open (not closed) accounts of a YNAB budget.</summary>
public record GetYnabAccountsQuery(string BudgetId) : IQuery<List<YnabAccount>>;
