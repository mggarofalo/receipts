namespace API.Authentication;

/// <summary>Authorization policy names registered in <c>AuthConfiguration</c>.</summary>
public static class AuthPolicies
{
	/// <summary>Any authenticated JWT or API-key caller; the default policy.</summary>
	public const string ApiOrJwt = "ApiOrJwt";

	/// <summary>Callers holding the Admin role.</summary>
	public const string RequireAdmin = "RequireAdmin";

	/// <summary>
	/// JWT callers only, for the entity hub. A connection is revalidated by its token's security stamp,
	/// which an API-key principal does not carry, so API keys are refused at the door instead of being
	/// accepted and then closed on every broadcast (RECEIPTS-1181).
	/// </summary>
	public const string EntityHub = "EntityHub";
}
