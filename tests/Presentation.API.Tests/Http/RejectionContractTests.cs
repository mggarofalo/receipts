using System.Reflection;
using System.Text.Json;
using API.Http;
using Application.Exceptions;
using FluentAssertions;
using Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Presentation.API.Tests.Http;

/// <summary>
/// Guards for ADR 2026-11-27 (rejection exceptions): one exception base for statused
/// rejections and one status → title/type table for the problems the API writes.
/// </summary>
public class RejectionContractTests
{
	[Fact]
	public void EveryExceptionCarryingAStatusDerivesFromRejectionException()
	{
		// Arrange
		Assembly[] assemblies = [typeof(RejectionException).Assembly, typeof(ApplicationDbContext).Assembly];

		// Act
		List<Type> offenders = assemblies
			.SelectMany(assembly => assembly.GetTypes())
			.Where(type => typeof(Exception).IsAssignableFrom(type))
			.Where(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.Any(property => property.PropertyType == typeof(int) && property.Name is "Status" or "StatusCode"))
			.Where(type => !typeof(RejectionException).IsAssignableFrom(type))
			.ToList();

		// Assert
		offenders.Should().BeEmpty(
			"an exception that names an HTTP status is a rejection; derive it from RejectionException so the API translates it in one place");
	}

	[Theory]
	[InlineData(400, "Bad Request", "https://tools.ietf.org/html/rfc9110#section-15.5.1")]
	[InlineData(403, "Forbidden", "https://tools.ietf.org/html/rfc9110#section-15.5.4")]
	[InlineData(404, "Not Found", "https://tools.ietf.org/html/rfc9110#section-15.5.5")]
	[InlineData(409, "Conflict", "https://tools.ietf.org/html/rfc9110#section-15.5.10")]
	[InlineData(502, "Bad Gateway", "https://tools.ietf.org/html/rfc9110#section-15.6.3")]
	[InlineData(503, "Service Unavailable", "https://tools.ietf.org/html/rfc9110#section-15.6.4")]
	public void DescribeCoversEveryRejectionStatus(int status, string title, string type)
	{
		// Act
		(string actualTitle, string actualType) = ApiProblem.Describe(status);

		// Assert
		actualTitle.Should().Be(title);
		actualType.Should().Be(type);
	}

	[Theory]
	[InlineData(403)]
	[InlineData(503)]
	public async Task StandaloneProblemResultsAgreeWithTheTable(int status)
	{
		// Arrange
		IResult result = status == 403
			? new ForbiddenProblem("Specific reason.", "the_code")
			: new ServiceUnavailableProblem("Specific reason.", "the_code");
		DefaultHttpContext context = new()
		{
			RequestServices = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider(),
			Response = { Body = new MemoryStream() },
		};

		// Act
		await result.ExecuteAsync(context);

		// Assert
		(string title, string type) = ApiProblem.Describe(status);
		context.Response.StatusCode.Should().Be(status);
		context.Response.Body.Position = 0;
		using JsonDocument body = await JsonDocument.ParseAsync(context.Response.Body);
		body.RootElement.GetProperty("status").GetInt32().Should().Be(status);
		body.RootElement.GetProperty("title").GetString().Should().Be(title);
		body.RootElement.GetProperty("type").GetString().Should().Be(type);
		body.RootElement.GetProperty("detail").GetString().Should().Be("Specific reason.");
		body.RootElement.GetProperty("code").GetString().Should().Be("the_code");
	}

	[Fact]
	public void ToProblemDetailsCarriesTheWholeRejection()
	{
		// Arrange
		Application.NormalizationAi.NormalizationAiException rejection = new(502, "invalid_output", "Specific reason.",
			new Dictionary<string, object?> { ["itemCount"] = 3 });

		// Act
		Microsoft.AspNetCore.Mvc.ProblemDetails problem = ApiProblem.ToProblemDetails(rejection);

		// Assert
		problem.Status.Should().Be(502);
		problem.Title.Should().Be("Bad Gateway");
		problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.6.3");
		problem.Detail.Should().Be("Specific reason.");
		problem.Extensions.Should().Contain("itemCount", 3).And.Contain("code", "invalid_output");
	}

	[Fact]
	public void ToProblemDetailsOmitsCodeWhenTheRejectionHasNone()
	{
		// Act
		Microsoft.AspNetCore.Mvc.ProblemDetails problem = ApiProblem.ToProblemDetails(new Application.Taxonomy.TaxonomyException(409, "Specific reason."));

		// Assert
		problem.Extensions.Should().NotContainKey("code");
	}

	[Fact]
	public void ForbiddenWithoutAnyCodeFailsFast()
	{
		// Act
		Action act = () => ApiProblem.Forbidden(new Application.Taxonomy.TaxonomyException(403, "Specific reason."));

		// Assert
		act.Should().Throw<ArgumentException>();
	}
}
