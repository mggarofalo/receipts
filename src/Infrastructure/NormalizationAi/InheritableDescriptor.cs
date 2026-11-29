using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Infrastructure.NormalizationAi;

/// <summary>
/// A duplicate of an open file that a child process inherits. .NET opens every file close-on-exec;
/// dup() returns a descriptor without that flag that shares the original open file, and with it any
/// flock() the original holds. Close the duplicate as soon as the child has started.
/// </summary>
internal sealed class InheritableDescriptor : IDisposable
{
	private InheritableDescriptor(int number) => Number = number;

	public int Number { get; private set; }

	public static InheritableDescriptor Duplicate(SafeFileHandle handle)
	{
		bool added = false;
		try
		{
			handle.DangerousAddRef(ref added);
			int number = dup((int)handle.DangerousGetHandle());
			return number < 0
				? throw new IOException("dup failed", Marshal.GetLastPInvokeError())
				: new InheritableDescriptor(number);
		}
		finally
		{
			if (added) { handle.DangerousRelease(); }
		}
	}

	public void Dispose()
	{
		if (Number < 0) { return; }
		_ = close(Number);
		Number = -1;
	}

	// Blittable int-only signatures, so DllImport needs no marshalling or unsafe code.
	[DllImport("libc", SetLastError = true)]
	private static extern int dup(int descriptor);

	[DllImport("libc", SetLastError = true)]
	private static extern int close(int descriptor);
}
