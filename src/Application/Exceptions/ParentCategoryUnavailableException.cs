namespace Application.Exceptions;

/// <summary>
/// A subcategory create or move rejected because its target category cannot hold a live child:
/// it does not exist (400) or it is in the trash (409). The repository raises it while holding
/// the category's row lock, so a category delete cannot slip in between the check and the write.
/// </summary>
public sealed class ParentCategoryUnavailableException : RejectionException
{
	private ParentCategoryUnavailableException(int status, string detail, Guid categoryId)
		: base(status, detail, extensions: new Dictionary<string, object?> { ["categoryId"] = categoryId })
	{
	}

	public static ParentCategoryUnavailableException Missing(Guid categoryId) => new(
		400,
		$"Category {categoryId} does not exist.",
		categoryId);

	public static ParentCategoryUnavailableException Trashed(Guid categoryId, string categoryName) => new(
		409,
		$"Category '{categoryName}' is in the trash. Restore it first, or choose another category.",
		categoryId);
}
