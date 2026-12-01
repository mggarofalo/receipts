namespace Infrastructure.Tests.Helpers;

/// <summary>
/// A fact that needs Unix file modes to be enforced: it is reported as skipped on Windows, which
/// has no Unix modes, and under root, which reads and writes through any mode.
/// </summary>
public sealed class UnprivilegedUnixFactAttribute : FactAttribute
{
	public UnprivilegedUnixFactAttribute()
	{
		if (OperatingSystem.IsWindows())
		{
			Skip = "Unix file modes do not exist on Windows.";
		}
		else if (Environment.IsPrivilegedProcess)
		{
			Skip = "root bypasses Unix file modes, so there is nothing to enforce.";
		}
	}
}
