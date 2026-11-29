using Application.Models;
using FluentAssertions;

namespace Application.Tests.Models;

public class RoleChangeResultTests
{
	[Fact]
	public void SuccessDisabledAccount_IsASuccessThatReportsTheDisable()
	{
		RoleChangeResult.SuccessDisabledAccount.Status.Should().Be(RoleChangeStatus.Success);
		RoleChangeResult.SuccessDisabledAccount.Errors.Should().BeEmpty();
		RoleChangeResult.SuccessDisabledAccount.DisabledAccount.Should().BeTrue();
	}

	[Fact]
	public void OtherResults_DoNotReportADisable()
	{
		RoleChangeResult.Success.DisabledAccount.Should().BeFalse();
		RoleChangeResult.NotFound.DisabledAccount.Should().BeFalse();
		RoleChangeResult.Invalid("rejected").DisabledAccount.Should().BeFalse();
		RoleChangeResult.Conflict("conflict").DisabledAccount.Should().BeFalse();
		new RoleChangeResult(RoleChangeStatus.Success, []).DisabledAccount.Should().BeFalse();
	}
}
