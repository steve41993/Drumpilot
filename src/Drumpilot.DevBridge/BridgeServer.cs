using System.IO.Pipes;
using System.Text.Json;

namespace Drumpilot.DevBridge;

/// <summary>Handles one request and returns its result; throw to report an error to the caller.</summary>
public delegate Task<JsonElement> BridgeHandler(BridgeRequest request, CancellationToken ct);

/// <summary>Named-pipe server inside the app. Accepts connections until disposed; each connection carries one request.</summary>
public sealed class BridgeServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly BridgeHandler _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public BridgeServer(BridgeHandler handler, string pipeName = BridgeProtocol.DefaultPipeName)
    {
        _handler = handler;
        _pipeName = pipeName;
        _loop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, BridgeProtocol.Options);
            try
            {
                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }
            _ = Task.Run(() => HandleConnectionAsync(pipe));
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe)
    {
        await using (pipe.ConfigureAwait(false))
        {
            BridgeResponse response;
            try
            {
                var request = await BridgeProtocol.ReadLineAsync<BridgeRequest>(pipe, _cts.Token).ConfigureAwait(false)
                              ?? throw new InvalidDataException("Empty request.");
                response = new BridgeResponse(true, await _handler(request, _cts.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                return;
            }
#pragma warning disable CA1031 // Every failure is reported back to the client instead of crashing the app.
            catch (Exception e)
#pragma warning restore CA1031
            {
                response = new BridgeResponse(false, Error: $"{e.GetType().Name}: {e.Message}");
            }

            try
            {
                await BridgeProtocol.WriteLineAsync(pipe, response, _cts.Token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Client went away.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        _cts.Dispose();
    }
}
