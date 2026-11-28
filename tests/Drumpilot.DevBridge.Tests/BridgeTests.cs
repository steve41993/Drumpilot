using System.Diagnostics;
using System.Text.Json;
using Drumpilot.Mcp;

namespace Drumpilot.DevBridge.Tests;

public sealed class BridgeTests : IAsyncDisposable
{
    // A unique pipe per test run, so tests never talk to a running Drumpilot.
    private readonly string _pipe = "Drumpilot.DevBridge.Tests." + Guid.NewGuid().ToString("N");
    private BridgeServer? _server;

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
            await _server.DisposeAsync();
    }

    private BridgeClient StartServer(BridgeHandler handler)
    {
        _server = new BridgeServer(handler, _pipe);
        return new BridgeClient(_pipe);
    }

    [Fact]
    public async Task Request_and_result_travel_over_the_pipe()
    {
        var client = StartServer((request, _) => Task.FromResult(BridgeProtocol.ToElement(new
        {
            Echo = request.Method,
            Value = request.Params!.Value.GetProperty("value").GetInt32() * 2,
        })));

        var result = await client.CallAsync("double", new { value = 21 }, ct: TestContext.Current.CancellationToken);

        result.GetProperty("echo").GetString().ShouldBe("double");
        result.GetProperty("value").GetInt32().ShouldBe(42);
    }

    [Fact]
    public async Task Handler_exceptions_become_bridge_errors()
    {
        var client = StartServer((request, _) => throw new ArgumentException($"Unknown method '{request.Method}'."));

        var error = await Should.ThrowAsync<BridgeErrorException>(() => client.CallAsync("nope", ct: TestContext.Current.CancellationToken));
        error.Message.ShouldContain("Unknown method 'nope'");
    }

    [Fact]
    public async Task Several_sequential_and_parallel_calls_are_served()
    {
        var calls = 0;
        var client = StartServer((_, _) => Task.FromResult(BridgeProtocol.ToElement(Interlocked.Increment(ref calls))));

        for (var i = 0; i < 5; i++)
            await client.CallAsync("seq", ct: TestContext.Current.CancellationToken);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.CallAsync("par", ct: TestContext.Current.CancellationToken)));

        calls.ShouldBe(15);
    }

    [Fact]
    public async Task Missing_app_is_reported_quickly()
    {
        var client = new BridgeClient(_pipe); // no server
        var sw = Stopwatch.StartNew();

        await Should.ThrowAsync<BridgeUnavailableException>(() =>
            client.CallAsync(BridgeMethods.Status, connectTimeout: TimeSpan.FromMilliseconds(300), ct: TestContext.Current.CancellationToken));
        (await client.IsAvailableAsync(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken)).ShouldBeFalse();
        sw.ElapsedMilliseconds.ShouldBeLessThan(10_000); // the timeouts are 0.5 s; this only tells "quickly" from the 30 s defaults, also under load (#125)
    }

    [Fact]
    public void Protocol_uses_camel_case_json()
    {
        var json = JsonSerializer.Serialize(new BridgeRequest("runCommand", BridgeProtocol.ToElement(new { Id = "navigate.3" })), BridgeProtocol.JsonOptions);
        json.ShouldBe("""{"method":"runCommand","params":{"id":"navigate.3"}}""");
    }

    [Fact]
    public void Repository_root_is_found_above_the_server()
    {
        var controller = AppController.FromRepository(AppContext.BaseDirectory);
        File.Exists(Path.Combine(controller.RepositoryRoot, "Drumpilot.slnx")).ShouldBeTrue();
        controller.AppExecutable.ShouldEndWith(Path.Combine("bin", "Debug", "net10.0", "Drumpilot.exe"));
    }
}
