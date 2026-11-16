namespace Blocks.Hosting.Routing;

/// <summary>
/// The five areas of blocks-os-net-react. Every endpoint is served at <c>/api/&lt;area&gt;/...</c>
/// (design §7.1).
/// </summary>
public static class Areas
{
    public const string Os = "os";
    public const string Data = "data";
    public const string Logic = "logic";
    public const string Localization = "localization";
    public const string Monitor = "monitor";

    /// <summary>All area names, compared case-insensitively.</summary>
    public static IReadOnlySet<string> All { get; } =
        new HashSet<string>([Os, Data, Logic, Localization, Monitor], StringComparer.OrdinalIgnoreCase);

    /// <summary>The area's canonical (lower-case) name, or an <see cref="ArgumentException"/> naming it.</summary>
    public static string Normalize(string area, string? paramName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(area, paramName ?? nameof(area));
        var trimmed = area.Trim();
        if (!All.Contains(trimmed))
        {
            throw new ArgumentException(
                $"'{trimmed}' is not an area; expected one of: {string.Join(", ", All)}.", paramName ?? nameof(area));
        }

        return trimmed.ToLowerInvariant();
    }

    /// <summary>The area's section name under <c>Areas:</c> in configuration (e.g. <c>Localization</c>).</summary>
    public static string SectionName(string area)
    {
        var name = Normalize(area);
        return char.ToUpperInvariant(name[0]) + name[1..];
    }
}
