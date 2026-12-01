using System.Buffers;
using System.Security.Cryptography;
using Infrastructure.Utilities;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

/// <summary>
/// Ensures the ONNX embedding model is present on disk, downloading it once if it is not.
///
/// The model is not shipped in the container image (RECEIPTS-929), so on a fresh volume this
/// is what puts it there. It runs in the background: the API serves traffic immediately and
/// <see cref="OnnxEmbeddingService"/> reports <c>IsConfigured == false</c> until the download
/// lands, which every consumer already handles. Failures are logged and retried — they never
/// take the host down, because a HuggingFace outage must not stop the app from starting.
/// </summary>
public sealed class EmbeddingModelProvisioningService(
	IOptions<EmbeddingModelOptions> options,
	IHttpClientFactory httpClientFactory,
	ILogger<EmbeddingModelProvisioningService> logger,
	TimeProvider clock) : BackgroundService
{
	public const string HttpClientName = "embedding-model-download";

	private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(15);
	internal static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(30);
	internal static readonly TimeSpan StagedFilesPollInterval = TimeSpan.FromMinutes(1);
	private const int CopyBufferSize = 128 * 1024;

	private readonly EmbeddingModelOptions _options = options.Value;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		string directory = _options.ResolveModelDirectory();

		if (IsProvisioned(directory))
		{
			logger.LogInformation(
				"Embedding model already provisioned at {Directory} (revision {Revision})",
				directory,
				EmbeddingModelOptions.Revision);
			return;
		}

		if (!_options.AutoDownload)
		{
			await WaitForStagedFilesAsync(directory, EmbeddingModelOptions.Files, stoppingToken);
			return;
		}

		TimeSpan delay = InitialRetryDelay;

		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await ProvisionAsync(directory, EmbeddingModelOptions.Files, stoppingToken);

				logger.LogInformation(
					"Embedding model provisioned at {Directory} (revision {Revision})",
					directory,
					EmbeddingModelOptions.Revision);
				return;
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				return;
			}
			catch (Exception ex)
			{
				logger.LogError(
					ex,
					"Failed to provision the embedding model into {Directory}. Retrying in {Delay}. " +
					"Semantic features stay disabled until this succeeds.",
					directory,
					delay);
			}

			if (!await PollingDelay.WaitAsync(clock, delay, stoppingToken))
			{
				return;
			}

			// Exponential backoff, capped so a long upstream outage settles into an
			// occasional retry rather than either hammering the host or giving up.
			delay = delay < MaxRetryDelay
				? TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks))
				: MaxRetryDelay;
		}
	}

	/// <summary>
	/// With automatic download disabled, an operator stages the files by hand, possibly long after
	/// startup. Keep watching until a staged set verifies, so the marker appears without a restart.
	/// The 1.34 GB digest check runs only when the files' sizes match, and a set that was not
	/// accepted is held back by <see cref="StagedSetHold"/>: an unchanged rejected copy is re-hashed
	/// only every <see cref="MaxRetryDelay"/>, and a check that keeps erroring backs off up to it.
	/// </summary>
	internal async Task WaitForStagedFilesAsync(
		string directory,
		IReadOnlyList<EmbeddingModelFile> files,
		CancellationToken stoppingToken)
	{
		StagedSetHold? hold = null;
		string? initial = StagedFingerprint(directory, files);
		DateTimeOffset firstStarted = clock.GetUtcNow();
		StagedCheck first = await VerifyLocalFilesWithoutDownloadAsync(directory, files, stoppingToken);
		if (first == StagedCheck.Verified)
		{
			return;
		}

		if (initial is not null)
		{
			hold = Hold(null, initial, first, firstStarted);
		}

		while (await PollingDelay.WaitAsync(clock, StagedFilesPollInterval, stoppingToken))
		{
			if (IsProvisioned(directory, files))
			{
				return;
			}

			string? staged = StagedFingerprint(directory, files);
			if (staged is null || hold?.Holds(staged, clock.GetUtcNow()) == true)
			{
				continue;
			}

			DateTimeOffset started = clock.GetUtcNow();
			StagedCheck outcome = await VerifyLocalFilesWithoutDownloadAsync(directory, files, stoppingToken);
			if (outcome == StagedCheck.Verified)
			{
				return;
			}

			hold = Hold(hold, staged, outcome, started);
		}
	}

	/// <remarks>
	/// The retry time counts from when the check started, not when the multi-second hash finished.
	/// The next poll is timed from the end of the check on a timer that need not agree exactly with
	/// <see cref="TimeProvider.GetUtcNow"/>; counting from the end would let a poll that fires a
	/// moment early miss the retry time and slip a whole poll interval.
	/// </remarks>
	private static StagedSetHold Hold(StagedSetHold? previous, string fingerprint, StagedCheck outcome, DateTimeOffset started) =>
		StagedSetHold.After(previous, fingerprint, outcome, started, StagedFilesPollInterval, MaxRetryDelay);

	/// <summary>Size and write time of every file, or null while any is missing or the wrong size.</summary>
	private static string? StagedFingerprint(string directory, IReadOnlyList<EmbeddingModelFile> files)
	{
		System.Text.StringBuilder fingerprint = new();
		foreach (EmbeddingModelFile file in files)
		{
			FileInfo info = new(Path.Combine(directory, file.FileName));
			if (!info.Exists || info.Length != file.SizeBytes)
			{
				return null;
			}

			fingerprint.Append(file.FileName).Append('|').Append(info.Length).Append('|')
				.Append(info.LastWriteTimeUtc.Ticks).Append(';');
		}

		return fingerprint.ToString();
	}

	/// <returns><see cref="StagedCheck.Verified"/> once the marker is published; <see cref="StagedCheck.Rejected"/>
	/// when files are missing or a digest differs; <see cref="StagedCheck.Failed"/> when the check itself errored.</returns>
	internal async Task<StagedCheck> VerifyLocalFilesWithoutDownloadAsync(
		string directory,
		IReadOnlyList<EmbeddingModelFile> files,
		CancellationToken cancellationToken)
	{
		try
		{
			if (await VerifyExistingSetAndPublishMarkerAsync(directory, files, cancellationToken))
			{
				logger.LogInformation(
					"Verified the existing embedding model at {Directory} and upgraded its provenance marker",
					directory);
				return StagedCheck.Verified;
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			return StagedCheck.Failed;
		}
		catch (Exception ex)
		{
			logger.LogError(
				ex,
				"Failed to verify the locally staged embedding model in {Directory}. " +
				"Automatic download is disabled, so semantic features remain unavailable.",
				directory);
			return StagedCheck.Failed;
		}

		logger.LogWarning(
			"Embedding model is missing or failed verification in {Directory}, and automatic download is disabled. " +
			"Semantic features stay disabled until the files are staged in manually. Newly staged files are checked " +
			"every {Interval}; an unchanged rejected set is re-verified every {RecheckInterval}.",
			directory,
			StagedFilesPollInterval,
			MaxRetryDelay);
		return StagedCheck.Rejected;
	}

	/// <summary>
	/// Cheap startup check: the marker names the verifier contract and revision that were used,
	/// and each file's length is compared against the expected size. Re-hashing 1.34 GB on every
	/// boot would cost seconds for no real benefit — every digest is verified before the marker
	/// is published.
	/// </summary>
	internal static bool IsProvisioned(string directory) =>
		IsProvisioned(directory, EmbeddingModelOptions.Files);

	internal static bool IsProvisioned(string directory, IReadOnlyList<EmbeddingModelFile> files)
	{
		string markerPath = Path.Combine(directory, EmbeddingModelOptions.MarkerFileName);

		if (!File.Exists(markerPath))
		{
			return false;
		}

		string marker;
		try
		{
			marker = File.ReadAllText(markerPath).Trim();
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}

		if (!string.Equals(marker, EmbeddingModelOptions.VerifiedMarker, StringComparison.Ordinal))
		{
			return false;
		}

		foreach (EmbeddingModelFile file in files)
		{
			FileInfo info = new(Path.Combine(directory, file.FileName));
			if (!info.Exists || info.Length != file.SizeBytes)
			{
				return false;
			}
		}

		return true;
	}

	internal static async Task<bool> VerifyExistingSetAndPublishMarkerAsync(
		string directory,
		IReadOnlyList<EmbeddingModelFile> files,
		CancellationToken cancellationToken)
	{
		foreach (EmbeddingModelFile file in files)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (!await IsExistingFileVerifiedAsync(directory, file, cancellationToken))
			{
				return false;
			}
		}

		await File.WriteAllTextAsync(
			Path.Combine(directory, EmbeddingModelOptions.MarkerFileName),
			EmbeddingModelOptions.VerifiedMarker,
			cancellationToken);
		return true;
	}

	internal async Task ProvisionAsync(
		string directory,
		IReadOnlyList<EmbeddingModelFile> files,
		CancellationToken cancellationToken)
	{
		Directory.CreateDirectory(directory);

		HttpClient http = httpClientFactory.CreateClient(HttpClientName);

		foreach (EmbeddingModelFile file in files)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (await IsExistingFileVerifiedAsync(directory, file, cancellationToken))
			{
				// IsProvisioned already handles the inexpensive trusted-startup path. Reaching
				// here means provenance is absent or stale, so an equal-length artifact is only
				// reusable after its content has been verified against the pinned digest.
				continue;
			}

			await DownloadAndVerifyAsync(directory, file, http, cancellationToken);
		}

		// Written last: its presence is what lets a later boot skip all of the above.
		await File.WriteAllTextAsync(
			Path.Combine(directory, EmbeddingModelOptions.MarkerFileName),
			EmbeddingModelOptions.VerifiedMarker,
			cancellationToken);
	}

	private static async Task<bool> IsExistingFileVerifiedAsync(
		string directory,
		EmbeddingModelFile file,
		CancellationToken cancellationToken)
	{
		string path = Path.Combine(directory, file.FileName);
		FileInfo existing = new(path);
		if (!existing.Exists || existing.Length != file.SizeBytes)
		{
			return false;
		}

		await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		byte[] actualHash = await SHA256.HashDataAsync(stream, cancellationToken);
		return string.Equals(
			Convert.ToHexStringLower(actualHash),
			file.Sha256,
			StringComparison.OrdinalIgnoreCase);
	}

	private async Task DownloadAndVerifyAsync(
		string directory,
		EmbeddingModelFile file,
		HttpClient http,
		CancellationToken cancellationToken)
	{
		string finalPath = Path.Combine(directory, file.FileName);
		string tempPath = finalPath + ".tmp";
		Uri uri = _options.BuildDownloadUri(file);

		logger.LogInformation(
			"Downloading embedding model file {FileName} ({SizeBytes:N0} bytes) from {Uri}",
			file.FileName,
			file.SizeBytes,
			uri);

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(_options.DownloadTimeout);

		try
		{
			string actualHash;
			long actualSize;

			using (HttpResponseMessage response = await http.GetAsync(
				uri,
				HttpCompletionOption.ResponseHeadersRead,
				timeout.Token))
			{
				// The shell version of this used `curl -sL -o` with no --fail, so an HTTP error
				// wrote the error page into model.onnx and reported success. Fail loudly instead.
				response.EnsureSuccessStatusCode();

				await using Stream source = await response.Content.ReadAsStreamAsync(timeout.Token);
				await using FileStream target = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);

				using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
				byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);

				try
				{
					long total = 0;
					int read;
					while ((read = await source.ReadAsync(buffer, timeout.Token)) > 0)
					{
						hash.AppendData(buffer, 0, read);
						await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
						total += read;
					}

					actualSize = total;
				}
				finally
				{
					ArrayPool<byte>.Shared.Return(buffer);
				}

				actualHash = Convert.ToHexStringLower(hash.GetHashAndReset());
			}

			if (actualSize != file.SizeBytes)
			{
				throw new InvalidOperationException(
					$"{file.FileName} downloaded from {uri} is {actualSize:N0} bytes, expected {file.SizeBytes:N0}.");
			}

			if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidOperationException(
					$"{file.FileName} downloaded from {uri} has SHA-256 {actualHash}, expected {file.Sha256}.");
			}

			// Only now does the file appear under its real name, so a torn download can never
			// be picked up as a usable model by OnnxEmbeddingService.
			File.Move(tempPath, finalPath, overwrite: true);
		}
		catch
		{
			TryDeleteTemp(tempPath);
			throw;
		}
	}

	private void TryDeleteTemp(string tempPath)
	{
		try
		{
			File.Delete(tempPath);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			logger.LogWarning(ex, "Could not remove partial download {TempPath}", tempPath);
		}
	}
}
