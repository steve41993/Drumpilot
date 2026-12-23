using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.ViewModels;

/// <summary>A profile in the list; <see cref="Id"/> null is the built-in General MIDI profile.</summary>
public sealed record ProfileOption(int? Id, string Label);

/// <summary>One row of the mapping table: a pad, its notes and velocity range, and the last hit on it.</summary>
public sealed partial class PadRowViewModel : ObservableObject
{
    private readonly MappingViewModel _owner;

    public PadRowViewModel(MappingViewModel owner, MappedPad pad, bool isOptional = false)
    {
        _owner = owner;
        Pad = pad;
        IsOptional = isOptional;
        Instrument = NoteText.Instrument(pad.Instrument);
        Zone = ZoneText(pad);
    }

    public MappedPad Pad { get; }

    /// <summary>A voice beyond the editor's (#119); shown only when it has notes.</summary>
    public bool IsOptional { get; }

    public bool IsShown => !IsOptional || NoteList.Count > 0 || _owner.Voices?.Contains(Pad.Instrument) == true;

    internal void UpdateShown() => OnPropertyChanged(nameof(IsShown));

    /// <summary>The notes as chips (#118); empty while the text is invalid.</summary>
    public IReadOnlyList<int> NoteList => Notes.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(n => int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : -1).Where(v => v >= 0).ToList();

    /// <summary>The note being typed in the row's add box.</summary>
    [ObservableProperty]
    private string _newNote = "";

    [RelayCommand]
    private void RemoveNote(int note) => Notes = string.Join(" ", NoteList.Where(n => n != note));

    [RelayCommand]
    private void AddNote()
    {
        if (int.TryParse(NewNote.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var note) && note is >= 0 and <= 127 && !NoteList.Contains(note))
            Notes = string.Join(" ", NoteList.Append(note));
        NewNote = "";
    }
    public string Instrument { get; }

    /// <summary>"Snare · Rim", "Hi-hat": the row's name in the table (#118).</summary>
    public string Voice => Name(Pad);
    public string Zone { get; }

    /// <summary>The notes, e.g. "42 46"; committed when the box loses focus or Enter is pressed.</summary>
    [ObservableProperty]
    private string _notes = "";

    [ObservableProperty]
    private string _velocityMin = "1";

    [ObservableProperty]
    private string _velocityMax = "127";

    /// <summary>Raw velocity of the last hit on this pad, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastHit), nameof(LastValue), nameof(ShowLastHit), nameof(ShowNoHit))]
    private int? _lastVelocity;

    public bool HasLastHit => LastVelocity is not null;

    /// <summary>The learn wizard waits for this pad (row highlighted, "waiting…").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLastHit), nameof(ShowNoHit))]
    private bool _isLearning;

    public bool ShowLastHit => HasLastHit && !IsLearning;
    public bool ShowNoHit => !HasLastHit && !IsLearning;

    /// <summary>For the bar (a progress bar cannot show null).</summary>
    public double LastValue => LastVelocity ?? 0;

    private bool _filling;

    internal void Fill(PadMapping? mapping)
    {
        _filling = true;
        Notes = mapping is null ? "" : string.Join(" ", mapping.Notes);
        VelocityMin = (mapping?.VelocityMin ?? 1).ToString(CultureInfo.CurrentCulture);
        VelocityMax = (mapping?.VelocityMax ?? 127).ToString(CultureInfo.CurrentCulture);
        _filling = false;
    }

    partial void OnNotesChanged(string value)
    {
        OnPropertyChanged(nameof(NoteList));
        OnPropertyChanged(nameof(IsShown));
        Commit();
    }
    partial void OnVelocityMinChanged(string value) => Commit();
    partial void OnVelocityMaxChanged(string value) => Commit();

    private void Commit()
    {
        if (!_filling)
            _ = _owner.UpdateRowAsync(this);
    }

    /// <summary>"Snare · Head", "Kick" (no zone).</summary>
    public static string Name(MappedPad pad) => ZoneText(pad) is "—" ? NoteText.Instrument(pad.Instrument) : NoteText.Instrument(pad.Instrument) + " · " + ZoneText(pad);

    /// <summary>"Rim", "Cross-stick", "Bell" for the zone rows; "—" for a whole pad (all its zones, #118).</summary>
    public static string ZoneText(MappedPad pad)
    {
        var zone = pad.Zone switch
        {
            Core.Music.Zone.Rim => Strings.MidiZoneRim,
            Core.Music.Zone.CrossStick => Strings.MidiZoneCrossStick,
            Core.Music.Zone.Bell => Strings.MidiZoneBell,
            Core.Music.Zone.Edge => Strings.MidiZoneEdge,
            _ => null,
        };
        if (zone is null)
            return "—";
        zone = char.ToUpper(zone[0], CultureInfo.CurrentCulture) + zone[1..];
        return pad.Articulation.HasFlag(Articulation.Open) ? string.Format(CultureInfo.CurrentCulture, OpenFormat, zone) : zone;
    }

    private static readonly CompositeFormat OpenFormat = CompositeFormat.Parse(Strings.MappingZoneOpen);
}

/// <summary>
/// The "Mapping profile" card of mockup 08 (#25): the current input's profile (General MIDI or one of the user's), its pads with
/// notes and velocity range and the last hit on each, the hi-hat pedal threshold with the live pedal value, and copy, rename,
/// import / export (JSON), delete and reset to General MIDI. Editing the built-in profile stores a copy for this input.
/// The learn wizard (#26) fills the same table.
/// </summary>
public sealed partial class MappingViewModel : ObservableObject
{
    private static readonly CompositeFormat CustomNameFormat = CompositeFormat.Parse(Strings.MappingCustomName);
    private static readonly CompositeFormat CopyNameFormat = CompositeFormat.Parse(Strings.MappingCopyName);
    private static readonly CompositeFormat MovedFormat = CompositeFormat.Parse(Strings.MappingNoteMoved);
    private static readonly CompositeFormat InvalidNotesFormat = CompositeFormat.Parse(Strings.MappingInvalidNotes);
    private static readonly CompositeFormat ImportedFormat = CompositeFormat.Parse(Strings.MappingImported);
    private static readonly CompositeFormat FromPresetFormat = CompositeFormat.Parse(Strings.MappingFromPreset);
    private static readonly CompositeFormat PresetTipFormat = CompositeFormat.Parse(Strings.MappingPresetTip);
    private static readonly CompositeFormat ImportFailedFormat = CompositeFormat.Parse(Strings.MappingImportFailed);
    private static readonly CompositeFormat DeleteMessageFormat = CompositeFormat.Parse(Strings.MappingDeleteMessage);
    private static readonly CompositeFormat PedalFormat = CompositeFormat.Parse(Strings.MappingPedalLive);
    private static readonly CompositeFormat ThresholdFormat = CompositeFormat.Parse(Strings.MappingPedalThreshold);

    private readonly MidiService _midi;
    private bool _populating;

    public MappingViewModel(MidiService midi, Action<Action> post, KitVoicesViewModel? voices = null)
    {
        _midi = midi;
        Voices = voices;
        Rows = [.. MappingProfile.StandardPads.Select(p => new PadRowViewModel(this, p)), .. MappingProfile.OptionalPads.Select(p => new PadRowViewModel(this, p, isOptional: true))];
        if (voices is not null)
            voices.Changed += () =>
            {
                foreach (var row in Rows)
                    row.UpdateShown();
            };
        midi.ProfileChanged += () => _ = ShowProfileAsync();
        // #226: only the learn wizard reads the module's raw messages; the pedal's stream reaches the table as its latest position.
        midi.MessageReceived += message =>
        {
            if (_learner is not null && message.Kind is MidiMessageKind.NoteOn or MidiMessageKind.ControlChange)
                post(() => _ = LearnAsync(message));
        };
        var pedal = new LatestOnUi<KitEvent>(post, ShowLive);
        midi.KitEventReceived += e =>
        {
            if (e.Kind == KitEventKind.Pedal)
                pedal.Set(e);
            else if (e.Kind == KitEventKind.Hit)
                post(() => ShowLive(e));
        };
    }

    /// <summary>Tooltip of the learn buttons until the wizard exists.</summary>
    public static string LearnTip => Strings.LearnTip;

    /// <summary>Asked before a profile is deleted; null deletes without asking (tests).</summary>
    public IDialogs? Dialogs { get; set; }

    public IReadOnlyList<PadRowViewModel> Rows { get; }

    /// <summary>The kit's optional voices (#119): their rows are shown even without notes, and the Voices menu adds them.</summary>
    public KitVoicesViewModel? Voices { get; }

    /// <summary>Mapping presets for common drum modules (#76): each makes an editable profile for this input.</summary>
    public IReadOnlyList<PresetOption> Presets => _presets ??= MappingPresets.All.Select(p => new PresetOption(p.Name,
        string.Format(CultureInfo.CurrentCulture, PresetTipFormat, p.Modules), new AsyncRelayCommand(() => FromPresetAsync(p)))).ToList();

    private IReadOnlyList<PresetOption>? _presets;

    [ObservableProperty]
    private IReadOnlyList<ProfileOption> _profiles = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(RenameCommand), nameof(ResetToGeneralMidiCommand))]
    private ProfileOption? _selectedProfile;

    /// <summary>A stored profile is current (the built-in one cannot be renamed, deleted or reset).</summary>
    public bool IsCustom => SelectedProfile?.Id is not null;

    /// <summary>What just happened ("Note 38 moved from Snare · head") or what went wrong.</summary>
    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private string _renameText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThresholdText))]
    private double _hiHatOpenBelow = MappingProfile.GeneralMidi.HiHatOpenBelow;

    public string ThresholdText => string.Format(CultureInfo.CurrentCulture, ThresholdFormat, (int)HiHatOpenBelow);

    /// <summary>Live pedal position 0 (open) … 127 (closed).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PedalText))]
    private int _pedalValue;

    [ObservableProperty]
    private bool _pedalOpen;

    public string PedalText => string.Format(CultureInfo.CurrentCulture, PedalFormat, _midi.Profile.HiHatController, PedalValue);

    /// <summary>Lists the profiles and shows the current input's; called with the MIDI tab.</summary>
    public Task LoadAsync() => ShowProfileAsync();

    private async Task ShowProfileAsync()
    {
        var stored = await _midi.ListProfilesAsync();
        _populating = true;
        try
        {
            Profiles = [new ProfileOption(null, Strings.MappingGeneralMidi), .. stored.Select(p => new ProfileOption(p.Id, p.Profile.Name))];
            SelectedProfile = Profiles.First(p => p.Id == _midi.ProfileId);
            var profile = _midi.Profile;
            foreach (var row in Rows)
                row.Fill(profile.Pads.FirstOrDefault(p => p.Pad == row.Pad));
            HiHatOpenBelow = profile.HiHatOpenBelow;
            HalfOpenText = profile.JudgesHalfOpen
                ? string.Format(CultureInfo.CurrentCulture, HalfOpenBandFormat, profile.HiHatOpenBelow, profile.HiHatClosedFrom)
                : Strings.MappingHalfOpenOff;
            OnPropertyChanged(nameof(PedalText));
        }
        finally
        {
            _populating = false;
        }
    }

    partial void OnSelectedProfileChanged(ProfileOption? value)
    {
        IsRenaming = false;
        if (!_populating && value is not null && value.Id != _midi.ProfileId)
            _ = RunAsync(() => _midi.UseProfileAsync(value.Id));
    }

    partial void OnHiHatOpenBelowChanged(double value)
    {
        if (!_populating && (int)value != _midi.Profile.HiHatOpenBelow)
            _ = SaveAsync(_midi.Profile with { HiHatOpenBelow = (int)value });
    }

    /// <summary>Applies an edited row: notes another row had move here; invalid input is reported and not saved.</summary>
    internal async Task UpdateRowAsync(PadRowViewModel row)
    {
        if (!TryParseNotes(row.Notes, out var notes) || !TryParseVelocity(row.VelocityMin, out var min) || !TryParseVelocity(row.VelocityMax, out var max) || min >= max)
        {
            Status = string.Format(CultureInfo.CurrentCulture, InvalidNotesFormat, row.Instrument);
            HasError = true;
            return;
        }
        var profile = _midi.Profile;
        var current = profile.Pads.FirstOrDefault(p => p.Pad == row.Pad);
        if (current is not null && current.Notes.SequenceEqual(notes) && current.VelocityMin == min && current.VelocityMax == max)
            return;
        var moved = notes.Select(n => (Note: n, From: profile.Find(n))).Where(m => m.From is not null && m.From.Pad != row.Pad).ToList();
        await SaveAsync(profile.WithPad(new PadMapping(row.Pad, notes, min, max)));
        Status = moved.Count == 0 ? "" : string.Join(" ", moved.Select(m => string.Format(CultureInfo.CurrentCulture, MovedFormat, m.Note,
            PadRowViewModel.Name(m.From!.Pad))));
        HasError = false;
    }

    /// <summary>Saves an edited profile; the built-in one is copied for this input first ("Alesis 3 (custom)").</summary>
    private Task SaveAsync(MappingProfile profile)
    {
        if (_midi.ProfileId is null)
        {
            var device = _midi.DeviceKey.Length > 0 ? _midi.DeviceKey : Strings.MappingMyKit;
            profile = profile with { Name = UniqueName(string.Format(CultureInfo.CurrentCulture, CustomNameFormat, device)) };
        }
        return RunAsync(() => _midi.SaveProfileAsync(profile));
    }

    [RelayCommand]
    private Task DuplicateAsync() => RunAsync(() => _midi.SaveProfileAsync(
        _midi.Profile with { Name = UniqueName(string.Format(CultureInfo.CurrentCulture, CopyNameFormat, CurrentName())) }, asNew: true));

    [RelayCommand(CanExecute = nameof(IsCustom))]
    private void Rename()
    {
        RenameText = _midi.Profile.Name;
        IsRenaming = true;
    }

    [RelayCommand]
    private async Task CommitRenameAsync()
    {
        var name = RenameText.Trim();
        IsRenaming = false;
        if (name.Length > 0 && name != _midi.Profile.Name && _midi.ProfileId is not null)
            await RunAsync(() => _midi.SaveProfileAsync(_midi.Profile with { Name = name }));
    }

    [RelayCommand]
    private void CancelRename() => IsRenaming = false;

    [RelayCommand(CanExecute = nameof(IsCustom))]
    private async Task DeleteAsync()
    {
        if (_midi.ProfileId is not { } id)
            return;
        if (Dialogs is { } dialogs)
        {
            var choice = await dialogs.AskAsync(new DialogRequest(Strings.MappingDeleteTitle,
                string.Format(CultureInfo.CurrentCulture, DeleteMessageFormat, _midi.Profile.Name), Strings.MappingDelete, null, Strings.DialogCancel));
            if (choice != DialogChoice.Primary)
                return;
        }
        await RunAsync(() => _midi.DeleteProfileAsync(id));
    }

    /// <summary>Puts the General MIDI notes back into the current (stored) profile, keeping its name.</summary>
    [RelayCommand(CanExecute = nameof(IsCustom))]
    private Task ResetToGeneralMidiAsync() => RunAsync(() => _midi.SaveProfileAsync(MappingProfile.GeneralMidi with { Name = _midi.Profile.Name }));

    /// <summary>Stores a preset as a new profile for this input; it is untested on the module, so the status says so.</summary>
    public async Task FromPresetAsync(MappingPreset preset)
    {
        await RunAsync(() => _midi.SaveProfileAsync(preset.Profile with { Name = UniqueName(preset.Name) }, asNew: true));
        if (!HasError)
            Status = string.Format(CultureInfo.CurrentCulture, FromPresetFormat, _midi.Profile.Name, preset.Modules);
    }

    /// <summary>The current profile as JSON, for the export file.</summary>
    public string ExportJson() => MappingProfileJson.ToJson(_midi.Profile with { Name = CurrentName() });

    /// <summary>Stores an exported profile as a new one for this input.</summary>
    public async Task ImportJsonAsync(string json)
    {
        MappingProfile profile;
        try
        {
            profile = MappingProfileJson.FromJson(json);
        }
        catch (FormatException e)
        {
            Status = string.Format(CultureInfo.CurrentCulture, ImportFailedFormat, e.Message);
            HasError = true;
            return;
        }
        await RunAsync(() => _midi.SaveProfileAsync(profile with { Name = UniqueName(profile.Name) }, asNew: true));
        Status = string.Format(CultureInfo.CurrentCulture, ImportedFormat, _midi.Profile.Name);
    }

    /// <summary>A mapping file could not be read or written (#235).</summary>
    public void ShowFileError(Exception error)
    {
        Status = error.Message;
        HasError = true;
    }

    /// <summary>The file name offered for the export.</summary>
    public string ExportFileName => string.Concat(CurrentName().Split(Path.GetInvalidFileNameChars())) + ".json";

    private string CurrentName() => _midi.ProfileId is null ? Strings.MappingGeneralMidi : _midi.Profile.Name;

    private string UniqueName(string name)
    {
        var taken = Profiles.Select(p => p.Label).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var candidate = name;
        for (var n = 2; taken.Contains(candidate); n++)
            candidate = $"{name} {n}";
        return candidate;
    }

    // ---- Learn wizard (#26) ----

    private static readonly CompositeFormat LearnHitFormat = CompositeFormat.Parse(Strings.LearnHitNow);
    private static readonly CompositeFormat LearnStepFormat = CompositeFormat.Parse(Strings.LearnStep);
    private static readonly CompositeFormat LearnedFormat = CompositeFormat.Parse(Strings.LearnLearned);
    private static readonly CompositeFormat LearnHeardFormat = CompositeFormat.Parse(Strings.LearnNowHard);
    private static readonly CompositeFormat LearnSharedFormat = CompositeFormat.Parse(Strings.LearnShared);
    private static readonly CompositeFormat LearnPedalRangeFormat = CompositeFormat.Parse(Strings.LearnPedalRange);
    private static readonly CompositeFormat LearnPedalDoneFormat = CompositeFormat.Parse(Strings.LearnPedalDone);

    private MappingLearner? _learner;

    /// <summary>The wizard runs: the banner shows what to hit, hits are learned instead of only shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishPedalCommand))]
    private bool _isLearning;

    /// <summary>"Learn mode: hit TOM 2 · RIM now".</summary>
    [ObservableProperty]
    private string _learnTitle = "";

    /// <summary>"Step 9 of 32 · hit once softly and once hard to capture the velocity range".</summary>
    [ObservableProperty]
    private string _learnDetail = "";

    /// <summary>The current step is the hi-hat pedal (Done instead of Skip).</summary>
    [ObservableProperty]
    private bool _isPedalStep;

    [RelayCommand]
    private void LearnAll() => StartLearning(MappingLearner.AllPads());

    [RelayCommand]
    private void LearnRow(PadRowViewModel row) => StartLearning([new LearnStep(row.Pad)]);

    [RelayCommand]
    private void CalibratePedal() => StartLearning(LearnStep.PedalCalibration); // the range, then half-open (#77)

    /// <summary>Next (Enter / Space): learns what was hit on the current pad, or skips it if nothing was (#118).</summary>
    [RelayCommand]
    private async Task SkipLearnAsync()
    {
        if (_learner is not { } learner)
            return;
        var result = learner.Next();
        ShowStep();
        if (result.Kind == LearnResultKind.PadLearned)
            await ApplyLearnedAsync(result);
    }

    /// <summary>"Next" once the current pad was hit, otherwise "Skip".</summary>
    public string LearnNextLabel => _learner?.HitCount > 0 ? Strings.LearnNext : Strings.LearnSkip;

    private async Task ApplyLearnedAsync(LearnResult result)
    {
        var learned = result.Learned!;
        await SaveAsync(_midi.Profile.WithPad(learned));
        Status = result.SharedWith is { } shared
            ? string.Format(CultureInfo.CurrentCulture, LearnSharedFormat, PadName(learned.Pad), PadName(shared))
            : string.Format(CultureInfo.CurrentCulture, LearnedFormat, PadName(learned.Pad), string.Join(" ", learned.Notes),
                result.RangeKept ? Strings.LearnRangeKept : $"{learned.VelocityMin}–{learned.VelocityMax}");
        HasError = false;
    }

    [RelayCommand]
    private void StopLearn()
    {
        _learner = null;
        ShowStep();
    }

    [RelayCommand(CanExecute = nameof(CanFinishPedal))]
    private async Task FinishPedalAsync()
    {
        if (_learner is { CanFinishPosition: true, Current.Position: HiHatPedalState.Closed } closedLearner)
        {
            Status = string.Format(CultureInfo.CurrentCulture, LearnClosedDoneFormat, closedLearner.FinishClosed());
            ShowStep();
            return;
        }
        if (_learner is { CanFinishPosition: true } halfLearner)
        {
            // #77: the thresholds around the half-open position; too close to an end: no half-open band.
            var (halfOpenBelow, closedFrom) = halfLearner.FinishHalfOpen();
            await SaveAsync(_midi.Profile with { HiHatOpenBelow = halfOpenBelow, HiHatClosedFrom = closedFrom });
            Status = closedFrom is { } closed
                ? string.Format(CultureInfo.CurrentCulture, LearnHalfOpenDoneFormat, halfOpenBelow, closed)
                : Strings.LearnHalfOpenTooClose;
            ShowStep();
            return;
        }
        if (_learner is not { CanFinishPedal: true } learner)
            return;
        var (controller, openBelow) = learner.FinishPedal();
        await SaveAsync(_midi.Profile with { HiHatController = controller, HiHatOpenBelow = openBelow });
        Status = string.Format(CultureInfo.CurrentCulture, LearnPedalDoneFormat, controller, openBelow);
        ShowStep();
    }

    private bool CanFinishPedal() => _learner is { } learner && (learner.CanFinishPedal || learner.CanFinishPosition);

    private static readonly CompositeFormat LearnHalfOpenDoneFormat = CompositeFormat.Parse(Strings.LearnHalfOpenDone);
    private static readonly CompositeFormat LearnClosedDoneFormat = CompositeFormat.Parse(Strings.LearnClosedDone);
    private static readonly CompositeFormat LearnHalfOpenHeardFormat = CompositeFormat.Parse(Strings.LearnHalfOpenHeard);
    private static readonly CompositeFormat HalfOpenBandFormat = CompositeFormat.Parse(Strings.MappingHalfOpenBand);

    /// <summary>The half-open band of the pedal (#77), or that it is not calibrated.</summary>
    [ObservableProperty]
    private string _halfOpenText = Strings.MappingHalfOpenOff;

    private void StartLearning(IReadOnlyList<LearnStep> steps)
    {
        if (_midi.OpenPort is null)
        {
            Status = Strings.LearnNoInput;
            HasError = true;
            return;
        }
        var profile = _midi.Profile;
        _learner = new MappingLearner(steps, profile.HiHatController, profile.HiHatOpenBelow,
            note => profile.Map(note)?.Instrument == Drumpilot.Core.Music.DrumInstrument.HiHat);
        Status = "";
        HasError = false;
        ShowStep();
    }

    private async Task LearnAsync(MidiMessage message)
    {
        if (_learner is not { } learner)
            return;
        var result = learner.Read(message);
        switch (result.Kind)
        {
            case LearnResultKind.Heard when learner.Current is { IsPosition: true }:
                LearnDetail = StepDetail(learner, string.Format(CultureInfo.CurrentCulture, LearnHalfOpenHeardFormat, learner.PositionValues.Count,
                    learner.PositionValues[^1]));
                FinishPedalCommand.NotifyCanExecuteChanged();
                break;
            case LearnResultKind.Heard:
                LearnDetail = StepDetail(learner, string.Format(CultureInfo.CurrentCulture, LearnHeardFormat, string.Join(" ", learner.HeardNotes)));
                OnPropertyChanged(nameof(LearnNextLabel));
                break;
            case LearnResultKind.PedalMoved:
                if (learner.PedalRange is { } range)
                    LearnDetail = string.Format(CultureInfo.CurrentCulture, LearnPedalRangeFormat, range.Controller, range.Min, range.Max);
                FinishPedalCommand.NotifyCanExecuteChanged();
                break;
        }
    }

    // Shows the current step in the banner and the table, or ends the wizard.
    private void ShowStep()
    {
        var step = _learner?.Current;
        if (step is null)
            _learner = null;
        IsLearning = step is not null;
        IsPedalStep = step is { IsPedal: true } or { IsPosition: true };
        foreach (var row in Rows)
            row.IsLearning = step?.Pad is { } pad && row.Pad == pad;
        if (step is null)
            return;
        LearnTitle = step.Pad is { } p
            ? string.Format(CultureInfo.CurrentCulture, LearnHitFormat, PadName(p).ToUpper(CultureInfo.CurrentCulture))
            : step.IsHalfOpen ? Strings.LearnHalfOpenTitle : step.IsPosition ? Strings.LearnClosedTitle : Strings.LearnPedalTitle;
        LearnDetail = StepDetail(_learner!, step.IsHalfOpen ? Strings.LearnHalfOpenHint : step.IsPosition ? Strings.LearnClosedHint
            : step.IsPedal ? Strings.LearnPedalHint : Strings.LearnSoftHard);
        OnPropertyChanged(nameof(LearnNextLabel));
        FinishPedalCommand.NotifyCanExecuteChanged();
    }

    private static string StepDetail(MappingLearner learner, string hint) =>
        string.Format(CultureInfo.CurrentCulture, LearnStepFormat, learner.Index + 1, learner.Steps.Count, hint);

    private static string PadName(MappedPad pad) => PadRowViewModel.Name(pad);

    private void ShowLive(KitEvent e)
    {
        if (e.Kind == KitEventKind.Pedal)
        {
            PedalValue = e.Raw;
            PedalOpen = e.HiHatOpen;
            return;
        }
        foreach (var row in Rows.Where(r => r.Pad == e.Pad))
            row.LastVelocity = e.Raw;
    }

    private async Task RunAsync(Func<Task> action)
    {
        HasError = false;
        Status = "";
        await action();
    }

    private static bool TryParseNotes(string text, out List<int> notes)
    {
        notes = [];
        foreach (var part in text.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var note) || note is < 0 or > 127)
                return false;
            if (!notes.Contains(note))
                notes.Add(note);
        }
        return true;
    }

    private static bool TryParseVelocity(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value is >= 1 and <= 127;
}

/// <summary>A mapping preset in the "New from preset" menu.</summary>
public sealed record PresetOption(string Name, string Tip, IAsyncRelayCommand Command);
