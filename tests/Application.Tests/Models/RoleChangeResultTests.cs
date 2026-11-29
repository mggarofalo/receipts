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
	public void SuccessEnabledAccount_IsASuccessThatReportsTheEnable()
	{
		RoleChangeResult.SuccessEnabledAccount.Status.Should().Be(RoleChangeStatus.Success);
		RoleChangeResult.SuccessEnabledAccount.Errors.Should().BeEmpty();
		RoleChangeResult.SuccessEnabledAccount.EnabledAccount.Should().BeTrue();
	}

	[Fact]
	public void EachEdgeResult_ReportsOnlyItsOwnEdge()
	{
		RoleChangeResult.SuccessDisabledAccount.EnabledAccount.Should().BeFalse();
		RoleChangeResult.SuccessEnabledAccount.DisabledAccount.Should().BeFalse();
	}

	[Fact]
	public void OtherResults_ReportNeitherADisableNorAnEnable()
	{
		RoleChangeResult[] others =
		[
			RoleChangeResult.Success,
			RoleChangeResult.NotFound,
			RoleChangeResult.Invalid("rejected"),
			RoleChangeResult.Conflict("conflict"),
			new RoleChangeResult(RoleChangeStatus.Success, []),
		];

		others.Should().OnlyContain(r => !r.DisabledAccount && !r.EnabledAccount);
	}
}
