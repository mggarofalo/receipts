using System.Security.Claims;
using System.Text.Json;
using API.Controllers;
using API.Controllers.Core;
using API.Mapping.Core;
using Application.Classification;
using Application.Commands.Envelope.Delete;
using Application.Commands.ItemTypeEnvelopeDefault.Set;
using Application.Envelopes;
using Application.Normalization;
using Application.Taxonomy;
using Application.Taxonomy.Restructure;
using FluentAssertions;
using Mediator;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Dtos = API.Generated.Dtos;

namespace Presentation.API.Tests.Controllers;

/// <summary>
/// Pins the wire output of the controller catch blocks that translate rejection exceptions
/// (ADR 2026-11-27, rejection exceptions). Each case throws a rejection carrying
/// <c>itemCount = 3</c> as an extension and asserts the exact status, title, type, detail,
/// <c>code</c> and whether the extension reaches the body. Rows marked
/// <see cref="AdrAddsExtensions"/> are the one sanctioned change: 409 arms that used to drop
/// extensions now carry them.
/// </summary>
public class RejectionWireCharacterisationTests
{
	private const string Actor = "actor-1";
	private const string Detail = "Specific actionable reason.";

	/// <summary>Before the ADR this 409 arm dropped the exception's extensions.</summary>
	private const bool AdrAddsExtensions = true;

	private static readonly Dictionary<string, object?> Extensions = new() { ["itemCount"] = 3 };

	private static readonly Dictionary<int, (string Title, string Type)> Expected = new()
	{
		[400] = ("Bad Request", "https://tools.ietf.org/html/rfc9110#section-15.5.1"),
		[403] = ("Forbidden", "https://tools.ietf.org/html/rfc9110#section-15.5.4"),
		[404] = ("Not Found", "https://tools.ietf.org/html/rfc9110#section-15.5.5"),
		[409] = ("Conflict", "https://tools.ietf.org/html/rfc9110#section-15.5.10"),
		[503] = ("Service Unavailable", "https://tools.ietf.org/html/rfc9110#section-15.6.4"),
	};

	// thrown status, expected wire status, expected code (null = absent), extensions on the wire
	[Theory]
	[InlineData(400, 400, null, false)]
	[InlineData(403, 403, "admin_required", false)]
	[InlineData(404, 400, null, false)]
	[InlineData(409, 409, null, AdrAddsExtensions)]
	public async Task TaxonomyChange(int thrown, int status, string? code, bool extensions)
	{
		Mock<ITaxonomyService> service = new();
		service.Setup(x => x.ChangeAsync(Actor, It.IsAny<TaxonomyChangeCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		TaxonomyController controller = WithUser(new TaxonomyController(service.Object));

		var result = await controller.Change(new Dtos.TaxonomyChangeRequest { Reason = "r" }, CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	[Theory]
	[InlineData(400, 400, null, false)]
	[InlineData(403, 403, "admin_required", false)]
	[InlineData(409, 409, null, AdrAddsExtensions)]
	public async Task CategoryAssistanceUpdateSettings(int thrown, int status, string? code, bool extensions)
	{
		Mock<ICategoryAssistanceSettingsStore> settings = new();
		settings.Setup(x => x.UpdateAsync(Actor, It.IsAny<Guid>(), It.IsAny<CategoryAssistanceSettings>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		CategoryAssistanceController controller = CategoryAssistance(settings: settings);

		var result = await controller.UpdateSettings(new(true, "p", "m", 1, 1, Guid.NewGuid(), AutoApply: false), CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	[Theory]
	[InlineData(400, 400, null)]
	[InlineData(403, 403, "writer_required")]
	[InlineData(409, 400, null)]
	public async Task CategoryAssistanceSavedReviewPreferences(int thrown, int status, string? code)
	{
		Mock<ICategoryAssistanceReviewPreferenceStore> preferences = new();
		preferences.Setup(x => x.ListSavedAsync(Actor, 0, 25, It.IsAny<CancellationToken>())).ThrowsAsync(Taxonomy(thrown));
		CategoryAssistanceController controller = CategoryAssistance(preferences: preferences);

		var result = await controller.SavedReviewPreferences(0, 25, CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions: false);
	}

	[Theory]
	[InlineData(400, 400, null, false)]
	[InlineData(403, 403, "writer_required", false)]
	[InlineData(404, 404, null, false)]
	[InlineData(409, 409, null, AdrAddsExtensions)]
	public async Task CategoryAssistanceReviewPreference(int thrown, int status, string? code, bool extensions)
	{
		Mock<ICategoryAssistanceReviewPreferenceStore> preferences = new();
		preferences.Setup(x => x.GetAsync(Actor, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(Taxonomy(thrown));
		CategoryAssistanceController controller = CategoryAssistance(preferences: preferences);

		var result = await controller.ReviewPreference(Guid.NewGuid(), CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	[Theory]
	[InlineData(400, 400, null, false)]
	[InlineData(403, 403, "writer_required", false)]
	[InlineData(404, 404, null, false)]
	[InlineData(409, 409, null, AdrAddsExtensions)]
	public async Task CategoryAssistanceAccept(int thrown, int status, string? code, bool extensions)
	{
		Mock<ICategoryAssistanceDecisionStore> decisions = new();
		decisions.Setup(x => x.AcceptAsync(Actor, It.IsAny<Guid>(), It.IsAny<CategoryAssistanceDecisionRequest>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		CategoryAssistanceController controller = CategoryAssistance(decisions: decisions);

		var result = await controller.Accept(Guid.NewGuid(), null!, CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	[Theory]
	[InlineData(404, 404)]
	[InlineData(409, 400)]
	public async Task CategoryAssistanceEligibleItems(int thrown, int status)
	{
		Mock<ICategoryAssistanceDecisionStore> decisions = new();
		decisions.Setup(x => x.ListEligibleItemsAsync(Actor, It.IsAny<Guid>(), 0, 25, It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		CategoryAssistanceController controller = CategoryAssistance(decisions: decisions);

		var result = await controller.EligibleItems(Guid.NewGuid(), 0, 25, CancellationToken.None);

		await AssertWire(result, status, Detail, code: null, extensions: false);
	}

	[Theory]
	[InlineData(400, 400, null, false)]
	[InlineData(403, 403, "writer_required", false)]
	[InlineData(409, 409, null, true)]
	public async Task HistoricalAssistanceEnroll(int thrown, int status, string? code, bool extensions)
	{
		Mock<ICategoryAssistanceHistoricalRequestStore> store = new();
		store.Setup(x => x.EnrollAsync(Actor, It.IsAny<CategoryAssistanceHistoricalRequest>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		CategoryAssistanceHistoricalRequestsController controller = WithUser(new CategoryAssistanceHistoricalRequestsController(store.Object));

		var result = await controller.Enroll(new(Guid.NewGuid(), Guid.NewGuid(), []), CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	/// <summary>Deliberate override: every rejection reads as the same fixed 404.</summary>
	[Theory]
	[InlineData(403)]
	[InlineData(409)]
	public async Task HistoricalAssistanceGet_AnswersAFixedNotFound(int thrown)
	{
		Mock<ICategoryAssistanceHistoricalRequestStore> store = new();
		store.Setup(x => x.GetAsync(Actor, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(Taxonomy(thrown));
		CategoryAssistanceHistoricalRequestsController controller = WithUser(new CategoryAssistanceHistoricalRequestsController(store.Object));

		var result = await controller.Get(Guid.NewGuid(), CancellationToken.None);

		await AssertWire(result, 404, "Historical assistance request does not exist.", code: null, extensions: false);
	}

	[Theory]
	[InlineData(400, 400, false)]
	[InlineData(404, 400, false)]
	[InlineData(409, 409, AdrAddsExtensions)]
	public async Task HistoricalSetDisposition(int thrown, int status, bool extensions)
	{
		Mock<IHistoricalOperationService> service = new();
		service.Setup(x => x.SetDispositionAsync(Actor, It.IsAny<HistoricalDispositionRequest>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		HistoricalReclassificationsController controller = Historical(service);

		var result = await controller.SetDisposition(null!, CancellationToken.None);

		await AssertWire(result, status, Detail, code: null, extensions);
	}

	[Fact]
	public async Task HistoricalSummary_NotFound()
	{
		Mock<IHistoricalOperationService> service = new();
		service.Setup(x => x.ReadSummaryAsync(Actor, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(Taxonomy(404));
		HistoricalReclassificationsController controller = Historical(service);

		var result = await controller.Summary(Guid.NewGuid(), CancellationToken.None);

		await AssertWire(result, 404, Detail, code: null, extensions: false);
	}

	[Theory]
	[InlineData(400, 400, false)]
	[InlineData(403, 400, false)]
	[InlineData(404, 404, false)]
	[InlineData(409, 409, true)]
	public async Task HistoricalCancel(int thrown, int status, bool extensions)
	{
		Mock<IHistoricalOperationService> service = new();
		service.Setup(x => x.CancelAsync(Actor, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(Taxonomy(thrown));
		HistoricalReclassificationsController controller = Historical(service);

		var result = await controller.Cancel(Guid.NewGuid(), CancellationToken.None);

		await AssertWire(result, status, Detail, code: null, extensions);
	}

	[Theory]
	[InlineData(400, 400, null, false)]
	[InlineData(403, 403, "admin_required", false)]
	[InlineData(404, 404, null, false)]
	[InlineData(409, 409, null, true)]
	public async Task HistoricalUndo(int thrown, int status, string? code, bool extensions)
	{
		Mock<IHistoricalOperationService> service = new();
		service.Setup(x => x.UndoChunkAsync(Actor, It.IsAny<Guid>(), It.IsAny<HistoricalUndoCommand>(), 1, It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		HistoricalReclassificationsController controller = Historical(service, role: "Admin");

		var result = await controller.Undo(Guid.NewGuid(), new(Guid.NewGuid(), "reason", 1), CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	[Theory]
	[InlineData(400, 400, null, false)]
	[InlineData(403, 403, "enabled_admin_required", false)]
	[InlineData(404, 404, null, false)]
	[InlineData(409, 409, null, true)]
	public async Task RestructureCancel(int thrown, int status, string? code, bool extensions)
	{
		Mock<IRestructurePlanService> service = new();
		service.Setup(x => x.CancelAsync(Actor, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(Taxonomy(thrown));
		RestructurePlansController controller = WithUser(new RestructurePlansController(service.Object));

		var result = await controller.Cancel(Guid.NewGuid(), CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	/// <summary>Deliberate override: a batch of reasons is joined into <c>detail</c> and the extension is not echoed.</summary>
	[Fact]
	public async Task RestructureCancel_JoinsErrorReasonsIntoDetail()
	{
		Mock<IRestructurePlanService> service = new();
		service.Setup(x => x.CancelAsync(Actor, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new TaxonomyException(400, Detail, new Dictionary<string, object?> { ["errors"] = new[] { "First.", "Second." } }));
		RestructurePlansController controller = WithUser(new RestructurePlansController(service.Object));

		var result = await controller.Cancel(Guid.NewGuid(), CancellationToken.None);

		JsonElement body = await AssertWire(result, 400, "First. Second.", code: null, extensions: false);
		body.TryGetProperty("errors", out _).Should().BeFalse();
	}

	/// <summary>Deliberate override: history rejections all read as 400.</summary>
	[Theory]
	[InlineData("catalog", 403)]
	[InlineData("catalog", 409)]
	[InlineData("taxonomy", 404)]
	[InlineData("taxonomy", 409)]
	public async Task CategoryMappingHistory_CollapsesToBadRequest(string kind, int thrown)
	{
		Mock<ICategoryMappingService> service = new();
		service.Setup(x => x.ReadHistoryAsync(It.IsAny<Application.Normalization.NormalizationSourceKey>(), It.IsAny<Guid?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(kind == "catalog" ? Catalog(thrown) : Taxonomy(thrown));
		CategoryMappingsController controller = WithUser(new CategoryMappingsController(service.Object));

		var result = await controller.History(new Dtos.CategoryMappingHistoryRequest { Source = Source(), Limit = 1 }, CancellationToken.None);

		await AssertWire(result, 400, Detail, code: null, extensions: false);
	}

	[Theory]
	[InlineData("catalog", 409, 400, null, false)]
	[InlineData("catalog", 403, 400, null, false)]
	[InlineData("taxonomy", 400, 400, null, false)]
	[InlineData("taxonomy", 403, 403, "enabled_actor_required", false)]
	[InlineData("taxonomy", 409, 409, null, true)]
	public async Task CategoryMappingChanges(string kind, int thrown, int status, string? code, bool extensions)
	{
		Mock<ICategoryMappingService> service = new();
		service.Setup(x => x.ChangeAsync(Actor, It.IsAny<CategoryMappingCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(kind == "catalog" ? Catalog(thrown) : Taxonomy(thrown));
		CategoryMappingsController controller = WithUser(new CategoryMappingsController(service.Object));

		var result = await controller.Changes(new Dtos.CategoryMappingChangeRequest { Source = Source(), SourceFingerprint = "f", Reason = "r" }, CancellationToken.None);

		await AssertWire(result, status, Detail, code, extensions);
	}

	[Theory]
	[InlineData(400, 400, false)]
	[InlineData(404, 404, false)]
	[InlineData(409, 409, AdrAddsExtensions)]
	public async Task ClassificationAssign(int thrown, int status, bool extensions)
	{
		Mock<IClassificationService> service = new();
		service.Setup(x => x.AssignAsync(Actor, It.IsAny<Guid>(), It.IsAny<ClassificationCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(Taxonomy(thrown));
		ClassificationController controller = WithUser(new ClassificationController(service.Object));

		var result = await controller.Assign(Guid.NewGuid(), new Dtos.ClassificationRequest { Reason = "r" }, CancellationToken.None);

		await AssertWire(result, status, Detail, code: null, extensions);
	}

	[Fact]
	public async Task EnvelopeDelete_ConflictCarriesExtensions()
	{
		Mock<IMediator> mediator = new();
		mediator.Setup(x => x.Send(It.IsAny<DeleteEnvelopeCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new EnvelopeException(409, Detail, Extensions));
		EnvelopesController controller = new(mediator.Object, new EnvelopeMapper());

		var result = await controller.DeleteEnvelope(Guid.NewGuid());

		await AssertWire(result, 409, Detail, code: null, extensions: true);
	}

	[Fact]
	public async Task ItemTypeEnvelopeDefault_BadRequestIsDetailOnly()
	{
		Mock<IMediator> mediator = new();
		mediator.Setup(x => x.Send(It.IsAny<SetItemTypeEnvelopeDefaultCommand>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new EnvelopeException(400, Detail, Extensions));
		ItemTypeEnvelopeDefaultsController controller = new(mediator.Object);

		var result = await controller.SetItemTypeEnvelopeDefault(Guid.NewGuid(), new Dtos.SetItemTypeEnvelopeDefaultRequest { EnvelopeId = Guid.NewGuid() });

		await AssertWire(result, 400, Detail, code: null, extensions: false);
	}

	private static TaxonomyException Taxonomy(int status) => new(status, Detail, new Dictionary<string, object?>(Extensions));

	private static NormalizationCatalogException Catalog(int status) => new(status, "catalog_code", Detail, Extensions);

	private static Dtos.NormalizationSourceKey Source() => new() { Location = "Store", Description = "MILK" };

	private static CategoryAssistanceController CategoryAssistance(
		Mock<ICategoryAssistanceSettingsStore>? settings = null,
		Mock<ICategoryAssistanceDecisionStore>? decisions = null,
		Mock<ICategoryAssistanceReviewPreferenceStore>? preferences = null) =>
		WithUser(new CategoryAssistanceController(
			(settings ?? new()).Object,
			Mock.Of<ICategoryAssistanceReadStore>(),
			Mock.Of<ICategoryAssistanceCapabilitySource>(),
			(decisions ?? new()).Object,
			(preferences ?? new()).Object));

	private static HistoricalReclassificationsController Historical(Mock<IHistoricalOperationService> service, string? role = null) =>
		WithUser(new HistoricalReclassificationsController(service.Object, Mock.Of<IHistoricalGroupReader>()), role);

	private static T WithUser<T>(T controller, string? role = null) where T : Microsoft.AspNetCore.Mvc.ControllerBase
	{
		List<Claim> claims = [new(ClaimTypes.NameIdentifier, Actor)];
		if (role is not null)
		{
			claims.Add(new(ClaimTypes.Role, role));
		}

		controller.ControllerContext = new()
		{
			HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
		};
		return controller;
	}

	private static async Task<JsonElement> AssertWire(INestedHttpResult result, int status, string detail, string? code, bool extensions)
	{
		DefaultHttpContext context = new()
		{
			RequestServices = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider(),
			Response = { Body = new MemoryStream() },
		};
		await result.Result.ExecuteAsync(context);

		context.Response.StatusCode.Should().Be(status);
		context.Response.ContentType.Should().StartWith("application/problem+json");
		context.Response.Body.Position = 0;
		using JsonDocument document = await JsonDocument.ParseAsync(context.Response.Body);
		JsonElement body = document.RootElement.Clone();
		body.GetProperty("status").GetInt32().Should().Be(status);
		body.GetProperty("title").GetString().Should().Be(Expected[status].Title);
		body.GetProperty("type").GetString().Should().Be(Expected[status].Type);
		body.GetProperty("detail").GetString().Should().Be(detail);
		if (code is null)
		{
			body.TryGetProperty("code", out _).Should().BeFalse();
		}
		else
		{
			body.GetProperty("code").GetString().Should().Be(code);
		}

		if (extensions)
		{
			body.GetProperty("itemCount").GetInt32().Should().Be(3);
		}
		else
		{
			body.TryGetProperty("itemCount", out _).Should().BeFalse();
		}

		return body;
	}
}
