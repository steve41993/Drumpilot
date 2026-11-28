using System.Diagnostics;
using System.Text;
using Drumpilot.DevBridge;

namespace Drumpilot.Mcp;

/// <summary>Builds, starts and stops the Drumpilot Debug build and talks to its dev bridge.</summary>
public sealed class AppController(string repositoryRoot, BridgeClient bridge)
{
    private Process? _process;
    private string? _profileDirectory;

    public string RepositoryRoot { get; } = repositoryRoot;

    /// <summary>The clean test profile of the app this server started, while it runs (#69: the product tools then work on it).</summary>
    public string? ProfileDirectory => _process is { HasExited: false } ? _profileDirectory : null;
    public BridgeClient Bridge { get; } = bridge;

    public string AppProject => Path.Combine(RepositoryRoot, "src", "Drumpilot.App", "Drumpilot.App.csproj");
    public string AppExecutable => Path.Combine(RepositoryRoot, "src", "Drumpilot.App", "bin", "Debug", "net10.0", "Drumpilot.exe");

    /// <summary>Finds the repository (the folder containing Drumpilot.slnx) above the server's own location.</summary>
    public static AppController FromRepository(string startDirectory)
    {
        var dir = new DirectoryInfo(startDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Drumpilot.slnx")))
            dir = dir.Parent;
        return new AppController(dir?.FullName ?? "", new BridgeClient()); // #195: installed with the app, without a checkout
    }

    /// <summary>The server runs from a Drumpilot checkout (the dev tools need one; the installed server has none, #195).</summary>
    public bool HasRepository => RepositoryRoot.Length > 0;

    private void RequireRepository()
    {
        if (!HasRepository)
            throw new ModelContextProtocol.McpException("The dev tools need a Drumpilot checkout: this server was installed with the app.");
    }

    public async Task<string> BuildAsync(CancellationToken ct)
    {
        RequireRepository();
        var (exitCode, output) = await RunAsync("dotnet", ["build", AppProject, "-c", "Debug", "-nologo", "-v", "q"], ct);
        return exitCode == 0
            ? "Build succeeded."
            : throw new ModelContextProtocol.McpException($"Build failed (exit code {exitCode}):\n{output}");
    }

    public async Task<string> StartAsync(bool cleanProfile, bool silentAudio, CancellationToken ct)
    {
        if (await Bridge.IsAvailableAsync(TimeSpan.FromMilliseconds(300), ct))
            return "Drumpilot is already running.";
        RequireRepository();
        if (!File.Exists(AppExecutable))
            throw new ModelContextProtocol.McpException($"{AppExecutable} not found. Build first (app_start with build=true).");

        var start = new ProcessStartInfo(AppExecutable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(AppExecutable)! };
        if (cleanProfile)
        {
            _profileDirectory = Path.Combine(Path.GetTempPath(), "Drumpilot.McpProfile", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_profileDirectory);
            start.Environment["DRUMPILOT_DATA_DIR"] = _profileDirectory;
        }
        if (silentAudio)
            start.Environment["DRUMPILOT_SILENT_AUDIO"] = "1"; // the silent dev clock (#91)
        _process = Process.Start(start) ?? throw new ModelContextProtocol.McpException("Could not start Drumpilot.");

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (_process.HasExited)
                throw new ModelContextProtocol.McpException($"Drumpilot exited during start-up (exit code {_process.ExitCode}).");
            if (await Bridge.IsAvailableAsync(TimeSpan.FromMilliseconds(500), ct))
                return $"Drumpilot started (pid {_process.Id}, {(cleanProfile ? $"clean profile {_profileDirectory}" : "real profile")}{(silentAudio ? ", silent audio" : "")}) in {sw.ElapsedMilliseconds} ms.";
        }
        throw new TimeoutException("Drumpilot did not open its dev bridge within 30 s. Is it a Debug build?");
    }

    public async Task<string> StopAsync(CancellationToken ct)
    {
        var wasRunning = false;
        try
        {
            await Bridge.CallAsync(BridgeMethods.Shutdown, connectTimeout: TimeSpan.FromMilliseconds(500), ct: ct);
            wasRunning = true;
        }
        catch (BridgeUnavailableException)
        {
        }

        if (_process is { HasExited: false })
        {
            wasRunning = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await _process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        _process = null;
        if (_profileDirectory is not null && Directory.Exists(_profileDirectory))
        {
            try
            {
                Directory.Delete(_profileDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Leftover temp files are harmless.
            }
            _profileDirectory = null;
        }
        return wasRunning ? "Drumpilot stopped." : "Drumpilot was not running.";
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string file, IEnumerable<string> args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
            start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, output.ToString());
    }
}
