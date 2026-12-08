using Application.Interfaces;
using Application.Models.Ynab;

namespace Application.Queries.Core.Ynab;

public record GetYnabPushReviewsQuery(Guid ReceiptId) : IQuery<List<YnabPushReview>>;
