using System.Windows;
using ApexMapper.App.ViewModels;
using ApexMapper.Core.Bindings;
using ApexMapper.Core.Calibration;
using ApexMapper.Core.Keys;
using ApexMapper.Core.Profiles;
using ApexMapper.Windows.Input;
using ApexMapper.Windows.Session;
using Xunit;
using CoreResponse = ApexMapper.Core.Response.Response;

namespace ApexMapper.App.Tests.ViewModels;

public sealed class ProfileViewModelTests : IDisposable
{
    private static readonly ScanCode K = new(0x25);
    private static readonly ScanCode J = new(0x24);
    private static readonly ScanCode LeftCtrl = new(0x1D);
    private static readonly ScanCode Escape = new(0x01);

    private readonly AppHarness _h = new();

    public void Dispose() => _h.Dispose();

    private ProfileViewModel Create() => new(_h.Services, _h.Workspace, remembered: null);

    /// <summary>A press stamped just late enough for a capture that began at stamp zero, the harness's clock.</summary>
    private static RawKeyEvent Down(ScanCode key, nint device = 1) => new(key, true, device, ProfileViewModel.CaptureArmTicks);

    private static RawKeyEvent Up(ScanCode key) => new(key, false, 1, ProfileViewModel.CaptureArmTicks);

    private BindingRowViewModel RowOf(ProfileViewModel profile, ScanCode key) => profile.Rows.Single(r => !r.IsAxis && r.Key == key);

    [Fact]
    public void Capture_refuses_a_reserved_key_and_takes_the_next_physical_key_down()
    {
        var profile = Create();
        var rows = profile.Rows.Count;
        profile.AddKey.Execute(null);

        profile.OnKey(Down(K, device: 0));
        profile.OnKey(Up(K));
        profile.OnKey(Down(LeftCtrl));

        Assert.True(profile.IsCapturing);
        Assert.StartsWith("Ctrl, Alt, Windows and F12 cannot be mapped", profile.Prompt?.Title);

        profile.OnKey(Down(K));

        Assert.False(profile.IsCapturing);
        Assert.Equal(rows + 1, profile.Rows.Count);
        Assert.Equal(K, profile.SelectedRow!.Key);
        Assert.True(profile.IsDirty);
    }

    [Fact]
    public void An_axis_takes_two_keys_and_Esc_cancels()
    {
        var profile = Create();
        var rows = profile.Rows.Count;

        profile.AddAxis.Execute(null);
        profile.OnKey(Down(J));
        profile.OnKey(Down(Escape));

        Assert.False(profile.IsCapturing);
        Assert.Equal(rows, profile.Rows.Count);
        profile.OnKey(Up(J));

        profile.AddAxis.Execute(null);
        profile.OnKey(Down(J));
        profile.OnKey(Down(K));

        var axis = profile.SelectedRow!;
        Assert.True(axis.IsAxis);
        Assert.Equal(J, axis.NegativeKey);
        Assert.Equal(K, axis.Key);
    }

    [Fact]
    public void Capture_skips_the_press_that_started_it_and_auto_repeats()
    {
        var profile = Create();
        var enter = new ScanCode(0x1C);

        // Enter clicked the button: its press lands around the moment the capture began, then repeats.
        profile.AddKey.Execute(null);
        profile.OnKey(new RawKeyEvent(enter, true, 1, ProfileViewModel.CaptureArmTicks - 1));
        profile.OnKey(Down(enter));
        Assert.True(profile.IsCapturing);
        profile.OnKey(Up(enter));
        profile.OnKey(Down(K));
        Assert.Equal(K, profile.SelectedRow!.Key);

        // The first key of an axis still held past the repeat delay is not the second.
        profile.AddAxis.Execute(null);
        profile.OnKey(Down(J));
        profile.OnKey(Down(J));
        Assert.True(profile.IsCapturing);
        profile.OnKey(Down(new ScanCode(0x26)));
        Assert.Equal("0x24 and 0x26", profile.SelectedRow!.KeysText);
    }

    [Fact]
    public void The_editor_keeps_a_selection_after_removing_and_discarding_a_binding()
    {
        var profile = Create();
        profile.IsOpen = true;
        Assert.Same(profile.Rows[0], profile.SelectedRow);

        var w = RowOf(profile, DefaultProfiles.Key.W);
        var next = profile.Rows[profile.Rows.IndexOf(w) + 1];
        profile.SelectedRow = w;
        profile.Remove.Execute(null);
        Assert.Same(next, profile.SelectedRow);

        profile.Discard.Execute(null);
        Assert.Equal(next.Target, profile.SelectedRow!.Target);
        Assert.Contains(profile.SelectedRow, profile.Rows);
    }

    [Fact]
    public void Capture_refuses_a_key_another_binding_uses_and_keys_the_hook_reports_differently()
    {
        var profile = Create();
        profile.AddKey.Execute(null);

        profile.OnKey(Down(DefaultProfiles.Key.W));
        Assert.Equal(new Notice(Severity.Warning, "W is already bound to Right trigger", "Press the key to add. Esc cancels."), profile.Prompt);
        profile.OnKey(Down(new ScanCode(0xE11D)));
        Assert.StartsWith("0xE11D cannot be mapped", profile.Prompt?.Title);
        profile.OnKey(Down(new ScanCode(0x45)));
        Assert.StartsWith("0x45 cannot be mapped", profile.Prompt?.Title);
        Assert.True(profile.IsCapturing);

        // A row may keep its own key; an axis may not take its other direction's.
        profile.CancelCapture.Execute(null);
        profile.SelectedRow = profile.Rows.First(r => r.IsAxis);
        profile.CaptureNegativeKey.Execute(null);
        profile.OnKey(Down(profile.SelectedRow.Key));
        Assert.Equal(new Notice(Severity.Warning, "The two directions need different keys", "Press the key for left. Esc cancels."), profile.Prompt);
        profile.OnKey(Down(profile.SelectedRow.NegativeKey));
        Assert.False(profile.IsCapturing);
        Assert.False(profile.IsDirty);
    }

    [Fact]
    public void Discarding_during_a_capture_ends_it()
    {
        var profile = Create();
        profile.Name = "Drift";
        profile.AddKey.Execute(null);

        profile.Discard.Execute(null);

        Assert.False(profile.IsCapturing);
        Assert.Null(profile.Prompt);
        Assert.True(profile.CanEdit);
        profile.OnKey(Down(K));
        Assert.False(profile.IsDirty);
    }

    [Fact]
    public async Task The_editor_holds_still_while_a_save_waits_for_the_session_to_stop()
    {
        var profile = Create();
        _h.Workspace.RunningProfileText = ProfileJson.Serialize(_h.Workspace.ActiveProfile!);
        _h.Workspace.Session = SessionState.Running;
        Assert.Null(profile.HomeHint);
        profile.Name = "Forza edited!";
        Assert.Equal("Save or discard to switch profiles", profile.HomeHint);
        Assert.Equal(new Notice(Severity.Warning, "Saving stops mapping", "Press Start on Home to resume"), profile.SaveWarning);
        // Putting the running settings back means the save leaves mapping alone.
        profile.Name = "Forza";
        Assert.Equal(profile.SwitchHint, profile.ToolbarHint);
        profile.Name = "Forza edited";
        _h.Session.StopGate = new TaskCompletionSource();

        var saving = profile.SaveAsync();

        Assert.False(profile.CanEdit);
        Assert.False(profile.Save.CanExecute(null));
        Assert.False(profile.Discard.CanExecute(null));
        Assert.False(profile.Reset.CanExecute(null));
        _h.Session.StopGate.SetResult();
        await saving;
        Assert.True(profile.CanEdit);
        Assert.Equal("Forza edited", profile.Name);
    }

    [Fact]
    public async Task Save_points_to_the_invalid_binding_and_leaves_the_fix_in_the_editor()
    {
        var profile = Create();
        var w = RowOf(profile, DefaultProfiles.Key.W);

        w.Deadzone = 0.5;
        w.Saturation = 0.4;
        await profile.SaveAsync();
        Assert.Equal(new Notice(Severity.Error, "Fix W to save"), profile.Message);
        Assert.Equal("Fix W to save", profile.ToolbarHint);
        Assert.Equal(new Notice(Severity.Error, "End the dead zone before full output", "Lower the dead zone or raise full output"), w.DeadzoneProblem);

        profile.Name = " ";
        Assert.Equal(new Notice(Severity.Error, "Enter a profile name"), profile.Message);
        profile.Name = "Forza";

        w.Saturation = 1;
        w.Target = RowOf(profile, DefaultProfiles.Key.S).Target;
        await profile.SaveAsync();
        Assert.Equal(new Notice(Severity.Error, "Left trigger is bound to \"W\" and \"S\"", "Change one binding"), profile.Message);
        Assert.True(profile.IsDirty);

        // Fixing the edits clears the error.
        RowOf(profile, DefaultProfiles.Key.W).Target = PadTarget.RightTrigger;
        Assert.Null(profile.Message);
    }

    [Fact]
    public void The_preview_follows_the_key_in_counts_and_depth()
    {
        _h.ChooseTkl();
        var profile = Create();
        Assert.False(_h.Sensor.Wanted);
        profile.IsOpen = true;
        profile.SelectedRow = RowOf(profile, DefaultProfiles.Key.W);
        // The preview shows with a Custom preset's settings.
        Assert.False(_h.Sensor.Wanted);
        profile.SelectedRow.Preset = ResponsePreset.Custom;
        Assert.True(_h.Sensor.Wanted);

        profile.Tick();
        Assert.Null(profile.Marker);
        Assert.Equal(new Notice(Severity.Info, "Waiting for sensor readings"), profile.PreviewNote);
        var tkl = _h.Workspace.Board;
        _h.Workspace.Board = null;
        profile.Tick();
        Assert.Equal(new Notice(Severity.Info, "Connect and select your Apex Pro for live readings"), profile.PreviewNote);
        _h.Workspace.Board = tkl;

        _h.Sensor.Reading = AppHarness.Holding(16, 2375);
        profile.Tick();
        Assert.Null(profile.Marker);
        Assert.Equal(("W: 2375 counts", new Notice(Severity.Info, "Calibrate W to see key depth")), (profile.PreviewText, profile.PreviewNote));
        // An edit leaves the note in place rather than blanking it until the next reading.
        profile.SelectedRow.Deadzone = 0.05;
        Assert.Equal(new Notice(Severity.Info, "Calibrate W to see key depth"), profile.PreviewNote);
        profile.SelectedRow.Deadzone = 0;

        // A stick names both keys.
        profile.SelectedRow = profile.Rows.First(r => r.Target == PadTarget.LeftStickX);
        profile.SelectedRow.Preset = ResponsePreset.Custom;
        profile.Tick();
        Assert.Equal(new Notice(Severity.Info, "Calibrate A and D to see key depth"), profile.PreviewNote);
        profile.SelectedRow = profile.Rows.First(r => r.Target == PadTarget.RightStickX);
        profile.SelectedRow.Preset = ResponsePreset.Custom;
        profile.Tick();
        Assert.Equal(new Notice(Severity.Info, "Left and Right have no sensors", "Both work as on/off keys"), profile.PreviewNote);
        profile.SelectedRow = RowOf(profile, DefaultProfiles.Key.W);
        profile.SelectedRow.Preset = ResponsePreset.Custom;

        _h.CalibrateForza();
        _h.ChooseTkl();
        profile.Tick();
        var depth = Normalizer.Depth(_h.Workspace.Calibration!.Keys[DefaultProfiles.Key.W], 2375);
        var output = profile.SelectedRow.CurrentResponse.Map(depth);
        Assert.Equal(depth * ProfileViewModel.PreviewWidth, profile.Marker!.Value.X, 6);
        Assert.Equal((1 - output) * ProfileViewModel.PreviewHeight, profile.Marker.Value.Y, 6);
        Assert.Equal($"W: {depth:P0} pressed, output {output:P0}", profile.PreviewText);
        Assert.Null(profile.PreviewNote);
        Assert.Equal(51, profile.Curve.Count);
        Assert.Equal(new Point(0, ProfileViewModel.PreviewHeight), profile.Curve[0]);
        Assert.Equal(new Point(ProfileViewModel.PreviewWidth, 0), profile.Curve[^1]);

        _h.Workspace.Session = SessionState.Starting;
        Assert.False(_h.Sensor.Wanted);
        Assert.Null(profile.Marker);
        Assert.Equal(new Notice(Severity.Info, "Stop mapping for live readings"), profile.PreviewNote);
        Assert.Null(profile.PreviewText);

        _h.Workspace.Session = SessionState.Idle;
        Assert.True(_h.Sensor.Wanted);
        profile.IsOpen = false;
        Assert.False(_h.Sensor.Wanted);
    }

    [Fact]
    public void An_edit_marks_the_profile_unsaved_and_a_preset_sets_the_whole_response()
    {
        var profile = Create();
        var w = RowOf(profile, DefaultProfiles.Key.W);

        w.Deadzone = 0.1;
        Assert.True(profile.IsDirty);
        Assert.True(_h.Workspace.ProfileUnsaved);
        Assert.True(profile.Save.CanExecute(null));
        Assert.False(profile.CanSwitch);
        // The buttons an edit turns off say why.
        Assert.Equal(("Save or discard to create a profile", "Save or discard to reset bindings"), (profile.NewHint, profile.ResetHint));
        Assert.Equal(ResponsePreset.Custom, w.Preset);

        w.Preset = ResponsePreset.Default;
        Assert.Equal(CoreResponse.Default, w.CurrentResponse);
        Assert.Equal(ResponsePreset.Default, w.Preset);

        // What a screen reader says for the row in the list.
        Assert.Equal("W, Right trigger", w.ToString());
    }

    [Fact]
    public void The_default_response_is_not_editable_until_the_row_is_set_to_custom()
    {
        var profile = Create();
        var w = RowOf(profile, DefaultProfiles.Key.W);
        Assert.False(w.IsCustom);

        w.Preset = ResponsePreset.Custom;
        Assert.True(w.IsCustom);
        Assert.Equal(CoreResponse.Default, w.CurrentResponse);
        w.Preset = ResponsePreset.Default;
        Assert.False(w.IsCustom);
        Assert.False(profile.IsDirty);

        w.Exponent = 1;
        Assert.True(w.IsCustom);
        w.Preset = ResponsePreset.Default;
        Assert.False(w.IsCustom);
        Assert.Equal(CoreResponse.Default, w.CurrentResponse);
    }

    [Fact]
    public void The_default_preset_puts_back_every_setting_of_a_stick()
    {
        var profile = Create();
        var axis = profile.Rows.First(r => r.IsAxis);
        Assert.Equal(ResponsePreset.Default, axis.Preset);

        axis.Mode = AxisMode.Rate;
        axis.RateMs = 300;
        axis.Conflict = ConflictRule.Neutral;
        axis.PressRampMs = 50;
        Assert.Equal(ResponsePreset.Custom, axis.Preset);
        Assert.Equal("Custom", axis.CustomTag);
        Assert.EndsWith(", Custom", axis.Summary);

        axis.Preset = ResponsePreset.Default;
        Assert.Equal((AxisMode.Position, ConflictRule.LastInputWins, AxisBinding.DefaultRateMs, 0.0),
            (axis.Mode, axis.Conflict, axis.RateMs, axis.PressRampMs));
        Assert.Null(axis.CustomTag);
    }

    [Fact]
    public async Task A_saved_stick_setting_opens_as_custom()
    {
        var profile = Create();
        profile.Rows.First(r => r.IsAxis).ReleaseRampMs = 80;
        await profile.SaveAsync();

        Assert.Equal(ResponsePreset.Custom, profile.Rows.First(r => r.IsAxis).Preset);
        Assert.Equal(ResponsePreset.Default, RowOf(profile, DefaultProfiles.Key.W).Preset);
    }

    [Fact]
    public void A_stick_prompt_names_the_direction_its_axis_moves()
    {
        var profile = Create();
        profile.AddAxis.Execute(null);
        Assert.Equal(new Notice(Severity.Info, "Left stick Y", "Press the key for down. Esc cancels."), profile.Prompt);
        profile.OnKey(Down(J));
        Assert.Equal(new Notice(Severity.Info, "Press the key for up", "Esc cancels"), profile.Prompt);
        profile.OnKey(Down(DefaultProfiles.Key.W));
        Assert.Equal(new Notice(Severity.Warning, "W is already bound to Right trigger", "Press the key for up. Esc cancels."), profile.Prompt);
        profile.CancelCapture.Execute(null);

        profile.SelectedRow = profile.Rows.First(r => r.Target == PadTarget.LeftStickX);
        profile.CaptureNegativeKey.Execute(null);
        Assert.Equal(new Notice(Severity.Info, "Press the key for left", "Esc cancels"), profile.Prompt);
        Assert.Equal("The key for left", profile.SelectedRow.NegativeKeyHint);
    }

    [Fact]
    public async Task A_button_drops_a_hidden_response_that_would_not_save_and_adding_stops_when_every_input_is_bound()
    {
        var profile = Create();
        var w = RowOf(profile, DefaultProfiles.Key.W);
        w.Deadzone = 0.1;
        w.Saturation = 0.05;
        w.Target = PadTarget.ButtonA;
        RowOf(profile, DefaultProfiles.Key.Space).Target = PadTarget.RightTrigger;
        await profile.SaveAsync();
        Assert.Null(profile.Message);

        // The Forza profile binds three of the four stick axes.
        Assert.True(profile.AddAxis.CanExecute(null));
        profile.AddAxis.Execute(null);
        profile.OnKey(Down(J));
        profile.OnKey(Down(K));
        Assert.False(profile.AddAxis.CanExecute(null));
        Assert.Equal("All stick directions are bound. Select one to reassign.", profile.AddAxisHint);
    }

    [Fact]
    public void One_binding_is_open_at_a_time_and_opening_another_ends_a_capture()
    {
        var profile = Create();
        Assert.Null(profile.SelectedRow);
        var w = RowOf(profile, DefaultProfiles.Key.W);
        var s = RowOf(profile, DefaultProfiles.Key.S);

        w.IsExpanded = true;
        Assert.Same(w, profile.SelectedRow);
        profile.CaptureKey.Execute(null);
        Assert.True(w.IsCapturing);

        s.IsExpanded = true;
        Assert.Same(s, profile.SelectedRow);
        Assert.False(w.IsExpanded);
        Assert.False(w.IsCapturing);
        Assert.False(profile.IsCapturing);

        s.IsExpanded = false;
        Assert.Null(profile.SelectedRow);

        // Custom with nothing changed is Default again once the row closes.
        s.IsExpanded = true;
        s.Preset = ResponsePreset.Custom;
        s.IsExpanded = false;
        Assert.Equal(ResponsePreset.Default, s.Preset);
        Assert.Null(s.CustomTag);

        // Adding closes the open binding, and its prompt shows by the add buttons.
        w.IsExpanded = true;
        profile.AddKey.Execute(null);
        Assert.False(w.IsExpanded);
        Assert.True(profile.IsAdding);
    }

    [Fact]
    public async Task An_axis_switched_to_rate_saves_that_way()
    {
        var profile = Create();
        var axis = profile.Rows.First(r => r.IsAxis);

        axis.Mode = AxisMode.Rate;
        Assert.True(axis.IsRateMode);
        await profile.SaveAsync();

        Assert.Equal(AxisMode.Rate, _h.Workspace.ActiveProfile!.Axes.Single(a => a.NegativeKey == axis.NegativeKey).Mode);
    }

    [Fact]
    public void Changing_one_key_of_an_axis_leaves_the_other()
    {
        var profile = Create();
        var axis = profile.Rows.First(r => r.IsAxis);
        profile.SelectedRow = axis;
        var right = axis.Key;

        profile.CaptureNegativeKey.Execute(null);
        profile.OnKey(Down(J));

        Assert.Equal(J, axis.NegativeKey);
        Assert.Equal(right, axis.Key);
    }

    [Fact]
    public async Task Resetting_the_running_profile_stops_the_session()
    {
        var profile = Create();
        RowOf(profile, DefaultProfiles.Key.W).Deadzone = 0.1;
        await profile.SaveAsync();
        _h.Workspace.RunningProfileText = ProfileJson.Serialize(_h.Workspace.ActiveProfile!);
        _h.Workspace.Session = SessionState.Running;

        await profile.ResetAsync();

        Assert.Equal([EndReason.ProfileEdited], _h.Session.Stops);
        Assert.Equal(DefaultProfiles.Forza().Keys[0].Response, _h.Workspace.ActiveProfile!.Keys[0].Response);
    }

    [Fact]
    public async Task A_reset_of_the_running_profile_says_it_stops_mapping_and_holds_the_editor_until_it_has()
    {
        var profile = Create();
        profile.New.Execute(null);
        RowOf(profile, DefaultProfiles.Key.W).Deadzone = 0.1;
        await profile.SaveAsync();
        _h.Workspace.RunningProfileText = ProfileJson.Serialize(_h.Workspace.ActiveProfile!);
        _h.Workspace.Session = SessionState.Running;
        _h.Session.StopGate = new TaskCompletionSource();

        var resetting = profile.ResetAsync();

        Assert.EndsWith(" This stops mapping.", Assert.Single(_h.Dialogs.Messages));
        Assert.False(profile.Reset.CanExecute(null));
        Assert.False(profile.Delete.CanExecute(null));
        _h.Session.StopGate.SetResult();
        await resetting;
        Assert.True(profile.Delete.CanExecute(null));
    }

    [Fact]
    public void A_key_held_on_a_keyboard_that_was_unplugged_is_not_taken_for_a_repeat()
    {
        _h.ChooseTkl();
        var profile = Create();
        profile.OnKey(Down(K));

        // Unplugged with K down, so its key-up never came.
        _h.Workspace.Board = null;
        profile.AddKey.Execute(null);
        profile.OnKey(Down(K));

        Assert.Equal(K, profile.SelectedRow!.Key);
    }

    [Fact]
    public void The_profile_cannot_change_while_a_session_runs()
    {
        var profile = Create();
        profile.New.Execute(null);
        var forza = profile.Profiles.Single(p => p.Id == DefaultProfiles.ForzaId);
        _h.Workspace.Session = SessionState.Running;

        profile.Selected = forza;

        Assert.Equal("profile-2", profile.Selected!.Id);
        Assert.False(profile.CanSwitch);
        Assert.False(profile.New.CanExecute(null));
        Assert.Equal("Stop mapping to create a profile", profile.NewHint);
    }

    [Fact]
    public async Task Saving_the_running_profile_stops_the_session_only_when_the_saved_text_changed()
    {
        var profile = Create();
        _h.Workspace.RunningProfileText = ProfileJson.Serialize(_h.Workspace.ActiveProfile!);
        _h.Workspace.Session = SessionState.Running;

        await profile.SaveAsync();
        Assert.Empty(_h.Session.Stops);

        RowOf(profile, DefaultProfiles.Key.W).Deadzone = 0.1;
        await profile.SaveAsync();

        Assert.Equal([EndReason.ProfileEdited], _h.Session.Stops);
        Assert.Equal(0.1f, _h.Workspace.ActiveProfile!.Keys[0].Response.Deadzone, 6);
        Assert.False(profile.IsDirty);
    }

    [Fact]
    public async Task Deleting_the_running_profile_stops_the_session()
    {
        var profile = Create();
        profile.New.Execute(null);
        Assert.Equal("profile-2", profile.Selected!.Id);
        Assert.Equal("profile-2", _h.SavedSettings.ActiveProfile);
        _h.Workspace.RunningProfileText = ProfileJson.Serialize(_h.Workspace.ActiveProfile!);
        _h.Workspace.Session = SessionState.Running;

        _h.Dialogs.Answer = false;
        await profile.DeleteAsync();
        Assert.Empty(_h.Session.Stops);

        _h.Dialogs.Answer = true;
        await profile.DeleteAsync();

        Assert.Equal([EndReason.ProfileEdited], _h.Session.Stops);
        Assert.Equal(DefaultProfiles.ForzaId, profile.Selected!.Id);
        Assert.DoesNotContain(profile.Profiles, p => p.Id == "profile-2");
    }

    [Fact]
    public void Switching_profiles_waits_for_unsaved_edits()
    {
        var profile = Create();
        profile.New.Execute(null);
        var forza = profile.Profiles.Single(p => p.Id == DefaultProfiles.ForzaId);

        profile.Name = "Drift";
        profile.Selected = forza;

        Assert.Equal("profile-2", profile.Selected!.Id);
        Assert.False(profile.New.CanExecute(null));

        profile.Discard.Execute(null);
        profile.Selected = forza;

        Assert.Equal(DefaultProfiles.ForzaId, profile.Selected!.Id);
        Assert.Equal(DefaultProfiles.ForzaId, _h.SavedSettings.ActiveProfile);
    }
}
