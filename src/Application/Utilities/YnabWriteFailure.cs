using System.Net;
using Application.Interfaces.Services;

namespace Application.Utilities;

/// <summary>
/// Classifies a failed YNAB write. Only a definite rejection proves YNAB did not apply the
/// write; any other failure (a timeout, a server error, a dropped connection) may have
/// followed an accepted write, so its outcome is unknown until YNAB is read again.
/// </summary>
public static class YnabWriteFailure
{
	public static bool IsDefiniteRejection(Exception exception) =>
		exception is IYnabDefiniteRejection ||
		exception is HttpRequestException httpException &&
		httpException.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError &&
		httpException.StatusCode != HttpStatusCode.RequestTimeout;
}
