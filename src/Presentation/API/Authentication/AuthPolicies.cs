namespace API.Authentication;

/// <summary>Authorization policy names registered in <c>AuthConfiguration</c>.</summary>
public static class AuthPolicies
{
	/// <summary>Any authenticated JWT or API-key caller; the default policy.</summary>
	public const string ApiOrJwt = "ApiOrJwt";

	/// <summary>Callers holding the Admin role.</summary>
	public const string RequireAdmin = "RequireAdmin";
}
