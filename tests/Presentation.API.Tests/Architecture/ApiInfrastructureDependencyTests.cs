using System.Text.RegularExpressions;
using FluentAssertions;

namespace Presentation.API.Tests.Architecture;

/// <summary>
/// Clean Architecture guard: the API project uses the Infrastructure layer only from its
/// composition roots (<c>Program.cs</c> and <c>Configuration/</c>). Every other file talks to
/// Application ports. Existing exceptions are listed in <see cref="Allowlist"/> with a reason;
/// the list may only shrink.
/// </summary>
public partial class ApiInfrastructureDependencyTests
{
	private const string ApiRelativeRoot = "src/Presentation/API";

	/// <summary>
	/// Non-root API files that still reference Infrastructure, each with the type it uses.
	/// Remove an entry when its file stops referencing Infrastructure; never add one without a reason.
	/// </summary>
	private static readonly IReadOnlyDictionary<string, string> Allowlist = new Dictionary<string, string>
	{
		["Authentication/ApiKeyAuthenticationHandler.cs"] = "Resolves the key's owner through UserManager<ApplicationUser> (Infrastructure.Entities identity user).",
		["Authentication/JwtSecurityStampValidator.cs"] = "Checks the token's security stamp through UserManager<ApplicationUser> (Infrastructure.Entities identity user).",
		["Controllers/AuthController.cs"] = "Signs users in and manages passwords through UserManager<ApplicationUser> (Infrastructure.Entities identity user).",
		["Controllers/ChatGptConnectionController.cs"] = "Reads IOptions<NormalizationAiOptions> and catches NormalizationAiException (Infrastructure.NormalizationAi).",
		["Controllers/HealthController.cs"] = "Probes the database through ApplicationDbContext (Infrastructure); task pool B22.",
		["Controllers/UserRolesController.cs"] = "Assigns roles through UserManager<ApplicationUser> (Infrastructure.Entities identity user).",
		["Controllers/UsersController.cs"] = "Administers users through UserManager<ApplicationUser> (Infrastructure.Entities identity user).",
		["Controllers/YnabController.cs"] = "Catches YnabAuthException (Infrastructure.Ynab); task pool B10.",
		["Services/ChatGptCommand.cs"] = "Drives NormalizationAiService, NormalizationAiOptions and NormalizationAiException (Infrastructure.NormalizationAi).",
	};

	[Fact]
	public void OnlyCompositionRootsAndAllowlistedFilesReferenceInfrastructure()
	{
		// Arrange
		List<string> expected = [];

		// Act
		List<string> actual = ApiSourceFiles()
			.Where(file => !IsCompositionRoot(file.RelativePath))
			.Where(file => !Allowlist.ContainsKey(file.RelativePath))
			.Where(file => ReferencesInfrastructure(file.FullPath))
			.Select(file => file.RelativePath)
			.Order(StringComparer.Ordinal)
			.ToList();

		// Assert
		actual.Should().BeEquivalentTo(expected,
			"the API project may use the Infrastructure layer only from its composition roots "
			+ "(src/Presentation/API/Program.cs and src/Presentation/API/Configuration/**). "
			+ "Fix the listed files by depending on an Application port (an interface or exception in "
			+ "the Application layer, implemented in Infrastructure and registered from a composition root) "
			+ "instead of an Infrastructure type. Offending files under " + ApiRelativeRoot + ": "
			+ string.Join(", ", actual));
	}

	[Fact]
	public void EveryAllowlistEntryStillReferencesInfrastructure()
	{
		// Arrange
		string apiRoot = Path.Combine(RepositoryRoot(), ApiRelativeRoot);
		List<string> expected = [];

		// Act
		List<string> actual = Allowlist.Keys
			.Where(relativePath =>
			{
				string fullPath = Path.Combine(apiRoot, relativePath);
				return !File.Exists(fullPath) || !ReferencesInfrastructure(fullPath);
			})
			.Order(StringComparer.Ordinal)
			.ToList();

		// Assert
		actual.Should().BeEquivalentTo(expected,
			"an allowlist entry whose file no longer references Infrastructure (or no longer exists) is stale; "
			+ "delete it from ApiInfrastructureDependencyTests.Allowlist so the list only shrinks. Stale entries: "
			+ string.Join(", ", actual));
	}

	[Theory]
	[InlineData("using Infrastructure;", true)]
	[InlineData("using Infrastructure.Services;", true)]
	[InlineData("global using static Infrastructure.Ynab.YnabErrors;", true)]
	[InlineData("using Db = Infrastructure.ApplicationDbContext;", true)]
	[InlineData("var context = (global::Infrastructure.ApplicationDbContext)service;", true)]
	[InlineData("services.RegisterInfrastructureServices(configuration);", false)]
	[InlineData("using API.Infrastructure.Helpers;", false)]
	[InlineData("// using Infrastructure.Services;", false)]
	[InlineData("logger.LogInformation(\"Infrastructure.Services started\");", false)]
	public void ReferenceDetectionMatchesOnlyTheInfrastructureNamespace(string line, bool expected)
	{
		// Act
		bool actual = ReferencesInfrastructureInSource(line);

		// Assert
		actual.Should().Be(expected);
	}

	private static bool IsCompositionRoot(string relativePath)
		=> relativePath == "Program.cs" || relativePath.StartsWith("Configuration/", StringComparison.Ordinal);

	private static bool ReferencesInfrastructure(string fullPath)
		=> ReferencesInfrastructureInSource(File.ReadAllText(fullPath));

	/// <summary>
	/// True when the source names the Infrastructure namespace outside comments and string
	/// literals: a <c>using Infrastructure...;</c> directive or a qualified <c>Infrastructure.X</c>.
	/// </summary>
	private static bool ReferencesInfrastructureInSource(string source)
	{
		string withoutBlockComments = BlockComment().Replace(source, string.Empty);
		return withoutBlockComments
			.Split('\n')
			.Select(line => LineComment().Replace(StringLiteral().Replace(line, "\"\""), string.Empty))
			.Any(line => UsingDirective().IsMatch(line) || QualifiedReference().IsMatch(line));
	}

	private static IEnumerable<(string FullPath, string RelativePath)> ApiSourceFiles()
	{
		string apiRoot = Path.Combine(RepositoryRoot(), ApiRelativeRoot);
		List<(string FullPath, string RelativePath)> files = Directory
			.EnumerateFiles(apiRoot, "*.cs", SearchOption.AllDirectories)
			.Select(fullPath => (fullPath, Path.GetRelativePath(apiRoot, fullPath).Replace('\\', '/')))
			.Where(file => !IsExcludedDirectory(file.Item2))
			.ToList();
		files.Should().NotBeEmpty("the scan should find the API project's C# sources");
		return files;
	}

	private static bool IsExcludedDirectory(string relativePath)
		=> relativePath.Split('/').SkipLast(1).Any(segment => segment is "obj" or "bin" or "Generated");

	/// <summary>Walks up from the test assembly to the directory holding <c>Receipts.slnx</c>.</summary>
	private static string RepositoryRoot()
	{
		DirectoryInfo? directory = new(AppContext.BaseDirectory);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Receipts.slnx")))
		{
			directory = directory.Parent;
		}

		directory.Should().NotBeNull("the tests must run from within the repository so the sources can be scanned");
		return directory!.FullName;
	}

	[GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
	private static partial Regex BlockComment();

	[GeneratedRegex(@"//.*$")]
	private static partial Regex LineComment();

	[GeneratedRegex(@"@?""(?:[^""\\]|\\.)*""")]
	private static partial Regex StringLiteral();

	[GeneratedRegex(@"^\s*(?:global\s+)?using\s+(?:static\s+)?(?:\w+\s*=\s*)?(?:global::)?Infrastructure\s*(?:[.;])")]
	private static partial Regex UsingDirective();

	[GeneratedRegex(@"(?<![\w.])(?:global::)?Infrastructure\.[A-Z]")]
	private static partial Regex QualifiedReference();
}
