using System.Diagnostics;
using System.Globalization;
using Application.NormalizationAi;

namespace Infrastructure.NormalizationAi;

/// <summary>Holds both the API runner lock and the provider-child lifetime guard.
/// Missing/ambiguous process identity is busy, never an expired lease.</summary>
public sealed class ChatGptRunnerIdleLease : IDisposable
{
	private readonly FileStream runner;
	private readonly IDisposable child;
	private ChatGptRunnerIdleLease(FileStream runner, IDisposable child) { this.runner = runner; this.child = child; }
	public static ChatGptRunnerIdleLease Acquire(PiNormalizationRunnerOptions options)
	{
		string home = Path.GetFullPath(options.HomeDirectory);
		Directory.CreateDirectory(home);
		FileStream? runner = null;
		try
		{
			runner = new(Path.Combine(home, ".runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			IDisposable child = AcquireChild(home);
			try
			{
				foreach (string permit in Directory.EnumerateFiles(home, ".permit-*")) { File.Delete(permit); }
				return new(runner, child);
			}
			catch { child.Dispose(); throw; }
		}
		catch (IOException) { runner?.Dispose(); throw new ChatGptRunnerException("busy", requestMayHaveStarted: false); }
		catch { runner?.Dispose(); throw; }
	}

	internal const string AliveLockName = ".node.alive";
	internal const string AliveProtocol = "alive";

	/// <summary>
	/// Kernel lock that every provider child holds for its whole life: the spawning API passes it an
	/// inherited descriptor of this same open file, and the lock outlives the API if the child is orphaned.
	/// Acquiring it therefore proves that no alive-protocol owner of .node.lock is still running,
	/// on any host or PID namespace that shares this volume. Contention is busy, never stealable.
	/// </summary>
	internal static FileStream AcquireAlive(string home)
	{
		try { return new(Path.Combine(home, AliveLockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{ throw new ChatGptRunnerException("busy", requestMayHaveStarted: false); }
	}

	// Caller already holds .runner.lock. Also used before spawning a new provider child.
	internal static IDisposable AcquireChild(string home)
	{
		string path = Path.Combine(home, ".node.lock");
		FileStream alive = AcquireAlive(home);
		try
		{
			if (File.Exists(path))
			{
				if (!IsProvablyStale(File.ReadAllText(path).Split('|')))
				{ throw new ChatGptRunnerException("busy", requestMayHaveStarted: false); }
				File.Delete(path);
			}
			FileStream marker = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
			try
			{
				byte[] bytes = System.Text.Encoding.UTF8.GetBytes(System.Net.Dns.GetHostName() + "|" + ProcessNamespace() + "|"
					+ Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "|" + AliveProtocol);
				marker.Write(bytes); marker.Flush();
				return new ChildLease(marker, path, alive);
			}
			catch { marker.Dispose(); throw; }
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
		{ alive.Dispose(); throw new ChatGptRunnerException("busy", requestMayHaveStarted: false); }
		catch { alive.Dispose(); throw; }
	}

	// The caller holds the alive lock. An alive-protocol owner held it for life, so it has exited,
	// whatever host or namespace it ran in. A legacy owner is stale only when the OS here proves its PID gone.
	private static bool IsProvablyStale(string[] identity)
	{
		if (identity.Length == 4) { return identity[3] == AliveProtocol; }
		string processNamespace = ProcessNamespace();
		if (identity.Length != 3 || !string.Equals(identity[0], System.Net.Dns.GetHostName(), StringComparison.OrdinalIgnoreCase)
			|| identity[1] != processNamespace || processNamespace == "unknown"
			|| !int.TryParse(identity[2], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
		{ return false; }
		try
		{
			using Process process = Process.GetProcessById(pid);
			return process.HasExited;
		}
		catch (ArgumentException) { return true; /* OS confirms this PID no longer exists. */ }
	}

	private static string ProcessNamespace()
		=> OperatingSystem.IsLinux() ? new FileInfo("/proc/self/ns/pid").LinkTarget ?? "unknown" : "host";

	public void Dispose() { try { child.Dispose(); } finally { runner.Dispose(); } }
	private sealed class ChildLease(FileStream marker, string path, FileStream alive) : IDisposable
	{
		public void Dispose() { try { marker.Dispose(); File.Delete(path); } finally { alive.Dispose(); } }
	}
}
