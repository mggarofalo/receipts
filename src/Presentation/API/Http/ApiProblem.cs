using Application.Exceptions;
using Microsoft.AspNetCore.WebUtilities;

namespace API.Http;

/// <summary>
/// Builds the API's error responses as RFC 9457 problem documents.
///
/// Controllers used to answer with <c>TypedResults.BadRequest("some reason")</c>, which
/// serialises to a bare JSON <em>string</em> rather than an object. Every consumer then
/// has to special-case that shape: the React client does it in
/// <c>errorNormalizationMiddleware</c>, and any second consumer would have to reimplement
/// the same repair. Defining the error shape on the server instead is RECEIPTS-886.
///
/// Concrete status-specific result types execute as <c>application/problem+json</c>.
/// Their status stays visible in each endpoint's <c>Results&lt;…&gt;</c> signature,
/// so OpenAPI generation retains a separate ProblemDetails response for each status.
/// </summary>
public static class ApiProblem
{
	/// <summary>
	/// The one status → title/type table for every problem this API writes. Types are the
	/// RFC 9110 section anchors ASP.NET's own ProblemDetailsFactory uses.
	/// </summary>
	internal static (string Title, string Type) Describe(int status) => status switch
	{
		StatusCodes.Status400BadRequest => ("Bad Request", Rfc9110("15.5.1")),
		StatusCodes.Status403Forbidden => ("Forbidden", Rfc9110("15.5.4")),
		StatusCodes.Status404NotFound => ("Not Found", Rfc9110("15.5.5")),
		StatusCodes.Status409Conflict => ("Conflict", Rfc9110("15.5.10")),
		StatusCodes.Status502BadGateway => ("Bad Gateway", Rfc9110("15.6.3")),
		StatusCodes.Status503ServiceUnavailable => ("Service Unavailable", Rfc9110("15.6.4")),
		_ => (ReasonPhrases.GetReasonPhrase(status), Rfc9110(status >= 500 ? "15.6" : "15.5")),
	};

	/// <summary>
	/// The complete problem document for a rejection: its status, the table's title and type,
	/// the message as <c>detail</c>, its extensions as top-level members, and <c>code</c> when
	/// the rejection has one. The global exception handler writes this for every subtype.
	/// </summary>
	public static ProblemDetails ToProblemDetails(RejectionException rejection)
	{
		ProblemDetails problem = Build(rejection.Status, rejection.Message);
		AddExtensions(problem, rejection);
		return problem;
	}

	/// <summary>400 with the reason in <c>detail</c>.</summary>
	public static BadRequestProblem BadRequest(string detail) =>
		new(Build(StatusCodes.Status400BadRequest, detail));

	/// <summary>400 carrying only a rejection's reason; its code and extensions stay server-side.</summary>
	public static BadRequestProblem BadRequest(RejectionException rejection) => BadRequest(rejection.Message);

	/// <summary>
	/// 400 for a batch of rejection reasons. ASP.NET Identity hands back several at once
	/// ("Passwords must have at least one digit", "…one uppercase character").
	///
	/// These previously serialised as a bare JSON <em>array</em>, which is worse than the
	/// bare-string case: the client's normaliser spreads it into <c>{0: "…", 1: "…"}</c>,
	/// finds no <c>detail</c> and no <c>title</c>, and falls back to a generic status
	/// message — so the user was told their request failed and never told why. Each entry
	/// is already a complete sentence, so joining them reads correctly.
	/// </summary>
	public static BadRequestProblem BadRequest(IEnumerable<string> details) =>
		BadRequest(string.Join(" ", details));

	/// <summary>404 with the reason in <c>detail</c>. Use the bodiless <c>TypedResults.NotFound()</c> when there is nothing useful to say.</summary>
	public static NotFoundProblem NotFound(string detail) =>
		new(Build(StatusCodes.Status404NotFound, detail));

	/// <summary>404 carrying only a rejection's reason.</summary>
	public static NotFoundProblem NotFound(RejectionException rejection) => NotFound(rejection.Message);

	/// <summary>409 with the reason in <c>detail</c>.</summary>
	public static ConflictProblem Conflict(string detail) =>
		new(Build(StatusCodes.Status409Conflict, detail));

	/// <summary>
	/// 409 carrying machine-readable context alongside the prose. Callers that need a
	/// consumer to branch on something more than text — a count, a set of ids — put it in
	/// <paramref name="extensions"/> rather than encoding it into <c>detail</c>.
	/// </summary>
	public static ConflictProblem Conflict(string detail, IReadOnlyDictionary<string, object?> extensions)
	{
		ProblemDetails problem = Build(StatusCodes.Status409Conflict, detail);
		foreach (KeyValuePair<string, object?> entry in extensions)
		{
			problem.Extensions[entry.Key] = entry.Value;
		}

		return new ConflictProblem(problem);
	}

	/// <summary>409 carrying a rejection's reason, extensions and code (when it has one).</summary>
	public static ConflictProblem Conflict(RejectionException rejection)
	{
		ProblemDetails problem = Build(StatusCodes.Status409Conflict, rejection.Message);
		AddExtensions(problem, rejection);
		return new ConflictProblem(problem);
	}

	/// <summary>
	/// 403 carrying a rejection's reason and code. A rejection without its own code takes the
	/// route's <paramref name="fallbackCode"/>; a 403 without either is a programming error.
	/// </summary>
	public static ForbiddenProblem Forbidden(RejectionException rejection, string? fallbackCode = null) =>
		new(rejection.Message, rejection.Code ?? fallbackCode
			?? throw new ArgumentException("A forbidden rejection needs a code.", nameof(fallbackCode)));

	/// <summary>503 carrying a rejection's reason and code.</summary>
	public static ServiceUnavailableProblem ServiceUnavailable(RejectionException rejection) =>
		new(rejection.Message, rejection.Code
			?? throw new ArgumentException("A service-unavailable rejection needs a code.", nameof(rejection)));

	private static void AddExtensions(ProblemDetails problem, RejectionException rejection)
	{
		foreach (KeyValuePair<string, object?> entry in rejection.Extensions)
		{
			problem.Extensions[entry.Key] = entry.Value;
		}

		if (rejection.Code is not null)
		{
			problem.Extensions["code"] = rejection.Code;
		}
	}

	internal static ProblemDetails Build(int status, string detail)
	{
		(string title, string type) = Describe(status);
		return new()
		{
			Type = type,
			Title = title,
			Status = status,
			Detail = detail,
		};
	}

	private static string Rfc9110(string section) => $"https://tools.ietf.org/html/rfc9110#section-{section}";
}
