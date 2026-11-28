using Application.Interfaces;
using Application.Models.Ynab;

namespace Application.Queries.Core.Ynab;

/// <summary>The visible (not hidden) categories of a YNAB budget.</summary>
public record GetYnabCategoriesQuery(string BudgetId) : IQuery<List<YnabCategory>>;
