using System.Reflection;
using Api.Composition.BillingGuard;
using Api.Controllers.Data;
using Api.Controllers.Localization;
using Api.Controllers.Logic;
using Api.Controllers.Os;
using ProjectController = Api.Controllers.Os.ProjectController;
using Blocks.Billing;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Services.RegexAssistant;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Identifier.DomainService.Shared.Certificates;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Localization.DomainService.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Services;

namespace Api.Tests.Composition;

/// <summary>
/// Each billable OS operation asks billing before its business logic: the action's own [BillingGuard] runs in front of the
/// real controller action here, and the business service is called only when billing does not refuse.
/// </summary>
public sealed class BillingGuardCallSiteTests : IDisposable
{
    private const string _tenant = "Dgroup-1";
    private readonly Mock<IBillingGuardClient> _guard = new();
    private readonly Mock<IBillingUsageReporter> _usage = new();

    public BillingGuardCallSiteTests() => TestBlocksContext.Set(tenantId: _tenant);

    public void Dispose() => TestBlocksContext.Clear();

    private static BillingGuardDecision Decision(string operation, bool allowed) => new(
        allowed, allowed ? "allowed" : "plan_limit", operation, Limit: 1, Used: 1, Requested: 1, Plan: "free",
        Message: allowed ? "Allowed." : "Your plan does not allow more.", UpgradeHint: allowed ? null : "starter");

    private void Billing(string operation, bool allowed)
    {
        var outcome = allowed ? GuardOutcome.Allow(Decision(operation, true)) : GuardOutcome.Deny(Decision(operation, false));
        _guard.Setup(g => g.CheckTenantAsync(_tenant, operation, It.IsAny<decimal>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(outcome);
        _guard.Setup(g => g.CheckAsync(It.IsAny<string>(), operation, It.IsAny<decimal>(), null, null, It.IsAny<CancellationToken>())).ReturnsAsync(outcome);
    }

    /// <summary>Runs <paramref name="action"/> of <paramref name="controller"/> behind its [BillingGuard]; the filter's result, or null.</summary>
    private async Task<IActionResult?> RunAsync(ControllerBase controller, string action, string operation, params object?[] arguments)
    {
        var method = controller.GetType().GetMethod(action, BindingFlags.Public | BindingFlags.Instance)!;
        var guard = method.GetCustomAttribute<BillingGuardAttribute>();
        guard.Should().NotBeNull($"{controller.GetType().Name}.{action} must ask billing first");
        guard!.Operation.Should().Be(operation);

        var services = new ServiceCollection().AddSingleton(_guard.Object).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        var named = method.GetParameters().Select((p, i) => (p.Name!, arguments[i])).ToDictionary(p => p.Item1, p => p.Item2);
        var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(context, [], named!, controller);

        var filter = (IAsyncActionFilter)guard.CreateInstance(services);
        await filter.OnActionExecutionAsync(executing, async () =>
        {
            await ((Task)method.Invoke(controller, arguments)!).ConfigureAwait(false);
            return new ActionExecutedContext(context, [], controller);
        }).ConfigureAwait(false);
        return executing.Result;
    }

    private static void IsRefusal(IActionResult? result, string operation)
    {
        var refusal = result.Should().BeOfType<ObjectResult>().Subject;
        refusal.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        var body = refusal.Value.Should().BeOfType<BillingRefusalResponse>().Subject;
        body.IsSuccess.Should().BeFalse();
        body.Errors.Should().ContainKey("billing");
        body.Billing.Code.Should().Be("billing_denied");
        body.Billing.Operation.Should().Be(operation);
        body.Billing.UpgradeHint.Should().Be("starter");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnvironmentCreateAsksBillingForTheProjectAndItsNewEnvironmentsAsync(bool allowed)
    {
        Billing(BillingOperations.EnvironmentCreate, allowed);
        var service = new Mock<IProjectManagementService>();
        service.Setup(s => s.SaveProjectAsync(It.IsAny<CreateProjectRequest>())).ReturnsAsync(new CreateProjectResponse { IsSuccess = true });
        var validator = new Mock<IValidator<CreateProjectRequest>>();
        validator.Setup(v => v.ValidateAsync(It.IsAny<CreateProjectRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ValidationResult());
        var controller = new ProjectController(service.Object, validator.Object, Mock.Of<IValidator<UpdateProjectRequest>>());
        var request = new CreateProjectRequest
        {
            Name = "p", TenantGroupId = "group-1",
            applicationContexts = [new() { Environment = "stg" }, new() { Environment = "prod" }],
        };

        var result = await RunAsync(controller, nameof(ProjectController.Create), BillingOperations.EnvironmentCreate, request);

        _guard.Verify(g => g.CheckAsync("group-1", BillingOperations.EnvironmentCreate, 2, null, null, It.IsAny<CancellationToken>()), Times.Once);
        service.Verify(s => s.SaveProjectAsync(request), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.EnvironmentCreate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABrandNewProjectIsCheckedAgainstTheDefaultPlanAsync(bool allowed)
    {
        _guard.Setup(g => g.CheckNewProjectAsync(BillingOperations.EnvironmentCreate, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(allowed ? GuardOutcome.Proceed : GuardOutcome.Deny(Decision(BillingOperations.EnvironmentCreate, false)));
        var service = new Mock<IProjectManagementService>();
        service.Setup(s => s.SaveProjectAsync(It.IsAny<CreateProjectRequest>())).ReturnsAsync(new CreateProjectResponse { IsSuccess = true });
        var validator = new Mock<IValidator<CreateProjectRequest>>();
        validator.Setup(v => v.ValidateAsync(It.IsAny<CreateProjectRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ValidationResult());
        var controller = new ProjectController(service.Object, validator.Object, Mock.Of<IValidator<UpdateProjectRequest>>());
        var request = new CreateProjectRequest { Name = "p", applicationContexts = [new() { Environment = "dev" }] };

        var result = await RunAsync(controller, nameof(ProjectController.Create), BillingOperations.EnvironmentCreate, request);

        service.Verify(s => s.SaveProjectAsync(request), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.EnvironmentCreate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TranslationSuggestionAsksBillingForAiUseAsync(bool allowed)
    {
        Billing(BillingOperations.AiUse, allowed);
        var assistant = new Mock<IAssistantService>();
        assistant.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>())).ReturnsAsync(new SuggestionResult());
        var controller = new AssistantController(assistant.Object, Mock.Of<IModuleManagementService>(),
            Mock.Of<ILocalizationAiSettingsService>(), Mock.Of<Microsoft.AspNetCore.Authorization.IAuthorizationService>(), NullLogger<AssistantController>.Instance);

        var result = await RunAsync(controller, nameof(AssistantController.GetTranslationSuggestion), BillingOperations.AiUse,
            new SuggestLanguageRequest { SourceText = "Hello" });

        assistant.Verify(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.AiUse);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RegexAssistantAsksBillingForAiUseAsync(bool allowed)
    {
        Billing(BillingOperations.AiUse, allowed);
        var assistant = new Mock<IRegexAssistantService>();
        assistant.Setup(a => a.GenerateRegexPattern(It.IsAny<RegexAssistantRequest>())).ReturnsAsync("^a$");
        var controller = new RegexAssistantController(assistant.Object);

        var result = await RunAsync(controller, nameof(RegexAssistantController.GenerateRegex), BillingOperations.AiUse,
            new RegexAssistantRequest { Description = "only a" }, _usage.Object);
        _usage.Verify(u => u.ReportAiUseAsync(_tenant, 1, It.IsAny<string>()), allowed ? Times.Once() : Times.Never());

        assistant.Verify(a => a.GenerateRegexPattern(It.IsAny<RegexAssistantRequest>()), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.AiUse);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CustomDomainAsksBillingAsync(bool allowed)
    {
        Billing(BillingOperations.DomainConfigure, allowed);
        var domains = new Mock<IDomainManagementService>();
        domains.Setup(d => d.ConfigureDomainAsync(It.IsAny<ConfigureDomainRequest>())).ReturnsAsync(new BaseResponse { IsSuccess = true });
        var controller = new DomainController(domains.Object, Mock.Of<ICustomDomainCertificateService>(), NullLogger<DomainController>.Instance);

        var result = await RunAsync(controller, nameof(DomainController.Configure), BillingOperations.DomainConfigure,
            new ConfigureDomainRequest { CookieDomain = "example.com" });

        domains.Verify(d => d.ConfigureDomainAsync(It.IsAny<ConfigureDomainRequest>()), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.DomainConfigure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SavingACustomDomainAsksBillingAsync(bool allowed)
    {
        Billing(BillingOperations.DomainConfigure, allowed);
        var service = new Mock<IProjectManagementService>();
        service.Setup(s => s.UpdateProjectAsync(It.IsAny<UpdateProjectRequest>())).ReturnsAsync(new BaseResponse { IsSuccess = true });
        var validator = new Mock<IValidator<UpdateProjectRequest>>();
        validator.Setup(v => v.ValidateAsync(It.IsAny<UpdateProjectRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ValidationResult());
        var controller = new ProjectController(service.Object, Mock.Of<IValidator<CreateProjectRequest>>(), validator.Object);

        var result = await RunAsync(controller, nameof(ProjectController.UpdateProject), BillingOperations.DomainConfigure,
            new UpdateProjectRequest { Action = ApplicationAction.Add, Application = new Application { Domain = "https://app.example.com", CookieDomain = "example.com" } });

        service.Verify(s => s.UpdateProjectAsync(It.IsAny<UpdateProjectRequest>()), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.DomainConfigure);
    }

    [Fact]
    public void CustomDomainStreamAsksBillingToo() =>
        typeof(DomainController).GetMethod(nameof(DomainController.ConfigureStream))!.GetCustomAttribute<BillingGuardAttribute>()!
            .Operation.Should().Be(BillingOperations.DomainConfigure);

    private static WorkflowController Workflows(Mock<IWorkflowService> service) => new(
        service.Object, Mock.Of<IWorkflowVersionService>(), Mock.Of<IWorkflowExecutionService>(), Mock.Of<IExecutionLogService>());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkflowCreateAsksBillingAsync(bool allowed)
    {
        Billing(BillingOperations.WorkflowCreate, allowed);
        var service = new Mock<IWorkflowService>();
        service.Setup(s => s.CreateAsync(It.IsAny<string>(), It.IsAny<WorkflowCreateRequestDto>())).ReturnsAsync(new BaseMutationResponse { IsSuccess = true });

        var result = await RunAsync(Workflows(service), nameof(WorkflowController.Create), BillingOperations.WorkflowCreate,
            new WorkflowCreateRequestDto { Name = "w" });

        service.Verify(s => s.CreateAsync(It.IsAny<string>(), It.IsAny<WorkflowCreateRequestDto>()), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.WorkflowCreate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkflowDuplicateAsksBillingAsync(bool allowed)
    {
        Billing(BillingOperations.WorkflowCreate, allowed);
        var service = new Mock<IWorkflowService>();
        service.Setup(s => s.DuplicateAsync(It.IsAny<string>(), It.IsAny<WorkflowDuplicateRequestDto>())).ReturnsAsync(new BaseMutationResponse { IsSuccess = true });

        var result = await RunAsync(Workflows(service), nameof(WorkflowController.Duplicate), BillingOperations.WorkflowCreate,
            new WorkflowDuplicateRequestDto { Name = "w", WorkflowId = "w-1" });

        service.Verify(s => s.DuplicateAsync(It.IsAny<string>(), It.IsAny<WorkflowDuplicateRequestDto>()), allowed ? Times.Once() : Times.Never());
        if (!allowed) IsRefusal(result, BillingOperations.WorkflowCreate);
    }

    [Theory]
    [InlineData(nameof(SchemaController.CreateSchemaDefinition), true)]
    [InlineData(nameof(SchemaController.CreateSchemaDefinition), false)]
    [InlineData(nameof(SchemaController.CreateSchema), true)]
    [InlineData(nameof(SchemaController.CreateSchema), false)]
    public async Task SchemaCreateAsksBillingAsync(string action, bool allowed)
    {
        Billing(BillingOperations.SchemaCreate, allowed);
        var schemas = new Mock<ISchemaDefinitionService>();
        var ok = new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse());
        schemas.Setup(s => s.CreateSchemaDefinitionAsync(It.IsAny<CreateSchemaDefinitionRequest>())).ReturnsAsync(ok);
        schemas.Setup(s => s.CreateSchemaAsync(It.IsAny<CreateSchemaRequest>())).ReturnsAsync(ok);
        var controller = new SchemaController(schemas.Object, Mock.Of<ISchemaChangeLogService>());
        object request = action == nameof(SchemaController.CreateSchema) ? new CreateSchemaRequest() : new CreateSchemaDefinitionRequest();

        var result = await RunAsync(controller, action, BillingOperations.SchemaCreate, request);

        var calls = schemas.Invocations.Count;
        calls.Should().Be(allowed ? 1 : 0);
        if (!allowed) IsRefusal(result, BillingOperations.SchemaCreate);
    }

    [Theory]
    [InlineData(typeof(global::Api.Controllers.Os.PeopleController), "Invite", BillingOperations.MemberAdd)]
    [InlineData(typeof(global::Api.Controllers.Os.PeopleController), "TransferOwnerShip", BillingOperations.MemberAdd)]
    [InlineData(typeof(WorkflowController), nameof(WorkflowController.ImportApply), BillingOperations.WorkflowCreate)]
    [InlineData(typeof(SchemaExchangeController), nameof(SchemaExchangeController.ImportSchemas), BillingOperations.SchemaCreate)]
    [InlineData(typeof(KeyController), nameof(KeyController.TranslateAll), BillingOperations.AiUse)]
    [InlineData(typeof(KeyController), nameof(KeyController.TranslateKey), BillingOperations.AiUse)]
    [InlineData(typeof(KeyController), nameof(KeyController.TranslateKeys), BillingOperations.AiUse)]
    public void InvitationsImportsAndBulkTranslationsAskBillingToo(Type controller, string action, string operation) =>
        controller.GetMethod(action)!.GetCustomAttribute<BillingGuardAttribute>()!.Operation.Should().Be(operation);

    private sealed class Translator(string? answer) : IAssistantService
    {
        public int Calls { get; private set; }
        public Task<string> AiCompletion(global::Localization.DomainService.Services.AiCompletionRequest request) => Task.FromResult("");
        public Task<SuggestionResult> SuggestTranslation(SuggestLanguageRequest query)
        {
            Calls++;
            return Task.FromResult(new SuggestionResult { Content = answer });
        }
        public Task<BatchSuggestionResult> SuggestTranslations(IReadOnlyList<SuggestLanguageRequest> queries)
        {
            Calls += queries.Count;
            return Task.FromResult(new BatchSuggestionResult { Results = [.. queries.Select(_ => new SuggestionResult { Content = answer })] });
        }
        public Task<IAsyncDisposable> BeginModelScopeAsync() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(true, "plan_limit", 98, 3)]
    [InlineData(false, "plan_limit", 98, 2)]
    [InlineData(false, "plan_limit", 100, 0)]
    [InlineData(false, "subscription_inactive", 0, 0)]
    public async Task ABatchTranslatesWhatThePlanHasCreditsForAsync(bool allowed, string reason, int used, int translated)
    {
        var decision = new BillingGuardDecision(allowed, reason, BillingOperations.AiUse, Limit: 100, Used: used, Requested: 3);
        _guard.Setup(g => g.CheckTenantAsync(_tenant, BillingOperations.AiUse, 3, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(allowed ? GuardOutcome.Allow(decision) : GuardOutcome.Deny(decision));
        var translator = new Translator("Hallo");
        using var services = new ServiceCollection()
            .AddSingleton(_guard.Object).AddSingleton(_usage.Object).AddSingleton<IAssistantService>(translator)
            .MeterAssistant(checkFirst: true).BuildServiceProvider();

        var result = await services.GetRequiredService<IAssistantService>()
            .SuggestTranslations([.. Enumerable.Range(0, 3).Select(i => new SuggestLanguageRequest { SourceText = $"Hello {i}" })]);

        translator.Calls.Should().Be(translated);
        result.Results.Select(r => r.Content is not null).Should().Equal(Enumerable.Range(0, 3).Select(i => i < translated));
        _usage.Verify(u => u.ReportAiUseAsync(_tenant, translated, It.IsAny<string>()), translated > 0 ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(true, "Hallo", 1, 1)]
    [InlineData(true, null, 1, 0)]
    [InlineData(false, "Hallo", 0, 0)]
    public async Task ABulkTranslationAsksAndCountsEveryAiCallAsync(bool allowed, string? answer, int calls, int credits)
    {
        Billing(BillingOperations.AiUse, allowed);
        var translator = new Translator(answer);
        using var services = new ServiceCollection()
            .AddSingleton(_guard.Object).AddSingleton(_usage.Object).AddSingleton<IAssistantService>(translator)
            .MeterAssistant(checkFirst: true).BuildServiceProvider();

        var result = await services.GetRequiredService<IAssistantService>().SuggestTranslation(new SuggestLanguageRequest());

        translator.Calls.Should().Be(calls);
        result.Content.Should().Be(allowed ? answer : null);
        _usage.Verify(u => u.ReportAiUseAsync(_tenant, 1, It.IsAny<string>()), Times.Exactly(credits));
    }
}
