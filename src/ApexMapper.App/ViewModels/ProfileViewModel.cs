using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using ApexMapper.App.Model;
using ApexMapper.App.Mvvm;
using ApexMapper.App.Storage;
using ApexMapper.Core.Bindings;
using ApexMapper.Core.Calibration;
using ApexMapper.Core.Keys;
using ApexMapper.Core.Profiles;
using ApexMapper.Core.Sensors;
using ApexMapper.Windows.Input;
using ApexMapper.Windows.Session;

namespace ApexMapper.App.ViewModels;

/// <summary>One profile in the list.</summary>
/// <param name="Problem">Why the file could not be used, or what was done about it; null when it loaded cleanly.</param>
public sealed record ProfileItem(string Id, string Name, string? Problem)
{
    /// <summary>What a screen reader says for the item.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// The Profile page. The chosen profile is the active one, the one Start maps, and the
/// editor works on a copy of it until Save. One binding is open at a time, the
/// <see cref="SelectedRow"/>. Saving the active profile while a session
/// runs stops the session when the saved text differs from what the session compiled;
/// resetting or deleting it does too (E8). Keys are captured from Raw Input, which gives
/// the exact scan code; a reserved key, one the hook reports differently, and one another
/// binding uses are refused (B6). The preview draws the chosen binding's response and,
/// from the live sensor, where its key is right now, in counts as well as depth (A18).
/// </summary>
public sealed class ProfileViewModel : ObservableObject
{
    // The plot scales these coordinates to the editor's width.
    public const double PreviewWidth = 440;
    public const double PreviewHeight = 160;
    private const ushort Escape = 0x01;

    /// <summary>
    /// Presses stamped this soon after a capture begins are not for it. Enter clicks a
    /// focused button on its key down, and that press reaches Raw Input at about the
    /// moment the capture starts.
    /// </summary>
    public static readonly long CaptureArmTicks = Stopwatch.Frequency / 10;

    private readonly AppServices _services;
    private readonly Workspace _workspace;
    private readonly ushort[] _raw = new ushort[SensorProtocol.SensorCount];
    private IReadOnlyList<ProfileItem> _profiles = [];
    private ProfileItem? _selected;
    private Profile? _saved;
    private string _name = "";
    private BindingRowViewModel? _selectedRow;
    private bool _dirty;
    private Notice? _message;
    private Capture? _capture;
    private Notice? _prompt;
    private bool _busy;
    private readonly HashSet<ScanCode> _held = [];
    private bool _isOpen;
    private PointCollection _curve = [];
    private string? _previewText;
    private Notice? _previewNote;
    private Reading? _reading;
    private string? _remembered;

    /// <summary>What the next key press is for, and the stamp a press must be at or after. <see cref="Row"/> is null while adding a binding.</summary>
    private sealed record Capture(BindingRowViewModel? Row, bool Negative, bool Axis, ScanCode? First = null, long From = 0);

    public ProfileViewModel(AppServices services, Workspace workspace, string? remembered)
    {
        _services = services;
        _workspace = workspace;
        Save = new Command(() => Background.Run(SaveAsync()), () => CanEdit && _dirty);
        Discard = new Command(DiscardEdits, () => _dirty && !_busy);
        New = new Command(CreateProfile, () => CanSwitch);
        Delete = new Command(() => Background.Run(DeleteAsync()), () => _selected is { Id: not DefaultProfiles.ForzaId } && !_dirty && !_busy && _capture is null);
        Reset = new Command(() => Background.Run(ResetAsync()), () => _selected is not null && !_dirty && !_busy && _capture is null);
        AddKey = new Command(() => BeginCapture(new Capture(null, false, false)), () => CanEdit && NextKeyTarget() is not null);
        AddAxis = new Command(() => BeginCapture(new Capture(null, true, true)), () => CanEdit && NextAxisTarget() is not null);
        Remove = new Command(RemoveRow, () => CanEdit && _selectedRow is not null);
        CaptureKey = new Command(() => BeginCapture(new Capture(_selectedRow, false, _selectedRow!.IsAxis)), () => CanEdit && _selectedRow is not null);
        CaptureNegativeKey = new Command(() => BeginCapture(new Capture(_selectedRow, true, true)), () => CanEdit && _selectedRow is { IsAxis: true });
        CancelCapture = new Command(() =>
        {
            EndCapture(null);
            SelectedRow ??= Rows.FirstOrDefault();
        }, () => _capture is not null);
        Rows.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<BindingRowViewModel>() ?? [])
            {
                row.PropertyChanged += OnRowState;
            }
        };
        _workspace.PropertyChanged += OnWorkspaceChanged;
        _remembered = remembered;
        Reload(remembered ?? DefaultProfiles.ForzaId, byUser: false);
    }

    public IReadOnlyList<ProfileItem> Profiles
    {
        get => _profiles;
        private set => Set(ref _profiles, value);
    }

    /// <summary>The active profile. Switching waits for unsaved edits and for the session to stop. A null from the view is ignored.</summary>
    public ProfileItem? Selected
    {
        get => _selected;
        set
        {
            if (value is null || value.Id == _selected?.Id || !CanSwitch)
            {
                Raise(nameof(Selected));
                return;
            }
            Reload(value.Id);
        }
    }

    public bool CanSwitch => !_dirty && !_workspace.SessionActive && _capture is null && !_busy;

    /// <summary>What stops the profile list and New profile, or null.</summary>
    private string? SwitchBlocker => _workspace.SessionActive && _dirty ? "Stop mapping and save or discard"
        : _workspace.SessionActive ? "Stop mapping"
        : _dirty ? "Save or discard"
        : _capture is not null ? "Finish or cancel key capture"
        : null;

    /// <summary>Why the profile list is locked, or null.</summary>
    public string? SwitchHint => SwitchBlocker is { } blocker ? $"{blocker} to switch profiles" : null;

    // The game hint on Home already covers both pickers while mapping.
    public string? HomeHint => _dirty ? "Save or discard to switch profiles" : null;

    public string NewHint => SwitchBlocker is { } blocker ? $"{blocker} to create a profile" : "Create a profile with default bindings";

    public string ResetHint => _dirty ? "Save or discard to reset bindings"
        : _capture is not null ? "Finish or cancel key capture to reset bindings"
        : "Restore all default bindings";

    public string DeleteHint => _dirty ? "Save or discard to delete the profile"
        : _capture is not null ? "Finish or cancel key capture to delete the profile"
        : "Delete this profile";

    /// <summary>The Forza profile can't be deleted, so it shows no Delete button.</summary>
    public bool CanDelete => _selected is { Id: not DefaultProfiles.ForzaId };

    /// <summary>The chosen profile loaded and can be edited: no key capture, and no save waiting for the session to stop.</summary>
    public bool CanEdit => _saved is not null && _capture is null && !_busy;

    /// <summary>Warn before saving a profile that differs from the one in use.</summary>
    public Notice? SaveWarning => _dirty && _workspace.RunningProfileText is { } running && ProfileJson.Serialize(BuildProfile()) != running
        ? new(Severity.Warning, "Saving stops mapping", "Press Start on Home to resume")
        : null;

    // A one-line error replaces the hint so correcting a slider doesn't move the editor.
    public string? ToolbarHint => Message switch
    {
        { Detail: null } message => message.Title,
        null when SaveWarning is null => SwitchHint,
        _ => null,
    };

    public Notice? Problem => _selected?.Problem is { } problem ? new(Severity.Warning, "Profile file problem", Wording.Hint(problem)) : null;

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value))
            {
                MarkDirty();
            }
        }
    }

    public ObservableCollection<BindingRowViewModel> Rows { get; } = [];

    /// <summary>The open binding, or null. Opening another one stops waiting for a key.</summary>
    public BindingRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!Set(ref _selectedRow, value))
            {
                return;
            }
            if (_capture is not null)
            {
                EndCapture(null);
            }
            foreach (var row in Rows)
            {
                row.IsExpanded = row == value;
            }
            Preview = null;
            PreviewText = null;
            PreviewNote = null;
            RefreshCommands();
            UpdateCurve();
            WantSensor();
        }
    }

    public bool IsDirty => _dirty;

    /// <summary>Why a save, delete or reset failed, or what is wrong with the edits.</summary>
    public Notice? Message
    {
        get => _message;
        private set
        {
            if (Set(ref _message, value))
            {
                Raise(nameof(ToolbarHint));
            }
        }
    }

    /// <summary>While capturing: which key to press, or why the last one was refused.</summary>
    public Notice? Prompt
    {
        get => _prompt;
        private set => Set(ref _prompt, value);
    }

    public bool IsCapturing => _capture is not null;

    /// <summary>Waiting for the key of a new binding, whose prompt shows under the add buttons.</summary>
    public bool IsAdding => _capture is { Row: null };

    /// <summary>Only the visible page needs a selection and a live preview.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (Set(ref _isOpen, value))
            {
                if (value && !IsAdding)
                {
                    SelectedRow ??= Rows.FirstOrDefault();
                }
                WantSensor();
            }
        }
    }

    /// <summary>The chosen binding's response, depth across and output up, in a <see cref="PreviewWidth"/> by <see cref="PreviewHeight"/> box.</summary>
    public PointCollection Curve
    {
        get => _curve;
        private set => Set(ref _curve, value);
    }

    public readonly record struct Reading(float Depth, float Output);

    public Reading? Preview
    {
        get => _reading;
        private set
        {
            if (Set(ref _reading, value))
            {
                Raise(nameof(Marker));
            }
        }
    }

    public Point? Marker => Preview is { } reading ? new Point(reading.Depth * PreviewWidth, (1 - reading.Output) * PreviewHeight) : null;

    /// <summary>The key's reading under the graph, which changes too often to be read out as it changes.</summary>
    public string? PreviewText
    {
        get => _previewText;
        private set => Set(ref _previewText, value);
    }

    /// <summary>Why the graph shows no reading, or what to do about it: mapping runs, no readings yet, or the key needs calibrating.</summary>
    public Notice? PreviewNote
    {
        get => _previewNote;
        private set => Set(ref _previewNote, value);
    }

    public Command Save { get; }

    public Command Discard { get; }

    public Command New { get; }

    public Command Delete { get; }

    public Command Reset { get; }

    public Command AddKey { get; }

    public Command AddAxis { get; }

    public Command Remove { get; }

    /// <summary>Captures the key of the chosen binding, or the positive key of an axis.</summary>
    public Command CaptureKey { get; }

    public Command CaptureNegativeKey { get; }

    /// <summary>Stops waiting for a key: the card's button, and the window when it loses focus, since Raw Input keeps seeing keys typed elsewhere.</summary>
    public Command CancelCapture { get; }

    /// <summary>Forgets every key held, for when a key-up may have gone missing: see <see cref="MainViewModel.OnActivated"/>.</summary>
    public void ForgetHeldKeys() => _held.Clear();

    /// <summary>
    /// A key event from Raw Input, drained on the UI thread. Every event keeps track of
    /// which keys are down, so an auto-repeat is never taken for a new press. While
    /// capturing, the first new press stamped after the capture began is the key.
    /// </summary>
    public void OnKey(in RawKeyEvent key)
    {
        if (key.Device == 0)
        {
            return;
        }
        if (!key.Down)
        {
            _held.Remove(key.Code);
            return;
        }
        if (!_held.Add(key.Code) || _capture is not { } capture || key.Ticks < capture.From)
        {
            return;
        }
        if (key.Code.Value == Escape)
        {
            CancelCapture.Execute(null);
            return;
        }
        if (Refusal(capture, key.Code) is { } refusal)
        {
            Prompt = refusal;
            return;
        }
        if (capture.Row is { } row)
        {
            if (capture.Negative)
            {
                row.NegativeKey = key.Code;
            }
            else
            {
                row.Key = key.Code;
            }
            EndCapture(null);
        }
        else if (capture.Axis && capture.First is null)
        {
            _capture = capture with { First = key.Code };
            Prompt = new(Severity.Info, Ask(_capture), "Esc cancels");
        }
        else
        {
            EndCapture(capture.Axis ? NewAxisRow(capture.First!.Value, key.Code) : NewKeyRow(key.Code));
        }
    }

    /// <summary>Moves the preview marker. Called by the window's timer.</summary>
    public void Tick()
    {
        if (!PreviewWanted || _selectedRow is not { ShapesOutput: true } row)
        {
            return;
        }
        if (!_services.Sensor.TryRead(_raw))
        {
            Preview = null;
            PreviewText = null;
            PreviewNote = _workspace.Board is not { } board ? new(Severity.Info, "Connect and select your Apex Pro for live readings")
                : board.Firmware.Version is null ? new(Severity.Error, "Firmware unreadable", "Reconnect the keyboard for live readings")
                : board.Unsupported ? new(Severity.Warning, "This model doesn't support live readings")
                : !board.CanReadSensors ? new(Severity.Info, "Run the sensor check under Keyboard for live readings")
                : _services.Sensor.Problem is { } problem ? new(Severity.Error, "Lost sensor readings", Wording.Hint(problem))
                : new(Severity.Info, "Waiting for sensor readings");
            return;
        }
        // The marker follows the deepest calibrated key; the others are named in the note.
        (ScanCode Key, float Depth, int Raw)? deepest = null;
        List<string> uncalibrated = [], noSensor = [], counts = [];
        foreach (var key in row.IsAxis ? new[] { row.NegativeKey, row.Key } : [row.Key])
        {
            var keyName = _services.KeyName(key);
            if (_workspace.Calibration?.Keys.TryGetValue(key, out var calibration) == true)
            {
                var raw = _raw[calibration.SensorIndex];
                var depth = Normalizer.Depth(calibration, raw);
                if (deepest is null || depth > deepest.Value.Depth)
                {
                    deepest = (key, depth, raw);
                }
            }
            else if (_workspace.Map.TryGetSensorIndex(key, out var index))
            {
                uncalibrated.Add(keyName);
                counts.Add($"{keyName}: {_raw[index]} counts");
            }
            else
            {
                noSensor.Add(keyName);
            }
        }
        var calibrate = uncalibrated.Count == 0 ? null : $"Calibrate {Wording.List(uncalibrated)} to see key depth";
        PreviewNote = noSensor.Count switch
        {
            0 => calibrate is null ? null : new(Severity.Info, calibrate),
            1 => new(Severity.Info, $"{noSensor[0]} has no sensor", calibrate is null ? "It works as an on/off key" : $"It works as an on/off key. {calibrate}."),
            _ => new(Severity.Info, $"{Wording.List(noSensor)} have no sensors", "Both work as on/off keys"),
        };
        if (deepest is not { } shown)
        {
            Preview = null;
            PreviewText = counts.Count == 0 ? null : string.Join(", ", counts);
            return;
        }
        var name = _services.KeyName(shown.Key);
        var output = row.CurrentResponse.Map(shown.Depth);
        Preview = new Reading(shown.Depth, output);
        PreviewText = $"{name}: {shown.Depth:P0} pressed, {row.OutputName.ToLowerInvariant()} {output:P0}";
    }

    private bool PreviewWanted => _isOpen && _selectedRow is { ShapesOutput: true, IsCustom: true } && !_workspace.SessionActive;

    private static readonly Notice MappingNote = new(Severity.Info, "Stop mapping for live readings");

    /// <summary>Reads the keyboard only while the preview shows. While it runs, <see cref="Tick"/> keeps the note, so an edit does not blank it.</summary>
    private void WantSensor()
    {
        _services.Sensor.Want(this, PreviewWanted);
        if (!PreviewWanted)
        {
            Preview = null;
            PreviewText = null;
            // Mapping has the keyboard, so the preview waits for it to stop.
            PreviewNote = _isOpen && _selectedRow is { ShapesOutput: true, IsCustom: true } && _workspace.SessionActive ? MappingNote : null;
        }
        else if (PreviewNote == MappingNote)
        {
            PreviewNote = null;
        }
    }

    /// <summary>Lists the profiles again and makes <paramref name="id"/> the active one, falling back to Forza.</summary>
    private void Reload(string id, bool byUser = true)
    {
        var entries = _services.Profiles.List();
        Profiles = [.. entries.Select(e => new ProfileItem(e.Id, e.Profile?.Name ?? e.Id, e.Problem))];
        var entry = entries.FirstOrDefault(e => e.Id == id) ?? entries[0];
        _selected = Profiles.First(p => p.Id == entry.Id);
        Raise(nameof(Selected));
        Raise(nameof(Problem));
        Raise(nameof(CanDelete));
        if (entry.Id != _remembered)
        {
            _remembered = entry.Id;
            _workspace.Remember(_services.Settings, s => s with { ActiveProfile = entry.Id }, byUser);
        }
        _saved = entry.Profile;
        _workspace.ActiveProfile = entry.Profile;
        LoadEditor();
    }

    /// <summary>Puts the saved profile in the editor, axes first since they are what most profiles are for.</summary>
    private void LoadEditor()
    {
        if (_capture is not null)
        {
            EndCapture(null);
        }
        _name = _saved?.Name ?? "";
        Raise(nameof(Name));
        var target = _selectedRow?.Target;
        Rows.Clear();
        if (_saved is not null)
        {
            foreach (var axis in _saved.Axes)
            {
                Rows.Add(BindingRowViewModel.From(axis, _services.KeyName, OnRowChanged));
            }
            foreach (var key in _saved.Keys)
            {
                Rows.Add(BindingRowViewModel.From(key, _services.KeyName, OnRowChanged));
            }
        }
        SelectedRow = IsOpen ? Rows.FirstOrDefault(row => row.Target == target) ?? Rows.FirstOrDefault() : null;
        SetDirty(false);
        Message = null;
    }

    private Profile BuildProfile() => new(
        _selected!.Id,
        _name.Trim(),
        [.. Rows.Where(r => !r.IsAxis).Select(r => r.ToKeyBinding())],
        [.. Rows.Where(r => r.IsAxis).Select(r => r.ToAxisBinding())]);

    internal async Task SaveAsync()
    {
        var profile = BuildProfile();
        if (EditProblem() is { } problem)
        {
            Message = problem;
            return;
        }
        if (profile.Validate() is { } invalid)
        {
            Message = new(Severity.Error, "Invalid profile", Wording.Hint(invalid));
            return;
        }
        try
        {
            _services.Profiles.Save(profile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Message = new(Severity.Error, "Couldn't save this profile", Wording.Hint(e.Message));
            return;
        }
        _services.Log($"Profile \"{profile.Id}\" saved.");
        await StopIfTheRunningProfileChanged(ProfileJson.Serialize(profile));
        Reload(profile.Id);
    }

    internal async Task DeleteAsync()
    {
        var item = _selected!;
        if (!await _services.Dialogs.ConfirmAsync("Delete profile", $"Delete \"{item.Name}\"? This is permanent.{StopsMapping()}", "Delete"))
        {
            return;
        }
        await StopIfTheRunningProfileChanged(null);
        try
        {
            _services.Profiles.Delete(item.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = new(Severity.Error, "Couldn't delete this profile", Wording.Hint(e.Message));
            return;
        }
        _services.Log($"Profile \"{item.Id}\" deleted.");
        Reload(DefaultProfiles.ForzaId);
    }

    internal async Task ResetAsync()
    {
        var item = _selected!;
        var forza = DefaultProfiles.Forza().Name;
        var renamed = item.Id == DefaultProfiles.ForzaId && item.Name != forza ? $"\nThis restores the name {forza}." : "";
        if (!await _services.Dialogs.ConfirmAsync("Reset bindings", $"Reset keys, controller inputs and Custom settings in \"{item.Name}\"?\nThis saves the defaults immediately.{renamed}{StopsMapping()}", "Reset"))
        {
            return;
        }
        Profile reset;
        try
        {
            (reset, _) = _services.Profiles.Reset(item.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = new(Severity.Error, "Couldn't reset this profile", Wording.Hint(e.Message));
            return;
        }
        _services.Log($"Profile \"{item.Id}\" reset.");
        await StopIfTheRunningProfileChanged(ProfileJson.Serialize(reset));
        Reload(item.Id);
    }

    /// <summary>
    /// E8: a running session stops when the active profile it compiled is no longer what
    /// is saved. Null text means the profile is going away. The editor holds still until
    /// the session has stopped, since the reload after would drop anything typed meanwhile.
    /// </summary>
    private async Task StopIfTheRunningProfileChanged(string? savedText)
    {
        if (_workspace.RunningProfileText is not { } running || savedText == running)
        {
            return;
        }
        SetBusy(true);
        try
        {
            await _services.Session.StopAsync(EndReason.ProfileEdited);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private string StopsMapping() => _workspace.RunningProfileText is null ? "" : " This stops mapping.";

    /// <summary>What the edits would save wrongly, in the card's words. The profile's own check backs this up.</summary>
    private Notice? EditProblem()
    {
        if (string.IsNullOrWhiteSpace(_name))
        {
            return new(Severity.Error, "Enter a profile name");
        }
        if (Rows.GroupBy(r => r.Target).FirstOrDefault(g => g.Count() > 1) is { } shared)
        {
            return new(Severity.Error, $"{BindingRowViewModel.NameOf(shared.Key)} is bound to {Wording.List([.. shared.Select(r => $"\"{r.KeysText}\"")])}", "Change one binding");
        }
        if (Rows.FirstOrDefault(r => r.DeadzoneProblem is not null) is { } row)
        {
            return new(Severity.Error, $"Fix {row.KeysText} to save");
        }
        return null;
    }

    /// <summary>The key the capture waits for, as its prompt asks for it.</summary>
    private string Ask(Capture capture) => capture switch
    {
        { Row: null, Axis: true, First: null } => $"Press the key for {BindingRowViewModel.DirectionsOf(NextAxisTarget()!.Value).Negative}",
        { Row: null, Axis: true } => $"Press the key for {BindingRowViewModel.DirectionsOf(NextAxisTarget()!.Value).Positive}",
        { Row: null } => "Press the key to add",
        { Row: { } open, Negative: true } => $"Press the key for {BindingRowViewModel.DirectionsOf(open.Target).Negative}",
        { Row: { } open, Axis: true } => $"Press the key for {BindingRowViewModel.DirectionsOf(open.Target).Positive}",
        _ => "Press the new key",
    };

    /// <summary>Why a key cannot be taken for this capture, or null.</summary>
    private Notice? Refusal(Capture capture, ScanCode key)
    {
        var again = $"{Ask(capture)}. Esc cancels.";
        var name = _services.KeyName(key);
        if (key.IsReserved)
        {
            return new(Severity.Warning, "Ctrl, Alt, Windows and F12 cannot be mapped", again);
        }
        if (!key.IsBindable)
        {
            return new(Severity.Warning, $"{name} cannot be mapped", "Key blocking is unreliable. " + again);
        }
        var otherDirection = capture.Row is { IsAxis: true } axis ? (capture.Negative ? axis.Key : axis.NegativeKey) : capture.First;
        if (otherDirection == key)
        {
            return new(Severity.Warning, "The two directions need different keys", again);
        }
        if (Rows.FirstOrDefault(r => r != capture.Row && r.Uses(key)) is { } other)
        {
            return new(Severity.Warning, $"{name} is already bound to {other.TargetText}", again);
        }
        return null;
    }

    private void CreateProfile()
    {
        var taken = _profiles.Select(p => p.Id).ToHashSet();
        var number = 2;
        while (taken.Contains($"profile-{number}"))
        {
            number++;
        }
        var profile = DefaultProfiles.Forza() with { Id = $"profile-{number}", Name = $"Profile {number}" };
        try
        {
            _services.Profiles.Save(profile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = new(Severity.Error, "Couldn't create this profile", Wording.Hint(e.Message));
            return;
        }
        Reload(profile.Id);
    }

    private void DiscardEdits() => LoadEditor();

    private void RemoveRow()
    {
        var index = Rows.IndexOf(_selectedRow!);
        Rows.RemoveAt(index);
        SelectedRow = Rows.ElementAtOrDefault(index) ?? Rows.LastOrDefault();
        MarkDirty();
    }

    private BindingRowViewModel NewKeyRow(ScanCode key)
    {
        return BindingRowViewModel.From(new KeyBinding(key, NextKeyTarget()!.Value, Core.Response.Response.Default, 0f, 0f), _services.KeyName, OnRowChanged);
    }

    /// <summary>The stick axis a new stick binding gets: the first one no binding uses, or null when all four have one.</summary>
    private PadTarget? NextAxisTarget() => NextFree(BindingRowViewModel.AxisTargets);

    /// <summary>The button or trigger a new key binding gets, or null when every one has a binding.</summary>
    private PadTarget? NextKeyTarget() => NextFree(BindingRowViewModel.KeyTargets);

    private PadTarget? NextFree(IReadOnlyList<Option<PadTarget>> targets)
    {
        var used = Rows.Select(r => r.Target).ToHashSet();
        return targets.Select(t => (PadTarget?)t.Value).FirstOrDefault(t => !used.Contains(t!.Value));
    }

    /// <summary>The add buttons' hints, which say why one is off.</summary>
    public string AddKeyHint => NextKeyTarget() is null ? "All buttons and triggers are bound. Select one to reassign." : "Bind a key to a button or trigger";

    public string AddAxisHint => NextAxisTarget() is null ? "All stick directions are bound. Select one to reassign." : "Bind two keys to opposite stick directions";

    private BindingRowViewModel NewAxisRow(ScanCode negative, ScanCode positive)
    {
        return BindingRowViewModel.From(
            new AxisBinding(negative, positive, NextAxisTarget()!.Value, Core.Response.Response.Default, 0f, 0f, ConflictRule.LastInputWins, AxisMode.Position, AxisBinding.DefaultRateMs, AxisBinding.DefaultReturnMs),
            _services.KeyName,
            OnRowChanged);
    }

    private void BeginCapture(Capture capture)
    {
        if (capture.Row is null)
        {
            SelectedRow = null;
        }
        _capture = capture with { From = _services.Timestamp() + CaptureArmTicks };
        if (capture.Row is { } row)
        {
            row.IsCapturing = true;
        }
        Message = null;
        Prompt = capture is { Row: null, Axis: true }
            ? new(Severity.Info, BindingRowViewModel.NameOf(NextAxisTarget()!.Value), $"{Ask(capture)}. Esc cancels.")
            : new(Severity.Info, Ask(capture), "Esc cancels");
        Raise(nameof(IsCapturing));
        Raise(nameof(IsAdding));
        RefreshCommands();
    }

    private void EndCapture(BindingRowViewModel? added)
    {
        if (_capture?.Row is { } row)
        {
            row.IsCapturing = false;
        }
        _capture = null;
        Prompt = null;
        Raise(nameof(IsCapturing));
        Raise(nameof(IsAdding));
        if (added is not null)
        {
            Rows.Add(added);
            SelectedRow = added;
            MarkDirty();
        }
        RefreshCommands();
    }

    private void OnRowChanged(BindingRowViewModel row)
    {
        MarkDirty();
        if (row == _selectedRow)
        {
            UpdateCurve();
            WantSensor();
        }
    }

    /// <summary>Opening or closing a row in the list, and a switch to Custom, which shows the preview.</summary>
    private void OnRowState(object? sender, PropertyChangedEventArgs e)
    {
        var row = (BindingRowViewModel)sender!;
        if (e.PropertyName == nameof(BindingRowViewModel.IsExpanded) && Rows.Contains(row))
        {
            if (row.IsExpanded)
            {
                SelectedRow = row;
            }
            else if (row == _selectedRow)
            {
                SelectedRow = null;
            }
        }
        else if (e.PropertyName == nameof(BindingRowViewModel.IsCustom) && row == _selectedRow)
        {
            WantSensor();
        }
    }

    private void MarkDirty()
    {
        SetDirty(true);
        if (Message is not null)
        {
            Message = EditProblem();
        }
    }

    private void SetDirty(bool dirty)
    {
        if (Set(ref _dirty, dirty, nameof(IsDirty)))
        {
            _workspace.ProfileUnsaved = dirty;
            Raise(nameof(HomeHint));
            Raise(nameof(CanSwitch));
            Raise(nameof(SwitchHint));
            Raise(nameof(NewHint));
            Raise(nameof(ResetHint));
            Raise(nameof(DeleteHint));
        }
        RefreshCommands();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Raise(nameof(CanSwitch));
        RefreshCommands();
    }

    private void UpdateCurve()
    {
        var points = new PointCollection();
        if (_selectedRow is { ShapesOutput: true } row)
        {
            var response = row.CurrentResponse;
            const int Steps = 50;
            for (var i = 0; i <= Steps; i++)
            {
                var depth = i / (float)Steps;
                points.Add(new Point(depth * PreviewWidth, (1 - response.Map(depth)) * PreviewHeight));
            }
        }
        points.Freeze();
        Curve = points;
    }

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Workspace.SessionActive))
        {
            Raise(nameof(CanSwitch));
            Raise(nameof(SwitchHint));
            Raise(nameof(NewHint));
            Raise(nameof(ResetHint));
            Raise(nameof(DeleteHint));
            RefreshCommands();
            WantSensor();
        }
        else if (e.PropertyName == nameof(Workspace.RunningProfileText))
        {
            Raise(nameof(ToolbarHint));
            Raise(nameof(SaveWarning));
        }
        else if (e.PropertyName == nameof(Workspace.Board))
        {
            // An unplugged keyboard sends no key-up for the keys held on it.
            _held.Clear();
        }
    }

    private void RefreshCommands()
    {
        Raise(nameof(CanEdit));
        Raise(nameof(CanSwitch));
        Raise(nameof(SwitchHint));
        Raise(nameof(ToolbarHint));
        Raise(nameof(SaveWarning));
        Raise(nameof(NewHint));
        Raise(nameof(ResetHint));
        Raise(nameof(DeleteHint));
        Raise(nameof(AddKeyHint));
        Raise(nameof(AddAxisHint));
        foreach (var command in new[] { Save, Discard, New, Delete, Reset, AddKey, AddAxis, Remove, CaptureKey, CaptureNegativeKey, CancelCapture })
        {
            command.Refresh();
        }
    }
}
