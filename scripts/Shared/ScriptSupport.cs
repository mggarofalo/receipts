using System.Diagnostics;

// Helpers shared by the file-based scripts. A script pulls them in with
// `#:include Shared/ScriptSupport.cs` (`../Shared/ScriptSupport.cs` from a subfolder).
//
// update.cs, rollback.cs and backup.cs deliberately keep their own copies: they run on the
// deployment host (docs/deployment.md), whose .NET SDK is not pinned and may predate
// `#:include`. A failure there would break the update and rollback path itself.
static class ScriptSupport
{
	/// <summary>The working tree's top level, from git. Fails when git cannot answer.</summary>
	public static string GetRepoRoot()
	{
		ProcessStartInfo startInfo = new("git", ["rev-parse", "--show-toplevel"])
		{
			RedirectStandardOutput = true,
			UseShellExecute = false,
		};

		using Process process = Process.Start(startInfo)
			?? throw new InvalidOperationException("Failed to start git to locate the repository root.");
		string output = process.StandardOutput.ReadToEnd().Trim();
		process.WaitForExit();
		if (process.ExitCode != 0 || output.Length == 0)
		{
			throw new InvalidOperationException("Failed to locate the repository root; run the script inside the git working tree.");
		}
		return output;
	}

	/// <summary>
	/// Sets an environment variable for each <c>KEY=value</c> line of a dotenv file. Blank lines and
	/// <c>#</c> comments are skipped, and surrounding quotes are dropped. A missing file is ignored.
	/// </summary>
	public static void LoadEnvFile(string path)
	{
		if (!File.Exists(path))
		{
			return;
		}

		foreach (string line in File.ReadLines(path))
		{
			string trimmed = line.Trim();
			if (trimmed.Length == 0 || trimmed.StartsWith('#'))
			{
				continue;
			}

			int eq = trimmed.IndexOf('=');
			if (eq <= 0)
			{
				continue;
			}

			string key = trimmed[..eq];
			string value = trimmed[(eq + 1)..].Trim('"').Trim('\'');
			Environment.SetEnvironmentVariable(key, value);
		}
	}
}
