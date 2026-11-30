using Application.Normalization;
using Infrastructure.Entities.Core;

namespace Infrastructure.Utilities;

internal static class CatalogOperationQueries
{
	/// <summary>
	/// Filters to <paramref name="states"/> in SQL. The lifecycle exposes its state sets read-only; this copies one
	/// into the array EF Core sends as a single parameter (<c>"State" = ANY (@states)</c>).
	/// </summary>
	internal static IQueryable<NormalizationCatalogOperationEntity> WhereState(this IQueryable<NormalizationCatalogOperationEntity> operations,
		IReadOnlyList<CatalogOperationState> states)
	{
		CatalogOperationState[] values = [.. states];
		return operations.Where(operation => values.Contains(operation.State));
	}
}
