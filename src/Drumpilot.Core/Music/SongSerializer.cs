using System.Text.Json;
using System.Text.Json.Serialization;

namespace Drumpilot.Core.Music;

/// <summary>JSON format of a <see cref="Song"/> as stored in the library. Versioned for future migrations.</summary>
public static class SongSerializer
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string ToJson(Song song) => JsonSerializer.Serialize(new Envelope(SchemaVersion, song), Options);

    /// <exception cref="InvalidDataException">The JSON is malformed, from an unknown schema version, or describes an invalid song.</exception>
    public static Song FromJson(string json)
    {
        Envelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(json, Options);
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"Invalid song JSON: {e.Message}", e);
        }

        if (envelope?.Song is null)
            throw new InvalidDataException("Invalid song JSON: no song.");
        if (envelope.SchemaVersion != SchemaVersion)
            throw new InvalidDataException($"Unsupported song schema version {envelope.SchemaVersion} (expected {SchemaVersion}).");

        var problems = envelope.Song.Validate().ToList();
        if (problems.Count > 0)
            throw new InvalidDataException("Invalid song: " + string.Join("; ", problems));
        return envelope.Song;
    }

    private sealed record Envelope(int SchemaVersion, Song Song);
}
