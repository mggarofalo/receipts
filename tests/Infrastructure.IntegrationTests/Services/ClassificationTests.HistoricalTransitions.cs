using Application.Taxonomy;
using Domain.Envelopes;
using FluentAssertions;
using Infrastructure.Entities.Envelopes;
using Infrastructure.Entities.Taxonomy;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Infrastructure.IntegrationTests.Services;

[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public sealed class ClassificationHistoricalTransitionTests(PostgresFixture server) : ClassificationTestBase(server), IClassFixture<PostgresFixture>
{
	// Copies a saved header with a new id in the given state. Every copy carries paired undo intent, which the trigger
	// requires for Undoing/Undone and permits elsewhere, so only the state table decides each UPDATE below.
	private const string CopyHeader = """
		INSERT INTO taxonomy."HistoricalOperations"
		("Id", "Actor", "RequestHash", "SelectionJson", "TaxonomyRevisionId", "CapturedAt", "Reason",
		 "State", "UndoTaxonomyRevisionId", "UndoReason")
		SELECT {0}, "Actor", "RequestHash", "SelectionJson", "TaxonomyRevisionId", "CapturedAt", "Reason",
		       {1}, "TaxonomyRevisionId", 'Transition matrix'
		FROM taxonomy."HistoricalOperations" WHERE "Id" = {2}
		""";

	[Fact]
	public async Task HeaderTriggerAgreesWithPolicyForEveryStatePair()
	{
		// Arrange
		var seed = await HistoricalSeedAsync();
		var request = await HistoricalRequest(seed.Item, seed.Revision, seed.Root);
		await Historical().SavePreviewAsync(request);
		await using ApplicationDbContext db = fixture.CreateDbContext();
		HistoricalOperationState[] states = Enum.GetValues<HistoricalOperationState>();
		List<string> disagreements = [];

		// Act
		foreach (HistoricalOperationState from in states)
		{
			foreach (HistoricalOperationState to in states)
			{
				Guid id = Guid.NewGuid();
				await db.Database.ExecuteSqlRawAsync(CopyHeader, id, from.ToString(), request.OperationId);
				bool accepted;
				try
				{
					await db.Database.ExecuteSqlRawAsync(
						"UPDATE taxonomy.\"HistoricalOperations\" SET \"State\" = {0} WHERE \"Id\" = {1}", to.ToString(), id);
					accepted = true;
				}
				catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation)
				{
					error.MessageText.Should().Contain("state transition");
					accepted = false;
				}
				if (accepted != HistoricalReclassificationPolicy.CanTransition(from, to))
				{ disagreements.Add($"{from} -> {to}: database {(accepted ? "accepts" : "refuses")}"); }
			}
		}

		// Assert
		disagreements.Should().BeEmpty();
	}

	[Fact]
	public async Task ItemOutcomesLeavePendingOnceAndUndoOutcomeNeedsAnAppliedPurchase()
	{
		// Arrange
		var seed = await HistoricalSeedAsync();
		var request = await HistoricalRequest(seed.Item, seed.Revision, seed.Root);
		await Historical().SavePreviewAsync(request);
		var other = await HistoricalSeedAsync();
		var unapplied = await HistoricalRequest(other.Item, other.Revision, other.Root);
		await Historical().SavePreviewAsync(unapplied);
		await using ApplicationDbContext db = fixture.CreateDbContext();
		const string set = "UPDATE taxonomy.\"HistoricalOperationItems\" SET {0} WHERE \"OperationId\" = {{0}}";

		// Act / Assert — Pending to an outcome is allowed, then the outcome is final.
		await db.Database.ExecuteSqlRawAsync(string.Format(set, "\"State\" = 'Applied'"), request.OperationId);
		foreach (string state in new[] { "Pending", "Conflicted", "Skipped" })
		{
			await RejectHistoricalSql(db, string.Format(set, $"\"State\" = '{state}'"), request.OperationId, "apply outcome is final");
		}
		// Rewriting the same outcome is a no-op the trigger allows.
		await db.Database.ExecuteSqlRawAsync(string.Format(set, "\"State\" = 'Applied'"), request.OperationId);
		await db.Database.ExecuteSqlRawAsync(string.Format(set, "\"UndoState\" = 'Conflicted'"), request.OperationId);
		foreach (string undo in new[] { "Pending", "Applied", "Skipped" })
		{
			await RejectHistoricalSql(db, string.Format(set, $"\"UndoState\" = '{undo}'"), request.OperationId, "undo outcome is final");
		}
		await RejectHistoricalSql(db, string.Format(set, "\"State\" = 'Skipped', \"UndoState\" = 'Pending'"), request.OperationId, "outcome is final");

		await AssertCheckViolation(db, string.Format(set, "\"UndoState\" = 'Skipped'"), unapplied.OperationId,
			"CK_HistoricalOperationItems_UndoRequiresApplied");
		await AssertCheckViolation(db, string.Format(set, "\"State\" = 'Unknown'"), unapplied.OperationId,
			"CK_HistoricalOperationItems_State");
		await AssertCheckViolation(db, string.Format(set, "\"State\" = 'Applied', \"UndoState\" = 'Unknown'"), unapplied.OperationId,
			"CK_HistoricalOperationItems_UndoState");
		await db.Database.ExecuteSqlRawAsync(string.Format(set, "\"State\" = 'Skipped'"), unapplied.OperationId);
		await AssertCheckViolation(db, string.Format(set, "\"UndoState\" = 'Applied'"), unapplied.OperationId,
			"CK_HistoricalOperationItems_UndoRequiresApplied");

		var rows = await db.HistoricalOperationItems.AsNoTracking()
			.Where(x => x.OperationId == request.OperationId || x.OperationId == unapplied.OperationId)
			.ToDictionaryAsync(x => x.OperationId);
		rows[request.OperationId].State.Should().Be(HistoricalItemState.Applied);
		rows[request.OperationId].UndoState.Should().Be(HistoricalItemState.Conflicted);
		rows[unapplied.OperationId].State.Should().Be(HistoricalItemState.Skipped);
		rows[unapplied.OperationId].UndoState.Should().Be(HistoricalItemState.Pending);
	}

	[Fact]
	public async Task StaleGenerationSweepsAreRetiredAndCurrentOnesStayOpen()
	{
		// Arrange
		Guid current = CurrentRestoreGeneration();
		HistoricalMappingSweepEntity stale = new() { Id = Guid.NewGuid(), RequestHash = "stale", RestoreGeneration = Guid.NewGuid() };
		HistoricalMappingSweepEntity live = new() { Id = Guid.NewGuid(), RequestHash = "live", RestoreGeneration = current };
		HistoricalMappingSweepEntity done = new() { Id = Guid.NewGuid(), RequestHash = "done", RestoreGeneration = Guid.NewGuid(), Completed = true };
		await using (ApplicationDbContext db = fixture.CreateDbContext())
		{
			db.Set<HistoricalMappingSweepEntity>().AddRange(stale, live, done);
			await db.SaveChangesAsync();
		}

		// Act
		int retired;
		await using (ApplicationDbContext db = fixture.CreateDbContext())
		{
			retired = await ApprovedMappingBackgroundWorker.RetireStaleSweepsAsync(db, default);
		}

		// Assert
		retired.Should().Be(1);
		await using ApplicationDbContext read = fixture.CreateDbContext();
		var completed = await read.Set<HistoricalMappingSweepEntity>().AsNoTracking()
			.Where(x => x.Id == stale.Id || x.Id == live.Id || x.Id == done.Id).ToDictionaryAsync(x => x.Id, x => x.Completed);
		completed[stale.Id].Should().BeTrue();
		completed[live.Id].Should().BeFalse();
		completed[done.Id].Should().BeTrue();
	}

	[Fact]
	public async Task RunOnceRetiresStaleGenerationSweeps()
	{
		// Arrange
		HistoricalMappingSweepEntity stale = new() { Id = Guid.NewGuid(), RequestHash = "stale-run", RestoreGeneration = Guid.NewGuid() };
		await using (ApplicationDbContext db = fixture.CreateDbContext())
		{
			db.Set<HistoricalMappingSweepEntity>().Add(stale);
			await db.SaveChangesAsync();
		}

		// Act
		using (var worker = MappingWorker()) { await worker.RunOnceAsync(); }

		// Assert
		await using ApplicationDbContext read = fixture.CreateDbContext();
		(await read.Set<HistoricalMappingSweepEntity>().AsNoTracking().SingleAsync(x => x.Id == stale.Id)).Completed.Should().BeTrue();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ApplyThatMovesTheEnvelopeCanBeUndoneEvenAfterASourceEditBumpsTheRevision(bool editSourceAfterApply)
	{
		// Arrange — the target item type has a default envelope, so the apply rewrites the item row's envelope. The
		// envelope trigger (AddEnvelopes) keeps the normalization revision for an envelope-only rewrite; a later
		// description edit does give the item a new revision, and neither may block the undo.
		var seed = await HistoricalSeedAsync();
		Guid envelope = Guid.NewGuid();
		await using (ApplicationDbContext db = fixture.CreateDbContext())
		{
			db.Envelopes.Add(new EnvelopeEntity { Id = envelope, Name = "Historical " + envelope, IsActive = true });
			db.ItemTypeEnvelopeDefaults.Add(new ItemTypeEnvelopeDefaultEntity
			{
				Id = Guid.NewGuid(),
				CategoryId = seed.Root,
				EnvelopeId = envelope,
				CreatedAt = DateTimeOffset.UtcNow,
				UpdatedAt = DateTimeOffset.UtcNow,
			});
			await db.SaveChangesAsync();
		}
		var request = await HistoricalRequest(seed.Item, seed.Revision, seed.Root);
		await Historical().SavePreviewAsync(request);
		Guid frozenRevision = (await Historical().ReadItemsAsync(Actor, request.OperationId, 0, 1)).Items.Single().Item.ItemRevision;
		Guid? previousCategory = (await Service().HistoryAsync(seed.Item, null, 1)).Items.Single().CategoryId;

		// Act
		(await Historical().ApplyChunkAsync(Actor, request.OperationId, 100)).Applied.Should().Be(1);
		EnvelopeAssignment appliedEnvelope = await ReadEnvelopeAsync(seed.Item);
		Guid appliedRevision, editedRevision;
		await using (ApplicationDbContext db = fixture.CreateDbContext())
		{
			appliedRevision = await ItemRevisionAsync(db, seed.Item);
			if (editSourceAfterApply)
			{
				await db.ReceiptItems.Where(x => x.Id == seed.Item)
					.ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, "Source edited after apply"));
			}
			editedRevision = await ItemRevisionAsync(db, seed.Item);
		}
		HistoricalProgress undone = await Historical().UndoChunkAsync(Actor, request.OperationId, new(seed.Revision, "Undo envelope move"), 100);

		// Assert
		appliedEnvelope.Should().Be(new EnvelopeAssignment(envelope, EnvelopeSource.Default), "the apply moved the envelope");
		appliedRevision.Should().Be(frozenRevision, "an envelope-only rewrite keeps the normalization revision");
		if (editSourceAfterApply) { editedRevision.Should().NotBe(frozenRevision, "a description edit is a new revision"); }
		undone.Undone.Should().Be(1);
		undone.UndoConflicted.Should().Be(0);
		undone.State.Should().Be(HistoricalOperationState.Undone);
		await using ApplicationDbContext read = fixture.CreateDbContext();
		(await read.HistoricalOperationItems.AsNoTracking().SingleAsync(x => x.OperationId == request.OperationId))
			.UndoState.Should().Be(HistoricalItemState.Applied);
		(await Service().HistoryAsync(seed.Item, null, 1)).Items.Single().CategoryId.Should().Be(previousCategory);
	}

	private static Task<Guid> ItemRevisionAsync(ApplicationDbContext db, Guid itemId) =>
		db.ReceiptItems.IgnoreAutoIncludes().AsNoTracking().Where(x => x.Id == itemId).Select(x => x.NormalizationRevision).SingleAsync();

	private static async Task AssertCheckViolation(ApplicationDbContext db, string sql, Guid operationId, string constraint)
	{
		Func<Task> mutate = () => db.Database.ExecuteSqlRawAsync(sql, operationId);
		var error = (await mutate.Should().ThrowAsync<PostgresException>()).Which;
		error.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
		error.ConstraintName.Should().Be(constraint);
	}
}
