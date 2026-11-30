using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.IntegrationTests.Services;

/// <summary>
/// Seeds lifecycle fields that production code may only change through checked transitions. Use it to stage a row
/// a test needs (an interrupted worker, a legacy per-purchase run), never to exercise a transition under test.
/// </summary>
internal static class NormalizationAiSeeding
{
	public static void Force<TEntity, TValue>(this DbContext db, TEntity entity, Expression<Func<TEntity, TValue>> property, TValue value)
		where TEntity : class
		=> db.Entry(entity).Property(property).CurrentValue = value;
}
