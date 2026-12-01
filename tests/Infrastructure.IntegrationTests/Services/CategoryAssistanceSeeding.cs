using System.Text.Json;
using Application.Classification;
using Infrastructure.Entities.CategoryAssistance;

namespace Infrastructure.IntegrationTests.Services;

/// <summary>
/// Seeds attempt lifecycle fields that production code may only change through checked transitions. Use it to stage
/// a row a test needs (a stored suggestion, a staged second stage), never to exercise a transition under test.
/// </summary>
internal static class CategoryAssistanceSeeding
{
	public static CategoryAssistanceAttemptEntity InState(this CategoryAssistanceAttemptEntity attempt,
		CategoryAssistanceAttemptState state)
	{
		typeof(CategoryAssistanceAttemptEntity).GetProperty(nameof(CategoryAssistanceAttemptEntity.State))!.SetValue(attempt, state);
		return attempt;
	}

	public static CategoryAssistanceAttemptEntity WithStagedBaseline(this CategoryAssistanceAttemptEntity attempt,
		string? baselineJson)
	{
		typeof(CategoryAssistanceAttemptEntity).GetProperty(nameof(CategoryAssistanceAttemptEntity.StagedBaselineJson))!
			.SetValue(attempt, baselineJson);
		return attempt;
	}

	/// <summary>The attempt as JSON for a raw json_populate_record insert, with its state as the stored wire name.</summary>
	public static string ToRawJson(this CategoryAssistanceAttemptEntity attempt)
	{
		var row = JsonSerializer.SerializeToNode(attempt)!.AsObject();
		row[nameof(CategoryAssistanceAttemptEntity.State)] = attempt.State.ToWire();
		return row.ToJsonString();
	}
}
