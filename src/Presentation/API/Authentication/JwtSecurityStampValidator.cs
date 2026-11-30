using Common;
using Infrastructure.Entities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace API.Authentication;

/// <summary>
/// Per-request revalidation of a JWT access token against the owning user's live state.
/// A JWT carries baked-in role claims and, by default, is trusted until it expires — so an access
/// token issued before a user is deactivated or has their password reset would keep working. This
/// re-checks the token's <c>security_stamp</c> claim (and lockout state) against the database on
/// every authenticated request, mirroring the API-key handler's per-request account re-check
/// (RECEIPTS-757, RECEIPTS-800). Costs one DB read per authenticated request, which is acceptable.
/// </summary>
public static class JwtSecurityStampValidator
{
	/// <summary>
	/// <see cref="JwtBearerEvents.OnTokenValidated"/> handler: fails the authentication when the token's
	/// security stamp no longer matches the user's live stamp (or the account is gone / locked out).
	/// </summary>
	public static async Task RevalidateAsync(TokenValidatedContext context)
	{
		UserManager<ApplicationUser> userManager = context.HttpContext.RequestServices
			.GetRequiredService<UserManager<ApplicationUser>>();

		string? userId = context.Principal.FindUserId();
		string? tokenStamp = context.Principal?.FindFirst(AuthClaimTypes.SecurityStamp)?.Value;

		SecurityStampRevalidationResult result = await EvaluateAsync(userManager, userId, tokenStamp);
		if (!result.IsValid)
		{
			context.Fail(result.FailureReason!);
		}
	}

	/// <summary>
	/// Revalidates several (user id, stamp) pairs with one user query, each distinct pair once. Used by
	/// long-lived connections that authenticated once and never pass through the HTTP pipeline again
	/// (RECEIPTS-1181).
	/// </summary>
	public static async Task<IReadOnlyDictionary<(string? UserId, string? Stamp), SecurityStampRevalidationResult>> EvaluateManyAsync(
		IServiceScopeFactory scopeFactory,
		IEnumerable<(string? UserId, string? Stamp)> identities,
		CancellationToken cancellationToken = default)
	{
		Dictionary<(string? UserId, string? Stamp), SecurityStampRevalidationResult> verdicts = [];
		(string? UserId, string? Stamp)[] distinct = [.. identities.Distinct()];
		if (distinct.Length == 0)
		{
			return verdicts;
		}

		string[] userIds = [.. distinct
			.Where(identity => !string.IsNullOrEmpty(identity.UserId) && !string.IsNullOrEmpty(identity.Stamp))
			.Select(identity => identity.UserId!)
			.Distinct(StringComparer.Ordinal)];

		await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
		UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		Dictionary<string, ApplicationUser> users = userIds.Length == 0
			? []
			: await userManager.Users
				.Where(user => userIds.Contains(user.Id))
				.ToDictionaryAsync(user => user.Id, StringComparer.Ordinal, cancellationToken);

		foreach ((string? UserId, string? Stamp) identity in distinct)
		{
			ApplicationUser? user = identity.UserId is not null ? users.GetValueOrDefault(identity.UserId) : null;
			verdicts[identity] = await EvaluateUserAsync(userManager, identity.UserId, identity.Stamp, () => Task.FromResult(user));
		}

		return verdicts;
	}

	/// <summary>
	/// Core comparison, split out from the event handler so it can be unit-tested with a mocked
	/// <see cref="UserManager{TUser}"/> without constructing a full HTTP pipeline / token context.
	/// </summary>
	public static Task<SecurityStampRevalidationResult> EvaluateAsync(
		UserManager<ApplicationUser> userManager,
		string? userId,
		string? tokenStamp) =>
		EvaluateUserAsync(userManager, userId, tokenStamp, () => userManager.FindByIdAsync(userId!));

	/// <summary>
	/// The one rule both paths apply. <paramref name="loadUser"/> runs only after the claims pass, so
	/// a token without a subject or stamp never costs a lookup.
	/// </summary>
	private static async Task<SecurityStampRevalidationResult> EvaluateUserAsync(
		UserManager<ApplicationUser> userManager,
		string? userId,
		string? tokenStamp,
		Func<Task<ApplicationUser?>> loadUser)
	{
		if (string.IsNullOrEmpty(userId))
		{
			return SecurityStampRevalidationResult.Invalid("Token is missing the subject (sub) claim.");
		}

		// Tokens minted before this feature shipped carry no security_stamp claim. Treat an absent stamp
		// as invalid so those sessions fail closed; the user simply logs in once after deploy (RECEIPTS-800).
		if (string.IsNullOrEmpty(tokenStamp))
		{
			return SecurityStampRevalidationResult.Invalid("Token is missing the security_stamp claim.");
		}

		ApplicationUser? user = await loadUser();
		if (user is null)
		{
			return SecurityStampRevalidationResult.Invalid("Token subject no longer exists.");
		}

		if (await userManager.IsLockedOutAsync(user))
		{
			return SecurityStampRevalidationResult.Invalid("Account is disabled or locked out.");
		}

		if (!string.Equals(tokenStamp, user.SecurityStamp, StringComparison.Ordinal))
		{
			return SecurityStampRevalidationResult.Invalid("Security stamp has changed; token is no longer valid.");
		}

		return SecurityStampRevalidationResult.Valid;
	}
}

/// <summary>Outcome of <see cref="JwtSecurityStampValidator.EvaluateAsync"/>.</summary>
public sealed record SecurityStampRevalidationResult(bool IsValid, string? FailureReason)
{
	public static readonly SecurityStampRevalidationResult Valid = new(true, null);

	public static SecurityStampRevalidationResult Invalid(string reason) => new(false, reason);
}
