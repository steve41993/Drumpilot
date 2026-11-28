using System.IO.Pipes;
using System.Text.Json;

namespace Drumpilot.DevBridge;

/// <summary>Calls the in-app dev bridge. Used by the Drumpilot MCP server.</summary>
public sealed class BridgeClient(string pipeName = BridgeProtocol.DefaultPipeName)
{
    /// <summary>Sends one request and returns the result.</summary>
    /// <param name="connectTimeout">How long to wait for the app to accept the connection.</param>
    /// <exception cref="BridgeUnavailableException">No app with a dev bridge is listening.</exception>
    /// <exception cref="BridgeErrorException">The app could not execute the request.</exception>
    public async Task<JsonElement> CallAsync(string method, object? parameters = null, TimeSpan? connectTimeout = null, CancellationToken ct = default)
    {
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, BridgeProtocol.Options);
        try
        {
            await pipe.ConnectAsync((int)(connectTimeout ?? TimeSpan.FromSeconds(2)).TotalMilliseconds, ct).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new BridgeUnavailableException("Drumpilot is not running (or is a Release build without the dev bridge).", e);
        }

        var request = new BridgeRequest(method, parameters is null ? null : BridgeProtocol.ToElement(parameters));
        await BridgeProtocol.WriteLineAsync(pipe, request, ct).ConfigureAwait(false);
        var response = await BridgeProtocol.ReadLineAsync<BridgeResponse>(pipe, ct).ConfigureAwait(false)
                       ?? throw new BridgeUnavailableException("The app closed the connection without answering.");
        if (!response.Ok)
            throw new BridgeErrorException(response.Error ?? "Unknown error.");
        return response.Result ?? default;
    }

    /// <summary>True if an app with a dev bridge answers within the timeout.</summary>
    public async Task<bool> IsAvailableAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            await CallAsync(BridgeMethods.Status, connectTimeout: timeout, ct: ct).ConfigureAwait(false);
            return true;
        }
        catch (BridgeUnavailableException)
        {
            return false;
        }
    }
}

/// <summary>Methods understood by the in-app bridge.</summary>
public static class BridgeMethods
{
    public const string Status = "status";
    public const string Screenshot = "screenshot";
    public const string State = "state";
    public const string Commands = "commands";
    public const string RunCommand = "runCommand";
    public const string SendKey = "sendKey";
    public const string SendText = "sendText";
    public const string LoadSong = "loadSong";
    public const string GetSong = "getSong";
    public const string WaitIdle = "waitIdle";
    public const string Shutdown = "shutdown";
    public const string Log = "log";
    public const string AudioState = "audioState";
    public const string Controls = "controls";
    public const string Click = "click";
    public const string PointerClick = "pointerClick";
    public const string SetValue = "setValue";
    public const string SetTheme = "setTheme";
    public const string SendMidi = "sendMidi";
    public const string SimulateHits = "simulateHits";
    public const string MidiReplay = "midiReplay";
    public const string GetJudgements = "getJudgements";
    public const string ImportOpen = "importOpen";
    public const string ImportReview = "importReview";
    public const string ImportFinish = "importFinish";
    public const string Watch = "watch";
    public const string BackingAttach = "backingAttach";
}
