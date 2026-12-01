using Application.Interfaces;
using Application.Models.NormalizedDescriptions;
using Domain.NormalizedDescriptions;

namespace Application.Commands.NormalizedDescription.UpdateStatus;

// Moves a NormalizedDescription along its lifecycle (NormalizedDescriptionStatusTransitions). ExpectedStatus is the
// status the caller last saw; the change applies only when the row still has it, so two reviewers acting on the
// same row cannot silently undo each other.
public record UpdateNormalizedDescriptionStatusCommand(
	Guid Id,
	NormalizedDescriptionStatus ExpectedStatus,
	NormalizedDescriptionStatus Status) : ICommand<NormalizedDescriptionStatusChange>;
