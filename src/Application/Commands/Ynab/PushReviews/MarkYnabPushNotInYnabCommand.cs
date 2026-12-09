using Application.Interfaces;
using Application.Models.Ynab;

namespace Application.Commands.Ynab.PushReviews;

public record MarkYnabPushNotInYnabCommand(Guid LocalTransactionId) : ICommand<YnabPushReviewResult>;
