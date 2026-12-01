using Application.Interfaces.Services;
using Application.Models.NormalizedDescriptions;
using Mediator;

namespace Application.Commands.NormalizedDescription.UpdateStatus;

public class UpdateNormalizedDescriptionStatusCommandHandler(INormalizedDescriptionService service)
	: IRequestHandler<UpdateNormalizedDescriptionStatusCommand, NormalizedDescriptionStatusChange>
{
	public async ValueTask<NormalizedDescriptionStatusChange> Handle(UpdateNormalizedDescriptionStatusCommand request, CancellationToken cancellationToken)
	{
		return await service.UpdateStatusAsync(request.Id, request.ExpectedStatus, request.Status, cancellationToken);
	}
}
