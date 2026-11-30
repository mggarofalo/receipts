using Microsoft.AspNetCore.Identity;

namespace Infrastructure.Entities;

public class ApplicationUser : IdentityUser
{
	/// <summary>
	/// The lockout end that marks an administrator-disabled account. Any earlier lockout end is a
	/// temporary failed-login lockout that expires on its own. Identity enforces both the same way.
	/// </summary>
	public static readonly DateTimeOffset DisabledLockoutEnd = DateTimeOffset.MaxValue;

	/// <summary>Disabled by an administrator, as opposed to temporarily locked out by failed logins.</summary>
	public bool IsDisabled => LockoutEnabled && LockoutEnd == DisabledLockoutEnd;

	public string? FirstName { get; set; }
	public string? LastName { get; set; }
	public string? RefreshToken { get; set; }
	/// <summary>Null only for sessions issued before refresh-family tracking was introduced.</summary>
	public Guid? RefreshSessionId { get; set; }
	public DateTimeOffset? RefreshTokenExpiresAt { get; set; }
	public bool MustResetPassword { get; set; }
	public DateTimeOffset CreatedAt { get; set; }
	public DateTimeOffset? LastLoginAt { get; set; }
	public virtual ICollection<ApiKeyEntity> ApiKeys { get; set; } = [];
}
