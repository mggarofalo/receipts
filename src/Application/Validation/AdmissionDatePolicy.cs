using Common;

namespace Application.Validation;

public sealed class AdmissionDatePolicy(TimeProvider timeProvider)
{
	public DateOnly Today => timeProvider.LocalToday();

	public bool IsNotFuture(DateOnly date) => date <= Today;
}
