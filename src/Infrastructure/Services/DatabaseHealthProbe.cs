using Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

internal sealed class DatabaseHealthProbe(IDbContextFactory<ApplicationDbContext> contextFactory) : IDatabaseHealthProbe
{
	public async Task<bool> CanConnectAsync(CancellationToken cancellationToken)
	{
		await using ApplicationDbContext context = await contextFactory.CreateDbContextAsync(cancellationToken);
		return await context.Database.CanConnectAsync(cancellationToken);
	}
}
