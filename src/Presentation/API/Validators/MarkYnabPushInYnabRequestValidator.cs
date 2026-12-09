using API.Generated.Dtos;
using FluentValidation;

namespace API.Validators;

public class MarkYnabPushInYnabRequestValidator : AbstractValidator<MarkYnabPushInYnabRequest>
{
	public const string YnabTransactionIdMustNotBeEmpty = "YNAB transaction ID must not be empty.";
	public const string YnabTransactionIdTooLong = "YNAB transaction ID must not exceed 256 characters.";

	public MarkYnabPushInYnabRequestValidator()
	{
		RuleFor(x => x.YnabTransactionId)
			.NotEmpty()
			.WithMessage(YnabTransactionIdMustNotBeEmpty)
			.MaximumLength(256)
			.WithMessage(YnabTransactionIdTooLong);
	}
}
