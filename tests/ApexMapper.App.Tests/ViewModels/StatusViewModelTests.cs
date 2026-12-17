using System.IO;
using ApexMapper.App.Model;
using ApexMapper.App.Storage;
using ApexMapper.App.ViewModels;
using ApexMapper.Core.Calibration;
using ApexMapper.Core.Keys;
using ApexMapper.Core.Profiles;
using ApexMapper.Core.Sensors;
using ApexMapper.Windows.Hid;
using ApexMapper.Windows.Input;
using ApexMapper.Windows.Output;
using ApexMapper.Windows.Session;
using Xunit;

namespace ApexMapper.App.Tests.ViewModels;

public sealed class StatusViewModelTests : IDisposable
{
    private readonly AppHarness _h = new();

    public void Dispose() => _h.Dispose();

    private StatusViewModel Create() => new(_h.Services, _h.Workspace, new GameViewModel(_h.Services, _h.Workspace, _h.Workspace.GamePath));

    private static bool MentionsOtherKeyboard(string warning) => warning.Contains("another keyboard", StringComparison.Ordinal);

    [Fact]
    public void Start_says_what_is_missing_until_everything_is_in_place()
    {
        var status = Create();
        Assert.Equal("Plug in your Apex Pro keyboard.", status.Blocker);
        Assert.Equal(("Keyboard not plugged in", StatusTone.NotReady, false), (status.StateText, status.Tone, status.BlockedByKeyboard));
        Assert.False(status.Start.CanExecute(null));

        _h.Keyboards.Refresh();
        status.Tick(_h.Now);
        Assert.Equal("Choose your keyboard.", status.Blocker);
        Assert.True(status.BlockedByKeyboard);
        _h.Workspace.ReadingFirmware = true;
        Assert.Equal("Reading the keyboard's firmware.", status.Blocker);
        Assert.False(status.BlockedByKeyboard);
        _h.Workspace.ReadingFirmware = false;

        _h.Workspace.Board = new Board(AppHarness.Gen3Info, new FirmwareReading(null, null, "The device is busy."), Consented: false);
        status.Tick(_h.Now);
        Assert.Equal("The keyboard's firmware could not be read. The device is busy. Unplug the keyboard and plug it back in to try again.", status.Blocker);

        _h.Workspace.Board = new Board(AppHarness.Gen3Info, new FirmwareReading("1.0.0", null, null), Consented: false);
        status.Tick(_h.Now);
        Assert.Equal("Check its sensors first, under Try this keyboard on the Keyboard page.", status.Blocker);
        Assert.True(status.BlockedByKeyboard);

        _h.ChooseTkl();
        status.Tick(_h.Now);
        Assert.Equal("Launch your game, then choose its window under Game.", status.Blocker);
        Assert.False(status.BlockedByKeyboard);

        _h.Workspace.GamePath = AppHarness.Game;
        _h.Workspace.ActiveProfile = DefaultProfiles.Forza();
        status.Tick(_h.Now);
        Assert.StartsWith("Calibrate ", status.Blocker);
        Assert.Contains("W", status.Blocker);
        Assert.True(status.BlockedByCalibration);

        _h.CalibrateForza();
        _h.ChooseTkl();
        status.Tick(_h.Now);
        Assert.Null(status.Blocker);
        Assert.False(status.BlockedByCalibration);
        Assert.True(status.Start.CanExecute(null));
        Assert.Equal(("Ready", StatusTone.Ready), (status.StateText, status.Tone));
        Assert.Equal("Press Start, then launch or switch to the game.", status.Reason);
        _h.Workspace.ProfileUnsaved = true;
        Assert.EndsWith("Start uses your saved bindings. To use your changes, save them in Edit profiles.", status.Reason);
        _h.Workspace.ProfileUnsaved = false;

        _h.Session.NotStartable = SessionEnd.For(EndReason.DriverMissing);
        status.Tick(_h.Now);
        Assert.Equal(SessionEnd.For(EndReason.DriverMissing).Message, status.Blocker);
        Assert.False(status.CanStart);
        Assert.Null(status.Reason);
    }

    [Fact]
    public void A_missing_driver_is_the_first_thing_start_waits_for_and_the_card_links_its_page()
    {
        var status = Create();

        _h.Workspace.Driver = DriverState.Missing;
        Assert.Equal($"Install the ViGEmBus controller driver first. Get version {SetupViewModel.DriverVersion} from its release page, run the installer, then come back to this window.", status.Blocker);
        Assert.True(status.BlockedByDriver);
        status.OpenDriverPage.Execute(null);
        Assert.Equal([SetupViewModel.DriverPage], _h.Opened);

        _h.Workspace.Driver = DriverState.NotStarted;
        Assert.Equal(SessionEnd.For(EndReason.DriverNotStarted).Message, status.Blocker);
        Assert.False(status.BlockedByDriver);

        _h.Workspace.Driver = DriverState.Running;
        Assert.Equal("Plug in your Apex Pro keyboard.", status.Blocker);
    }

    [Fact]
    public async Task The_workspace_says_starting_before_the_session_opens_the_board_and_a_start_that_throws_leaves_it_stopped()
    {
        _h.MakeReady();
        var status = Create();
        SessionState? seen = null;
        _h.Session.Starting = () => seen = _h.Workspace.Session;
        _h.Session.StartFault = new InvalidOperationException("The pad could not be connected.");

        await status.StartAsync();

        // The live sensor lets go of the board on Starting.
        Assert.Equal(SessionState.Starting, seen);
        Assert.Equal(SessionState.Idle, _h.Workspace.Session);
        Assert.True(status.Start.CanExecute(null));
        Assert.Contains(_h.Log, line => line.StartsWith("Start failed: System.InvalidOperationException: The pad could not be connected.", StringComparison.Ordinal));
        Assert.Equal(("Couldn't start mapping", StatusTone.NotReady), (status.StateText, status.Tone));
        Assert.Equal("Mapping could not start because of an unexpected error. Press Start to try again.", status.Reason);
    }

    [Fact]
    public async Task A_refused_start_says_so_until_the_next_one_works()
    {
        _h.MakeReady();
        var status = Create();
        _h.Session.StartRefusal = new SessionEnd(EndReason.PadFailed, "The virtual controller could not be connected.");

        await status.StartAsync();

        Assert.Equal(("Couldn't start mapping", StatusTone.NotReady), (status.StateText, status.Tone));
        Assert.Equal("The virtual controller could not be connected.", status.Reason);
        Assert.True(status.Start.CanExecute(null));

        _h.Session.StartRefusal = null;
        await status.StartAsync();
        await status.StopAsync();
        Assert.Equal(("Ready", StatusTone.Ready), (status.StateText, status.Tone));
    }

    [Fact]
    public async Task The_log_has_each_session_and_never_a_key()
    {
        _h.MakeReady();
        var status = Create();
        var profile = new ProfileViewModel(_h.Services, _h.Workspace, null);
        profile.AddKey.Execute(null);
        profile.OnKey(new RawKeyEvent(new ScanCode(0x25), true, 1, ProfileViewModel.CaptureArmTicks));

        // A mapped key on another keyboard: the warning is logged, the key is not.
        _h.Keys.Containers[2] = Guid.NewGuid();
        await status.StartAsync();
        status.OnKey(new RawKeyEvent(DefaultProfiles.Key.W, true, 2, 0));
        await status.StopAsync();

        Assert.Contains("Session Running.", _h.Log);
        Assert.Contains($"Session ended (UserStop): {SessionEnd.For(EndReason.UserStop).Message}", _h.Log);
        Assert.Contains(_h.Log, line => line.StartsWith("Warning: A mapped key was pressed on another keyboard.", StringComparison.Ordinal));
        Assert.DoesNotContain(_h.Log, line => line.Contains("0x25", StringComparison.Ordinal) || line.Contains(DefaultProfiles.Key.W.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public void An_untested_board_the_user_agreed_to_try_can_start_and_is_named_on_the_card()
    {
        var store = _h.Services.Calibrations;
        foreach (var (key, index) in new[] { (DefaultProfiles.Key.W, 16), (DefaultProfiles.Key.S, 30), (DefaultProfiles.Key.A, 29), (DefaultProfiles.Key.D, 31) })
        {
            store.Put(AppHarness.Gen3, "1.0", key, KeyCalibration.Create(850, 3900, 40, index));
        }
        _h.Workspace.Board = new Board(AppHarness.Gen3Info, new FirmwareReading("1.0", null, null), Consented: true);
        _h.Workspace.Calibration = store.Load(AppHarness.Gen3, "1.0");
        _h.Workspace.GamePath = AppHarness.Game;
        _h.Workspace.ActiveProfile = DefaultProfiles.Forza();

        var status = Create();

        Assert.Null(status.Blocker);
        Assert.Contains("The Apex Pro Gen 3 is not on the tested list yet. If mapping acts oddly, stop it and report it on GitHub.", status.Warnings);
    }

    [Fact]
    public void A_setting_that_cannot_be_saved_says_so_on_the_status_card()
    {
        _h.Services.Settings.Save(new AppSettings());
        var status = Create();

        using (new FileStream(_h.File("settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            _h.Workspace.Remember(_h.Services.Settings, s => s with { GamePath = AppHarness.Game });
        }

        Assert.StartsWith("Settings could not be saved", _h.Workspace.SettingsProblem);
        Assert.Contains(_h.Workspace.SettingsProblem, status.Warnings);
    }

    [Fact]
    public void The_calibration_link_asks_for_the_calibration_page()
    {
        var status = Create();
        var asked = 0;
        status.CalibrationRequested += () => asked++;

        status.GoToCalibration.Execute(null);

        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task Start_hands_the_session_the_compiled_profile_and_the_stored_signatures()
    {
        _h.MakeReady();
        var status = Create();

        await status.StartAsync();

        var request = Assert.Single(_h.Session.Starts);
        Assert.Equal(AppHarness.Tkl, request.Keyboard);
        Assert.Equal(AppHarness.Game, request.GamePath);
        Assert.Equal(new GroupSignature(0x2000), request.Signatures![2]);
        Assert.Equal(new GroupSignature(0x1000), request.Signatures[3]);
        Assert.Equal(SessionState.Running, _h.Workspace.Session);
        Assert.Equal(ProfileJson.Serialize(DefaultProfiles.Forza()), _h.Workspace.RunningProfileText);
        Assert.Equal(("Mapping", StatusTone.Mapping), (status.StateText, status.Tone));
        Assert.False(status.Start.CanExecute(null));
        Assert.True(status.Stop.CanExecute(null));

        await status.StopAsync();

        Assert.Equal([EndReason.UserStop], _h.Session.Stops);
        Assert.Equal(SessionState.Idle, _h.Workspace.Session);
        Assert.Null(_h.Workspace.RunningProfileText);
        Assert.Equal("Ready", status.StateText);
        Assert.Equal("Press Start, then launch or switch to the game.", status.Reason);
    }

    [Fact]
    public async Task A_key_on_its_on_and_off_state_shows_why()
    {
        _h.MakeReady();
        var status = Create();
        await status.StartAsync();

        _h.Session.NextStatus = new SessionStatus(
            SessionState.Running, null, GameRunning: true, GameHasFocus: true, GameElevation: Elevation.Visible, FallbackKeys: 2,
            SensorProblem: "The keyboard stopped answering.", KeysAwaitingRelease: false, SubmitCount: 0, HookReinstalls: 0, RestartRequired: false);
        status.Tick(_h.Now);

        const string Warning = "2 analog keys are working as on/off keys because their readings are late or missing. They turn analog again when the readings return. " +
            "If this lasts, stop mapping, then unplug the keyboard and plug it back in.";
        Assert.Contains(Warning, status.Warnings);
        Assert.Contains("Warning: " + Warning, _h.Log);
        Assert.Contains("Sensor fault: The keyboard stopped answering.", _h.Log);

        // Logged once a session, not every time the card reads the status or the fault comes back.
        var faulty = _h.Session.NextStatus;
        status.Tick(_h.Now + StatusViewModel.RefreshMs);
        _h.Session.NextStatus = faulty with { FallbackKeys = 0, SensorProblem = null };
        status.Tick(_h.Now + 2 * StatusViewModel.RefreshMs);
        Assert.DoesNotContain(Warning, status.Warnings);
        _h.Session.NextStatus = faulty;
        status.Tick(_h.Now + 3 * StatusViewModel.RefreshMs);
        Assert.Single(_h.Log, line => line.StartsWith("Sensor fault", StringComparison.Ordinal));
        Assert.Single(_h.Log, line => line.StartsWith("Warning", StringComparison.Ordinal));

        await status.StopAsync();
        await status.StartAsync();
        status.Tick(_h.Now + 4 * StatusViewModel.RefreshMs);
        Assert.Equal(2, _h.Log.Count(line => line.StartsWith("Sensor fault", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_session_the_driver_ended_says_why_on_the_card_and_in_the_log()
    {
        const string Why = "The controller driver reported an error: the device is not connected.";
        _h.MakeReady();
        var status = Create();
        await status.StartAsync();

        _h.Session.LastEnd = new SessionEnd(EndReason.EngineFault, Why);
        _h.Session.Move(SessionState.Idle);

        Assert.Equal(Why, status.Reason);
        Assert.Contains("Session ended (EngineFault): " + Why, _h.Log);

        _h.Workspace.ProfileUnsaved = true;
        Assert.Equal(Why + " Start uses your saved bindings. To use your changes, save them in Edit profiles.", status.Reason);
    }

    [Fact]
    public async Task A_session_end_says_to_press_start_again_only_while_start_is_available()
    {
        _h.MakeReady();
        var status = Create();
        await status.StartAsync();
        _h.Session.LastEnd = SessionEnd.For(EndReason.SleepOrWake);
        _h.Session.Move(SessionState.Idle);
        Assert.Equal("Stopped because the PC went to sleep. Press Start to map again.", status.Reason);

        _h.Workspace.GamePath = null;
        Assert.Equal("Stopped because the PC went to sleep.", status.Reason);
        Assert.NotNull(status.Blocker);
    }

    [Fact]
    public async Task Until_the_game_runs_and_is_in_front_the_state_says_mapping_waits_for_it()
    {
        _h.MakeReady();
        var status = Create();
        await status.StartAsync();

        _h.Session.NextStatus = new SessionStatus(SessionState.Running, null, GameRunning: false, false, Elevation.Visible, 0, null, false, 0, 0, false);
        status.Tick(_h.Now);
        Assert.Equal("Mapping, waiting for the game", status.StateText);
        Assert.Equal("Launch the game. The controller starts moving once it is in front.", status.Reason);
        Assert.Empty(status.Warnings);

        _h.Session.NextStatus = _h.Session.NextStatus with { GameRunning = true, KeysAwaitingRelease = true, HookReinstalls = 2 };
        status.Tick(_h.Now + StatusViewModel.RefreshMs);
        Assert.Equal("Mapping, game in background", status.StateText);
        Assert.Equal("Switch to the game. If it does not see the controller, press Stop, close the game, press Start, then open the game again.", status.Reason);

        _h.Session.NextStatus = _h.Session.NextStatus with { GameHasFocus = true };
        status.Tick(_h.Now + 2 * StatusViewModel.RefreshMs);
        Assert.Equal("Mapping", status.StateText);
        Assert.Contains("A key that was already down stays off until you release it once.", status.Notes);
        Assert.Contains("Windows turned off key blocking 2 times, and the app turned it back on each time.", status.Notes);
        Assert.Empty(status.Warnings);

        // Only the note that changed is replaced.
        var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        status.Notes.CollectionChanged += (_, e) => changes.Add(e.Action);
        _h.Session.NextStatus = _h.Session.NextStatus with { HookReinstalls = 3 };
        status.Tick(_h.Now + 3 * StatusViewModel.RefreshMs);
        Assert.Equal([System.Collections.Specialized.NotifyCollectionChangedAction.Remove, System.Collections.Specialized.NotifyCollectionChangedAction.Add], changes);
        Assert.Contains("A key that was already down stays off until you release it once.", status.Notes);
    }

    [Fact]
    public async Task Until_the_session_sees_the_game_the_card_goes_by_the_game_list()
    {
        _h.MakeReady();
        _h.Workspace.GameElevation = Elevation.Elevated;
        var status = Create();
        var behind = new SessionStatus(SessionState.Running, null, GameRunning: true, GameHasFocus: false, Elevation.Visible, 0, null, false, 0, 0, false);
        _h.Session.NextStatus = behind;
        await status.StartAsync();
        status.Tick(_h.Now);
        Assert.Equal("Mapping, but the game runs as administrator", status.StateText);

        // In front, the session's own reading wins and then holds.
        _h.Session.NextStatus = behind with { GameHasFocus = true };
        status.Tick(_h.Now + StatusViewModel.RefreshMs);
        Assert.Equal("Mapping", status.StateText);
        _h.Session.NextStatus = behind;
        status.Tick(_h.Now + 2 * StatusViewModel.RefreshMs);
        Assert.Equal("Mapping, game in background", status.StateText);
    }

    [Fact]
    public async Task A_game_the_app_leaves_alone_says_why_and_one_windows_would_not_describe_is_not_called_elevated()
    {
        _h.MakeReady();
        var status = Create();
        await status.StartAsync();
        var elevated = new SessionStatus(SessionState.Running, null, true, true, Elevation.Elevated, 0, null, false, 0, 0, false);

        _h.Session.NextStatus = elevated;
        status.Tick(_h.Now);
        const string whatHappens = " Its keys reach it as plain key presses and the controller stays at rest. To map it, close this app, then right-click it and choose Run as administrator.";
        Assert.Contains("Because the game runs as administrator and this app does not, this app leaves it alone." + whatHappens, status.Warnings);
        Assert.Equal(("Mapping, but the game runs as administrator", StatusTone.NotReady), (status.StateText, status.Tone));

        // This window in front: the session no longer sees the game, but the cause still holds.
        _h.Session.NextStatus = elevated with { GameElevation = Elevation.Visible, GameHasFocus = false };
        status.Tick(_h.Now + StatusViewModel.RefreshMs / 2);
        Assert.Equal("Mapping, but the game runs as administrator", status.StateText);
        Assert.Contains(status.Warnings, w => w.StartsWith("Because the game runs as administrator", StringComparison.Ordinal));

        _h.Session.NextStatus = elevated with { GameElevation = Elevation.Unknown };
        status.Tick(_h.Now + StatusViewModel.RefreshMs);
        Assert.Contains("Windows would not say whether the game runs as administrator, so this app leaves it alone." + whatHappens, status.Warnings);
        Assert.DoesNotContain(status.Warnings, w => w.StartsWith("Because", StringComparison.Ordinal));
        Assert.Equal("Mapping, but the game may run as administrator", status.StateText);

        // A new copy of the game, not run as administrator.
        _h.Session.NextStatus = elevated with { GameRunning = false, GameElevation = Elevation.Visible, GameHasFocus = false };
        status.Tick(_h.Now + 2 * StatusViewModel.RefreshMs);
        _h.Session.NextStatus = elevated with { GameElevation = Elevation.Visible, GameHasFocus = true };
        status.Tick(_h.Now + 3 * StatusViewModel.RefreshMs);
        Assert.Equal("Mapping", status.StateText);
        Assert.DoesNotContain(status.Warnings, w => w.Contains("administrator", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_that_stays_at_the_sensor_s_limit_warns_after_a_few_seconds()
    {
        const string Warning = "W presses deeper than when it was calibrated, so it reaches full output early. Stop mapping and calibrate W again.";
        _h.MakeReady();
        var status = Create();
        await status.StartAsync();
        var atLimit = new SessionStatus(SessionState.Running, null, true, true, Elevation.Visible, 0, null, false, 0, 0, false, KeysAtLimit: [DefaultProfiles.Key.W]);

        _h.Session.NextStatus = atLimit;
        status.Tick(_h.Now);
        status.Tick(_h.Now + StatusViewModel.AtLimitWarningMs - 1);
        Assert.DoesNotContain(Warning, status.Warnings);

        status.Tick(_h.Now + StatusViewModel.AtLimitWarningMs);
        Assert.Contains(Warning, status.Warnings);

        _h.Session.NextStatus = atLimit with { KeysAtLimit = [] };
        status.Tick(_h.Now + StatusViewModel.AtLimitWarningMs + 250);
        Assert.DoesNotContain(Warning, status.Warnings);

        // After Stop, until W is calibrated again.
        const string Reminder = "While mapping, W pressed deeper than when it was calibrated. Calibrate W again.";
        await status.StopAsync();
        Assert.Contains(Reminder, status.Warnings);
        var calibration = _h.Workspace.Calibration!;
        // Unplugged and back: the same readings return, so the reminder stays.
        _h.Workspace.Calibration = null;
        _h.Workspace.Calibration = calibration;
        Assert.Contains(Reminder, status.Warnings);
        _h.Workspace.Calibration = calibration with
        {
            Keys = new Dictionary<ScanCode, KeyCalibration>(calibration.Keys) { [DefaultProfiles.Key.W] = KeyCalibration.Create(850, 4095, 40, 16) },
        };
        Assert.DoesNotContain(Reminder, status.Warnings);
    }

    [Fact]
    public async Task The_controller_update_rate_is_counted_over_a_second_and_hidden_while_paused()
    {
        _h.MakeReady();
        var status = Create();
        await status.StartAsync();
        var running = new SessionStatus(SessionState.Running, null, true, true, Elevation.Visible, 0, null, false, SubmitCount: 500, 0, false, CycleP50Ms: 1.2f, CycleP99Ms: 2.5f);

        _h.Session.NextStatus = running;
        status.Tick(_h.Now);
        _h.Session.NextStatus = running with { SubmitCount = 1500 };
        status.Tick(_h.Now + 1000);

        Assert.Equal(new MappingTiming($"{1.2:0.0} ms", $"{2.5:0.0} ms", "1000 Hz"), status.Timing);

        _h.Session.NextStatus = running with { GameHasFocus = false };
        status.Tick(_h.Now + 1100);
        Assert.Equal(new MappingTiming($"{1.2:0.0} ms", $"{2.5:0.0} ms", null), status.Timing);

        _h.Session.Move(SessionState.Paused);
        status.Tick(_h.Now + 1250);
        Assert.Null(status.Timing);
        Assert.Equal("Plug the same keyboard back in and mapping picks up again.", status.Reason);
    }

    [Fact]
    public void Restart_is_offered_only_when_a_controller_could_not_be_removed()
    {
        _h.MakeReady();
        var status = Create();
        Assert.False(status.RestartRequired);

        _h.Session.RestartRequired = true;
        _h.Session.LastEnd = SessionEnd.For(EndReason.EngineStalled);
        status.Tick(_h.Now);

        Assert.True(status.RestartRequired);
        Assert.Equal(SessionEnd.For(EndReason.RestartRequired).Message, status.Blocker);
        // The stall's own message ends with "Press Start to try again", which a restart has to come before.
        Assert.Null(status.Reason);
        Assert.Empty(status.Warnings);

        // A restart would lose edits the profile page has not saved.
        _h.Workspace.ProfileUnsaved = true;
        Assert.EndsWith("Save or discard your profile changes in Edit profiles first.", status.Blocker);
        Assert.False(status.Restart.CanExecute(null));

        _h.Workspace.ProfileUnsaved = false;
        status.Restart.Execute(null);
        Assert.Equal(1, _h.Restarts);
    }

    [Fact]
    public async Task A_mapped_key_from_another_keyboard_shows_the_notice_once_per_run_of_the_app()
    {
        _h.MakeReady();
        _h.Keys.Containers[1] = AppHarness.Tkl;
        _h.Keys.Containers[2] = Guid.NewGuid();
        var status = Create();
        await status.StartAsync();

        status.OnKey(new RawKeyEvent(DefaultProfiles.Key.W, true, 1, 0));
        status.OnKey(new RawKeyEvent(new ScanCode(0x25), true, 2, 0));
        Assert.DoesNotContain(status.Notes, MentionsOtherKeyboard);

        status.OnKey(new RawKeyEvent(DefaultProfiles.Key.W, true, 2, 0));
        Assert.Contains(status.Notes, MentionsOtherKeyboard);

        await status.StopAsync();
        Assert.DoesNotContain(status.Notes, MentionsOtherKeyboard);

        await status.StartAsync();
        status.OnKey(new RawKeyEvent(DefaultProfiles.Key.W, true, 2, 0));
        Assert.DoesNotContain(status.Notes, MentionsOtherKeyboard);
    }
}
