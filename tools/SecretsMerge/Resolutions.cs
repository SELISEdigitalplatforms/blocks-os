using System.Text.Json;
using Blocks.Hosting.Routing;

namespace SecretsMerge;

public enum ResolutionKind
{
    Area,
    PerArea,
    Manual,
}

/// <summary>One line of resolutions.json: take an area's value, keep each area's value, or leave the key to a person.</summary>
public sealed record Resolution(ResolutionKind Kind, string? Area = null);

/// <summary>
/// The choices in <c>resolutions.json</c> (key names and choices only, never values), plus the keys <c>per-area</c>
/// may be used for (<c>per-area-readers.json</c>). A key or key prefix (<c>FrontendRuntime</c> covers
/// <c>FrontendRuntime:*</c>); the longest prefix wins.
/// </summary>
public sealed class Resolutions
{
    public const string PerAreaChoice = "per-area";
    public const string ManualChoice = "manual";
    public const string ReadersFileName = "per-area-readers.json";

    private readonly Dictionary<string, Resolution> _entries;
    private readonly Dictionary<string, HashSet<string>> _readers;

    public Resolutions(
        IReadOnlyDictionary<string, string> entries,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? perAreaReaders = null)
    {
        _entries = new Dictionary<string, Resolution>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, choice) in entries)
        {
            _entries[key] = Parse(key, choice);
        }

        _readers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, areas) in perAreaReaders ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            _readers[key] = areas.Select(a => Areas.Normalize(a, key)).ToHashSet(StringComparer.Ordinal);
        }
    }

    public static Resolutions None { get; } = new(new Dictionary<string, string>());

    /// <summary>Reads the file; the readers file is read from the same folder when it exists.</summary>
    public static Resolutions Load(string path)
    {
        var entries = ReadObject(path)
            .ToDictionary(p => p.Key, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : string.Empty);

        var readers = new Dictionary<string, IReadOnlyList<string>>();
        var readersPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ReadersFileName);
        if (File.Exists(readersPath))
        {
            foreach (var (key, value) in ReadObject(readersPath))
            {
                readers[key] = value.ValueKind switch
                {
                    JsonValueKind.String => [value.GetString()!],
                    JsonValueKind.Array => value.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToList(),
                    _ => throw new InvalidDataException($"{ReadersFileName}: '{key}' must be an area name or a list of them."),
                };
            }
        }

        return new Resolutions(entries, readers);
    }

    private static Dictionary<string, JsonElement> ReadObject(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"{Path.GetFileName(path)} must be a JSON object.");
            }

            return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        }
        catch (JsonException)
        {
            // The parser's message can quote file text; say only which file.
            throw new InvalidDataException($"{Path.GetFileName(path)} is not valid JSON.");
        }
    }

    private static Resolution Parse(string key, string choice)
    {
        if (choice.Equals(PerAreaChoice, StringComparison.OrdinalIgnoreCase))
        {
            return new Resolution(ResolutionKind.PerArea);
        }

        if (choice.Equals(ManualChoice, StringComparison.OrdinalIgnoreCase))
        {
            return new Resolution(ResolutionKind.Manual);
        }

        if (Areas.All.Contains(choice.Trim()))
        {
            return new Resolution(ResolutionKind.Area, Areas.Normalize(choice));
        }

        throw new InvalidDataException(
            $"Resolution for '{key}' must be an area ({string.Join(", ", Areas.All)}), '{PerAreaChoice}' or '{ManualChoice}'.");
    }

    /// <summary>The resolution for the key (an exact entry, else the longest entry that is a <c>:</c>-prefix of it).</summary>
    public Resolution? Find(string key)
    {
        for (var path = key; ; )
        {
            if (_entries.TryGetValue(path, out var resolution))
            {
                return resolution;
            }

            var cut = path.LastIndexOf(':');
            if (cut < 0)
            {
                return null;
            }

            path = path[..cut];
        }
    }

    /// <summary>
    /// <c>per-area</c> is allowed only for keys listed in per-area-readers.json, and only when every area holding
    /// the key is one of the listed areas (the ones whose readers get <c>AreaConfiguration.For(area)</c>).
    /// </summary>
    public bool AllowsPerArea(string key, IEnumerable<string> holdingAreas)
    {
        for (var path = key; ; )
        {
            if (_readers.TryGetValue(path, out var readers))
            {
                return holdingAreas.All(a => readers.Contains(Areas.Normalize(a)));
            }

            var cut = path.LastIndexOf(':');
            if (cut < 0)
            {
                return false;
            }

            path = path[..cut];
        }
    }
}
