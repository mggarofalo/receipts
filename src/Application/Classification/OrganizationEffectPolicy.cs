using Application.Taxonomy;

namespace Application.Classification;

public enum OrganizationEligibility
{
	Eligible,
	Unavailable,
	LeaveAsIs,
	Suppressed,
	ManualChoice,
	ExistingAssignment,
	UnknownProvenance
}

/// <summary>
/// Pure purchase preservation rules, not authorization to dispatch or write. A future caller must
/// recheck these facts and all authorization, decision and revision fences in its effect transaction.
/// No automatic writer is registered by this policy.
/// </summary>
public static class OrganizationEffectPolicy
{
	/// <summary>
	/// Only absent and untyped assignments (see AutomationEligibility) are eligible. A deliberate
	/// manual null is a choice, not an unresolved observation. Existing automation is preserved here;
	/// correction of still-owned effects requires a separate explicit reconciliation policy.
	/// </summary>
	public static OrganizationEligibility Eligibility(PurchaseClassification? current, bool available,
		bool leaveAsIs, bool suppressed)
	{
		if (!available) { return OrganizationEligibility.Unavailable; }
		if (leaveAsIs) { return OrganizationEligibility.LeaveAsIs; }
		if (suppressed) { return OrganizationEligibility.Suppressed; }
		return current switch
		{
			{ Source: "manual" } => OrganizationEligibility.ManualChoice,
			{ CategoryId: not null } => OrganizationEligibility.ExistingAssignment,
			null => OrganizationEligibility.Eligible,
			_ when AutomationEligibility.IsUntyped(current.Source, current.CategoryId, current.LegacyResolution)
				=> OrganizationEligibility.Eligible,
			_ => OrganizationEligibility.UnknownProvenance
		};
	}
}
