using FluentAssertions;
using Infrastructure.Entities;

namespace Infrastructure.Tests.Entities;

public class ApplicationUserTests
{
	[Fact]
	public void IsDisabled_IsTrue_OnlyForTheAdministratorLockoutEnd()
	{
		ApplicationUser disabled = new() { LockoutEnabled = true, LockoutEnd = ApplicationUser.DisabledLockoutEnd };
		ApplicationUser temporarilyLocked = new() { LockoutEnabled = true, LockoutEnd = DateTimeOffset.UtcNow.AddHours(1) };
		ApplicationUser expiredLockout = new() { LockoutEnabled = true, LockoutEnd = DateTimeOffset.UtcNow.AddHours(-1) };
		ApplicationUser neverLocked = new() { LockoutEnabled = true, LockoutEnd = null };
		// Identity ignores LockoutEnd when lockout is disabled for the user, so this account can sign in.
		ApplicationUser lockoutOff = new() { LockoutEnabled = false, LockoutEnd = ApplicationUser.DisabledLockoutEnd };

		disabled.IsDisabled.Should().BeTrue();
		temporarilyLocked.IsDisabled.Should().BeFalse();
		expiredLockout.IsDisabled.Should().BeFalse();
		neverLocked.IsDisabled.Should().BeFalse();
		lockoutOff.IsDisabled.Should().BeFalse();
	}
}
