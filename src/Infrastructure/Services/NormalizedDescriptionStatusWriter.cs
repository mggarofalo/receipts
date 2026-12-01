using Domain.NormalizedDescriptions;
using Infrastructure.Entities.Audit;
using Infrastructure.Entities.Core;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

/// <summary>
/// The one way the application changes a normalized description's status after creation. It checks each move
/// against <see cref="NormalizedDescriptionStatusTransitions"/> and applies that move's side effects, so no
/// caller can flip a status and forget what the flip implies.
/// </summary>
/// <remarks>
/// Callers own the transaction, the row locks (<c>NormalizationWriteGuard</c>) and SaveChanges. Rows passed in must
/// be tracked by <paramref name="context"/>.
/// </remarks>
internal static class NormalizedDescriptionStatusWriter
{
	public static async Task ChangeStatusAsync(
		ApplicationDbContext context,
		IReadOnlyCollection<NormalizedDescriptionEntity> entities,
		NormalizedDescriptionStatus to,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		if (entities.Count == 0)
		{
			return;
		}

		Dictionary<Guid, NormalizedDescriptionStatus> previous = entities.ToDictionary(entity => entity.Id, entity => entity.Status);
		foreach (NormalizedDescriptionEntity entity in entities)
		{
			entity.ChangeStatus(to);
		}

		if (NormalizedDescriptionStatusTransitions.RevokesSourceMappings(to))
		{
			Guid[] ids = [.. previous.Keys];
			foreach (NormalizationSourceMappingEntity mapping in await context.NormalizationSourceMappings
				.Where(mapping => mapping.TargetId != null && ids.Contains(mapping.TargetId.Value) && mapping.State == "active")
				.ToListAsync(cancellationToken))
			{
				mapping.State = "revoked";
				mapping.Revision = Guid.NewGuid();
			}
		}

		if (NormalizedDescriptionStatusTransitions.DetachesLinks(to))
		{
			foreach (NormalizedDescriptionEntity entity in entities)
			{
				await DetachForRejectionAsync(context, entity, previous[entity.Id], now, cancellationToken);
			}
		}
	}

	/// <summary>
	/// Unlinks every receipt item from a row being rejected, so the items fall back to
	/// unnormalized while the row survives as a tombstone (RECEIPTS-876).
	/// </summary>
	/// <remarks>
	/// IgnoreQueryFilters reaches past soft-delete so trashed items are detached too. A trashed
	/// item left pointing at a tombstone would come back from the recycle bin linked to a row the
	/// reviewer rejected, and no report would ever show it again.
	/// </remarks>
	private static async Task DetachForRejectionAsync(
		ApplicationDbContext context,
		NormalizedDescriptionEntity entity,
		NormalizedDescriptionStatus previous,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		IQueryable<ReceiptItemEntity> itemQuery = context.Database.IsNpgsql()
			? context.ReceiptItems.FromSqlInterpolated($"""
				SELECT * FROM receipts."ReceiptItems" WHERE "NormalizedDescriptionId" = {entity.Id}
				ORDER BY "Id" FOR UPDATE
				""")
			: context.ReceiptItems.Where(item => item.NormalizedDescriptionId == entity.Id);
		List<ReceiptItemEntity> items = await itemQuery.IgnoreQueryFilters().IgnoreAutoIncludes().ToListAsync(cancellationToken);

		int unlinkedItemCount = 0;
		foreach (ReceiptItemEntity item in items)
		{
			if (item.DeletedAt is null)
			{
				unlinkedItemCount++;
			}

			item.NormalizedDescriptionId = null;
		}

		// Templates declaring this text are unlinked too (RECEIPTS-881). The row survives as a
		// tombstone, so nothing in the database forces this — a template would keep pointing at a
		// Rejected entry and go on stamping new receipt items with it, which is precisely the
		// resolver bypass working against the reviewer's decision.
		//
		// The template itself is left alone. Rejecting a canonical entry is a judgement about
		// receipt text, not about the user's curated entry-time defaults, and silently deleting
		// someone's template as a side effect of an admin action on a different screen would be a
		// much bigger surprise than an unlinked one. An unlinked template simply re-links on its
		// next use — which, if the text is still tombstoned, GetOrCreateForTemplateAsync treats as
		// the user contradicting the rejection on purpose.
		IQueryable<ItemTemplateEntity> templateQuery = context.Database.IsNpgsql()
			? context.ItemTemplates.FromSqlInterpolated($"""
				SELECT * FROM library."ItemTemplates" WHERE "NormalizedDescriptionId" = {entity.Id}
				ORDER BY "Id" FOR UPDATE
				""")
			: context.ItemTemplates.Where(template => template.NormalizedDescriptionId == entity.Id);
		List<ItemTemplateEntity> templates = await templateQuery.IgnoreQueryFilters().ToListAsync(cancellationToken);

		foreach (ItemTemplateEntity template in templates)
		{
			template.NormalizedDescriptionId = null;
		}

		// A rejection is a reviewer's judgement, not the mechanical status flip the automatic
		// audit would record. Naming it explicitly keeps "who decided this text was garbage, and
		// how much data moved" answerable later (RECEIPTS-890).
		context.AddSemanticAuditEntry(
			NormalizedDescriptionService.NormalizedDescriptionEntityType,
			entity.Id.ToString(),
			AuditAction.Update,
			[
				new FieldChange { FieldName = "operation", OldValue = null, NewValue = "Reject" },
				new FieldChange { FieldName = "status", OldValue = previous.ToString(), NewValue = NormalizedDescriptionStatus.Rejected.ToString() },
				new FieldChange { FieldName = "canonicalName", OldValue = null, NewValue = entity.CanonicalName },
				new FieldChange { FieldName = "unlinkedItemCount", OldValue = null, NewValue = unlinkedItemCount.ToString() },
				new FieldChange { FieldName = "unlinkedTrashedItemCount", OldValue = null, NewValue = (items.Count - unlinkedItemCount).ToString() },
				new FieldChange { FieldName = "unlinkedTemplateCount", OldValue = null, NewValue = templates.Count.ToString() },
			],
			now);
	}
}
