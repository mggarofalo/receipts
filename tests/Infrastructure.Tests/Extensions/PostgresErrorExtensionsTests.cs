using FluentAssertions;
using Infrastructure.Extensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Infrastructure.Tests.Extensions;

public class PostgresErrorExtensionsTests
{
	[Fact]
	public void IsUniqueViolation_UniqueViolationInner_ReturnsTrue()
	{
		// Arrange
		DbUpdateException exception = Wrap(Postgres(PostgresErrorCodes.UniqueViolation, "IX_Some"));

		// Act
		bool actual = exception.IsUniqueViolation();

		// Assert
		actual.Should().BeTrue();
	}

	[Theory]
	[InlineData(PostgresErrorCodes.ForeignKeyViolation)]
	[InlineData(PostgresErrorCodes.SerializationFailure)]
	[InlineData(PostgresErrorCodes.CheckViolation)]
	public void IsUniqueViolation_OtherSqlState_ReturnsFalse(string sqlState)
	{
		// Arrange
		DbUpdateException exception = Wrap(Postgres(sqlState, "IX_Some"));

		// Act
		bool actual = exception.IsUniqueViolation();

		// Assert
		actual.Should().BeFalse();
	}

	[Fact]
	public void IsUniqueViolation_NoInnerException_ReturnsFalse()
	{
		// Arrange
		DbUpdateException exception = new("save failed");

		// Act
		bool actual = exception.IsUniqueViolation();

		// Assert
		actual.Should().BeFalse();
	}

	[Fact]
	public void IsUniqueViolation_NonPostgresInner_ReturnsFalse()
	{
		// Arrange
		DbUpdateException exception = new("save failed", new InvalidOperationException("other"));

		// Act
		bool actual = exception.IsUniqueViolation();

		// Assert
		actual.Should().BeFalse();
	}

	[Fact]
	public void IsUniqueViolation_UniqueViolationNestedDeeper_ReturnsFalse()
	{
		// Arrange — only the direct inner exception is the database's answer to this save.
		DbUpdateException exception = new("save failed",
			new InvalidOperationException("wrapper", Postgres(PostgresErrorCodes.UniqueViolation, "IX_Some")));

		// Act
		bool actual = exception.IsUniqueViolation();

		// Assert
		actual.Should().BeFalse();
	}

	[Fact]
	public void IsUniqueViolation_MatchingConstraint_ReturnsTrue()
	{
		// Arrange
		DbUpdateException exception = Wrap(Postgres(PostgresErrorCodes.UniqueViolation, "IX_Expected"));

		// Act
		bool actual = exception.IsUniqueViolation("IX_Expected");

		// Assert
		actual.Should().BeTrue();
	}

	[Theory]
	[InlineData("IX_Other")]
	[InlineData(null)]
	public void IsUniqueViolation_DifferentConstraint_ReturnsFalse(string? constraintName)
	{
		// Arrange
		DbUpdateException exception = Wrap(Postgres(PostgresErrorCodes.UniqueViolation, constraintName));

		// Act
		bool actual = exception.IsUniqueViolation("IX_Expected");

		// Assert
		actual.Should().BeFalse();
	}

	private static DbUpdateException Wrap(Exception inner) => new("save failed", inner);

	private static PostgresException Postgres(string sqlState, string? constraintName) =>
		new("violation", "ERROR", "ERROR", sqlState, constraintName: constraintName);
}
