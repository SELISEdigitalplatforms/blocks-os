using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.ResponseModel;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Projects;

namespace Api.Composition.Logic;

/// <summary>
/// Adapters that give logic's endpoints the response shapes they had before Phase 5, now that logic uses os's
/// <c>Configuration.DomainService</c> and <c>Identifier.DomainService</c>. The logic area itself comes in stage B2.
/// </summary>
public static class LogicNotificationConfigurationMapper
{
    /// <summary>
    /// os's <c>Notification/Get</c> answers a <see cref="NotificationConfigurationDetail"/> (the stored fields plus the
    /// push platforms and options). Logic's answered the stored configuration only: no <c>pushPlatforms</c> or
    /// <c>pushOptions</c> keys.
    /// </summary>
    public static NotificationConfiguration ToLogicShape(NotificationConfigurationDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        // A copy of the base type: the push fields of the derived class are not carried over.
        var json = JsonSerializer.Serialize<NotificationConfiguration>(detail);
        return JsonSerializer.Deserialize<NotificationConfiguration>(json)!;
    }
}

/// <summary>The project logic's <c>Project/Get</c> answers: the fields it always had, without os's later additions.</summary>
public sealed class LogicProjectData : BaseEntity
{
    public string? TenantSlug { get; set; }
    public string? Name { get; set; }
    public List<ApplicationDto>? Applications { get; set; }
    public bool IsProduction { get; set; }
    public string? TenantId { get; set; }
    public string? TenantGroupId { get; set; }
    public bool IsDomainVerified { get; set; }
    public string? CookieDomain { get; set; }
    public bool IsCookieEnable { get; set; }
    public string? Environment { get; set; }
    public bool IsDisabled { get; set; }
    public string? CustomDomain { get; set; }
}

public sealed class LogicProjectResponse : BaseQueryResponse<LogicProjectData>
{
}

/// <summary>
/// Logic's <c>Project/Get</c>. Its error case is part of the contract: it answered 200 with an <c>errors</c> entry, where
/// os's service would throw on a project it does not know.
/// </summary>
public static class LogicProjectGet
{
    public const string ContextNotFound = "context_not_found";
    public const string ProjectNotExist = "project_not_exist";

    public static async Task<LogicProjectResponse> GetAsync(IProjectRepository projects, IProjectManagementService service)
    {
        var context = BlocksContext.GetContext();
        if (context is null)
        {
            return new LogicProjectResponse { Errors = new Dictionary<string, string> { { ContextNotFound, "BlocksContext is null" } } };
        }

        var tenantId = context.TenantId;
        if (await projects.GetByTenantIdAsync(tenantId) is null)
        {
            return new LogicProjectResponse
            {
                Errors = new Dictionary<string, string> { { ProjectNotExist, $"project_with_id_{tenantId}_not_exist_into_our_system" } }
            };
        }

        return ToLogicShape(await service.GetAsync());
    }

    public static LogicProjectResponse ToLogicShape(GetProjectResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Data is null)
        {
            return new LogicProjectResponse { Errors = response.Errors };
        }

        var p = response.Data;
        return new LogicProjectResponse
        {
            Data = new LogicProjectData
            {
                TenantSlug = p.TenantSlug,
                Name = p.Name,
                Applications = p.Applications,
                TenantId = p.TenantId,
                TenantGroupId = p.TenantGroupId,
                IsDomainVerified = p.IsDomainVerified,
                // Logic never answered the cookie domain of the first application.
                CookieDomain = null,
                IsCookieEnable = p.IsCookieEnable,
                Environment = p.Environment,
                IsDisabled = p.IsDisabled,
                CustomDomain = p.CustomDomain,
                ItemId = p.ItemId,
                CreatedDate = p.CreatedDate,
                LastUpdatedDate = p.LastUpdatedDate,
                CreatedBy = p.CreatedBy,
                LastUpdatedBy = p.LastUpdatedBy,
                Language = p.Language,
                OrganizationId = p.OrganizationId,
                Tags = p.Tags,
            },
            Errors = response.Errors,
        };
    }
}

/// <summary>
/// The body logic's <c>Health/SaveHealth</c> binds: monitor's request plus <c>Emails</c>, which the request of the
/// monitor driver the old logic host used (MonitorDriver.OS 4.1.0) carried. Monitor manages alert recipients on its Alert
/// recipients page since the cut-off and its own <c>SaveHealth</c> ignores an <c>emails</c> property; logic's route keeps
/// declaring and accepting it, so a caller that sends it is not refused and its contract (Swagger) does not change.
/// </summary>
public sealed class LogicSaveHealthConfigurationRequest : global::Monitor.DomainService.Health.Models.SaveHealthConfigurationRequest
{
    public List<string> Emails { get; set; } = [];
}

/// <summary>The body logic's <c>Health/UpdateHealth</c> binds: as <see cref="LogicSaveHealthConfigurationRequest"/>, with the item id.</summary>
public sealed class LogicUpdateHealthConfigurationRequest : global::Monitor.DomainService.Health.Models.UpdateHealthConfigurationRequest
{
    public List<string> Emails { get; set; } = [];
}
