namespace Blocks.Hosting.Workers;

/// <summary>Parses <c>Worker:Modules</c>, the comma-separated list of worker parts a composed process runs.</summary>
public static class WorkerModules
{
    public const string SectionKey = "Worker:Modules";

    /// <summary>Trims, lower-cases and de-duplicates the names; blank means every known module; separators with no names (",") fail.</summary>
    public static IReadOnlySet<string> Parse(string? value, IReadOnlyCollection<string> known)
    {
        ArgumentNullException.ThrowIfNull(known);

        if (string.IsNullOrWhiteSpace(value))
            return new HashSet<string>(known, StringComparer.Ordinal);

        var names = value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => name.ToLowerInvariant())
            .ToList();

        if (names.Count == 0)
            throw new InvalidOperationException(
                $"{SectionKey} is \"{value}\", which names no module. Leave it unset for every module, or name some of: {string.Join(", ", known)}.");

        var unknown = names.Where(name => !known.Contains(name)).Distinct(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                $"{SectionKey} names unknown module(s): {string.Join(", ", unknown)}. Known modules: {string.Join(", ", known)}.");

        return new HashSet<string>(names, StringComparer.Ordinal);
    }
}
