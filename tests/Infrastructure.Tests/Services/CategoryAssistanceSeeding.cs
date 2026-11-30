using Application.Classification;
using Infrastructure.Entities.CategoryAssistance;

namespace Infrastructure.Tests.Services;

/// <summary>
/// Seeds attempt lifecycle fields that production code may only change through checked transitions. Use it to stage
/// a row a test needs (a stored suggestion or a failure), never to exercise a transition under test.
/// </summary>
internal static class CategoryAssistanceSeeding
{
	public static CategoryAssistanceAttemptEntity InState(this CategoryAssistanceAttemptEntity attempt,
		CategoryAssistanceAttemptState state)
	{
		typeof(CategoryAssistanceAttemptEntity).GetProperty(nameof(CategoryAssistanceAttemptEntity.State))!.SetValue(attempt, state);
		return attempt;
	}
}
