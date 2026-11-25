using System.Text.Json.Serialization;
using DataGateway.DomainService.Entities;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Models.Export;

public class SchemaExportDocument
{
    public string CollectionName { get; set; } = string.Empty;
    public string SchemaName { get; set; } = string.Empty;
    /// <summary>Left out when the schema has none, so such schemas export as before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
    public SchemaType SchemaType { get; set; }
    public SchemaAccessLevel ReadAccessLevel { get; set; }
    public SchemaAccessLevel WriteAccessLevel { get; set; }
    public SchemaAccessLevel EditAccessLevel { get; set; }
    public SchemaAccessLevel DeleteAccessLevel { get; set; }
    /// <summary>RLS (row-level) policies — always included, not tied to a specific field.</summary>
    public List<ExportAccessPolicy> RowLevelPolicies { get; set; } = new();
    public List<ExportFieldDefinition> Fields { get; set; } = new();
    /// <summary>
    /// The schema's SchemaIndexDefinition rows; written only when the export has the Indexes option (<c>[]</c> for a
    /// schema without any), left out otherwise. 2dsphere indexes are automatic, not rows, and are never written.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ExportIndexDefinition>? Indexes { get; set; }
}

public class ExportFieldDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public bool IsArray { get; set; }
    public List<string> EnumValues { get; set; } = [];
    public bool IsPIIData { get; set; }
    public bool IsUniqueData { get; set; }
    /// <summary>
    /// Written by every version 2 export, as its number like the file's other enums (the type itself serializes as
    /// a name elsewhere); missing in a version 1 file (read as None).
    /// </summary>
    [JsonConverter(typeof(JsonNumberEnumConverter<RequiredOn>))]
    public RequiredOn RequiredOn { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsReferenceField { get; set; }
    public string ReferenceFieldType { get; set; } = string.Empty;
    public SchemaAccessLevel ReadAccessLevel { get; set; }
    public SchemaAccessLevel WriteAccessLevel { get; set; }
    public SchemaAccessLevel EditAccessLevel { get; set; }
    public SchemaAccessLevel DeleteAccessLevel { get; set; }
    /// <summary>CLS (column-level) policies covering this field. Null when AccessPolicies flag is not set.</summary>
    public List<ExportAccessPolicy>? AccessPolicies { get; set; }
    /// <summary>Validation rules for this field. Null when ValidationRules flag is not set.</summary>
    public List<ExportValidationRule>? ValidationRules { get; set; }
    /// <summary>The default value applied on insert; null when the field has none.</summary>
    public FieldDefaultValue? DefaultValue { get; set; }
}

public class ExportAccessPolicy
{
    public string PolicyName { get; set; } = string.Empty;
    public string PolicyDescription { get; set; } = string.Empty;
    public PolicyType PolicyType { get; set; }
    public PolicyOperation Operation { get; set; }
    public PolicyRuleGroup RuleGroup { get; set; } = new();
    public int Priority { get; set; }
    public bool IsAllowPolicy { get; set; }
}

public class ExportValidationRule
{
    public ValidationType Type { get; set; }
    public object? Value { get; set; }
    public object? SecondaryValue { get; set; }
    public string? ErrorMessage { get; set; }
    public bool IsActive { get; set; }
    /// <summary>Missing in files exported before it existed, which import as 0 (rules as they always were).</summary>
    public int EvaluationVersion { get; set; }
    /// <summary>Left out when the rule has none, so older rules export as before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PolicyRuleGroup? When { get; set; }
    /// <summary>Left out when the rule has none, so older rules export as before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PolicyRuleGroup? TargetFilter { get; set; }
}

public class ExportIndexDefinition
{
    public string Name { get; set; } = string.Empty;
    public bool IsUnique { get; set; }
    public List<ExportIndexField> Fields { get; set; } = [];
}

public class ExportIndexField
{
    public string FieldName { get; set; } = string.Empty;
    /// <summary>1 for ascending, -1 for descending, as stored.</summary>
    public int Direction { get; set; }
}
