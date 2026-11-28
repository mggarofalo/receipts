using Application.Behaviors;
using Application.Interfaces;
using Application.Interfaces.Services;
using Application.Utilities;
using Application.Validation;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Application.Services;

public static class ApplicationService
{
	public static IServiceCollection RegisterApplicationServices(this IServiceCollection services)
	{
		services.TryAddSingleton(TimeProvider.System);
		services.TryAddSingleton<AdmissionDatePolicy>();
		services.TryAddSingleton<IYnabSplitCalculator, YnabSplitCalculator>();

		// Register validators with their owning layer so every Mediator entry point
		// receives the same validation, independently of the HTTP host.
		services.AddValidatorsFromAssembly(typeof(ApplicationService).Assembly);

		services.AddMediator(opts =>
		{
			opts.ServiceLifetime = ServiceLifetime.Scoped;
			opts.Assemblies = [typeof(ICommand<>)];
			opts.PipelineBehaviors = [typeof(ValidationBehavior<,>)];
		});

		return services;
	}
}
