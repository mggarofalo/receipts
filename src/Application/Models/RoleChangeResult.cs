namespace Application.Models;

public enum RoleChangeMode { Add, Remove, Replace }

public enum RoleChangeStatus { Success, NotFound, Invalid, Conflict }

public sealed record UserProfileUpdate(string Email, string? FirstName, string? LastName, bool IsDisabled);

public sealed record RoleChangeResult(RoleChangeStatus Status, IReadOnlyList<string> Errors)
{
	public static RoleChangeResult Success { get; } = new(RoleChangeStatus.Success, []);
	/// <summary>Succeeded, and the change moved the account from enabled to disabled.</summary>
	public static RoleChangeResult SuccessDisabledAccount { get; } = new(RoleChangeStatus.Success, []) { DisabledAccount = true };

	/// <summary>Succeeded, and the change moved the account from disabled to enabled.</summary>
	public static RoleChangeResult SuccessEnabledAccount { get; } = new(RoleChangeStatus.Success, []) { EnabledAccount = true };

	public bool DisabledAccount { get; private init; }
	public bool EnabledAccount { get; private init; }
	public static RoleChangeResult NotFound { get; } = new(RoleChangeStatus.NotFound, []);
	public static RoleChangeResult Invalid(params string[] errors) => new(RoleChangeStatus.Invalid, errors);
	public static RoleChangeResult Conflict(params string[] errors) => new(RoleChangeStatus.Conflict, errors);
}
