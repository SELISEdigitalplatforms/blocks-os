using System.Text.Json.Serialization;
using DataGateway.DomainService.Entities;

namespace DataGateway.DomainService.Models.Responses;

/// <summary>Read-only UI options. Contains no database routing or secret fields.</summary>
public sealed record GatewayOptions(
    bool IsCollectionNameEditable,
    string CollectionNamePattern,
    AnalyticsConfiguration? AnalyticsConfiguration)
{
    /// <summary>
    /// Where the editors may offer cross-schema access rules: <c>"Off"</c>, <c>"TenantSchemas"</c> or
    /// <c>"AllSchemas"</c> (setting <c>DataGateway:CrossSchemaAccessRules</c>). Not written when unknown.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CrossSchemaAccessRules { get; init; }
}
