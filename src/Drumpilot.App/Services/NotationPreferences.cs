using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.Notation;

namespace Drumpilot.App.Services;

/// <summary>How far apart the bars of the play view's scroll mode are (#45): Compact fits more, Wide reads easier.</summary>
public enum ScrollSpeed
{
    Compact,
    Normal,
    Wide,
}

/// <summary>How notation is displayed in every view (editor, play view). Persisted in the settings.</summary>
public sealed partial class NotationPreferences : ObservableObject
{
    private readonly SettingsStore _store;

    public NotationPreferences(SettingsStore store)
    {
        _store = store;
        var settings = store.Load();
        _sticking = settings.Sticking;
        _playScroll = settings.PlayScroll;
        _scrollSpeed = settings.ScrollSpeed;
    }

    [ObservableProperty]
    private StickingPlacement _sticking;

    /// <summary>The play view scrolls one staff past a fixed play line instead of showing pages (#45).</summary>
    [ObservableProperty]
    private bool _playScroll;

    [ObservableProperty]
    private ScrollSpeed _scrollSpeed = ScrollSpeed.Normal;

    partial void OnStickingChanged(StickingPlacement value) => _store.Save(_store.Load() with { Sticking = value });

    partial void OnPlayScrollChanged(bool value) => _store.Save(_store.Load() with { PlayScroll = value });

    partial void OnScrollSpeedChanged(ScrollSpeed value) => _store.Save(_store.Load() with { ScrollSpeed = value });
}
