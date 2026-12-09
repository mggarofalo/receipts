using Application.Interfaces;
using Application.Models.Ynab;

namespace Application.Commands.Ynab.PushReviews;

public record MarkYnabPushInYnabCommand(Guid LocalTransactionId, string YnabTransactionId) : ICommand<YnabPushReviewResult>;
