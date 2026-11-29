namespace Application.Exceptions;

/// <summary>
/// A restore rejected because the row's parent is still in the trash (409). A child is live
/// only under a live parent: restoring it alone would leave an active row the next purge
/// cannot keep. The repository raises it while holding the parent's row lock, so a parent
/// delete cannot slip in between the check and the restore.
/// </summary>
public sealed class RestoreBlockedException : RejectionException
{
	private RestoreBlockedException(string detail, IReadOnlyDictionary<string, object?> extensions)
		: base(409, detail, extensions: extensions)
	{
	}

	public static RestoreBlockedException SubcategoryParentDeleted(Guid categoryId, string categoryName) => new(
		$"Cannot restore — its category '{categoryName}' is in the trash. Restore the category first.",
		new Dictionary<string, object?> { ["categoryId"] = categoryId });
}
