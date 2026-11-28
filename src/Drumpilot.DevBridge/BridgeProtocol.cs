using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Drumpilot.DevBridge;

/// <summary>One request; parameters are method-specific JSON.</summary>
public sealed record BridgeRequest(string Method, JsonElement? Params = null);

/// <summary>Answer to a request: either a JSON result or an error message.</summary>
public sealed record BridgeResponse(bool Ok, JsonElement? Result = null, string? Error = null);

/// <summary>The app is not running, or was built without the dev bridge (Release).</summary>
public sealed class BridgeUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The app received the request but could not execute it.</summary>
public sealed class BridgeErrorException(string message) : Exception(message);

/// <summary>
/// Wire format: one connection per request; client and server each write one JSON line (UTF-8, newline-terminated).
/// The pipe is restricted to the current user.
/// </summary>
public static class BridgeProtocol
{
    public const string DefaultPipeName = "Drumpilot.DevBridge.v1";

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal static async Task WriteLineAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, JsonOptions) + "\n");
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<T?> ReadLineAsync<T>(Stream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        return line is null ? default : JsonSerializer.Deserialize<T>(line, JsonOptions);
    }

    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, JsonOptions);

    internal static PipeOptions Options => PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
}
