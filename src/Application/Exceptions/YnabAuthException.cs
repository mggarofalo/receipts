using Application.Interfaces.Services;

namespace Application.Exceptions;

/// <summary>
/// The YNAB API refused the personal access token (missing or rejected). Part of the
/// <see cref="IYnabApiClient"/> contract, so callers outside Infrastructure can tell an
/// authentication failure apart from other YNAB errors.
/// </summary>
public class YnabAuthException(string message) : Exception(message), IYnabDefiniteRejection;
