using Application.Interfaces.Services;

namespace Infrastructure.Services;

/// <summary>For hosts with no live connections to close: the CLI tools and isolated harnesses.</summary>
internal sealed class NullLiveConnectionRevoker : ILiveConnectionRevoker
{
	public void RevokeUser(string userId)
	{
		_ = userId;
	}
}
