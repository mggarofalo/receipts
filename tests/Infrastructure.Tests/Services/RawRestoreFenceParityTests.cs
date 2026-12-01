using System.Text.RegularExpressions;
using Application.Classification;
using FluentAssertions;

namespace Infrastructure.Tests.Services;

/// <summary>
/// scripts/restore.cs reconciles attempts in raw SQL, outside the entity's checked transitions. These tests pin that
/// SQL to the lifecycle so the raw restore and the portable restore fence (RevokeForRestore) retire the same states.
/// </summary>
public partial class RawRestoreFenceParityTests
{
	private static readonly string Script = File.ReadAllText(Path.Combine(RepositoryRoot(), "scripts", "restore.cs"));

	[Fact]
	public void AttemptReconcile_TouchesExactlyTheRetireSetAndAStartedDispatch()
	{
		Match update = AttemptReconcile().Match(Script);
		update.Success.Should().BeTrue(
			"scripts/restore.cs must hold `UPDATE category_assistance.\"Attempts\" SET \"State\"=CASE ... WHERE \"State\" IN (...)`; "
			+ "if the SQL was reshaped, update this test's pattern");

		string[] reconciled = Literals(update.Groups["states"].Value);

		string[] expected = [.. CategoryAssistanceAttemptLifecycle.Retirable.Append(CategoryAssistanceAttemptState.Dispatching)
			.Select(state => state.ToWire())];
		reconciled.Should().BeEquivalentTo(expected);
	}

	[Fact]
	public void AttemptReconcile_KeepsTheResultOfAnAbstentionOnly()
	{
		Match update = AttemptReconcile().Match(Script);
		update.Success.Should().BeTrue("the attempts reconcile UPDATE must be present in scripts/restore.cs");

		Match kept = KeptResult().Match(update.Value);
		kept.Success.Should().BeTrue(
			"the reconcile must keep some results with `\"ResultJson\"=CASE WHEN \"State\"... THEN \"ResultJson\" END`; "
			+ "if the SQL was reshaped, update this test's pattern");
		Literals(kept.Groups["condition"].Value).Should().Equal(CategoryAssistanceAttemptState.Abstained.ToWire());
	}

	private static string[] Literals(string sql) => [.. Quoted().Matches(sql).Select(match => match.Groups[1].Value)];

	[GeneratedRegex("""UPDATE category_assistance\."Attempts" SET "State"=CASE.*?WHERE "State" IN \((?<states>[^)]*)\)""", RegexOptions.Singleline)]
	private static partial Regex AttemptReconcile();

	[GeneratedRegex(@"""ResultJson""\s*=\s*CASE WHEN (?<condition>""State"".*?) THEN ""ResultJson"" END", RegexOptions.Singleline)]
	private static partial Regex KeptResult();

	[GeneratedRegex("'([^']*)'")]
	private static partial Regex Quoted();

	/// <summary>Walks up from the test assembly to the directory holding <c>Receipts.slnx</c>.</summary>
	private static string RepositoryRoot()
	{
		DirectoryInfo? directory = new(AppContext.BaseDirectory);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Receipts.slnx")))
		{
			directory = directory.Parent;
		}

		return directory?.FullName
			?? throw new InvalidOperationException("Receipts.slnx was not found above " + AppContext.BaseDirectory);
	}
}
