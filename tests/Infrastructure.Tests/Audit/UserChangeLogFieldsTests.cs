using FluentAssertions;
using Infrastructure.Entities;
using Infrastructure.Entities.Audit;
using Infrastructure.Tests.Helpers;
using Infrastructure.Tests.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Infrastructure.Tests.Audit;

/// <summary>
/// A user-account change entry records only <see cref="ApplicationDbContext.AuditedUserFields"/>. Identity's own writes go
/// through a real <see cref="UserManager{TUser}"/> so every column it touches is exercised.
/// </summary>
public class UserChangeLogFieldsTests : IDisposable
{
	private static readonly string[] UnrecordedFields =
	[
		nameof(ApplicationUser.PasswordHash), nameof(ApplicationUser.SecurityStamp), nameof(ApplicationUser.ConcurrencyStamp),
		nameof(ApplicationUser.RefreshToken), nameof(ApplicationUser.RefreshSessionId), nameof(ApplicationUser.RefreshTokenExpiresAt),
		nameof(ApplicationUser.AccessFailedCount), nameof(ApplicationUser.LastLoginAt), nameof(ApplicationUser.NormalizedEmail),
		nameof(ApplicationUser.NormalizedUserName),
	];

	private readonly IDbContextFactory<ApplicationDbContext> _contextFactory;

	public UserChangeLogFieldsTests()
	{
		(_contextFactory, _) = DbContextWithUserHelpers.CreateInMemoryContextFactoryWithUser();
	}

	public void Dispose()
	{
		_contextFactory.ResetDatabase();
		GC.SuppressFinalize(this);
	}

	[Fact]
	public async Task ChangePassword_WritesNoCredentialFieldOrValueToTheChangeLog()
	{
		// Arrange
		string userId = await CreateUserAsync("Original-password-1");
		string oldHash;
		string newHash;

		// Act
		await using (ApplicationDbContext context = _contextFactory.CreateDbContext())
		{
			using UserManager<ApplicationUser> users = CreateUserManager(context);
			ApplicationUser user = (await users.FindByIdAsync(userId))!;
			oldHash = user.PasswordHash!;
			IdentityResult result = await users.ChangePasswordAsync(user, "Original-password-1", "Changed-password-2");
			result.Succeeded.Should().BeTrue();
			newHash = user.PasswordHash!;
		}

		// Assert
		await using (ApplicationDbContext context = _contextFactory.CreateDbContext())
		{
			List<AuditLogEntity> logs = await context.AuditLogs.ToListAsync();
			logs.Should().NotBeEmpty("the user's creation is recorded");
			logs.Should().AllSatisfy(log =>
			{
				log.ChangesJson.Should().NotContain(nameof(ApplicationUser.PasswordHash));
				log.ChangesJson.Should().NotContain(oldHash);
				log.ChangesJson.Should().NotContain(newHash);
				log.GetChanges().Select(c => c.FieldName).Should().NotIntersectWith(UnrecordedFields);
			});
			logs.Should().ContainSingle("a password change touches no recorded field")
				.Which.Action.Should().Be(AuditAction.Create);
		}
	}

	[Fact]
	public async Task CreateUser_RecordsOnlyTheListedFields()
	{
		// Act
		await CreateUserAsync("Original-password-1");

		// Assert
		await using ApplicationDbContext context = _contextFactory.CreateDbContext();
		AuditLogEntity log = await context.AuditLogs.SingleAsync();
		log.EntityType.Should().Be(nameof(ApplicationUser));
		log.Action.Should().Be(AuditAction.Create);
		log.GetChanges().Select(c => c.FieldName).Should().BeSubsetOf(ApplicationDbContext.AuditedUserFields)
			.And.Contain([nameof(ApplicationUser.FirstName), nameof(ApplicationUser.Email)]);
	}

	[Fact]
	public async Task SignInBookkeeping_WritesNoEntry()
	{
		// Arrange
		string userId = await CreateUserAsync("Original-password-1");

		// Act: what a sign-in or refresh saves on the user.
		await using (ApplicationDbContext context = _contextFactory.CreateDbContext())
		{
			ApplicationUser user = await context.Users.SingleAsync(u => u.Id == userId);
			user.RefreshToken = "refresh-token-hash";
			user.RefreshSessionId = Guid.NewGuid();
			user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(7);
			user.LastLoginAt = DateTimeOffset.UtcNow;
			user.AccessFailedCount = 0;
			user.SecurityStamp = Guid.NewGuid().ToString();
			await context.SaveChangesAsync();
		}

		// Assert
		await using (ApplicationDbContext context = _contextFactory.CreateDbContext())
		{
			(await context.AuditLogs.CountAsync(l => l.Action == AuditAction.Update)).Should().Be(0);
			(await context.AuditLogs.AnyAsync(l => l.ChangesJson.Contains("refresh-token-hash"))).Should().BeFalse();
		}
	}

	[Fact]
	public async Task NameEdit_RecordsTheNameButNotTheStamps()
	{
		// Arrange
		string userId = await CreateUserAsync("Original-password-1");

		// Act
		await using (ApplicationDbContext context = _contextFactory.CreateDbContext())
		{
			using UserManager<ApplicationUser> users = CreateUserManager(context);
			ApplicationUser user = (await users.FindByIdAsync(userId))!;
			user.FirstName = "Renamed";
			(await users.UpdateAsync(user)).Succeeded.Should().BeTrue();
		}

		// Assert
		await using (ApplicationDbContext context = _contextFactory.CreateDbContext())
		{
			AuditLogEntity update = await context.AuditLogs.SingleAsync(l => l.Action == AuditAction.Update);
			update.EntityId.Should().Be(userId);
			FieldChange change = update.GetChanges().Should().ContainSingle().Subject;
			change.FieldName.Should().Be(nameof(ApplicationUser.FirstName));
			change.OldValue.Should().Be("Ada");
			change.NewValue.Should().Be("Renamed");
		}
	}

	private async Task<string> CreateUserAsync(string password)
	{
		await using ApplicationDbContext context = _contextFactory.CreateDbContext();
		using UserManager<ApplicationUser> users = CreateUserManager(context);
		ApplicationUser user = new()
		{
			UserName = "ada@example.com",
			Email = "ada@example.com",
			FirstName = "Ada",
			LastName = "Lovelace",
			CreatedAt = DateTimeOffset.UtcNow,
		};
		IdentityResult result = await users.CreateAsync(user, password);
		result.Succeeded.Should().BeTrue(string.Join("; ", result.Errors.Select(e => e.Description)));
		return user.Id;
	}

	private static UserManager<ApplicationUser> CreateUserManager(ApplicationDbContext context) =>
		new(
			new UserStore<ApplicationUser>(context),
			Options.Create(new IdentityOptions()),
			new PasswordHasher<ApplicationUser>(),
			[new UserValidator<ApplicationUser>()],
			[new PasswordValidator<ApplicationUser>()],
			new UpperInvariantLookupNormalizer(),
			new IdentityErrorDescriber(),
			null!,
			NullLogger<UserManager<ApplicationUser>>.Instance);
}
