using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Tests;

/// <summary>A library in its own temporary database (created through the migrations, like in the app).</summary>
internal static class TestLibrary
{
    public static LibraryService Create(string? directory = null) =>
        new(Path.Combine(directory ?? Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N")), "drumpilot.db"));
}

/// <summary>Answers every question with <see cref="Answer"/> and records what was asked.</summary>
internal sealed class StubDialogs : IDialogs
{
    public DialogChoice Answer { get; set; } = DialogChoice.Cancel;
    public List<DialogRequest> Asked { get; } = [];

    public Task<DialogChoice> AskAsync(DialogRequest request)
    {
        Asked.Add(request);
        return Task.FromResult(Answer);
    }
}

internal static class Eventually
{
    /// <summary>
    /// Waits for a condition that background work (the library thread, playback starting) makes true. It returns as soon as the
    /// condition holds; the time limit only catches a hang, so it is generous: a loaded machine (all test projects at once) must not
    /// turn a slow start into a failure (#125). <paramref name="what"/> says what did not happen. A condition that throws while the
    /// background work is still changing what it reads (a list being refilled, #182) counts as not met yet; the last exception is
    /// reported if it never holds.
    /// </summary>
    public static async Task True(Func<bool> condition, string what = "Condition was not met in time.", int timeoutMs = 30_000)
    {
        var start = Environment.TickCount64;
        Exception? last = null;
        while (true)
        {
            try
            {
                if (condition())
                    return;
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or InvalidOperationException or NullReferenceException)
            {
                last = e;
            }
            if (Environment.TickCount64 - start > timeoutMs)
                throw new TimeoutException(what, last);
            await Task.Delay(5);
        }
    }

    /// <summary>Waits until <paramref name="read"/> gives a value (e.g. a row the library thread is still writing).</summary>
    public static async Task<T?> Value<T>(Func<Task<T?>> read, string what = "No value in time.", int timeoutMs = 30_000) where T : class
    {
        var start = Environment.TickCount64;
        while (true)
        {
            if (await read() is { } value)
                return value;
            if (Environment.TickCount64 - start > timeoutMs)
                throw new TimeoutException(what);
            await Task.Delay(5);
        }
    }
}

internal static class TempDirectory
{
    /// <summary>
    /// Deletes a test folder. Background library work (a refresh after the last change) may still hold the database for a moment,
    /// so this retries briefly and then leaves the folder to the temp cleanup.
    /// </summary>
    public static void Delete(string path)
    {
        for (var attempt = 0; attempt < 20 && Directory.Exists(path); attempt++)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
