using System.ComponentModel;
using System.IO;
using ApexMapper.App.Model;
using ApexMapper.App.Mvvm;
using ApexMapper.Core.Profiles;
using ApexMapper.Core.Sensors;
using ApexMapper.Windows.Devices;
using ApexMapper.Windows.Hid;
using ApexMapper.Windows.Session;

namespace ApexMapper.App.ViewModels;

/// <summary>One board in the keyboard list.</summary>
public sealed record BoardItem(KeyboardInfo Info, string Detail)
{
    public Guid Id => Info.ContainerId;

    public string Name => Info.Name;

    /// <summary>What a screen reader says for the item.</summary>
    public override string ToString() => $"{Name}, {Detail}";
}

/// <summary>
/// The Keyboard page: the Apex Pro boards plugged in, the remembered choice, and the
/// firmware the chosen one reports. An unverified model gets the try-it steps: the
/// firmware request is the only thing sent until the user agrees to the risk, then a
/// check that its sensors move when a key is pressed, which names the sensor that
/// moved, and a capture export for a GitHub issue whose form the page fills in. The
/// Calibration page's Find sensor step finds each key's sensor. An unsupported model is told so and never
/// gets the sensor request. The firmware is never asked while a session runs: the
/// session's poller has the board open.
/// </summary>
public sealed class KeyboardViewModel : ObservableObject
{
    public const int CheckTimeoutMs = 10_000;

    /// <summary>Every field a capture can hold, shown before export.</summary>
    public static readonly IReadOnlyList<string> CaptureHolds =
    [
        "App version, file format version and time saved",
        "Keyboard model, product ID, Windows container ID and report sizes",
        "Firmware version or the reason it was unreadable",
        "Firmware reply, if the keyboard sent one",
    ];

    public static readonly IReadOnlyList<string> CheckHolds =
    [
        "Every sensor at rest",
        "Every sensor with one key held",
        "Any unreadable sensor reply",
    ];

    public static readonly IReadOnlyList<string> CaptureLimits =
    [
        "Each reading shows which keys were down at that moment",
        "No typing history, profiles or other data from your PC",
        "The file stays where you save it. Apex Analog Mapper never uploads it.",
        "Anyone can read files you attach to a GitHub issue",
    ];

    public const string UnsupportedText =
        "Mapping needs key depth. No known request reads it on this model.\n" +
        "No sensor request is sent. Report a working request if you find one.";

    /// <summary>The guide's steps for adding a model the app does not know, which never shows in the list.</summary>
    public const string AddGuide = "https://github.com/lavindeep/apex-analog-mapper/blob/main/docs/adding-a-keyboard.md#add-a-model-the-app-doesnt-know";

    /// <summary>The guide's steps for reporting a model the app cannot read.</summary>
    public const string ReportGuide = "https://github.com/lavindeep/apex-analog-mapper/blob/main/docs/adding-a-keyboard.md#report-a-model-the-app-cant-read";

    private readonly AppServices _services;
    private readonly Workspace _workspace;
    private readonly HashSet<Guid> _consented;
    private readonly ushort[] _raw = new ushort[SensorProtocol.SensorCount];
    private readonly ushort[] _filtered = new ushort[SensorProtocol.SensorCount];
    private IReadOnlyList<BoardItem> _boards = [];
    private BoardItem? _selected;
    private Guid? _remembered;
    private int _probe;
    private bool _reading;
    private CheckPhase _check;
    private long _checkSince;
    private LearnStep? _checkStep;
    private (ushort[] Raw, ushort[] Filtered)? _restCapture;
    private (ushort[] Raw, ushort[] Filtered)? _heldCapture;
    private CapturedReply? _rejectedCapture;
    private CapturedReply? _rejectedBefore;
    private (KeyboardInfo Info, string? Firmware)? _capturedFrom;
    private SensorCheckResult? _checkResult;
    private Notice? _checkMessage;
    private bool _exported;
    private Notice? _exportMessage;
    private (KeyboardInfo Info, string? Firmware)? _exportedFrom;
    private string _issueUrl = SupportIssue.Form;

    private enum CheckPhase
    {
        None,
        Rest,
        Pressing,
    }

    /// <summary>A check ended with its result on show. Not raised when a result comes back with its board.</summary>
    public event Action? CheckEnded;

    /// <summary>A capture was written to disk.</summary>
    public event Action? CaptureSaved;

    public KeyboardViewModel(AppServices services, Workspace workspace, Guid? remembered, IEnumerable<Guid>? consented)
    {
        _services = services;
        _workspace = workspace;
        _remembered = remembered;
        _consented = [.. consented ?? []];
        Consent = new Command(GiveConsent, () => NeedsConsent);
        Check = new Command(StartCheck, () => CanCheck);
        Export = new Command(ExportCapture, () => _selected is not null && !IsChecking);
        OpenIssue = new Command(() => _services.Open(_issueUrl));
        OpenReportGuide = new Command(() => _services.Open(ReportGuide));
        OpenAddGuide = new Command(() => _services.Open(AddGuide));
        _services.Keyboards.Changed += list => _services.Post(() => OnKeyboards(list));
        _workspace.PropertyChanged += OnWorkspaceChanged;
    }

    public IReadOnlyList<BoardItem> Boards
    {
        get => _boards;
        private set => Set(ref _boards, value);
    }

    /// <summary>The chosen board while it is connected. A null from the view (its list was replaced) is ignored.</summary>
    public BoardItem? Selected
    {
        get => _selected;
        set
        {
            if (value is null || value.Id == _selected?.Id || _workspace.SessionActive)
            {
                return;
            }
            _remembered = value.Id;
            _workspace.Remember(_services.Settings, s => s with { Keyboard = value.Id });
            _selected = value;
            Raise(nameof(Selected));
            Raise(nameof(Summary));
            Raise(nameof(Description));
            Raise(nameof(Missing));
            Raise(nameof(ChoiceText));
            Sync();
        }
    }

    public bool CanChoose => !_workspace.SessionActive;

    /// <summary>The Keyboard row's line: why the list is off, what to do while no board is chosen, or what the list is for.</summary>
    public string ChoiceText => _workspace.Session == SessionState.Paused ? $"Plug the {_workspace.Board?.Info.Name ?? "same keyboard"} back in to resume mapping"
        : _workspace.SessionActive ? "Stop mapping to choose another keyboard"
        : Missing ?? "The keyboard you use with the app";

    /// <summary>The card header: the chosen board, or why there is none.</summary>
    public string Summary => _selected?.Name ?? (_boards.Count == 0 ? "Not plugged in" : "No keyboard chosen");

    /// <summary>Home shows the chosen model and its test status, or how many keyboards are connected. A passed check counts only for the board and firmware it ran on.</summary>
    public string Description => _selected is not { } board ? $"{_boards.Count} connected"
        : $"{board.Name} · {(!IsUnverified ? board.Detail
            : CheckPassed ? "Sensor check passed"
            : NeedsConsent ? "Not tested yet · Review risk"
            : board.Detail)}";

    /// <summary>What to do while no board is chosen, or null.</summary>
    public string? Missing => _selected is not null ? null
        : _boards.Count == 0 ? "Plug in your Apex Pro"
        : _remembered is not null ? "Last keyboard disconnected. Choose another."
        : "Choose one of the connected keyboards";

    /// <summary>The Firmware row's line, or null while no board is chosen.</summary>
    public string? FirmwareText => _reading ? "Reading..."
        : _workspace.Board is not { } board ? null
        : board.Firmware.Version is { } version ? (board is { Verified: true, FirmwareVerified: false } ? $"{version} · Not tested yet" : version)
        : null;

    public Notice? FirmwareError => !_reading && _workspace.Board is { Firmware.Version: null } board
        ? new(Severity.Error, board.Info.HasVendorInterface ? "Couldn't read the firmware" : "Windows couldn't find the sensor interface", "Reconnect the keyboard")
        : null;

    /// <summary>
    /// The firmware is not one the app was tested on (H7). It warns and never refuses.
    /// An untested model says so in its own banner, so this stays quiet for one.
    /// </summary>
    public Notice? FirmwareWarning => _workspace.Board is { Verified: true, Firmware.Version: { } version, FirmwareVerified: false }
        ? new(Severity.Info, $"Firmware {version} is untested but likely to work", "Invalid readings switch analog keys to on/off. Check Home for details.")
        : null;

    /// <summary>The board is a model the app has not been verified on but may work; the banner stays for as long as it is chosen (H6).</summary>
    public bool IsUnverified => _workspace.Board is { Verified: false, Unsupported: false };

    /// <summary>The board is a model whose firmware has no sensor request anyone has found.</summary>
    public bool IsUnsupported => _workspace.Board is { Unsupported: true };

    /// <summary>Try-it step 1 is done: the user agreed to have this untested board's sensors read.</summary>
    public bool HasConsented => _workspace.Board is { Verified: false, Unsupported: false, Consented: true };

    /// <summary>Step 2's instructions, naming W as the keyboard layout prints it, as the check's own prompt does.</summary>
    public string CheckHowTo => $"Release all keys. When prompted, hold {_services.KeyName(DefaultProfiles.Key.W)} all the way down.";

    /// <summary>Step 3's line while no finished check collected readings on this board and firmware, or null.</summary>
    public string? ExportNote => _workspace.Board is not { } board || IsChecking
        || (_restCapture is not null && _capturedFrom == (board.Info, board.Firmware.Version)) ? null
        : _rejectedCapture is not null && ResultsHere ? "No sensor readings. The file includes the unreadable reply."
        : CheckBlocked is not null || (_checkResult == SensorCheckResult.Failed && ResultsHere) ? "No sensor readings to export"
        : NeedsConsent ? "Complete steps 1 and 2 to include sensor readings" : "Complete step 2 to include sensor readings";

    /// <summary>W's sensor moved, so calibration is the next step.</summary>
    public bool CalibrateNext => CheckPassed && _movedW;

    /// <summary>The sensors may be read and W's sensor has not moved in a check yet, so a check is the next step.</summary>
    public bool CheckNext => HasConsented && !CalibrateNext;

    // The last passed check moved the sensor the app maps to W.
    private bool _movedW;

    /// <summary>Step 1's name for screen readers, with its state.</summary>
    public string Step1Name => HasConsented ? "Step 1 of 3, done: allow sensor reads" : "Step 1 of 3: allow sensor reads";

    /// <summary>Step 2's name for screen readers, with its state.</summary>
    public string Step2Name => CalibrateNext ? "Step 2 of 3, done: check the sensors" : "Step 2 of 3: check the sensors";

    /// <summary>Step 1's line once it is done, or null.</summary>
    public string? ConsentNote => HasConsented ? "Sensor access allowed for this keyboard" : null;

    /// <summary>The note for an unsupported model, or null.</summary>
    public Notice? UnsupportedNote => IsUnsupported ? new(Severity.Warning, "Key depth unavailable", UnsupportedText) : null;

    /// <summary>Try-it step 1 is waiting: the firmware answered and the user has not yet agreed to the sensor request.</summary>
    public bool NeedsConsent => _workspace.Board is { Verified: false, Unsupported: false, Consented: false, Firmware.Version: not null } && !_workspace.SessionActive;

    public bool CanCheck => _workspace.Board is { Verified: false, CanReadSensors: true } && _check == CheckPhase.None && !_workspace.SessionActive;

    /// <summary>Why steps 1 and 2 cannot run for this untested board, or null when they can.</summary>
    public Notice? CheckBlocked => _workspace.Board is not { Verified: false, Unsupported: false } board ? null
        : _workspace.SessionActive ? new(Severity.Info, "Stop mapping for steps 1 and 2", "Export is still available")
        : board.Firmware.Version is null ? new(Severity.Info, "Steps 1 and 2 need a firmware reading", "Export is still available")
        : null;

    /// <summary>The sensor check is waiting for readings or a key press.</summary>
    public bool IsChecking => _check != CheckPhase.None;

    /// <summary>Try-it step 2 is done: the last check saw a sensor move.</summary>
    public bool CheckPassed => _checkResult == SensorCheckResult.Passed && _workspace.Board is not null && ResultsHere;

    /// <summary>
    /// The last check ran on the chosen board as it is now, or no board is chosen. A result
    /// hides while another board or firmware is chosen and comes back with its own.
    /// </summary>
    private bool ResultsHere => _workspace.Board is not { } board || _capturedFrom == (board.Info, board.Firmware.Version);

    /// <summary>The last capture was saved from the chosen board as it is now, or no board is chosen.</summary>
    private bool ExportedHere => _workspace.Board is not { } board || _exportedFrom == (board.Info, board.Firmware.Version);

    /// <summary>Step 2's button: once a check has a result here, the next press runs it again.</summary>
    public string CheckLabel => _checkResult is not null && ResultsHere && !IsChecking ? "Check again" : "Check the sensors";

    public Notice? CheckMessage
    {
        get => ResultsHere ? _checkMessage : null;
        private set => Set(ref _checkMessage, value);
    }

    public Command Consent { get; }

    public Command Check { get; }

    public Command Export { get; }

    /// <summary>A capture was saved this run, so the card offers the page to attach it to.</summary>
    public bool Exported
    {
        get => _exported && ExportedHere;
        private set => Set(ref _exported, value);
    }

    public Command OpenIssue { get; }

    public Command OpenReportGuide { get; }

    public Command OpenAddGuide { get; }

    /// <summary>The picker shows while there is something to pick, or the board a session holds is listed.</summary>
    public bool ShowPicker => Boards.Count > 0 && (CanChoose || _selected is not null);

    /// <summary>
    /// The list is empty and no session holds a board: true also when an Apex Pro the app
    /// doesn't know is plugged in, as it never lists one. A paused session keeps its board.
    /// </summary>
    public bool NoBoards => Boards.Count == 0 && _workspace.Board is null;

    /// <summary>Try-it step 3: where the capture went, or why it could not be saved.</summary>
    public Notice? ExportMessage
    {
        get => ExportedHere ? _exportMessage : null;
        private set => Set(ref _exportMessage, value);
    }

    /// <summary>Takes a newer keyboard list. Raised off the UI thread by discovery and posted here.</summary>
    public void OnKeyboards(IReadOnlyList<KeyboardInfo> list)
    {
        Boards = [.. list.Where(k => k.Known).Select(k => new BoardItem(k, DetailOf(k)))];
        if (_remembered is null && Boards.Count == 1)
        {
            _remembered = Boards[0].Id;
            _workspace.Remember(_services.Settings, s => s with { Keyboard = _remembered }, byUser: false);
        }
        _selected = Boards.FirstOrDefault(b => b.Id == _remembered);
        Raise(nameof(Selected));
        Raise(nameof(ShowPicker));
        Raise(nameof(Summary));
        Raise(nameof(Description));
        Raise(nameof(Missing));
        Raise(nameof(NoBoards));
        Raise(nameof(ChoiceText));
        Export.Refresh();
        Sync();
    }

    /// <summary>Drives the sensor check. Called by the window's timer.</summary>
    public void Tick(long nowMs)
    {
        if (_check == CheckPhase.None)
        {
            return;
        }
        if (!_services.Sensor.TryRead(_raw, _filtered))
        {
            if (nowMs - _checkSince > CheckTimeoutMs)
            {
                // The poller's reason is for the log and the maintainer; the window says it plainly.
                var problem = _services.Sensor.Problem;
                if (problem is not null)
                {
                    _services.Log("Sensor check problem: " + problem);
                }
                EndCheck(problem is not null
                    ? "The keyboard's replies were not sensor readings the app could use."
                    : "No readings came from the keyboard's sensors.",
                    SensorCheckResult.Failed, next: "Retry. If it fails again, share a capture in step 3.",
                    display: problem is null ? "No sensor readings" : "Unreadable sensor reply");
            }
            return;
        }
        if (_check == CheckPhase.Rest)
        {
            // Enter may have clicked the button and still be on its way up.
            if (nowMs - _checkSince < CalibrationViewModel.SettleMs)
            {
                return;
            }
            _restCapture = ([.. _raw], [.. _filtered]);
            _checkStep = new LearnStep(_raw);
            _check = CheckPhase.Pressing;
            _checkSince = nowMs;
            CheckMessage = new(Severity.Busy, $"Hold {_services.KeyName(DefaultProfiles.Key.W)} all the way down");
            return;
        }
        _checkStep!.Observe(_raw);
        if (_checkStep.AnythingMoved())
        {
            _heldCapture = ([.. _raw], [.. _filtered]);
            var sensor = _checkStep.Result().SensorIndex;
            _movedW = SensorMap.DefaultKeyAt(sensor) == DefaultProfiles.Key.W;
            var next = _movedW ? "Calibrate each key before driving"
                : $"Check again with only {_services.KeyName(DefaultProfiles.Key.W)} held. This keyboard may use a different sensor.\nCalibration finds each key's sensor either way.";
            EndCheck("The sensors respond to key presses.", SensorCheckResult.Passed, WhichSensor(sensor), next);
        }
        else if (nowMs - _checkSince > CheckTimeoutMs)
        {
            var w = _services.KeyName(DefaultProfiles.Key.W);
            EndCheck("No sensor moved during the check.", SensorCheckResult.Failed,
                next: $"Retry and hold {w} fully down when prompted.\nIf this model still doesn't respond, share a capture in step 3.");
        }
    }

    /// <summary>
    /// For the pass message: the sensor that moved most and the key the built-in map puts
    /// there, because the tests accept a capture only when W moved W's sensor. Any key
    /// still passes, as the check only asks whether the sensors answer.
    /// </summary>
    private string WhichSensor(int sensor)
    {
        var w = _services.KeyName(DefaultProfiles.Key.W);
        return SensorMap.DefaultKeyAt(sensor) switch
        {
            { } key when key == DefaultProfiles.Key.W => $"Sensor {sensor} matches {w}",
            { } key => $"Sensor {sensor} matches {_services.KeyName(key)} instead of {w}",
            null => $"Sensor {sensor} has no assigned key",
        };
    }

    /// <summary>
    /// What a GitHub issue needs to add this board to the tested list (H6). The check's
    /// replies go in only for the board and firmware they came from, so a replug after a
    /// firmware update never labels old replies with the new version.
    /// </summary>
    internal CaptureExport BuildExport(KeyboardInfo info, Board? board)
    {
        var replies = new List<CapturedReply>();
        if (board?.Firmware.Reply is { } firmware)
        {
            replies.Add(new CapturedReply("firmware", 0, Convert.ToHexString(firmware)));
        }
        var fromThisBoard = _capturedFrom == (info, board?.Firmware.Version);
        if (_rejectedCapture is { } rejected && fromThisBoard)
        {
            replies.Add(rejected);
        }
        foreach (var (label, capture) in new[] { ("at rest", _restCapture), ("key held", _heldCapture) })
        {
            if (capture is { } c && fromThisBoard)
            {
                for (var group = 1; group <= SensorRequest.GroupCount; group++)
                {
                    var first = (group - 1) * SensorProtocol.SensorsPerGroup;
                    var reply = SensorProtocol.BuildGroupReply(
                        c.Raw.AsSpan(first, SensorProtocol.SensorsPerGroup),
                        c.Filtered.AsSpan(first, SensorProtocol.SensorsPerGroup));
                    replies.Add(new CapturedReply(label, group, Convert.ToHexString(reply)));
                }
            }
        }
        return new CaptureExport(
            _services.AppVersion,
            DateTimeOffset.Now,
            info.ProductId,
            info.Name,
            board?.Firmware.Version ?? board?.Firmware.Problem ?? "not read",
            info.ContainerId.ToString("D"),
            info.VendorInputLength,
            info.VendorOutputLength,
            replies);
    }

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Workspace.Board):
                Raise(nameof(NoBoards));
                Raise(nameof(Description));
                Raise(nameof(FirmwareText));
                Raise(nameof(FirmwareError));
                Raise(nameof(FirmwareWarning));
                Raise(nameof(IsUnverified));
                Raise(nameof(IsUnsupported));
                Raise(nameof(UnsupportedNote));
                Raise(nameof(HasConsented));
                Raise(nameof(Step1Name));
                Raise(nameof(ConsentNote));
                Raise(nameof(CheckPassed));
                Raise(nameof(Step2Name));
                Raise(nameof(CalibrateNext));
                Raise(nameof(CheckNext));
                Raise(nameof(CheckLabel));
                // Results show only for the board and firmware they came from.
                Raise(nameof(CheckMessage));
                Raise(nameof(Exported));
                Raise(nameof(ExportMessage));
                RefreshTryIt();
                break;
            case nameof(Workspace.Session):
                Raise(nameof(ChoiceText));
                break;
            case nameof(Workspace.SessionActive):
                Raise(nameof(CanChoose));
                Raise(nameof(ShowPicker));
                Raise(nameof(ChoiceText));
                // The session takes the board, so the check would only time out.
                if (_workspace.SessionActive && IsChecking)
                {
                    EndCheck("The check stopped when mapping started. Run it again.", display: "Mapping interrupted the check");
                }
                RefreshTryIt();
                if (!_workspace.SessionActive)
                {
                    Sync();
                }
                break;
        }
    }

    /// <summary>
    /// Makes the workspace's board match the choice: asks a newly chosen or replugged
    /// board for its firmware, or clears the board when it is gone. Waits while a
    /// session runs; the session pauses and resumes on the keyboard by itself.
    /// </summary>
    private void Sync()
    {
        if (_workspace.SessionActive)
        {
            return;
        }
        if (_selected is null)
        {
            _probe++;
            SetReading(false);
            _workspace.Board = null;
            if (IsChecking)
            {
                EndCheck("The check stopped because the keyboard was unplugged or changed. Run it again.", display: "Keyboard disconnected or changed");
            }
        }
        else if (_workspace.Board?.Info != _selected.Info && !_reading)
        {
            Background.Run(ReadFirmwareAsync(_selected));
        }
    }

    private async Task ReadFirmwareAsync(BoardItem item)
    {
        var probe = ++_probe;
        // Cleared first: the live sensor stops before the request, so the two never share the board.
        // The check ends after that, so a reply the stopping poller rejects goes in its capture.
        _workspace.Board = null;
        if (IsChecking)
        {
            EndCheck("The check stopped because the keyboard was unplugged or changed. Run it again.", display: "Keyboard disconnected or changed");
        }
        else
        {
            CancelCheck();
        }
        SetReading(true);
        FirmwareReading reading;
        try
        {
            reading = await _services.ReadFirmware(item.Id);
        }
        catch (Exception e)
        {
            // Nothing thrown by the HID library may leave the card stuck on "reading".
            reading = new FirmwareReading(null, null, e.Message);
        }
        if (probe != _probe)
        {
            return;
        }
        SetReading(false);
        _workspace.Board = new Board(item.Info, reading, _consented.Contains(item.Id));
        _services.Log(reading.Version is { } version
            ? $"Keyboard {item.Name} ({item.Info.ProductId:X4}), firmware {version}."
            : $"Keyboard {item.Name} ({item.Info.ProductId:X4}): {reading.Problem}");
        // The board may have changed while the request was out.
        if (_selected?.Info != item.Info)
        {
            Sync();
        }
    }

    private void SetReading(bool reading)
    {
        if (Set(ref _reading, reading, nameof(FirmwareText)))
        {
            Raise(nameof(FirmwareError));
            _workspace.ReadingFirmware = reading;
            RefreshTryIt();
        }
    }

    private void GiveConsent()
    {
        if (_workspace.Board is not { } board)
        {
            return;
        }
        _consented.Add(board.Id);
        // Added to what the file holds, which may know boards this run started without.
        _workspace.Remember(_services.Settings, s => s with { ConsentedKeyboards = [.. (s.ConsentedKeyboards ?? []).Append(board.Id).Distinct()] });
        _services.Log($"Consent given to read the sensors of unverified keyboard {board.Info.Name} ({board.Info.ProductId:X4}).");
        _workspace.Board = board with { Consented = true };
        StartCheck();
    }

    /// <summary>
    /// The Keyboard page closed or the window lost focus. A check left running would read
    /// keys typed elsewhere while its prompt is out of sight.
    /// </summary>
    public void StopCheck(string why, string? display = null)
    {
        if (IsChecking)
        {
            EndCheck(why, display: display);
        }
    }

    /// <summary>
    /// Starts the check. Another card can keep the live sensor polling between checks, so
    /// a rejected reply it already holds belongs to an earlier check and is set aside.
    /// </summary>
    private void StartCheck()
    {
        _check = CheckPhase.Rest;
        _checkSince = _services.NowMs();
        _restCapture = null;
        _heldCapture = null;
        _rejectedCapture = null;
        _checkResult = null;
        Raise(nameof(Description));
        Raise(nameof(CheckPassed));
        Raise(nameof(Step2Name));
        Raise(nameof(CalibrateNext));
        Raise(nameof(CheckNext));
        Raise(nameof(CheckLabel));
        Exported = false;
        ExportMessage = null;
        _rejectedBefore = _services.Sensor.Rejected;
        _capturedFrom = _workspace.Board is { } board ? (board.Info, board.Firmware.Version) : null;
        CheckMessage = new(Severity.Busy, "Keep your hands off the keyboard");
        _services.Sensor.Want(this, true);
        RefreshTryIt();
    }

    /// <param name="log">The original check result without key names.</param>
    /// <param name="result">How the check ended, or null when it stopped before it had an answer.</param>
    /// <param name="display">Use a shorter message or name the sensor and key in the window.</param>
    /// <param name="next">The next step, shown below the result and kept out of the log.</param>
    private void EndCheck(string log, SensorCheckResult? result = null, string? display = null, string? next = null)
    {
        CancelCheck();
        _checkResult = result;
        Raise(nameof(Description));
        Raise(nameof(CheckPassed));
        Raise(nameof(Step2Name));
        Raise(nameof(CalibrateNext));
        Raise(nameof(CheckNext));
        Raise(nameof(CheckLabel));
        var severity = result switch
        {
            SensorCheckResult.Passed when _movedW => Severity.Success,
            SensorCheckResult.Failed => Severity.Error,
            _ => Severity.Warning,
        };
        CheckMessage = new(severity, display ?? log.TrimEnd('.'), next ?? "Check again");
        _services.Log("Sensor check: " + log);
        CheckEnded?.Invoke();
    }

    /// <summary>
    /// Stops a running check, however it ends, and keeps a reply rejected during it for the
    /// capture. Read after the check lets go of the sensor, since a poller that stops can
    /// still reject a reply on its way out.
    /// </summary>
    private void CancelCheck()
    {
        var running = _check != CheckPhase.None;
        _check = CheckPhase.None;
        _checkStep = null;
        _services.Sensor.Want(this, false);
        if (running && _services.Sensor.Rejected is { } rejected && !ReferenceEquals(rejected, _rejectedBefore))
        {
            _rejectedCapture = rejected;
        }
        RefreshTryIt();
    }

    private void ExportCapture()
    {
        // Taken before the dialog: an unplug handled inside its modal loop clears the choice and the board.
        var info = _selected!.Info;
        var board = _workspace.Board is { } b && b.Id == info.ContainerId ? b : null;
        var path = _services.Dialogs.AskSavePath($"apex-capture-{info.ProductId:x4}.json");
        if (path is null)
        {
            return;
        }
        _exportedFrom = (info, board?.Firmware.Version);
        try
        {
            File.WriteAllText(path, BuildExport(info, board).ToJson());
            _issueUrl = IssueUrl(info, board);
            _exported = true;
            var folder = Path.GetDirectoryName(path) is { } dir && Path.GetFileName(dir) is { Length: > 0 } name ? name : Path.GetDirectoryName(path);
            _exportMessage = new(Severity.Success, $"Saved {Path.GetFileName(path)} in {folder}", "Open an issue, finish the form and attach the file");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _exported = false;
            _exportMessage = new(Severity.Error, "Couldn't save the capture", e.Message + "\nExport to another folder.");
        }
        // Both may hold the same values for another board, so the page is told either way.
        Raise(nameof(Exported));
        Raise(nameof(ExportMessage));
        if (_exported)
        {
            CaptureSaved?.Invoke();
        }
    }

    /// <summary>
    /// The keyboard support form filled in for the board just exported. The check's result
    /// counts only for the board and firmware it ran on, as in <see cref="BuildExport"/>.
    /// </summary>
    internal string IssueUrl(KeyboardInfo info, Board? board)
    {
        var check = _capturedFrom == (info, board?.Firmware.Version) ? _checkResult : SensorCheckResult.NotRun;
        return SupportIssue.Url(info.Name, info.ProductId, board?.Firmware.Version, KnownKeyboards.Find(info.ProductId)?.Support, check, _services.AppVersion);
    }

    private void RefreshTryIt()
    {
        Raise(nameof(CheckBlocked));
        Raise(nameof(CheckNext));
        Raise(nameof(ExportNote));
        Raise(nameof(NeedsConsent));
        Raise(nameof(CanCheck));
        Raise(nameof(IsChecking));
        Consent.Refresh();
        Check.Refresh();
        Export.Refresh();
    }

    private static string DetailOf(KeyboardInfo info) => (KnownKeyboards.Find(info.ProductId)?.Support, info.HasVendorInterface) switch
    {
        (SensorSupport.Unsupported, _) => "Not supported",
        (_, false) => "Sensors not found",
        (SensorSupport.Verified, _) => "Tested",
        _ => "Not tested yet",
    };
}
