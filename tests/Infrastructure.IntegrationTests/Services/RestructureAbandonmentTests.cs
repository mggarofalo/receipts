using Application.Taxonomy;
using Application.Taxonomy.Restructure;
using Common;
using FluentAssertions;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.IntegrationTests.Services;

/// <summary>
/// RECEIPTS-1159: an unfinished restructure refuses category edits, so one nobody finishes must not refuse them forever,
/// restore must not leave one running, and a finished undo records <c>UndoneAt</c> with its Undone state.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public sealed class RestructureAbandonmentTests(PostgresFixture server) : RestructureTestBase(server), IClassFixture<PostgresFixture>
{
	private static readonly TimeSpan PastTheLimit = RestructureLease.IdleLimit + TimeSpan.FromMinutes(1);

	/// <summary>The system clock moved forward, as if the administrator came back later.</summary>
	private sealed class Later(TimeSpan by) : TimeProvider
	{ public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + by; }

	private RestructurePlanService Service(TimeProvider clock)
	{
		Factory factory = new(fixture);
		return new(factory, clock, Enabled, new HistoricalReclassificationService(factory, clock, Enabled), new NullCommittedChangePublisher());
	}

	private async Task<TaxonomyRevision> RenameAsync(Guid category, string name, TimeSpan after)
	{
		TaxonomyService tree = new(new Factory(fixture), new Later(after), new NullCommittedChangePublisher());
		TaxonomyRevision head = (await tree.ReadAsync(null))!;
		return await tree.ChangeAsync(Actor, new(head.Id, Guid.NewGuid(), "Later edit", [new("rename", category, Name: name)]));
	}

	[Fact]
	public async Task ACategoryEditCancelsAPreviewNobodyAdvancedForTheIdleLimit()
	{
		// Arrange
		Seed seed = await SeedAsync();
		await AddItemsAsync(seed, seed.Placeholder, 2, seed.Pantry);
		RestructureApplicationSummary begun = await Service().BeginAsync(Actor, Guid.NewGuid(), Plan(seed, DateTimeOffset.UtcNow));

		// Act
		Func<Task> soon = () => RenameAsync(seed.Household, "Home", TimeSpan.FromMinutes(5));
		TaxonomyException refused = (await soon.Should().ThrowAsync<TaxonomyException>()).Which;
		TaxonomyRevision later = await RenameAsync(seed.Household, "Home", PastTheLimit);

		// Assert
		refused.Status.Should().Be(409);
		later.Nodes.Should().Contain(node => node.Id == seed.Household && node.Name == "Home");
		RestructureApplicationSummary after = await Service().ReadAsync(begun.Id);
		after.State.Should().Be(HistoricalOperationState.Cancelled);
		after.Progress.Pending.Should().Be(2);
	}

	[Fact]
	public async Task IdlenessCountsFromThePurchasesAnApplyLastMoved()
	{
		// Arrange
		Seed seed = await SeedAsync();
		await AddItemsAsync(seed, seed.Placeholder, 3, seed.Pantry);
		RestructureApplicationSummary begun = await Service().BeginAsync(Actor, Guid.NewGuid(), Plan(seed, DateTimeOffset.UtcNow));
		// One chunk moves a purchase 25 minutes after the capture.
		TimeSpan moved = RestructureLease.IdleLimit - TimeSpan.FromMinutes(5);
		await Service(new Later(moved)).ApplyChunkAsync(Actor, begun.Id, 1);

		// Act
		Func<Task> pastTheCapture = () => RenameAsync(seed.Household, "Home", PastTheLimit);
		TaxonomyException refused = (await pastTheCapture.Should().ThrowAsync<TaxonomyException>()).Which;
		TaxonomyRevision idle = await RenameAsync(seed.Household, "Home", moved + PastTheLimit);

		// Assert
		refused.Status.Should().Be(409);
		idle.Nodes.Should().Contain(node => node.Id == seed.Household && node.Name == "Home");
		RestructureApplicationSummary after = await Service().ReadAsync(begun.Id);
		after.State.Should().Be(HistoricalOperationState.Cancelled);
		after.Progress.Applied.Should().Be(1);
	}

	[Fact]
	public async Task AnUnfinishedUndoKeepsRefusingCategoryEditsHoweverLongItWaits()
	{
		// Arrange
		Seed seed = await SeedAsync();
		await AddItemsAsync(seed, seed.Placeholder, 3, seed.Pantry);
		RestructureApplicationSummary begun = await Service().BeginAsync(Actor, Guid.NewGuid(), Plan(seed, DateTimeOffset.UtcNow));
		await ApplyAllAsync(begun.Id);
		RestructureApplicationSummary undoing = await Service().UndoChunkAsync(Actor, begun.Id, 1);

		// Act
		Func<Task> edit = () => RenameAsync(seed.Household, "Home", TimeSpan.FromDays(30));

		// Assert
		undoing.State.Should().Be(HistoricalOperationState.Undoing);
		(await edit.Should().ThrowAsync<TaxonomyException>()).Which.Status.Should().Be(409);
		(await Service().ReadAsync(begun.Id)).State.Should().Be(HistoricalOperationState.Undoing);
	}

	[Fact]
	public async Task RestoreCancelsAnUnfinishedApplyAndRefusesAnUnfinishedUndo()
	{
		// Arrange
		Seed seed = await SeedAsync();
		await AddItemsAsync(seed, seed.Placeholder, 3, seed.Pantry);
		RestructureApplicationSummary begun = await Service().BeginAsync(Actor, Guid.NewGuid(), Plan(seed, DateTimeOffset.UtcNow));
		await Service().ApplyChunkAsync(Actor, begun.Id, 2);

		// Act
		await FenceAsync();
		RestructureApplicationSummary fenced = await Service().ReadAsync(begun.Id);
		RestructureApplicationSummary undoing = await Service().UndoChunkAsync(Actor, begun.Id, 1);
		Func<Task> refused = FenceAsync;

		// Assert
		fenced.State.Should().Be(HistoricalOperationState.Cancelled);
		fenced.Progress.Applied.Should().Be(2);
		undoing.State.Should().Be(HistoricalOperationState.Undoing);
		(await refused.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("still being undone");
		(await Service().ReadAsync(begun.Id)).State.Should().Be(HistoricalOperationState.Undoing);
	}

	[Fact]
	public async Task AnUndoneRestructureWhoseFinishNeverCommittedIsFinishedByTheNextUndoRequest()
	{
		// Arrange
		Seed seed = await SeedAsync();
		await AddItemsAsync(seed, seed.Placeholder, 2, seed.Pantry);
		RestructureApplicationSummary begun = await Service().BeginAsync(Actor, Guid.NewGuid(), Plan(seed, DateTimeOffset.UtcNow));
		await ApplyAllAsync(begun.Id);
		RestructureApplicationSummary undone = await UndoAllAsync(begun.Id);
		await using (ApplicationDbContext db = fixture.CreateDbContext())
		{
			// As a deployment that crashed between the Undone state and the separate finish transaction left it.
			await db.RestructureApplications.Where(x => x.Id == begun.Id)
				.ExecuteUpdateAsync(x => x.SetProperty(a => a.UndoneAt, (DateTimeOffset?)null));
		}

		// Act
		RestructureApplicationSummary repaired = await Service().UndoChunkAsync(Actor, begun.Id, 100);

		// Assert
		undone.UndoneAt.Should().NotBeNull();
		repaired.State.Should().Be(HistoricalOperationState.Undone);
		repaired.UndoneAt.Should().NotBeNull();
	}

	private async Task FenceAsync()
	{
		await using ApplicationDbContext db = fixture.CreateDbContext();
		await using var transaction = await db.Database.BeginTransactionAsync();
		await RestructureAbandonment.FenceForRestoreAsync(db, CancellationToken.None);
		await db.SaveChangesAsync();
		await transaction.CommitAsync();
	}
}
