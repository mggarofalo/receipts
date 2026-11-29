using Application.Interfaces.Services;
using Application.Normalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.IntegrationTests.Services;

public sealed partial class NormalizationCatalogTests
{
	[Theory]
	[InlineData("undoing")]
	[InlineData("undo_paused")]
	public async Task CanonicalMergeDuringUndo_CancelsTheUndoLikeEveryOtherNonTerminalOperation(string undoState)
	{
		// RECEIPTS-1163: merge cancelled preview/applying/paused history but left an undo of the
		// merged target running, while a backup restore fences all five non-terminal states.
		await ResetAsync();
		var original = await CanonicalAsync("Original beef franks");
		var survivor = await CanonicalAsync("Surviving beef franks");
		var ids = await ItemsAsync(Source, 205);
		var service = Service();
		var preview = await service.PreviewAsync(Actor, Request(original), CancellationToken.None);
		var operation = await service.ApproveAsync(Actor, preview.Id, preview.Revision, CancellationToken.None);
		while (operation.State == "applying") { operation = await service.ResumeAsync(Actor, operation.Id, CancellationToken.None); }
		operation.State.Should().Be("completed");
		operation = await service.UndoAsync(Actor, operation.Id, operation.Revision, CancellationToken.None);
		operation.State.Should().Be("undoing", "one undo chunk leaves applied members behind");
		if (undoState == "undo_paused")
		{
			await using var pause = fixture.CreateDbContext();
			var row = await pause.NormalizationCatalogOperations.SingleAsync(x => x.Id == operation.Id);
			row.Transition(CatalogOperationEvent.ProcessingFailed);
			await pause.SaveChangesAsync();
		}

		using (var provider = OfflineProvider())
		{
			await provider.GetRequiredService<INormalizedDescriptionService>().MergeAsync(survivor.Id, original.Id, CancellationToken.None);
		}

		var cancelled = (await service.GetOperationAsync(Actor, operation.Id, CancellationToken.None))!;
		cancelled.State.Should().Be("cancelled");
		cancelled.ErrorCode.Should().Be("target_changed");
		cancelled.Revision.Should().NotBe(operation.Revision);
		Func<Task> staleResume = () => service.ResumeAsync(Actor, operation.Id, CancellationToken.None);
		(await staleResume.Should().ThrowAsync<Application.Normalization.NormalizationCatalogException>()).Which.Status.Should().Be(409);
		var rows = await ReadAsync(ids);
		rows.Should().NotContain(x => x.NormalizedDescriptionId == original.Id);
		rows.Count(x => x.NormalizedDescriptionId == null).Should().Be(100, "the undo chunk committed before the merge stays undone");
		rows.Count(x => x.NormalizedDescriptionId == survivor.Id).Should().Be(105, "the merge relinks what the undo had not reached");
	}
}
