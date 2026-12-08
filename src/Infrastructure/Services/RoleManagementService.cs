using Application.Interfaces.Services;
using Application.Models;
using Common;
using Infrastructure.Entities;
using Infrastructure.Entities.Audit;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Infrastructure.Services;

public sealed class RoleManagementService(
	ApplicationDbContext context,
	UserManager<ApplicationUser> userManager,
	ILiveConnectionRevoker liveConnections) : IRoleManagementService
{
	private const string NotAnEnabledAdmin = "You are no longer an enabled Admin.";

	/// <summary>The change-log field that records a user's role membership, as a sorted comma-separated list.</summary>
	internal const string RolesField = "Roles";

	private static string JoinRoles(IEnumerable<string> roles) => string.Join(", ", roles.Order(StringComparer.Ordinal));

	public Task<RoleChangeResult> ChangeAsync(
		string userId,
		string actorId,
		RoleChangeMode mode,
		IReadOnlyCollection<string> roles,
		UserProfileUpdate? profile = null,
		CancellationToken cancellationToken = default) =>
		profile is not null && mode != RoleChangeMode.Replace
			? Task.FromResult(RoleChangeResult.Invalid("Profile updates require replacement roles."))
			: ApplyAsync(userId, actorId, mode, roles, profile, profile?.IsDisabled, cancellationToken);

	// Add with no roles leaves membership as it is.
	public Task<RoleChangeResult> UpdateProfileAsync(
		string userId,
		string actorId,
		UserProfileUpdate profile,
		CancellationToken cancellationToken = default) =>
		ApplyAsync(userId, actorId, RoleChangeMode.Add, [], profile, profile.IsDisabled, cancellationToken);

	public Task<RoleChangeResult> DeactivateAsync(string userId, string actorId, CancellationToken cancellationToken = default) =>
		ApplyAsync(userId, actorId, RoleChangeMode.Add, [], profile: null, disable: true, cancellationToken);

	/// <param name="disable">true disables, false re-enables, null leaves the account state alone.</param>
	private async Task<RoleChangeResult> ApplyAsync(
		string userId,
		string actorId,
		RoleChangeMode mode,
		IReadOnlyCollection<string> roles,
		UserProfileUpdate? profile,
		bool? disable,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(actorId))
		{
			return RoleChangeResult.Invalid("An authenticated actor is required to change roles.");
		}

		if (!Enum.IsDefined(mode) || roles.Any(role => !AppRoles.All.Contains(role)))
		{
			return RoleChangeResult.Invalid($"Valid roles: {string.Join(", ", AppRoles.All)}");
		}

		await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
		bool committed = false;
		try
		{
			// One stable coordinator for all membership decisions. Locking only the
			// target user would allow two administrators to demote each other.
			string normalizedAdmin = userManager.NormalizeName(AppRoles.Admin)
				?? throw new InvalidOperationException("The Admin role name could not be normalized.");
			IdentityRole? adminRole = await context.Roles
				.FromSqlInterpolated($"SELECT * FROM identity.\"AspNetRoles\" WHERE \"NormalizedName\" = {normalizedAdmin} FOR UPDATE")
				.AsNoTracking()
				.SingleOrDefaultAsync(cancellationToken);
			if (adminRole is null)
			{
				throw new InvalidOperationException("The Admin role must be provisioned before managing user roles.");
			}

			// The actor was authorized as an Admin before this lock. Another change may have disabled
			// or demoted it since, and it must not finish acting as one. Every change under this lock
			// therefore comes from an enabled Admin.
			if (!await EnabledAdmins(adminRole.Id).AnyAsync(admin => admin.Id == actorId, cancellationToken))
			{
				return RoleChangeResult.Conflict(NotAnEnabledAdmin);
			}

			// Authentication may already have tracked this user. Refresh it after
			// acquiring the lock so every decision observes the preceding commit.
			ApplicationUser? user = await userManager.FindByIdAsync(userId);
			if (user is null)
			{
				return RoleChangeResult.NotFound;
			}

			await context.Entry(user).ReloadAsync(cancellationToken);
			if (context.Entry(user).State == EntityState.Detached)
			{
				return RoleChangeResult.NotFound;
			}

			HashSet<string> currentRoles = new(await userManager.GetRolesAsync(user), StringComparer.Ordinal);
			HashSet<string> desiredRoles = mode switch
			{
				RoleChangeMode.Add => new(currentRoles.Concat(roles), StringComparer.Ordinal),
				RoleChangeMode.Remove => new(currentRoles.Except(roles), StringComparer.Ordinal),
				_ => new(roles, StringComparer.Ordinal),
			};
			bool removesAdmin = currentRoles.Contains(AppRoles.Admin) && !desiredRoles.Contains(AppRoles.Admin);
			bool wasDisabled = user.IsDisabled;
			bool disablesAccount = disable == true && !wasDisabled;
			bool enablesAccount = disable == false && wasDisabled;
			// The actor is an enabled Admin and cannot demote or disable itself, so any change it
			// makes leaves at least one enabled Admin: the actor. No separate last-Admin count is needed.
			if (userId == actorId)
			{
				if (disable == true)
				{
					return RoleChangeResult.Invalid("Cannot disable your own account.");
				}

				if (removesAdmin)
				{
					return RoleChangeResult.Invalid("Cannot remove your own Admin role.");
				}
			}

			if (profile is not null)
			{
				user.Email = profile.Email;
				user.UserName = profile.Email;
				user.FirstName = profile.FirstName;
				user.LastName = profile.LastName;
				// Preserve failed-login lockout support when re-enabling an account.
				user.LockoutEnabled = true;
			}

			// Both edges of the disabled state end every credential the account held. Ending them
			// again on re-enable also covers accounts disabled before disabling cleared sessions.
			// Saving an already-disabled account is no edge: its credentials already ended.
			bool endsCredentials = disablesAccount || enablesAccount;
			if (disable == true)
			{
				user.LockoutEnabled = true;
				user.LockoutEnd = ApplicationUser.DisabledLockoutEnd;
			}
			else if (enablesAccount)
			{
				// Clear only the administrator's lockout. A temporary failed-login lockout on an
				// enabled account is not part of this transition and must keep running.
				user.LockoutEnd = null;
			}

			if (endsCredentials)
			{
				user.RefreshToken = null;
				user.RefreshTokenExpiresAt = null;
			}

			if (profile is not null || disable is not null)
			{
				IdentityResult update = await userManager.UpdateAsync(user);
				if (!update.Succeeded)
				{
					return FromIdentity(update);
				}
			}

			string[] removed = currentRoles.Except(desiredRoles).ToArray();
			string[] added = desiredRoles.Except(currentRoles).ToArray();
			if (removed.Length > 0)
			{
				IdentityResult removal = await userManager.RemoveFromRolesAsync(user, removed);
				if (!removal.Succeeded)
				{
					return FromIdentity(removal);
				}
			}
			if (added.Length > 0)
			{
				IdentityResult addition = await userManager.AddToRolesAsync(user, added);
				if (!addition.Succeeded)
				{
					return FromIdentity(addition);
				}
			}
			if (removed.Length > 0 || added.Length > 0)
			{
				// Identity's role rows are not audited and the change log leaves out the stamps, so the membership
				// change is recorded here. The stamp save below commits it.
				context.AddSemanticAuditEntry(nameof(ApplicationUser), userId, AuditAction.Update,
				[
					new FieldChange { FieldName = RolesField, OldValue = JoinRoles(currentRoles), NewValue = JoinRoles(desiredRoles) },
				]);
			}

			bool rotatesStamp = removed.Length > 0 || added.Length > 0 || endsCredentials;
			if (rotatesStamp)
			{
				// Old JWTs carry the old roles, or predate a disable or re-enable: fail them per request.
				IdentityResult stamp = await userManager.UpdateSecurityStampAsync(user);
				if (!stamp.Succeeded)
				{
					return FromIdentity(stamp);
				}
			}

			if (endsCredentials)
			{
				// Revoke inside the transaction so re-enabling can never reactivate these keys,
				// and a failed disable leaves them untouched.
				await context.ApiKeys
					.Where(key => key.UserId == userId && !key.IsRevoked)
					.ExecuteUpdateAsync(setters => setters.SetProperty(key => key.IsRevoked, true), cancellationToken);
			}

			await transaction.CommitAsync(cancellationToken);
			committed = true;
			if (rotatesStamp)
			{
				// Open WebSockets authenticated under the old stamp; close them now rather than at
				// their next broadcast or token expiry.
				liveConnections.RevokeUser(userId);
			}
			return disablesAccount ? RoleChangeResult.SuccessDisabledAccount
				: enablesAccount ? RoleChangeResult.SuccessEnabledAccount
				: RoleChangeResult.Success;
		}
		catch (DbUpdateConcurrencyException)
		{
			return RoleChangeResult.Conflict("The user changed concurrently. Reload and retry.");
		}
		catch (Exception exception) when (IsDatabaseConflict(exception))
		{
			return RoleChangeResult.Conflict("User roles changed concurrently. Reload and retry.");
		}
		finally
		{
			if (!committed)
			{
				// Disposal rolls the transaction back. Do not leave rolled-back
				// Identity values available for a later save in this request scope.
				foreach (Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry in context.ChangeTracker.Entries().ToList())
				{
					if (entry.Entity is ApplicationUser user && user.Id == userId ||
						entry.Entity is IdentityUserRole<string> membership && membership.UserId == userId)
					{
						entry.State = EntityState.Detached;
					}
				}
			}
		}
	}

	/// <summary>Members of the Admin role whose account an administrator has not disabled.</summary>
	private IQueryable<ApplicationUser> EnabledAdmins(string adminRoleId) =>
		context.UserRoles
			.Where(membership => membership.RoleId == adminRoleId)
			.Join(context.Users, membership => membership.UserId, user => user.Id, (_, user) => user)
			.Where(user => !(user.LockoutEnabled && user.LockoutEnd == ApplicationUser.DisabledLockoutEnd));

	private static RoleChangeResult FromIdentity(IdentityResult result)
	{
		string[] errors = result.Errors.Select(error => error.Description).ToArray();
		return result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure))
			? RoleChangeResult.Conflict(errors)
			: RoleChangeResult.Invalid(errors);
	}

	private static bool IsDatabaseConflict(Exception exception) =>
		exception is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected } ||
		exception is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected } };
}
