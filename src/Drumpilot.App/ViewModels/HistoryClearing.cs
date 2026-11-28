using System.Globalization;
using System.Text;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// #210: clearing a song's or technique's practice history, in the library and for a course exercise: it asks first, saying what goes
/// (the runs, the best clean tempo and grade, the course progress) and what stays (the practice time of those days).
/// </summary>
public static class HistoryClearing
{
    private static readonly CompositeFormat MessageFormat = CompositeFormat.Parse(Strings.ClearHistoryMessage);

    /// <summary>The item has something to clear: runs, a best clean tempo or a grade.</summary>
    public static bool HasHistory(LibraryEntry? entry) =>
        entry is not null && (entry.Practice is { Runs: > 0 } || entry.BestCleanBpm is not null || entry.BestGrade is not null);

    /// <summary>Asks, then clears; true when it was cleared.</summary>
    public static async Task<bool> ClearAsync(IDialogs dialogs, LibraryService library, LibraryEntry entry)
    {
        var message = string.Format(CultureInfo.CurrentCulture, MessageFormat, entry.Title);
        if (await dialogs.AskAsync(new DialogRequest(Strings.ClearHistoryTitle, message, Strings.ClearHistoryConfirm, null, Strings.DialogCancel))
            != DialogChoice.Primary)
            return false;
        await library.ClearHistoryAsync(entry.Id);
        return true;
    }
}
