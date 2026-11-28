using Drumpilot.Core.Content;

namespace Drumpilot.App.Services;

/// <summary>
/// Puts the starter library (#56) into the database as the built-in book (#143): its courses with their exercises, which are bundled
/// (Courses page only, not in the library's list). The book is read-only and updated with the app.
/// </summary>
public static class StarterContent
{
    /// <summary>
    /// Once per <see cref="StarterLibrary.Version"/> (remembered in the settings), or when the built-in book is missing: a new profile
    /// gets the book at once; a profile with older content gets the new courses, and its starter exercises the new notes and texts (the
    /// progress stays). Starter courses from before books join the book.
    /// </summary>
    public static async Task InstallOnceAsync(LibraryService library, SettingsStore store)
    {
        if (store.Load().StarterLibraryVersion >= StarterLibrary.Version && (await library.BooksAsync()).Any(b => b.IsBuiltIn))
            return;
        await library.InstallBookAsync(StarterLibrary.Book, builtIn: true);
        store.Save(store.Load() with { StarterLibraryVersion = StarterLibrary.Version });
    }
}
