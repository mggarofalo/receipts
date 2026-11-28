using System.Reflection;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;

namespace API.Http;

/// <summary>A reasoned 403 whose status and schema survive OpenAPI generation.</summary>
public sealed class ForbiddenProblem(string detail, string code) : IResult, IEndpointMetadataProvider
{
	public Task ExecuteAsync(HttpContext context)
	{
		ProblemDetails problem = ApiProblem.Build(403, detail);
		problem.Extensions["code"] = code;
		return TypedResults.Problem(problem).ExecuteAsync(context);
	}

	public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
		builder.Metadata.Add(new ProducesResponseTypeMetadata(403, typeof(ProblemDetails), ["application/problem+json"]));
}
