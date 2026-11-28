using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Infrastructure.Extensions;

/// <summary>Reads the PostgreSQL error EF Core wraps in a failed save.</summary>
internal static class PostgresErrorExtensions
{
	/// <summary>
	/// True when the save failed on a unique index — the lost side of a check-then-insert race.
	/// Pass <paramref name="constraint"/> to match only that index.
	/// </summary>
	public static bool IsUniqueViolation(this DbUpdateException exception, string? constraint = null) =>
		exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres &&
		(constraint is null || postgres.ConstraintName == constraint);
}
