using Blocks.Genesis.DataAccess.Rules;

namespace DataGateway.DomainService.Models;

/// <summary>
/// The switch for cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN), setting <c>DataGateway:CrossSchemaAccessRules</c>:
/// <c>Off</c> (default), <c>TenantSchemas</c> or <c>AllSchemas</c>. It controls where such rules may be saved (policy
/// API, schema import) and what the editors offer; rules already saved are evaluated whatever it says.
/// </summary>
public sealed class CrossSchemaAccessOptions
{
    public const string SectionName = "DataGateway";
    public const string Key = SectionName + ":" + nameof(CrossSchemaAccessRules);

    public CrossSchemaAccessLevel CrossSchemaAccessRules { get; set; } = CrossSchemaAccessLevel.Off;

    /// <summary>
    /// The level a setting names (by name, ignoring case); anything else, numbers and lists ("A,B", which
    /// <see cref="Enum.TryParse{TEnum}(string?, bool, out TEnum)"/> would combine) included, is <c>Off</c>, so a typo
    /// never opens more than intended and never breaks saving policies that don't use these rules.
    /// </summary>
    public static CrossSchemaAccessLevel Parse(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || !char.IsLetter(text[0]) || text.Contains(','))
            return CrossSchemaAccessLevel.Off;
        return Enum.TryParse<CrossSchemaAccessLevel>(text, ignoreCase: true, out var level) && Enum.IsDefined(level)
            ? level
            : CrossSchemaAccessLevel.Off;
    }
}
