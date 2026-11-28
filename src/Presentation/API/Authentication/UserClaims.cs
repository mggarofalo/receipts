using System.Security.Claims;

namespace API.Authentication;

/// <summary>
/// The one place that knows which claim carries the authenticated user's id. JWT and API-key
/// authentication both issue it as <see cref="ClaimTypes.NameIdentifier"/>.
/// </summary>
public static class UserClaims
{
	/// <summary>The user's id, or <see langword="null"/> when the principal carries none.</summary>
	public static string? FindUserId(this ClaimsPrincipal? principal) =>
		principal?.FindFirstValue(ClaimTypes.NameIdentifier);

	/// <summary>The user's id read from one identity, or <see langword="null"/> when it carries none.</summary>
	public static string? FindUserId(this ClaimsIdentity identity) =>
		identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;

	/// <summary>
	/// The user's id as the actor that owns or audits a write. A principal without one acts as the
	/// empty actor, which stores and services treat as "nobody" rather than failing the request.
	/// </summary>
	public static string ActorId(this ClaimsPrincipal? principal) => principal.FindUserId() ?? string.Empty;
}
