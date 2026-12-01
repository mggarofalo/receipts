using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;

using FluentAssertions;
using Infrastructure.Services;
using Infrastructure.Tests.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Infrastructure.Tests.Services;

/// <summary>
/// Covers the startup check that decides whether the 1.34 GB download can be skipped.
/// Uses a synthetic file set so the assertions run against bytes we can actually create.
/// </summary>
public class EmbeddingModelProvisioningServiceTests : IDisposable
{
	private static readonly IReadOnlyList<EmbeddingModelFile> TestFiles =
	[
		new("model.onnx", "onnx/model.onnx", 4L, "0000000000000000000000000000000000000000000000000000000000000000"),
		new("vocab.txt", "vocab.txt", 3L, "1111111111111111111111111111111111111111111111111111111111111111"),
	];

	private readonly string _directory =
		Path.Combine(Path.GetTempPath(), "receipts-onnx-tests", Guid.NewGuid().ToString("N"));

	public EmbeddingModelProvisioningServiceTests() => Directory.CreateDirectory(_directory);

	[Fact]
	public void IsProvisioned_NothingOnDisk_ReturnsFalse()
	{
		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeFalse();
	}

	[Fact]
	public void IsProvisioned_FilesPresentButNoMarker_ReturnsFalse()
	{
		// Arrange — an interrupted run can leave correct-looking files behind; without the
		// marker we have never confirmed their digests, so they must not be trusted.
		WriteFiles();

		// Act / Assert
		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeFalse();
	}

	[Fact]
	public void IsProvisioned_MarkerNamesADifferentRevision_ReturnsFalse()
	{
		// Arrange — this is what makes bumping the pinned revision re-provision.
		WriteFiles();
		WriteMarker("0000000000000000000000000000000000000000");

		// Act / Assert
		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeFalse();
	}

	[Fact]
	public void IsProvisioned_FileTruncated_ReturnsFalse()
	{
		// Arrange — a half-written file with a valid marker is the dangerous case: it would
		// otherwise be handed to InferenceSession and crash on load.
		WriteFiles();
		WriteMarker(EmbeddingModelOptions.VerifiedMarker);
		File.WriteAllText(Path.Combine(_directory, "model.onnx"), "x");

		// Act / Assert
		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeFalse();
	}

	[Fact]
	public void IsProvisioned_OneFileMissing_ReturnsFalse()
	{
		// Arrange
		WriteFiles();
		WriteMarker(EmbeddingModelOptions.VerifiedMarker);
		File.Delete(Path.Combine(_directory, "vocab.txt"));

		// Act / Assert
		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeFalse();
	}

	[Fact]
	public void IsProvisioned_MarkerMatchesAndFilesIntact_ReturnsTrue()
	{
		// Arrange
		WriteFiles();
		WriteMarker(EmbeddingModelOptions.VerifiedMarker);

		// Act / Assert
		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeTrue();
	}

	[Fact]
	public void IsProvisioned_MarkerHasSurroundingWhitespace_StillMatches()
	{
		// Arrange — tolerate a trailing newline from a hand-staged air-gapped install.
		WriteFiles();
		File.WriteAllText(
			Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName),
			$"  {EmbeddingModelOptions.VerifiedMarker}\r\n");

		// Act / Assert
		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeTrue();
	}

	[Fact]
	public void IsProvisioned_DirectoryDoesNotExist_ReturnsFalseRatherThanThrowing()
	{
		string missing = Path.Combine(_directory, "nope");

		EmbeddingModelProvisioningService.IsProvisioned(missing, TestFiles).Should().BeFalse();
	}

	[Fact]
	public void IsProvisioned_LegacyRevisionOnlyMarkerAndIntactLengths_ReturnsFalse()
	{
		WriteFiles();
		WriteMarker(EmbeddingModelOptions.Revision);

		EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeFalse();
	}

	[Fact]
	public async Task VerifyExistingSetAndPublishMarkerAsync_ValidCompleteSet_PublishesVerifiedMarker()
	{
		byte[] modelBytes = [1, 2, 3, 4];
		byte[] vocabBytes = [5, 6, 7];
		EmbeddingModelFile model = FileDefinition("model.onnx", modelBytes);
		EmbeddingModelFile vocab = FileDefinition("vocab.txt", vocabBytes);
		File.WriteAllBytes(Path.Combine(_directory, model.FileName), modelBytes);
		File.WriteAllBytes(Path.Combine(_directory, vocab.FileName), vocabBytes);
		WriteMarker(EmbeddingModelOptions.Revision);

		bool verified = await EmbeddingModelProvisioningService.VerifyExistingSetAndPublishMarkerAsync(
			_directory,
			[model, vocab],
			CancellationToken.None);

		verified.Should().BeTrue();
		File.ReadAllText(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName))
			.Should().Be(EmbeddingModelOptions.VerifiedMarker);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task VerifyExistingSetAndPublishMarkerAsync_InvalidMember_DoesNotPublishVerifiedMarker(
		bool secondFileMissing)
	{
		byte[] firstBytes = [1, 3, 5];
		byte[] secondBytes = [2, 4, 6, 8];
		EmbeddingModelFile first = FileDefinition("first.bin", firstBytes);
		EmbeddingModelFile second = FileDefinition("second.bin", secondBytes);
		File.WriteAllBytes(Path.Combine(_directory, first.FileName), firstBytes);
		if (!secondFileMissing)
		{
			File.WriteAllBytes(Path.Combine(_directory, second.FileName), [8, 6, 4, 2]);
		}
		WriteMarker(EmbeddingModelOptions.Revision);

		bool verified = await EmbeddingModelProvisioningService.VerifyExistingSetAndPublishMarkerAsync(
			_directory,
			[first, second],
			CancellationToken.None);

		verified.Should().BeFalse();
		File.ReadAllText(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName))
			.Should().NotBe(EmbeddingModelOptions.VerifiedMarker);
	}

	[Fact]
	public void ProvisioningSources_MarkerFormatsAndOfflineFailureContractRemainAligned()
	{
		string repositoryRoot = FindRepositoryRoot();
		string script = File.ReadAllText(Path.Combine(repositoryRoot, "scripts", "download-onnx-model.cs"));

		EmbeddingModelOptions.VerifiedMarker.Should().Be($"sha256-v1:{EmbeddingModelOptions.Revision}");
		script.Should().Contain($"const string Revision = \"{EmbeddingModelOptions.Revision}\";");
		script.Should().Contain("const string VerifiedMarker = \"sha256-v1:\" + Revision;");
		script.Should().Contain("&& MarkerMatches(markerPath, VerifiedMarker)");
		script.Should().Contain("&& files.All(file =>");
		script.Should().Contain("existing.Exists && existing.Length == file.Size");
		script.Should().Contain("File.WriteAllTextAsync(markerPath, VerifiedMarker)");
	}

	[Fact]
	public async Task VerifyLocalFilesWithoutDownloadAsync_MarkerPublishFails_LogsAndCompletes()
	{
		byte[] contents = [11, 22, 33];
		EmbeddingModelFile file = FileDefinition("model.bin", contents);
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), contents);
		Directory.CreateDirectory(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName));
		CountingLogger logger = new();
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), logger);

		Func<Task> act = () =>
			service.VerifyLocalFilesWithoutDownloadAsync(_directory, [file], CancellationToken.None);

		await act.Should().NotThrowAsync();
		logger.ErrorCount.Should().Be(1);
	}

	[Fact]
	public async Task VerifyLocalFilesWithoutDownloadAsync_Cancelled_CompletesWithoutError()
	{
		byte[] contents = [44, 55, 66];
		EmbeddingModelFile file = FileDefinition("model.bin", contents);
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), contents);
		CountingLogger logger = new();
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), logger);
		using CancellationTokenSource cancellation = new();
		cancellation.Cancel();

		Func<Task> act = () =>
			service.VerifyLocalFilesWithoutDownloadAsync(_directory, [file], cancellation.Token);

		await act.Should().NotThrowAsync();
		logger.ErrorCount.Should().Be(0);
		File.Exists(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName)).Should().BeFalse();
	}

	[Fact]
	public async Task WaitForStagedFilesAsync_FilesStagedAfterStartup_PublishesMarkerWithoutRestart()
	{
		// Arrange — air-gapped host: nothing is staged when the service starts.
		byte[] contents = [7, 8, 9];
		EmbeddingModelFile file = FileDefinition("model.bin", contents);
		TimerSignallingClock clock = new();
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), clock: clock);
		using CancellationTokenSource stopping = new(TimeSpan.FromSeconds(30));
		Task watching = service.WaitForStagedFilesAsync(_directory, [file], stopping.Token);
		await AdvanceUntilAsync(clock, watching, polls: 3);
		watching.IsCompleted.Should().BeFalse("missing files keep the watch running");

		// Act — the operator copies the files in.
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), contents);
		await AdvanceUntilAsync(clock, watching);

		// Assert
		await watching;
		EmbeddingModelProvisioningService.IsProvisioned(_directory, [file]).Should().BeTrue();
	}

	[Fact]
	public async Task WaitForStagedFilesAsync_UnchangedBadCopy_IsVerifiedOnceThenAcceptedWhenReplaced()
	{
		// Arrange — a corrupt equal-length copy is staged before startup.
		byte[] expected = [1, 2, 3];
		EmbeddingModelFile file = FileDefinition("model.bin", expected);
		string path = Path.Combine(_directory, file.FileName);
		File.WriteAllBytes(path, [3, 2, 1]);
		CountingLogger logger = new();
		TimerSignallingClock clock = new();
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), logger, clock);
		using CancellationTokenSource stopping = new(TimeSpan.FromSeconds(30));
		Task watching = service.WaitForStagedFilesAsync(_directory, [file], stopping.Token);
		await AdvanceUntilAsync(clock, watching, polls: 3);
		logger.WarningCount.Should().Be(1, "an unchanged rejected set is not hashed or reported again");

		// Act — the operator replaces it with the right bytes.
		File.WriteAllBytes(path, expected);
		File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
		await AdvanceUntilAsync(clock, watching);

		// Assert
		await watching;
		EmbeddingModelProvisioningService.IsProvisioned(_directory, [file]).Should().BeTrue();
	}

	[Fact]
	public async Task WaitForStagedFilesAsync_ErrorFixedWithoutTouchingFiles_IsRetriedAndAccepted()
	{
		// Arrange — correct files, but the marker cannot be written (a directory squats its path).
		// Fixing that, like fixing permissions, changes no file size or write time.
		byte[] contents = [5, 6, 7];
		EmbeddingModelFile file = FileDefinition("model.bin", contents);
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), contents);
		string marker = Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName);
		Directory.CreateDirectory(marker);
		TimerSignallingClock clock = new();
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), clock: clock);
		using CancellationTokenSource stopping = new(TimeSpan.FromSeconds(30));
		Task watching = service.WaitForStagedFilesAsync(_directory, [file], stopping.Token);
		await AdvanceUntilAsync(clock, watching, polls: 2);
		watching.IsCompleted.Should().BeFalse();

		// Act
		Directory.Delete(marker);
		await AdvanceUntilAsync(clock, watching);

		// Assert — an error is not remembered as a rejected copy.
		await watching;
		EmbeddingModelProvisioningService.IsProvisioned(_directory, [file]).Should().BeTrue();
	}

	[Fact]
	public async Task WaitForStagedFilesAsync_PersistentErrorAfterHashing_BacksOffInsteadOfRetryingEveryPoll()
	{
		// Arrange — correct files, but the marker write keeps failing, so every check hashes the
		// whole set and then errors.
		byte[] contents = [5, 6, 7];
		EmbeddingModelFile file = FileDefinition("model.bin", contents);
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), contents);
		Directory.CreateDirectory(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName));
		CountingLogger logger = new();
		TimerSignallingClock clock = new();
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), logger, clock);
		using CancellationTokenSource stopping = new(TimeSpan.FromSeconds(30));

		// Act — an hour of polls.
		Task watching = service.WaitForStagedFilesAsync(_directory, [file], stopping.Token);
		await AdvanceUntilAsync(clock, watching, polls: 61);

		// Assert — checked at minutes 0, 1, 3, 7, 15, 31 and 61 rather than 62 times.
		watching.IsCompleted.Should().BeFalse();
		logger.ErrorCount.Should().Be(7);
		await stopping.CancelAsync();
		await watching;
	}

	[Fact]
	public async Task WaitForStagedFilesAsync_SlowCheckAndEarlyTimer_RetriesOnTheScheduledPoll()
	{
		// Arrange — the marker write keeps failing; each check takes 5 s of clock time, and poll
		// timers fire 1 ms before GetUtcNow reaches their due time, as a real timer may.
		byte[] contents = [5, 6, 7];
		EmbeddingModelFile file = FileDefinition("model.bin", contents);
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), contents);
		Directory.CreateDirectory(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName));
		TimerSignallingClock clock = new(earlyBy: TimeSpan.FromMilliseconds(1));
		CountingLogger logger = new(onError: () => clock.Advance(TimeSpan.FromSeconds(5)));
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), logger, clock);
		using CancellationTokenSource stopping = new(TimeSpan.FromSeconds(30));

		// Act
		Task watching = service.WaitForStagedFilesAsync(_directory, [file], stopping.Token);
		await AdvanceUntilAsync(clock, watching, polls: 61);

		// Assert — the retry is counted from the start of each check, so no retry slips a poll.
		logger.ErrorCount.Should().Be(7);
		await stopping.CancelAsync();
		await watching;
	}

	[Fact]
	public async Task WaitForStagedFilesAsync_SameSizeReplacementKeepingWriteTime_IsReverifiedAndAccepted()
	{
		// Arrange — a corrupt equal-length copy is rejected.
		byte[] expected = [1, 2, 3];
		EmbeddingModelFile file = FileDefinition("model.bin", expected);
		string path = Path.Combine(_directory, file.FileName);
		File.WriteAllBytes(path, [3, 2, 1]);
		DateTime writeTime = File.GetLastWriteTimeUtc(path);
		CountingLogger logger = new();
		TimerSignallingClock clock = new();
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), logger, clock);
		using CancellationTokenSource stopping = new(TimeSpan.FromSeconds(30));
		Task watching = service.WaitForStagedFilesAsync(_directory, [file], stopping.Token);
		await AdvanceUntilAsync(clock, watching, polls: 1);

		// Act — the operator overwrites it in place and keeps the write time, as `cp -p` does.
		File.WriteAllBytes(path, expected);
		File.SetLastWriteTimeUtc(path, writeTime);
		await AdvanceUntilAsync(clock, watching, polls: 28);
		watching.IsCompleted.Should().BeFalse("an unchanged-looking rejected set waits for its slow re-check");
		logger.WarningCount.Should().Be(1);
		await AdvanceUntilAsync(clock, watching, polls: 1);

		// Assert
		await watching;
		EmbeddingModelProvisioningService.IsProvisioned(_directory, [file]).Should().BeTrue();
	}

	[UnprivilegedUnixFact]
	[UnsupportedOSPlatform("windows")]
	public void IsProvisioned_UnreadableMarker_ReturnsFalseInsteadOfThrowing()
	{
		WriteFiles();
		string marker = Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName);
		File.WriteAllText(marker, EmbeddingModelOptions.VerifiedMarker);
		File.SetUnixFileMode(marker, UnixFileMode.None);
		try
		{
			EmbeddingModelProvisioningService.IsProvisioned(_directory, TestFiles).Should().BeFalse();
		}
		finally { File.SetUnixFileMode(marker, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
	}

	[Fact]
	public async Task WaitForStagedFilesAsync_Stopped_CompletesWithoutMarker()
	{
		EmbeddingModelFile file = FileDefinition("model.bin", [1]);
		EmbeddingModelProvisioningService service = CreateService(new QueueMessageHandler(), clock: new FakeTimeProvider());
		using CancellationTokenSource stopping = new();
		Task watching = service.WaitForStagedFilesAsync(_directory, [file], stopping.Token);

		await stopping.CancelAsync();

		await watching.WaitAsync(TimeSpan.FromSeconds(10));
		File.Exists(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName)).Should().BeFalse();
	}

	[Theory]
	[InlineData(null)]
	[InlineData("previous-revision")]
	public async Task ProvisionAsync_UntrustedEqualLengthFile_DownloadsAndReplacesIt(string? marker)
	{
		byte[] expected = [1, 2, 3, 4];
		byte[] corrupt = [4, 3, 2, 1];
		EmbeddingModelFile file = FileDefinition("model.onnx", expected);
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), corrupt);
		if (marker is not null)
		{
			WriteMarker(marker);
		}

		QueueMessageHandler handler = new(expected);
		EmbeddingModelProvisioningService service = CreateService(handler);

		await service.ProvisionAsync(_directory, [file], CancellationToken.None);

		handler.RequestCount.Should().Be(1);
		File.ReadAllBytes(Path.Combine(_directory, file.FileName)).Should().Equal(expected);
		File.ReadAllText(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName))
			.Should().Be(EmbeddingModelOptions.VerifiedMarker);
	}

	[Fact]
	public async Task ProvisionAsync_FileDigestMatches_DoesNotDownload()
	{
		byte[] expected = [10, 20, 30];
		EmbeddingModelFile file = FileDefinition("vocab.txt", expected);
		File.WriteAllBytes(Path.Combine(_directory, file.FileName), expected);
		QueueMessageHandler handler = new();
		EmbeddingModelProvisioningService service = CreateService(handler);

		await service.ProvisionAsync(_directory, [file], CancellationToken.None);

		handler.RequestCount.Should().Be(0);
		File.ReadAllBytes(Path.Combine(_directory, file.FileName)).Should().Equal(expected);
		File.ReadAllText(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName))
			.Should().Be(EmbeddingModelOptions.VerifiedMarker);
	}

	[Fact]
	public async Task ProvisionAsync_LaterArtifactFails_PublishesMarkerOnlyAfterSuccessfulRetry()
	{
		byte[] firstBytes = [1, 3, 5];
		byte[] secondBytes = [2, 4, 6, 8];
		byte[] corruptSecondBytes = [8, 6, 4, 2];
		EmbeddingModelFile first = FileDefinition("first.bin", firstBytes);
		EmbeddingModelFile second = FileDefinition("second.bin", secondBytes);
		QueueMessageHandler handler = new(firstBytes, corruptSecondBytes, secondBytes);
		EmbeddingModelProvisioningService service = CreateService(handler);
		string markerPath = Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName);

		Func<Task> firstAttempt = () =>
			service.ProvisionAsync(_directory, [first, second], CancellationToken.None);

		await firstAttempt.Should().ThrowAsync<InvalidOperationException>();
		File.Exists(markerPath).Should().BeFalse();
		File.ReadAllBytes(Path.Combine(_directory, first.FileName)).Should().Equal(firstBytes);
		File.Exists(Path.Combine(_directory, second.FileName)).Should().BeFalse();

		await service.ProvisionAsync(_directory, [first, second], CancellationToken.None);

		handler.RequestCount.Should().Be(3);
		File.ReadAllText(markerPath).Should().Be(EmbeddingModelOptions.VerifiedMarker);
		File.ReadAllBytes(Path.Combine(_directory, second.FileName)).Should().Equal(secondBytes);
	}

	/// <summary>
	/// Advances the clock one poll at a time until <paramref name="watching"/> completes or the poll
	/// budget runs out. Each step waits for the watcher to arm its next timer, so the watcher is idle
	/// whenever the clock moves and when this returns.
	/// </summary>
	private static async Task AdvanceUntilAsync(TimerSignallingClock clock, Task watching, int polls = 50)
	{
		for (int i = 0; i < polls && await clock.WaitForIdleAsync(watching); i++)
		{
			clock.AdvanceOnePoll();
		}

		await clock.WaitForIdleAsync(watching);
	}

	/// <summary>A fake clock that reports each timer it creates, so a test knows when the watcher is waiting.</summary>
	private sealed class TimerSignallingClock(TimeSpan earlyBy = default) : FakeTimeProvider
	{
		private readonly SemaphoreSlim _timersCreated = new(0);
		private bool _armed;

		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
		{
			ITimer timer = base.CreateTimer(callback, state, dueTime > earlyBy ? dueTime - earlyBy : dueTime, period);
			_timersCreated.Release();
			return timer;
		}

		/// <summary>Moves the clock to the armed poll timer's due time, waking the watcher.</summary>
		public void AdvanceOnePoll()
		{
			_armed = false;
			Advance(EmbeddingModelProvisioningService.StagedFilesPollInterval - earlyBy);
		}

		/// <summary>Waits until the watcher has armed its next timer (true) or finished (false).</summary>
		public async Task<bool> WaitForIdleAsync(Task watching)
		{
			if (watching.IsCompleted)
			{
				return false;
			}

			if (_armed)
			{
				return true;
			}

			Task armed = _timersCreated.WaitAsync();
			_armed = await Task.WhenAny(armed, watching).WaitAsync(TimeSpan.FromSeconds(30)) == armed;
			return _armed;
		}
	}

	private static EmbeddingModelProvisioningService CreateService(
		HttpMessageHandler handler,
		ILogger<EmbeddingModelProvisioningService>? logger = null,
		TimeProvider? clock = null)
	{
		HttpClient client = new(handler);
		TestHttpClientFactory factory = new(client);
		return new(
			Options.Create(new EmbeddingModelOptions { BaseUrl = "https://models.test" }),
			factory,
			logger ?? NullLogger<EmbeddingModelProvisioningService>.Instance, clock ?? TimeProvider.System);
	}

	private static EmbeddingModelFile FileDefinition(string fileName, byte[] contents) =>
		new(
			fileName,
			fileName,
			contents.LongLength,
			Convert.ToHexStringLower(SHA256.HashData(contents)));

	private static string FindRepositoryRoot()
	{
		DirectoryInfo? directory = new(AppContext.BaseDirectory);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Receipts.slnx")))
		{
			directory = directory.Parent;
		}

		return directory?.FullName
			?? throw new DirectoryNotFoundException("Could not locate the repository root from the test output directory.");
	}

	private void WriteFiles()
	{
		File.WriteAllText(Path.Combine(_directory, "model.onnx"), "ABCD");
		File.WriteAllText(Path.Combine(_directory, "vocab.txt"), "abc");
	}

	private void WriteMarker(string revision) =>
		File.WriteAllText(Path.Combine(_directory, EmbeddingModelOptions.MarkerFileName), revision);

	private sealed class TestHttpClientFactory(HttpClient client) : IHttpClientFactory
	{
		public HttpClient CreateClient(string name)
		{
			name.Should().Be(EmbeddingModelProvisioningService.HttpClientName);
			return client;
		}
	}

	private sealed class QueueMessageHandler(params byte[][] responses) : HttpMessageHandler
	{
		private readonly Queue<byte[]> _responses = new(responses);

		public int RequestCount { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			RequestCount++;
			if (_responses.Count == 0)
			{
				throw new InvalidOperationException($"Unexpected HTTP request to {request.RequestUri}");
			}

			HttpResponseMessage response = new(HttpStatusCode.OK)
			{
				Content = new ByteArrayContent(_responses.Dequeue()),
				RequestMessage = request,
			};
			return Task.FromResult(response);
		}
	}

	private sealed class CountingLogger(Action? onError = null) : ILogger<EmbeddingModelProvisioningService>
	{
		public int ErrorCount { get; private set; }

		public int WarningCount { get; private set; }

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(
			LogLevel logLevel,
			EventId eventId,
			TState state,
			Exception? exception,
			Func<TState, Exception?, string> formatter)
		{
			if (logLevel == LogLevel.Error)
			{
				ErrorCount++;
				onError?.Invoke();
			}
			else if (logLevel == LogLevel.Warning)
			{
				WarningCount++;
			}
		}
	}

	public void Dispose()
	{
		try
		{
			if (Directory.Exists(_directory))
			{
				Directory.Delete(_directory, recursive: true);
			}
		}
		catch (IOException)
		{
			// Best effort — a leftover temp directory must not fail the run.
		}

		GC.SuppressFinalize(this);
	}
}
