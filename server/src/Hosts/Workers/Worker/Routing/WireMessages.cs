using System.Text.Json;
using System.Text.Json.Serialization;

namespace Worker.Routing;

/// <summary>
/// Genesis routes by type <em>name</em> and deserializes into the one CLR type its route names. When two parts handle
/// different CLR types with the same name, the router for that name takes a wire type of that name, which keeps the
/// body as received, and each handler gets it read into its own type. A name with no wire type here fails startup.
/// </summary>
public static class WireMessages
{
    public static IReadOnlyDictionary<string, Type> ByName { get; } = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        [nameof(Wire.PublishScheduleCommand)] = typeof(Wire.PublishScheduleCommand),
    };
}

/// <summary>A message body kept as received: every property, as JSON.</summary>
public abstract class RawMessage
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Body { get; set; } = [];
}
