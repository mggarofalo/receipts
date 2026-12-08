using Application.Models;

namespace Application.Interfaces.Services;

/// <summary>
/// The single owner of role membership and account lifecycle (enabled/disabled). Every transition
/// runs in one transaction under one coordinator lock. Under that lock the actor must still be an
/// enabled Admin (otherwise the change is a conflict) and may not demote or disable itself, so at
/// least one enabled Admin always remains. Every disable path has identical side effects: lockout,
/// cleared refresh session, rotated security stamp, and revoked API keys.
/// </summary>
public interface IRoleManagementService
{
	/// <summary>
	/// Changes role membership and invalidates old JWT claims atomically. A supplied
	/// profile update participates in the same transaction as replacement roles, and its
	/// <see cref="UserProfileUpdate.IsDisabled"/> disables or re-enables the account.
	/// </summary>
	Task<RoleChangeResult> ChangeAsync(
		string userId,
		string actorId,
		RoleChangeMode mode,
		IReadOnlyCollection<string> roles,
		UserProfileUpdate? profile = null,
		CancellationToken cancellationToken = default);

	/// <summary>
	/// Updates the profile and disables or re-enables the account, in the same transaction and
	/// under the same rules as <see cref="ChangeAsync"/>, without changing role membership.
	/// </summary>
	Task<RoleChangeResult> UpdateProfileAsync(
		string userId,
		string actorId,
		UserProfileUpdate profile,
		CancellationToken cancellationToken = default);

	/// <summary>Disables the account without changing its profile or roles.</summary>
	Task<RoleChangeResult> DeactivateAsync(string userId, string actorId, CancellationToken cancellationToken = default);
}
